<#
.SYNOPSIS
  Builds, tests and packages Orchard, and with -Publish creates the GitHub release.

.DESCRIPTION
  One script for both CI (.github/workflows/ci.yml and release.yml) and releases by hand.
  The version comes from Directory.Build.props and the release notes from CHANGELOG.md.

  pwsh tools/release.ps1                      # test + package win-x64 and win-arm64 into artifacts/release
  pwsh tools/release.ps1 -Runtimes win-x64    # quicker local check
  pwsh tools/release.ps1 -Publish             # also tag v<version> and create the GitHub release (needs gh)

  To release: bump <Version> in Directory.Build.props, add a "## [x.y.z]" section to CHANGELOG.md,
  merge to main, then push the tag (git tag vX.Y.Z && git push origin vX.Y.Z) and CI does the rest.
  While the repo is private, CI is switched off (no paid GitHub minutes), so run -Publish by hand.
#>
[CmdletBinding()]
param(
  [switch]$Publish,
  [switch]$NoBuild,
  [switch]$SkipTests,
  [string[]]$Runtimes = @('win-x64', 'win-arm64')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$PSNativeCommandUseErrorActionPreference = $true

$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$isCI = $env:GITHUB_ACTIONS -eq 'true'

function Step([string]$text) { Write-Host "==> $text" -ForegroundColor Cyan }

# Version and tag.
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props') -Raw
$version = @($props.Project.PropertyGroup | ForEach-Object { $_.Version }) | Where-Object { $_ } | Select-Object -First 1
if (-not $version -or $version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
  throw "Directory.Build.props has no valid <Version> (found '$version')."
}
$tag = "v$version"
$prerelease = $version.StartsWith('0.') -or $version.Contains('-')
if ($isCI -and $env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -ne $tag) {
  throw "Tag $($env:GITHUB_REF_NAME) does not match Directory.Build.props version $version. Bump the version or fix the tag."
}
Step "Orchard $version ($tag)$(if ($prerelease) { ', preview' })"

# Release notes from CHANGELOG.md: the lines under "## [x.y.z]" (or "## x.y.z") up to the next "## ".
function Get-ReleaseNotes {
  $path = Join-Path $root 'CHANGELOG.md'
  if (-not (Test-Path $path)) { return $null }
  $lines = Get-Content $path
  $escaped = [regex]::Escape($version)
  $start = -1
  for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -match "^##\s+\[?$escaped\]?(\s|$)") { $start = $i + 1; break }
  }
  if ($start -lt 0) { return $null }
  $body = New-Object System.Collections.Generic.List[string]
  for ($i = $start; $i -lt $lines.Count -and $lines[$i] -notmatch '^##\s'; $i++) { $body.Add($lines[$i]) }
  return ($body -join "`n").Trim()
}
$notes = Get-ReleaseNotes
if ($Publish -and -not $notes) { throw "CHANGELOG.md has no '## [$version]' section. Add release notes first." }

$artifacts = Join-Path $root 'artifacts'
$out = Join-Path $artifacts 'release'

if (-not $NoBuild) {
  if (Test-Path $artifacts) { Remove-Item $artifacts -Recurse -Force }
  New-Item -ItemType Directory -Force $out | Out-Null

  if (-not $SkipTests) {
    Step 'Build and test'
    dotnet build Orchard.slnx -c Release -p:ContinuousIntegrationBuild=$isCI
    dotnet test Orchard.slnx -c Release --no-build
  }

  foreach ($rid in $Runtimes) {
    Step "Publish $rid"
    $pub = Join-Path $artifacts "publish/$rid"
    dotnet publish src/Orchard/Orchard.csproj -c Release -r $rid -o $pub -p:ContinuousIntegrationBuild=$isCI
    $exe = Join-Path $pub 'Orchard.exe'
    if (-not (Test-Path $exe)) { throw "Publish for $rid produced no Orchard.exe." }

    # The published exe must run WPF bindings (0.3.0 and 0.3.1 crashed on the first drop-down or hover because
    # they were published without cultures). Only the exe for this machine's CPU can run here.
    $hostRid = if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') { 'win-arm64' } else { 'win-x64' }
    if ($rid -eq $hostRid) {
      Step "Self-check $rid"
      $checkOut = Join-Path $artifacts "selfcheck-$rid.txt"
      $check = Start-Process $exe -ArgumentList '--self-check' -Wait -PassThru -NoNewWindow -RedirectStandardOutput $checkOut
      $checkText = (Get-Content $checkOut -Raw -ErrorAction SilentlyContinue)
      Write-Host "  $checkText"
      if ($check.ExitCode -ne 0) { throw "Orchard.exe --self-check failed for $rid (exit $($check.ExitCode)): $checkText" }
    }

    # Zip: the exe plus installer, uninstaller, licence and readme.
    $stage = Join-Path $artifacts "stage/$rid"
    New-Item -ItemType Directory -Force $stage | Out-Null
    Copy-Item (Join-Path $pub '*') $stage -Recurse
    Get-ChildItem $stage -Filter '*.pdb' -Recurse | Remove-Item -Force
    Copy-Item install.ps1, uninstall.ps1, LICENSE, README.md $stage

    # Keyboard driver: INF, the unsigned prebuilt DLL for this zip's CPU with the pinned hashes, and the
    # scripts (plus their C# helper) that sign it on the user's PC at install time. See docs/keyboard-driver.md.
    $kbdArch = if ($rid -eq 'win-arm64') { 'arm64' } else { 'x64' }
    $kbd = Join-Path $stage 'drivers/keyboard'
    New-Item -ItemType Directory -Force (Join-Path $kbd "prebuilt/$kbdArch") | Out-Null
    Copy-Item drivers/keyboard/OrchardKeyboard.inf, drivers/keyboard/Install-OrchardKeyboardDriver.ps1,
      drivers/keyboard/Uninstall-OrchardKeyboardDriver.ps1, drivers/keyboard/OrchardKeyboardSetup.cs $kbd
    Copy-Item drivers/keyboard/prebuilt/package.json (Join-Path $kbd 'prebuilt')
    Copy-Item "drivers/keyboard/prebuilt/$kbdArch/OrchardKeyboard.dll" (Join-Path $kbd "prebuilt/$kbdArch")
    # Magic Mouse driver (USB, x64 only so far): same layout and per-PC signing. See docs/magic-mouse-driver.md.
    if ($rid -eq 'win-x64') {
      $mm = Join-Path $stage 'drivers/magicmouse'
      New-Item -ItemType Directory -Force (Join-Path $mm 'prebuilt/x64') | Out-Null
      Copy-Item drivers/magicmouse/OrchardMagicMouse.inf, drivers/magicmouse/Install-OrchardMagicMouseDriver.ps1,
        drivers/magicmouse/Uninstall-OrchardMagicMouseDriver.ps1, drivers/magicmouse/OrchardMagicMouseSetup.cs $mm
      Copy-Item drivers/magicmouse/prebuilt/package.json (Join-Path $mm 'prebuilt')
      Copy-Item drivers/magicmouse/prebuilt/x64/OrchardMagicMouse.dll (Join-Path $mm 'prebuilt/x64')
    }
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath (Join-Path $out "Orchard-$version-$rid.zip") -CompressionLevel Optimal

    # Standalone exe per architecture, so "download Orchard.exe and install.ps1" keeps working.
    $name = if ($rid -eq 'win-x64') { 'Orchard.exe' } else { "Orchard-$($rid.Substring(4)).exe" }
    Copy-Item $exe (Join-Path $out $name)
  }
  Copy-Item install.ps1, uninstall.ps1 $out

  Step 'Checksums'
  $sums = Get-ChildItem $out -File | Where-Object Name -ne 'SHA256SUMS.txt' | Sort-Object Name | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
  }
  Set-Content (Join-Path $out 'SHA256SUMS.txt') $sums -Encoding ascii
}

