<#
.SYNOPSIS
    Removes the Magic Trackpad Precision Touchpad driver that Install-OrchardTrackpadDriver.ps1
    installed, and the Windows 10 certificate if that script added it.

.DESCRIPTION
    By default it removes only the Driver Store package recorded in
    %ProgramData%\Orchard\trackpad-driver.json. With -AllVersions it also removes every other
    MagicTrackpad2ForWindows package (provider "Vito Plantamura"), for example ones the user
    installed by hand. It never touches imbushuo, Apple or other vendors' packages.

    It uses pnputil /delete-driver <oemNN.inf> /uninstall, without /force. Once the driver is
    removed, the trackpad falls back to Windows' generic HID driver (basic pointer only).

    Works in Windows PowerShell 5.1 and PowerShell 7.

.NOTES
    Exit codes: 0 done (or nothing to do), 3010 done and reboot required, 1 failure,
    6 administrator rights needed.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch] $AllVersions,
    [switch] $KeepCertificate,
    [string] $PinsFile,
    [string] $StateDir = (Join-Path $env:ProgramData 'Orchard')
)

Set-StrictMode -Version 2.0
# $PSScriptRoot is empty inside param() defaults on Windows PowerShell 5.1, so resolve here.
if (-not $PinsFile) { $PinsFile = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) 'driver-pins.json' }
$ErrorActionPreference = 'Stop'

function Write-Step([string] $Message) { Write-Host "[Orchard trackpad] $Message" }

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Warning 'Run this script as administrator.'
    exit 6
}

$providerMatch = 'Vito Plantamura'
if (Test-Path $PinsFile) { $providerMatch = (Get-Content -Raw $PinsFile | ConvertFrom-Json).providerMatch }

$stateFile = Join-Path $StateDir 'trackpad-driver.json'
$state = $null
if (Test-Path $stateFile) { $state = Get-Content -Raw $stateFile | ConvertFrom-Json }

$ours = @(Get-WindowsDriver -Online | Where-Object {
        $_.OriginalFileName -like '*\amtptpdevice.inf' -and $_.ProviderName -match $providerMatch })

$targets = New-Object System.Collections.Generic.List[string]
if ($state -and $state.publishedName) { $targets.Add([string]$state.publishedName) }
elseif ($state) {
    # The install happened while no trackpad was connected, so the oem name was not known then.
    $ours | Where-Object { "$($_.Version)" -eq [string]$state.driverVersion } | ForEach-Object { $targets.Add($_.Driver) }
}
if ($AllVersions) { $ours | ForEach-Object { if (-not $targets.Contains($_.Driver)) { $targets.Add($_.Driver) } } }

$present = @($ours | ForEach-Object { $_.Driver })
$sysnative = Join-Path $env:SystemRoot 'Sysnative\pnputil.exe'
$pnputil = if (-not [Environment]::Is64BitProcess -and (Test-Path $sysnative)) { $sysnative } else { Join-Path $env:SystemRoot 'System32\pnputil.exe' }

$rebootNeeded = $false
$failed = $false
foreach ($oem in $targets) {
    if ($present -notcontains $oem) {
        Write-Step "$oem is no longer in the Driver Store; skipping."
        continue
    }
    if ($PSCmdlet.ShouldProcess($oem, 'pnputil /delete-driver /uninstall')) {
        Write-Step "Removing $oem"
        & $pnputil /delete-driver $oem /uninstall | ForEach-Object { Write-Verbose $_ }
        switch ($LASTEXITCODE) {
            0 { }
            3010 { $rebootNeeded = $true }
            default { Write-Warning "pnputil failed to remove $oem (exit code $LASTEXITCODE)."; $failed = $true }
        }
    }
}

if ($targets.Count -eq 0) { Write-Step 'No Orchard-installed trackpad driver found.' }

# Remove the Windows 10 certificate only if our installer added it.
if (-not $KeepCertificate -and $state -and $state.importedCertThumbprint -and -not $failed) {
    $thumb = [string]$state.importedCertThumbprint
    # Keep it if some other MagicTrackpad2ForWindows package still in the store depends on it.
    $remaining = @(Get-WindowsDriver -Online | Where-Object { $_.OriginalFileName -like '*\amtptpdevice.inf' -and $_.ProviderName -match $providerMatch })
    if ($remaining.Count -gt 0) {
        Write-Step "Keeping certificate $thumb because another MagicTrackpad2ForWindows package is still installed."
    }
    elseif ($PSCmdlet.ShouldProcess("LocalMachine\Root, LocalMachine\TrustedPublisher", "Remove certificate $thumb")) {
        foreach ($storeName in @('Root', 'TrustedPublisher')) {
            $path = "Cert:\LocalMachine\$storeName\$thumb"
            if (Test-Path $path) { Remove-Item -Path $path; Write-Step "Removed certificate from $storeName." }
        }
    }
}

if (-not $failed -and (Test-Path $stateFile) -and -not $WhatIfPreference) { Remove-Item $stateFile }

if ($failed) { exit 1 }
if ($rebootNeeded) { Write-Step 'Restart Windows to finish.'; exit 3010 }
exit 0
