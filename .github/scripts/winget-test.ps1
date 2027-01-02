# Makes the winget manifest for a release and tests it on this clean Windows machine:
#   1. winget finds the published Orchard and installs it.
#   2. The new manifest is valid and winget updates that copy with it.
#   3. The right build is installed, starts, and carries the globe key driver's files.
#   4. winget removes it again.
# The manifest is the newest one in microsoft/winget-pkgs with the version, hash, date and notes of the release.
# Run by .github/workflows/winget.yml. It needs GH_TOKEN for reading public releases; it publishes nothing.
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Out
)

$ErrorActionPreference = 'Stop'
$id = 'jiaweing.Orchard'
$repo = 'jiaweing/orchard'
$common = '--disable-interactivity', '--accept-source-agreements'

function Assert([bool]$Ok, [string]$What) {
    Write-Host ('{0} {1}' -f ($Ok ? 'ok  ' : 'FAIL'), $What)
    if (-not $Ok) { throw $What }
}

# A window nobody can answer would hold winget forever: after 90 seconds, say what is open and end it.
function Invoke-Winget {
    Write-Host "> winget $args"
    $watch = Start-ThreadJob {
        Start-Sleep -Seconds 90
        Get-CimInstance Win32_Process |
            Where-Object { $_.CreationDate -gt (Get-Date).AddMinutes(-3) -or $_.Name -match 'winget|Orchard|smartscreen|consent' } |
            Where-Object Name -notin 'svchost.exe', 'conhost.exe', 'WmiPrvSE.exe', 'RuntimeBroker.exe' |
            ForEach-Object {
                $title = (Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue).MainWindowTitle
                '{0} (from {1}) window "{2}": {3}' -f $_.Name, $_.ParentProcessId, $title, $_.CommandLine
            }
        Get-Process winget, WindowsPackageManagerServer, Orchard-Setup* -ErrorAction SilentlyContinue | Stop-Process -Force
    }
    & winget @args | Where-Object { $_ -match '\w' } | Out-Host
    $code = $LASTEXITCODE
    $open = Receive-Job $watch
    Remove-Job $watch -Force
    if ($open) {
        Write-Host 'winget did not end in 90 seconds. Open at that time:'
        $open | Out-Host
    }
    Assert ($code -eq 0) "winget $($args[0]) ends with code $code"
}

function Get-Installed {
    Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
        Where-Object { $_.PSChildName -eq '{30894144-5E9D-4BB0-9970-656284A9BB99}_is1' }
}

function Stop-Orchard {
    Get-Process Orchard -ErrorAction SilentlyContinue | Stop-Process -Force
}

# The manifest
$published = gh api 'repos/microsoft/winget-pkgs/contents/manifests/j/jiaweing/Orchard' --jq '.[].name' | Sort-Object { [version]$_ } | Select-Object -Last 1
Assert ([bool]$published) "winget-pkgs has Orchard $published"
$release = gh api "repos/$repo/releases/tags/v$Version" | ConvertFrom-Json
$setup = $release.assets | Where-Object name -eq 'Orchard-Setup.exe'
$hash = ($setup.digest -replace '^sha256:', '').ToUpperInvariant()
Assert ($hash -match '^[0-9A-F]{64}$') "the release has Orchard-Setup.exe with its SHA-256"
$notes = @($release.body -split '\r?\n' | Where-Object { $_.Trim() -and $_ -notmatch '^(Install:|Not affiliated)' } | ForEach-Object { '  ' + ($_ -replace '\*\*', '').TrimEnd() })
New-Item -ItemType Directory -Force $Out | Out-Null
foreach ($file in "$id.yaml", "$id.installer.yaml", "$id.locale.en-US.yaml") {
    $text = (gh api -H 'Accept: application/vnd.github.raw' "repos/microsoft/winget-pkgs/contents/manifests/j/jiaweing/Orchard/$published/$file") -join "`n"
    $text = $text.Replace("PackageVersion: $published", "PackageVersion: $Version").Replace("/v$published", "/v$Version")
    $text = $text -replace '(?m)^ReleaseDate: .*$', ('ReleaseDate: ' + ([datetime]$release.published_at).ToUniversalTime().ToString('yyyy-MM-dd'))
    $text = $text -replace '(?m)(InstallerSha256: ).*$', "`${1}$hash"
    $text = [regex]::Replace($text, '(?ms)^ReleaseNotes: \|-\n.*?(?=^ReleaseNotesUrl:)', { "ReleaseNotes: |-`n" + ($notes -join "`n") + "`n" })
    Assert (-not $text.Contains($published) -or $published -eq $Version) "$file names $Version only"
    [IO.File]::WriteAllText((Join-Path $Out $file), $text.TrimEnd() + "`n")
}