if (-not (Test-Path (Join-Path $out 'SHA256SUMS.txt'))) { throw "No packaged files in $out. Run without -NoBuild first." }

# What installed copies update from (src/Orchard/Platform/Updater.cs, src/Orchard.Core/Updates/ReleaseFeed.cs): the
# release's 'SHA256SUMS.txt' and "Orchard-<version>-<rid>.zip" for each CPU, listed in it with the hash of the file
# that is uploaded. Renaming either breaks updates for everyone already installed, so check before publishing.
Step 'Update assets'
$sumsText = Get-Content (Join-Path $out 'SHA256SUMS.txt') -Raw
foreach ($rid in $Runtimes) {
  $zipName = "Orchard-$version-$rid.zip"
  $zipPath = Join-Path $out $zipName
  if (-not (Test-Path $zipPath)) { throw "Missing ${zipName}: installed copies of Orchard update from it." }
  $zipHash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
  if ($sumsText -notmatch "(?m)^$zipHash  $([regex]::Escape($zipName))\r?$") { throw "SHA256SUMS.txt does not list $zipName with its current hash." }
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  $zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
  try {
    if (-not ($zip.Entries | Where-Object FullName -eq 'Orchard.exe')) { throw "$zipName has no Orchard.exe at its root." }
  } finally { $zip.Dispose() }
  Write-Host "  $zipName  $zipHash"
}
Get-ChildItem $out -File | ForEach-Object { '{0,-36} {1,8:N1} MB' -f $_.Name, ($_.Length / 1MB) }

if (-not $Publish) { Step "Done. Files in $out"; return }

# Publish.
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw 'GitHub CLI (gh) is needed for -Publish.' }
$PSNativeCommandUseErrorActionPreference = $false
$existing = gh release view $tag --json tagName 2>$null
$releaseExists = ($LASTEXITCODE -eq 0) -and $existing
$PSNativeCommandUseErrorActionPreference = $true
if ($releaseExists) { throw "Release $tag already exists. Bump the version instead of replacing a release." }

if (-not $isCI) {
  Step 'Checks before tagging'
  if (git status --porcelain) { throw 'Working tree has uncommitted changes. Commit or stash them first.' }
  git fetch origin --tags --quiet
  $branch = git rev-parse --abbrev-ref HEAD
  if ($branch -ne 'main') { throw "Release from main (you are on $branch)." }
  if ((git rev-parse HEAD) -ne (git rev-parse origin/main)) { throw 'Local main differs from origin/main. Pull or push first.' }
  $remoteTag = git ls-remote --tags origin "refs/tags/$tag"
  if (-not $remoteTag) {
    Step "Tag $tag"
    git tag -a $tag -m "Orchard $version"
    git push origin $tag
  }
}

Step "Create GitHub release $tag"
$notesFile = Join-Path $artifacts 'release-notes.md'
Set-Content $notesFile $notes -Encoding utf8
$ghArgs = @('release', 'create', $tag) + (Get-ChildItem $out -File | ForEach-Object FullName) +
  @('--title', "Orchard $version$(if ($prerelease) { ' (preview)' })", '--notes-file', $notesFile, '--verify-tag')
if ($prerelease) { $ghArgs += '--prerelease' }
gh @ghArgs
Step "Released $tag"
