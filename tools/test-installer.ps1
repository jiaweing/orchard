<#
.SYNOPSIS
  Installs Orchard-Setup.exe for the current user, installs it again over the top, then uninstalls it, and checks each
  step. Run by tools/release.ps1 on CI (and with -TestInstaller). It replaces an Orchard installed for this user.

  pwsh tools/test-installer.ps1 -Setup artifacts/release/Orchard-Setup.exe -Version 0.3.9
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory)][string]$Setup,
  [Parameter(Mandatory)][string]$Version
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$dir = Join-Path $env:LOCALAPPDATA 'Programs\Orchard'
$exe = Join-Path $dir 'Orchard.exe'
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Orchard.lnk'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{30894144-5E9D-4BB0-9970-656284A9BB99}_is1'
[xml]$props = Get-Content (Join-Path (Split-Path $PSScriptRoot -Parent) 'Directory.Build.props') -Raw
$publisher = @($props.Project.PropertyGroup | ForEach-Object { $_.Company }) | Where-Object { $_ } | Select-Object -First 1
$logDir = Join-Path ([IO.Path]::GetTempPath()) 'orchard-installer-test'
New-Item -ItemType Directory -Force $logDir | Out-Null

function Check([bool]$ok, [string]$what) {
  if (-not $ok) { throw "Installer test failed: $what" }
  Write-Host "  ok  $what"
}

function Install([string]$name) {
  $log = Join-Path $logDir "$name.log"
  $p = Start-Process $Setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/LAUNCH=0', "/LOG=`"$log`"" -Wait -PassThru
  if ($p.ExitCode -ne 0) { Get-Content $log -ErrorAction SilentlyContinue | Select-Object -Last 30; throw "Setup ($name) exited with $($p.ExitCode)." }
}

function Test-Installed([string]$name) {
  Check (Test-Path $exe) "$name puts Orchard.exe in $dir"
  Check (Test-Path (Join-Path $dir 'uninstall.ps1')) "$name puts uninstall.ps1 next to it"
  Check (Test-Path (Join-Path $dir 'drivers\keyboard\OrchardKeyboard.inf')) "$name puts the globe key driver files in drivers\keyboard"
  Check (Test-Path $lnk) "$name makes the Start menu shortcut"
  $entry = Get-ItemProperty $key -ErrorAction SilentlyContinue
  Check ($entry -and $entry.DisplayVersion -eq $Version) "$name lists Orchard $Version in Settings, Apps"
  Check ($entry.DisplayName -eq 'Orchard' -and $entry.Publisher -eq $publisher) "$name lists it as Orchard by $publisher"
  Check ($entry.DisplayIcon -like '*\Orchard.exe') "$name gives the entry Orchard's icon"
  Check ((Get-Item $exe).VersionInfo.ProductVersion -eq $Version) "$name installs Orchard.exe $Version"
  Check ((Get-Item $exe).VersionInfo.CompanyName -eq $publisher) "$name installs an Orchard.exe published by $publisher"
}

Write-Host "Orchard-Setup.exe $Version"
Install 'install'
Test-Installed 'Install'
Check (@(Get-Process Orchard -ErrorAction SilentlyContinue).Count -eq 0) '/LAUNCH=0 does not start Orchard'

# The installed exe must run (self-check covers WPF bindings and cultures). Only the build for this CPU can run here.
$check = Start-Process $exe -ArgumentList '--self-check' -Wait -PassThru -NoNewWindow -RedirectStandardOutput (Join-Path $logDir 'selfcheck.txt')
Check ($check.ExitCode -eq 0) "the installed Orchard.exe passes --self-check ($(Get-Content (Join-Path $logDir 'selfcheck.txt') -Raw))"

# Installing again over an existing install (the path of everyone who installed an older version) works too.
Install 'reinstall'
Test-Installed 'Reinstall'

# Installing over a running Orchard: Setup asks it to quit and ends it after 8 s if it does not. Both leave a working
# install, so only the install is checked; which way it went is reported.
Start-Process $exe -ArgumentList '--background' | Out-Null
for ($i = 0; $i -lt 40 -and @(Get-Process Orchard -ErrorAction SilentlyContinue).Count -eq 0; $i++) { Start-Sleep -Milliseconds 250 }
Start-Sleep -Seconds 3
$watch = [Diagnostics.Stopwatch]::StartNew()
Install 'over-running'
$watch.Stop()
Test-Installed 'Installing over a running Orchard'
Check (@(Get-Process Orchard -ErrorAction SilentlyContinue).Count -eq 0) 'Setup closes a running Orchard before replacing it'
$runLog = Get-Content (Join-Path $logDir 'over-running.log') -Raw
$how = if ($runLog -match 'Orchard quit\.') { 'it quit when asked' } elseif ($runLog -match 'Ending Orchard') { 'it did not answer the quit request and was ended' } else { 'it was not running' }
Write-Host ("  info  over a running Orchard: {0} ({1:N1} s for the whole install)" -f $how, $watch.Elapsed.TotalSeconds)

# Uninstall. The uninstaller copies itself to a temp folder and returns at once, so wait for the folder to go.
$uninstaller = (Get-ItemProperty $key).UninstallString.Trim('"')
Check (Test-Path $uninstaller) 'the uninstaller is where Settings, Apps runs it from'
Start-Process $uninstaller -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait
for ($i = 0; $i -lt 60 -and (Test-Path $dir); $i++) { Start-Sleep -Milliseconds 500 }
Check (-not (Test-Path $dir)) 'Uninstall removes the install folder'
Check (-not (Test-Path $lnk)) 'Uninstall removes the Start menu shortcut'
Check (-not (Test-Path $key)) 'Uninstall removes the Settings, Apps entry'
Check ($null -eq (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name Orchard -ErrorAction SilentlyContinue)) 'Uninstall leaves no start-at-sign-in entry'
Write-Host 'Installer test passed.'