# winget itself
if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
    Write-Host 'This machine has no winget: installing the newest.'
    Install-PackageProvider NuGet -Force -ErrorAction SilentlyContinue | Out-Null
    Install-Module Microsoft.WinGet.Client -Force -Repository PSGallery
    Repair-WinGetPackageManager -AllUsers -Latest
    $env:PATH += ";$env:LOCALAPPDATA\Microsoft\WindowsApps"
}
Write-Host "winget $(winget --version)"
Invoke-Winget settings --enable LocalManifestFiles

# A winget older than the manifest's format (1.28) only warns that it does not know it, and installs it all the same.
& winget validate --manifest $Out --disable-interactivity | Where-Object { $_ -match '\w' } | Out-Host
$validated = $LASTEXITCODE
$old = [version](((winget --version) -replace '^v', '') -replace '-.*$', '') -lt [version]'1.28'
$warnings = -1978335192 # 0x8A150028, valid with warnings
Assert ($validated -eq 0 -or ($old -and $validated -eq $warnings)) "winget validate ends with code $validated"

# As anybody would install it today
Invoke-Winget source update --name winget --disable-interactivity
Invoke-Winget search --id $id --exact --source winget @common
Invoke-Winget install --id $id --exact --source winget --silent --accept-package-agreements @common
Assert ((Get-Installed).DisplayVersion -eq $published) "winget install put Orchard $((Get-Installed).DisplayVersion) in Apps"
Stop-Orchard

# The new manifest
if ($published -ne $Version) {
    # winget marks a download from a manifest file as unknown, and Windows (SmartScreen, then "Open File") waits for a
    # click that nobody can give here. An install from the winget source, as above, has no such prompts. Off on GitHub's
    # throwaway machines only.
    if ($env:GITHUB_ACTIONS) {
        $policy = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System'
        New-Item $policy -Force | Out-Null
        Set-ItemProperty $policy -Name EnableSmartScreen -Value 0 -Type DWord
        $files = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\Associations'
        New-Item $files -Force | Out-Null
        Set-ItemProperty $files -Name LowRiskFileTypes -Value '.exe'
    }
    Invoke-Winget upgrade --manifest $Out --silent --accept-package-agreements @common
}
$app = Get-Installed
Assert ($app.DisplayVersion -eq $Version) "Orchard $($app.DisplayVersion) is in Apps"
$folder = Join-Path $env:LOCALAPPDATA 'Programs\Orchard'
$exe = Join-Path $folder 'Orchard.exe'
Assert ((Get-Item $exe).VersionInfo.ProductVersion -like "$Version*") 'Orchard.exe has that version'
$bytes = [IO.File]::ReadAllBytes($exe)[0..4095]
$machine = [BitConverter]::ToUInt16($bytes, [BitConverter]::ToInt32($bytes, 60) + 4)
$arm = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64'
Assert ($machine -eq ($arm ? 0xAA64 : 0x8664)) ("the build is for this machine's CPU ({0:X4})" -f $machine)

# What the missing driver notice (#95) needs on a clean PC. No Apple keyboard here, so the notice itself must not show.
Assert (Test-Path (Join-Path $folder 'drivers\keyboard\Install-OrchardKeyboardDriver.ps1')) "the globe key driver's installer is there"
Assert (Test-Path (Join-Path $folder ('drivers\keyboard\prebuilt\' + ($arm ? 'arm64' : 'x64')))) "the globe key driver's files are there"
Stop-Orchard
$log = Join-Path $env:LOCALAPPDATA 'Orchard\logs\orchard.log'
Remove-Item $log -ErrorAction SilentlyContinue
Start-Process $exe
Start-Sleep -Seconds 35
Assert ([bool](Get-Process Orchard -ErrorAction SilentlyContinue)) 'Orchard runs'
$lines = Get-Content $log
$lines | Out-Host
Assert ([bool]($lines -match 'Globe key driver: not installed$')) 'Orchard sees that the driver is missing'
Assert (-not ($lines -match 'said so in a tray notice')) 'no notice without an Apple keyboard'
Stop-Orchard

Invoke-Winget uninstall --manifest $Out --silent --disable-interactivity
Assert (-not (Get-Installed) -and -not (Test-Path $exe)) 'winget uninstall removed it'
