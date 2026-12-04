# Orchard per-user installer. No admin rights needed.
# Usage (from the folder containing Orchard.exe):  powershell -ExecutionPolicy Bypass -File install.ps1
param([string]$Source = (Join-Path $PSScriptRoot 'Orchard.exe'))

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Source)) { throw "Orchard.exe not found next to this script ($Source)." }

$dir = Join-Path $env:LOCALAPPDATA 'Programs\Orchard'
New-Item -ItemType Directory -Force $dir | Out-Null
Get-Process Orchard -ErrorAction SilentlyContinue | Stop-Process -Force
Copy-Item $Source (Join-Path $dir 'Orchard.exe') -Force
Copy-Item (Join-Path $PSScriptRoot 'uninstall.ps1') $dir -Force -ErrorAction SilentlyContinue
# The globe key driver's files, so the Keyboard tab can install it (the release zip carries them in drivers\keyboard).
$keyboardDriver = Join-Path $PSScriptRoot 'drivers\keyboard'
if (Test-Path (Join-Path $keyboardDriver 'Install-OrchardKeyboardDriver.ps1')) {
    $target = Join-Path $dir 'drivers\keyboard'
    Remove-Item $target -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
    Copy-Item $keyboardDriver $target -Recurse -Force
}

# Start menu shortcut.
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Orchard.lnk'
$shell = New-Object -ComObject WScript.Shell
$s = $shell.CreateShortcut($lnk)
$s.TargetPath = Join-Path $dir 'Orchard.exe'
$s.WorkingDirectory = $dir
$s.Description = 'Apple Magic Keyboard, Trackpad and Mouse support'
$s.Save()

# Start it; Orchard registers itself to start at sign-in (can be turned off in Settings).
Start-Process (Join-Path $dir 'Orchard.exe')
Write-Host "Orchard installed to $dir"
