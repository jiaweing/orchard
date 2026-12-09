# Orchard per-user uninstaller.
# Usage: powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Programs\Orchard\uninstall.ps1" [-KeepSettings]
param([switch]$KeepSettings)

$dir = Join-Path $env:LOCALAPPDATA 'Programs\Orchard'

# "Also work in admin windows": the elevated logon task, and a copy of Orchard running as administrator.
# Removing them needs administrator rights, so this asks Windows once.
$taskName = 'Orchard start as administrator'
& schtasks.exe /Query /TN $taskName *> $null
$hasTask = $LASTEXITCODE -eq 0
$settingsFile = Join-Path $env:APPDATA 'Orchard\settings.json'
if (-not $hasTask -and (Test-Path $settingsFile)) {
    # The task may not be readable without admin rights; the setting says whether Orchard made one.
    try { $hasTask = [bool](Get-Content $settingsFile -Raw | ConvertFrom-Json).StartAsAdmin } catch { }
}
if ($hasTask) {
    Write-Host 'Removing the task that starts Orchard as administrator (Windows asks for permission)...'
    $cmd = "schtasks.exe /End /TN '$taskName' *> `$null; schtasks.exe /Delete /TN '$taskName' /F *> `$null; Get-Process Orchard -ErrorAction SilentlyContinue | Stop-Process -Force"
    try {
        Start-Process powershell.exe -Verb RunAs -Wait -WindowStyle Hidden -ArgumentList '-NoProfile', '-Command', $cmd
    } catch {
        Write-Warning "The task '$taskName' was not removed. Delete it in Task Scheduler."
    }
}

Get-Process Orchard -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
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
# Updates Orchard downloaded and had not installed yet.
Remove-Item (Join-Path $env:LOCALAPPDATA 'Orchard\updates') -Recurse -Force -ErrorAction SilentlyContinue

Write-Host 'Orchard removed. Touchpad gesture settings it applied stay as normal Windows settings (Settings > Bluetooth & devices > Touchpad).'
