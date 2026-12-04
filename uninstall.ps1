# Orchard per-user uninstaller.
# Usage: powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Programs\Orchard\uninstall.ps1" [-KeepSettings]
param([switch]$KeepSettings)

$dir = Join-Path $env:LOCALAPPDATA 'Programs\Orchard'
Get-Process Orchard -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

# Autostart entry.
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'Orchard' -ErrorAction SilentlyContinue
# Start menu shortcut.
Remove-Item (Join-Path ([Environment]::GetFolderPath('Programs')) 'Orchard.lnk') -ErrorAction SilentlyContinue
# Settings.
if (-not $KeepSettings) { Remove-Item (Join-Path $env:APPDATA 'Orchard') -Recurse -Force -ErrorAction SilentlyContinue }
# Program files (this script may live there; remove the exe first, then the folder).
Remove-Item (Join-Path $dir 'Orchard.exe') -Force -ErrorAction SilentlyContinue
Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue

Write-Host 'Orchard removed. Touchpad gesture settings it applied stay as normal Windows settings (Settings > Bluetooth & devices > Touchpad).'
