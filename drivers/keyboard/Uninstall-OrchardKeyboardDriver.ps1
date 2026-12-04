<#
.SYNOPSIS
    Removes the Orchard keyboard driver: the driver from the keyboard, the driver package from the
    Driver Store, the per-PC certificate, its registry settings, the safety-net task, and the WinUSB
    binding of the battery interface (MI_00). The Magic Keyboard goes back to Windows' own drivers.

.DESCRIPTION
    Run elevated. Install-OrchardKeyboardDriver.ps1 also runs it to revert, and so does the SYSTEM
    scheduled task "Orchard keyboard driver safety revert" (with -IfNotConfirmed) when an install was
    never confirmed. Safe to run more than once; it only touches what Orchard created (packages whose
    catalog is OrchardKeyboard.cat, certificates whose subject is "CN=Orchard Keyboard Driver ...",
    WinUSB bindings that carry Orchard's interface GUID).

    Like the installer it uses no WMI, puts time limits on everything that can block, and logs every
    step before and after it runs.

    Works in Windows PowerShell 5.1 and PowerShell 7.

.PARAMETER IfNotConfirmed
    Do nothing (except remove the safety task) if state.json says the install was confirmed.

.PARAMETER KeepLogs
    Keep the logs folder under the state folder.

.PARAMETER KeepWinUsb
    Leave the battery interface (MI_00) on WinUSB. The installer and the safety task use this when they
    revert, since they never bind it before an install is confirmed.

.EXAMPLE
    Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File "D:\Code\orchard\drivers\keyboard\Uninstall-OrchardKeyboardDriver.ps1"'

.NOTES
    Exit codes: 0 removed (or nothing to remove); 1 something could not be removed (see output);
    6 administrator rights needed.
#>
[CmdletBinding()]
param(
    [switch] $IfNotConfirmed,
    [switch] $KeepLogs,
    [switch] $KeepWinUsb,
    [string] $StateDir = (Join-Path $env:ProgramData 'Orchard\keyboard-driver')
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$Pids = @('0320', '0321', '0322')
$KeyboardIds = @($Pids | ForEach-Object { "USB\VID_05AC&PID_$_&MI_01" })
$WinUsbInterfaceGuid = '{6E8F2A41-1D7B-4C1E-9B0A-0C4A5F0D3B21}'
$CertSubjectPrefix = 'CN=Orchard Keyboard Driver'
$TaskName = 'Orchard keyboard driver safety revert'
$ServiceKey = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardKeyboard'
$statePath = Join-Path $StateDir 'state.json'
$pnputil = Join-Path $env:SystemRoot 'System32\pnputil.exe'
$problems = 0

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Warning 'Run this script as administrator.'
    exit 6
}

$logDir = Join-Path $StateDir 'logs'
$script:LogFile = $null
if (Test-Path $StateDir) {
    if (-not (Test-Path $logDir)) { New-Item -ItemType Directory -Path $logDir -Force | Out-Null }
    $script:LogFile = Join-Path $logDir ('uninstall-{0:yyyyMMdd-HHmmss}.log' -f (Get-Date))
}
$script:Helper = $false
function Write-Log([string] $Message, [switch] $Warn) {
    $level = if ($Warn) { 'warn' } else { 'info' }
    if ($script:Helper) { [OrchardKeyboardSetup.Log]::Write($Message, $level); return }
    if ($script:LogFile) { try { Add-Content -Path $script:LogFile -Value ('{0:HH:mm:ss} {1}' -f (Get-Date), $Message) -Encoding UTF8 } catch { } }
}
function Start-Step([string] $Name) { if ($script:Helper) { [OrchardKeyboardSetup.Log]::BeginStep($Name) } }
function Stop-Step { if ($script:Helper) { [OrchardKeyboardSetup.Log]::EndStep() } }
function Exit-With([int] $Code) {
    Stop-Step
    if ($script:Helper) {
        Write-Log "Exit code $Code."
        [void][OrchardKeyboardSetup.Log]::Flush(3000)
        try { [OrchardKeyboardSetup.ConsoleWindow]::RestoreMode() } catch { }
    }
    exit $Code
}

Write-Log "Orchard keyboard driver uninstall (IfNotConfirmed=$IfNotConfirmed, KeepWinUsb=$KeepWinUsb); PowerShell $($PSVersionTable.PSVersion), process $PID"
$helperSource = Join-Path $here 'OrchardKeyboardSetup.cs'
try {
    Add-Type -Path $helperSource
    if ($script:LogFile) { [OrchardKeyboardSetup.Log]::Start($script:LogFile) }
    $script:Helper = $true
    Write-Log ('Console: ' + [OrchardKeyboardSetup.ConsoleWindow]::DisableQuickEdit())
}
catch {
    Write-Log "Could not load the native helper ($helperSource): $($_.Exception.Message)" -Warn
    Write-Warning "Could not load $helperSource. Run the uninstall script from the folder it came with."
    exit 1
}

function Invoke-Program([string] $Exe, [string] $Arguments, [int] $Seconds) {
    $lines = New-Object 'System.Collections.Generic.List[string]'
    $code = [OrchardKeyboardSetup.Proc]::Run($Exe, $Arguments, $Seconds * 1000, $lines)
    foreach ($l in $lines) { if ($l.Trim()) { Write-Log "  $l" } }
    $code
}
function Get-Devices([string[]] $Prefixes) { @([OrchardKeyboardSetup.Pnp]::Find([string[]]$Prefixes)) }
function Get-OrchardPackages {
    @(Get-ChildItem (Join-Path $env:SystemRoot 'INF') -Filter 'oem*.inf' -ErrorAction SilentlyContinue | Where-Object {
            Select-String -LiteralPath $_.FullName -Pattern '^\s*CatalogFile\s*=\s*OrchardKeyboard\.cat\s*$' -Quiet
        } | ForEach-Object Name)
}
function Unregister-SafetyTask {
    [void](Invoke-Program (Join-Path $env:SystemRoot 'System32\schtasks.exe') ('/Delete /TN "{0}" /F' -f $TaskName) 60)
}

$state = $null
if (Test-Path $statePath) { try { $state = Get-Content -Raw $statePath | ConvertFrom-Json } catch { } }

if ($IfNotConfirmed -and $state -and $state.PSObject.Properties['confirmed'] -and $state.confirmed) {
    Write-Log 'Install was confirmed; the safety net is not needed. Removing the task only.'
    Unregister-SafetyTask
    Exit-With 0
}

# 0. Stop the driver adding Left Ctrl right away: with FnMapping=None it re-sends the keyboard's last
#    report without it, so nothing stays held while pnputil takes its time. Then, before Windows lets go
#    of the keyboard, the driver itself sends an all-keys-up report.
$parametersKey = Join-Path $ServiceKey 'Parameters'
if (Test-Path $parametersKey) {
    try { New-ItemProperty -Path $parametersKey -Name FnMapping -PropertyType String -Value 'None' -Force | Out-Null; Write-Log 'FnMapping set to None for the removal.' }
    catch { Write-Log "Could not set FnMapping=None: $($_.Exception.Message)" -Warn }
}
# Key-ups for Ctrl, Shift, Alt and Win, when run in a user's session (the SYSTEM safety task runs in
# session 0, where it cannot reach the user's keyboard state).
$interactive = (Get-Process -Id $PID).SessionId -ne 0
function Invoke-ReleaseKeys([string] $When) {
    if (-not $interactive) { return }
    try { Write-Log ("Release stuck keys ($When): " + [OrchardKeyboardSetup.Keys]::ReleaseStuck()) } catch { Write-Log "Could not release keys: $($_.Exception.Message)" -Warn }
}
Invoke-ReleaseKeys 'before the removal'

# 1. Driver packages (this also takes the driver off the keyboard).
Start-Step 'Remove the driver packages'
$packages = @(Get-OrchardPackages)
foreach ($p in $packages) {
    Write-Log "pnputil /delete-driver $p /uninstall /force"
    $code = Invoke-Program $pnputil "/delete-driver $p /uninstall /force" 300
    if ($code -ne 0 -and $code -ne 3010) { Write-Log "pnputil exit code $code for $p" -Warn; $problems++ }
}
if ($packages.Count -eq 0) { Write-Log 'No Orchard keyboard driver package in the Driver Store.' }
Stop-Step

# 2. Battery interface: undo Orchard's WinUSB binding. Found through the registry, so a keyboard that
#    is unplugged right now is covered too. Removing the device node lets Windows detect it afresh
#    with its normal driver.
if (-not $KeepWinUsb) {
    Start-Step 'Undo the WinUSB binding of the battery interface (MI_00)'
    foreach ($pid_ in $Pids) {
        $base = "HKLM:\SYSTEM\CurrentControlSet\Enum\USB\VID_05AC&PID_$pid_&MI_00"
        foreach ($inst in @(Get-ChildItem $base -ErrorAction SilentlyContinue)) {
            $instanceId = "USB\VID_05AC&PID_$pid_&MI_00\$($inst.PSChildName)"
            $service = (Get-ItemProperty $inst.PSPath -Name Service -ErrorAction SilentlyContinue).Service
            $params = Join-Path $inst.PSPath 'Device Parameters'
            $guids = @((Get-ItemProperty $params -Name DeviceInterfaceGUIDs -ErrorAction SilentlyContinue).DeviceInterfaceGUIDs)
            if ("$service" -ne 'WinUSB' -or @($guids | Where-Object { $_ -eq $WinUsbInterfaceGuid }).Count -eq 0) { continue }
            Write-Log "$instanceId is on WinUSB with Orchard's interface GUID; removing the binding."
            try { Remove-ItemProperty -Path $params -Name DeviceInterfaceGUIDs -ErrorAction Stop } catch { Write-Log "  $($_.Exception.Message)" -Warn }
            $code = Invoke-Program $pnputil "/remove-device `"$instanceId`"" 120
            if ($code -ne 0 -and $code -ne 3010) { Write-Log "pnputil /remove-device exit code $code" -Warn; $problems++ }
        }
    }
    Stop-Step
}

# 3. Make sure the keyboard is back on Windows' own driver.
Start-Step 'Check the keyboard is back on Windows'' driver'
[void](Invoke-Program $pnputil '/scan-devices' 120)
$deadline = (Get-Date).AddSeconds(30)
$retried = $false
$pending = @()
do {
    Start-Sleep -Milliseconds 750
    try {
        $pending = @(Get-Devices $KeyboardIds | Where-Object { -not $_.Ok -or ($_.InfPath -and $packages -contains $_.InfPath) })
    }
    catch { Write-Log "Device query: $($_.Exception.Message)" -Warn }
    if ($pending.Count -gt 0 -and -not $retried -and (Get-Date) -gt $deadline.AddSeconds(-15)) {
        # Still not settled after 15 s: remove the device node and let Windows enumerate it afresh.
        foreach ($d in $pending) {
            Write-Log "Re-enumerating $($d.InstanceId)"
            [void](Invoke-Program $pnputil "/remove-device `"$($d.InstanceId)`"" 120)
        }
        [void](Invoke-Program $pnputil '/scan-devices' 120)
        $retried = $true
    }
} while ($pending.Count -gt 0 -and (Get-Date) -lt $deadline)
try {
    foreach ($d in Get-Devices ($KeyboardIds + @($Pids | ForEach-Object { "USB\VID_05AC&PID_$_&MI_00" }))) {
        Write-Log ("Interface {0}: {1}, driver {2}, service {3}" -f $d.InstanceId, $d.Status, $d.InfPath, $d.Service)
    }
}
catch { Write-Log "Device query: $($_.Exception.Message)" -Warn }
if ($pending.Count -gt 0) {
    Write-Log 'The keyboard is not back on Windows'' driver yet. Unplug it and plug it in again.' -Warn
    $problems++
}
Stop-Step

# 4. Certificates Orchard created (public parts in Root and TrustedPublisher; My only if a run was cut short).
Start-Step 'Remove the per-PC certificate'
$thumbs = New-Object System.Collections.Generic.List[string]
if ($state -and $state.PSObject.Properties['certThumbprint'] -and $state.certThumbprint) { $thumbs.Add([string]$state.certThumbprint) }
foreach ($storeName in 'Root', 'TrustedPublisher', 'My') {
    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store($storeName, 'LocalMachine')
    try {
        $store.Open('ReadWrite')
        foreach ($c in @($store.Certificates)) {
            if ($c.Subject.StartsWith($CertSubjectPrefix, [StringComparison]::Ordinal) -or $thumbs -contains $c.Thumbprint) {
                if ($storeName -eq 'My' -and $c.HasPrivateKey) {
                    try {
                        $k = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($c)
                        if ($k -is [System.Security.Cryptography.RSACng]) { $k.Key.Delete() }
                    } catch { }
                }
                $store.Remove($c)
                Write-Log "Removed certificate $($c.Thumbprint) ($($c.Subject)) from LocalMachine\$storeName."
            }
        }
    }
    catch { Write-Log "Could not clean LocalMachine\${storeName}: $($_.Exception.Message)" -Warn; $problems++ }
    finally { $store.Close() }
}
Stop-Step

# 5. Settings and the UMDF service entry.
if (@(Get-OrchardPackages).Count -eq 0 -and (Test-Path $ServiceKey)) {
    try { Remove-Item -Path $ServiceKey -Recurse -Force; Write-Log 'Removed the OrchardKeyboard UMDF service settings.' }
    catch { Write-Log "Could not remove ${ServiceKey}: $($_.Exception.Message)" -Warn; $problems++ }
}

# 6. Safety task and state. The helper source this script runs from stays until the very end.
Unregister-SafetyTask
if (Test-Path $StateDir) {
    Get-ChildItem $StateDir -Force | Where-Object { -not ($KeepLogs -and $_.Name -eq 'logs') } |
        ForEach-Object { try { Remove-Item $_.FullName -Recurse -Force -ErrorAction Stop } catch { } }
}

Invoke-ReleaseKeys 'after the removal'
if ($problems -gt 0) { Write-Log "Finished with $problems problem(s)." -Warn; Exit-With 1 }
Write-Log 'Orchard keyboard driver removed. The Magic Keyboard uses Windows'' own driver.'
Exit-With 0
