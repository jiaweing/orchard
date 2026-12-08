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
    Do nothing (except remove the safety task) if state.json says the install was confirmed. If it was
    confirmed for the first connection but state.json still names a pendingTransport (an Auto install
    whose second connection was not confirmed), remove only the packages added after the confirmed one
    (publishedName), reset the second connection's device nodes, point the driver service back at the
    package that stays, and restore FnMapping and LockMapping. The first connection keeps its driver.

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
# Driver 1.5.0.0 over Bluetooth: the keyboard collection HidBth and HIDClass make.
$BluetoothKeyboardIds = @($Pids | ForEach-Object { "HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&$_&COL01" })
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
    Write-Log "Exit code $Code."   # always: the installer's revert waits for this line
    if ($script:Helper) {
        [void][OrchardKeyboardSetup.Log]::Flush(3000)
        try { [OrchardKeyboardSetup.ConsoleWindow]::RestoreMode() } catch { }
    }
    exit $Code
}

Write-Log "Orchard keyboard driver uninstall (IfNotConfirmed=$IfNotConfirmed, KeepWinUsb=$KeepWinUsb); PowerShell $($PSVersionTable.PSVersion), process $PID"
# Child processes with a time limit. Uses the helper when it is loaded; plain .NET otherwise, so a run
# whose helper file is already gone (a late safety-task run) can still finish. A child that is too slow
# is left to finish on its own, never killed half-way.
function Invoke-Program([string] $Exe, [string] $Arguments, [int] $Seconds) {
    $lines = New-Object 'System.Collections.Generic.List[string]'
    if ($script:Helper) { $code = [OrchardKeyboardSetup.Proc]::Run($Exe, $Arguments, $Seconds * 1000, $lines, $false) }
    else {
        $psi = New-Object System.Diagnostics.ProcessStartInfo($Exe, $Arguments)
        $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
        $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
        $p = [System.Diagnostics.Process]::Start($psi)
        $out = $p.StandardOutput.ReadToEndAsync(); $err = $p.StandardError.ReadToEndAsync()
        if ($p.WaitForExit($Seconds * 1000)) {
            $code = $p.ExitCode
            foreach ($t in @($out.Result, $err.Result)) { foreach ($l in ($t -split "`r?`n")) { $lines.Add($l) } }
        }
        else { $code = -1; $lines.Add("(still running after $Seconds s; left to finish on its own)") }
    }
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
    [void](Invoke-Program (Join-Path $env:SystemRoot 'System32\schtasks.exe') ('/Delete /TN "{0}" /F' -f $TaskName) 120)
}
function Get-OrchardCertificates {
    @(foreach ($storeName in 'Root', 'TrustedPublisher', 'My') {
            Get-ChildItem "Cert:\LocalMachine\$storeName" -ErrorAction SilentlyContinue |
                Where-Object { $_.Subject.StartsWith($CertSubjectPrefix, [StringComparison]::Ordinal) }
        })
}

# One removal at a time. The installer's revert, the safety task (10-minute and start-up triggers) and a
# manual run can start close together on a slow PC (5 December: a second run started 6 s after the first
# had finished). A later run waits for the earlier one, then finds nothing left and exits 0.
$mutex = New-Object System.Threading.Mutex($false, 'Global\OrchardKeyboardDriverUninstall')
$owned = $false
try { $owned = $mutex.WaitOne([TimeSpan]::FromMinutes(30)) } catch [System.Threading.AbandonedMutexException] { $owned = $true }
if (-not $owned) { Write-Log 'Another Orchard keyboard driver removal is still running after 30 minutes; leaving it to finish.' -Warn; exit 0 }

# Everything already gone: nothing to do, and that is success (with or without the helper file).
if ($KeepWinUsb -and @(Get-OrchardPackages).Count -eq 0 -and -not (Test-Path $ServiceKey) -and
    @(Get-OrchardCertificates).Count -eq 0 -and -not (Test-Path $statePath)) {
    Write-Log 'Nothing left to remove: no Orchard keyboard driver package, certificate, settings or state (an earlier run removed them).'
    Unregister-SafetyTask
    Write-Log 'Exit code 0.'
    exit 0
}

$helperSource = Join-Path $here 'OrchardKeyboardSetup.cs'
try {
    if (-not (Test-Path -LiteralPath $helperSource)) { throw "missing file $helperSource" }
    Add-Type -Path $helperSource
    if ($script:LogFile) { [OrchardKeyboardSetup.Log]::Start($script:LogFile) }
    $script:Helper = $true
    Write-Log ('Console: ' + [OrchardKeyboardSetup.ConsoleWindow]::DisableQuickEdit())
}
catch {
    # Carry on without it: removing the package, the certificate and the settings needs no helper.
    # Only the device check and the key-ups are skipped.
    Write-Log "Native helper not loaded ($($_.Exception.Message)); removing without it (no device check, no key-ups)." -Warn
}

$state = $null
if (Test-Path $statePath) { try { $state = Get-Content -Raw $statePath | ConvertFrom-Json } catch { } }

$parametersKey = Join-Path $ServiceKey 'Parameters'
# Stop the driver adding Left Ctrl right away: with FnMapping=None it re-sends the keyboard's last report
# without it, so nothing stays held while pnputil takes its time. Then, before Windows lets go of the
# keyboard, the driver itself sends an all-keys-up report.
function Set-MappingNone {
    if (-not (Test-Path $parametersKey)) { return }
    try { New-ItemProperty -Path $parametersKey -Name FnMapping -PropertyType String -Value 'None' -Force | Out-Null; Write-Log 'FnMapping set to None for the removal.' }
    catch { Write-Log "Could not set FnMapping=None: $($_.Exception.Message)" -Warn }
    # Driver 1.6.0.0: no added Delete from the lock key either (older drivers ignore the value).
    try { New-ItemProperty -Path $parametersKey -Name LockMapping -PropertyType String -Value 'None' -Force | Out-Null }
    catch { Write-Log "Could not set LockMapping=None: $($_.Exception.Message)" -Warn }
}
# Key-ups for Ctrl, Shift, Alt and Win, when run in a user's session (the SYSTEM safety task runs in
# session 0, where it cannot reach the user's keyboard state).
$interactive = (Get-Process -Id $PID).SessionId -ne 0
function Invoke-ReleaseKeys([string] $When) {
    if (-not $interactive -or -not $script:Helper) { return }
    try { Write-Log ("Release stuck keys ($When): " + [OrchardKeyboardSetup.Keys]::ReleaseStuck()) } catch { Write-Log "Could not release keys: $($_.Exception.Message)" -Warn }
}

# Device nodes under these hardware IDs that still name the Orchard stack (MsHidUmdf, or WUDFRd as lower
# filter): removed, so the next connection is detected afresh with whatever driver ranks best then.
# Found through the registry, so a keyboard that is not connected right now is covered too.
function Remove-StaleNodes([string[]] $HardwareIds) {
    foreach ($hwKey in $HardwareIds) {
        foreach ($inst in @(Get-ChildItem -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Enum\$hwKey" -ErrorAction SilentlyContinue)) {
            $props = Get-ItemProperty $inst.PSPath -ErrorAction SilentlyContinue
            $service = if ($props -and $props.PSObject.Properties['Service']) { "$($props.Service)" } else { '' }
            $lower = if ($props -and $props.PSObject.Properties['LowerFilters']) { @($props.LowerFilters) } else { @() }
            if ($service -ne 'MsHidUmdf' -and -not ($lower -contains 'WUDFRd')) { continue }
            $instanceId = "$hwKey\$($inst.PSChildName)"
            Write-Log "$instanceId still names the Orchard stack (service $service); removing the device node so Windows sets it up again."
            $code = Invoke-Program $pnputil "/remove-device `"$instanceId`"" 300
            if ($code -ne 0 -and $code -ne 3010) { Write-Log "pnputil /remove-device exit code $code" -Warn; $script:problems++ }
        }
    }
}

# The file a UMDF service ImagePath names, as a path this script can test: "\SystemRoot\...", "%SystemRoot%\..."
# and "\??\C:\..." are all used by Windows.
function Resolve-ServiceImage([string] $Image) {
    if (-not $Image) { return $null }
    $p = $Image.Trim()
    if ($p.StartsWith('\??\')) { $p = $p.Substring(4) }
    if ($p -match '^\\SystemRoot\\') { $p = Join-Path $env:SystemRoot $p.Substring(12) }
    [Environment]::ExpandEnvironmentVariables($p)
}

# ImagePath with its Driver Store folder replaced by $Folder, in the same style as before (a missing value gets
# the style Windows writes for UMDF drivers in the Driver Store).
function Get-RepointedImage([string] $Image, [string] $Folder) {
    if ($Image -and $Image -match '(?i)\\FileRepository\\[^\\]+\\') {
        return [regex]::Replace($Image, '(?i)(\\FileRepository\\)[^\\]+(\\)', { param($m) $m.Groups[1].Value + $Folder + $m.Groups[2].Value }, 'None')
    }
    "\SystemRoot\System32\DriverStore\FileRepository\$Folder\OrchardKeyboard.dll"
}

# Waits until no present device under $Ids runs on one of the removed packages (or fails to start); after
# 45 s the stragglers are removed and enumerated afresh. Needs the helper's device queries.
function Wait-WindowsDriver([string[]] $Ids, [string[]] $Removed) {
    [void](Invoke-Program $pnputil '/scan-devices' 300)
    $deadline = (Get-Date).AddSeconds(120)
    $retried = $false
    $pending = @()
    do {
        Start-Sleep -Milliseconds 750
        try {
            $pending = @(Get-Devices $Ids | Where-Object { -not $_.Ok -or ($_.InfPath -and $Removed -contains $_.InfPath) })
        }
        catch { Write-Log "Device query: $($_.Exception.Message)" -Warn }
        if ($pending.Count -gt 0 -and -not $retried -and (Get-Date) -gt $deadline.AddSeconds(-75)) {
            # Still not settled after 45 s: remove the device node and let Windows enumerate it afresh.
            foreach ($d in $pending) {
                Write-Log "Re-enumerating $($d.InstanceId)"
                [void](Invoke-Program $pnputil "/remove-device `"$($d.InstanceId)`"" 300)
            }
            [void](Invoke-Program $pnputil '/scan-devices' 300)
            $retried = $true
        }
    } while ($pending.Count -gt 0 -and (Get-Date) -lt $deadline)
    $pending
}

if ($IfNotConfirmed -and $state -and $state.PSObject.Properties['confirmed'] -and $state.confirmed) {
    $pendingTransport = if ($state.PSObject.Properties['pendingTransport'] -and $state.pendingTransport) { [string]$state.pendingTransport } else { '' }
    $keep = if ($state.PSObject.Properties['publishedName'] -and $state.publishedName) { [string]$state.publishedName } else { '' }
    if (-not $pendingTransport) {
        Write-Log 'Install was confirmed; the safety net is not needed. Removing the task only.'
        Unregister-SafetyTask
        Exit-With 0
    }
    $all = @(Get-OrchardPackages)
    if ($keep -and $all -contains $keep) {
        # Auto install: the first connection was confirmed with package $keep; the second ($pendingTransport)
        # was not. Take away only what was added for the second one.
        Write-Log "The install was confirmed for its first connection ($keep) but not for $pendingTransport. Removing only what was added for $pendingTransport; the first connection keeps its driver."
        Set-MappingNone
        Invoke-ReleaseKeys 'before the removal'
        Start-Step "Remove the package added for $pendingTransport"
        $removed = @($all | Where-Object { $_ -ne $keep })
        # The UMDF service key both packages share, as it is before the removal (values only, not Parameters):
        # put back below if removing the second package takes the whole key with it.
        $serviceBackup = $null
        try {
            $sk = Get-Item -LiteralPath $ServiceKey -ErrorAction Stop
            $serviceBackup = @(foreach ($n in $sk.GetValueNames()) { @{ Name = $n; Value = $sk.GetValue($n, $null, 'DoNotExpandEnvironmentNames'); Kind = $sk.GetValueKind($n) } })
            Write-Log "Driver service key saved ($($serviceBackup.Count) values)."
        }
        catch { Write-Log "Driver service key not readable before the removal: $($_.Exception.Message)" -Warn }
        foreach ($p in $removed) {
            Write-Log "pnputil /delete-driver $p /uninstall /force"
            $code = Invoke-Program $pnputil "/delete-driver $p /uninstall /force" 900
            if ($code -ne 0 -and $code -ne 3010) { Write-Log "pnputil exit code $code for $p" -Warn; $problems++ }
        }
        if ($removed.Count -eq 0) { Write-Log "No package beyond $keep in the Driver Store (the second one was never added)." }
        Stop-Step

        # Both packages install the same UMDF service, and its ImagePath names the folder of the package
        # installed last. If that was the one just removed, point it at the package that stays, or the
        # first connection's driver would not load next time.
        Start-Step 'Point the driver service at the package that stays'
        if (-not (Test-Path -LiteralPath $ServiceKey) -and $serviceBackup) {
            try {
                New-Item -Path $ServiceKey -Force | Out-Null
                foreach ($v in $serviceBackup) { New-ItemProperty -Path $ServiceKey -Name $v.Name -PropertyType $v.Kind -Value $v.Value -Force | Out-Null }
                Write-Log 'The driver service key went with the removed package; put back as it was.' -Warn
            }
            catch { Write-Log "Could not put the driver service key back: $($_.Exception.Message)" -Warn; $problems++ }
        }
        $image = $null
        try { $image = (Get-Item -LiteralPath $ServiceKey -ErrorAction Stop).GetValue('ImagePath', $null, 'DoNotExpandEnvironmentNames') } catch { }
        $imageFile = Resolve-ServiceImage $image
        if ($imageFile -and (Test-Path -LiteralPath $imageFile)) { Write-Log "Driver service file: $image (present)." }
        else {
            $folder = @((Get-ItemProperty -LiteralPath "HKLM:\SYSTEM\DriverDatabase\DriverInfFiles\$keep" -Name Active -ErrorAction SilentlyContinue).Active)[0]
            if (-not $folder -or -not (Test-Path -LiteralPath (Join-Path $env:SystemRoot "System32\DriverStore\FileRepository\$folder\OrchardKeyboard.dll"))) {
                $found = @(Get-ChildItem (Join-Path $env:SystemRoot 'System32\DriverStore\FileRepository') -Directory -Filter 'orchardkeyboard.inf_*' -ErrorAction SilentlyContinue |
                        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'OrchardKeyboard.dll') })
                $folder = if ($found.Count -eq 1) { $found[0].Name } else { $null }
            }
            $newImage = if ($folder) { Get-RepointedImage $image $folder } else { $null }
            if ($newImage) {
                try { Set-ItemProperty -Path $ServiceKey -Name ImagePath -Value $newImage -ErrorAction Stop; Write-Log "Driver service file pointed at $newImage (package $keep)." }
                catch { Write-Log "Could not set the driver service file: $($_.Exception.Message)" -Warn; $problems++ }
            }
            else { Write-Log "The driver file of $keep was not found in the Driver Store (service file was $image)." -Warn; $problems++ }
        }
        Stop-Step

        $pendingIds = if ($pendingTransport -eq 'Bluetooth') { $BluetoothKeyboardIds } else { $KeyboardIds }
        Start-Step "Check the keyboard over $pendingTransport is back on Windows' driver"
        Remove-StaleNodes $pendingIds
        if ($script:Helper) {
            $left = @(Wait-WindowsDriver $pendingIds $removed)
            foreach ($d in @(Get-Devices $pendingIds)) { Write-Log ("Interface {0}: {1}, driver {2}, service {3}" -f $d.InstanceId, $d.Status, $d.InfPath, $d.Service) }
            if ($left.Count -gt 0) { Write-Log "The keyboard over $pendingTransport is not back on Windows' driver yet. Unplug it and plug it in again." -Warn; $problems++ }
        }
        else { [void](Invoke-Program $pnputil '/scan-devices' 300) }
        Stop-Step

        # The globe, lock key and modifier settings of the confirmed install (the removal set the first two to
        # None, and adding the second package may have emptied the Parameters key).
        $fn = if ($state.PSObject.Properties['fnMapping'] -and @('LeftCtrl', 'F24', 'None') -contains $state.fnMapping) { [string]$state.fnMapping } else { 'LeftCtrl' }
        $lock = if ($state.PSObject.Properties['lockMapping'] -and @('Delete', 'None') -contains $state.lockMapping) { [string]$state.lockMapping } else { 'Delete' }
        $layout = if ($state.PSObject.Properties['modifierLayout'] -and @('Native', 'SwapCommandOption', 'SwapCommandControl') -contains $state.modifierLayout) { [string]$state.modifierLayout } else { 'Native' }
        try {
            if (-not (Test-Path $parametersKey)) { New-Item -Path $parametersKey -Force | Out-Null }
            New-ItemProperty -Path $parametersKey -Name FnMapping -PropertyType String -Value $fn -Force | Out-Null
            New-ItemProperty -Path $parametersKey -Name LockMapping -PropertyType String -Value $lock -Force | Out-Null
            New-ItemProperty -Path $parametersKey -Name ModifierLayout -PropertyType String -Value $layout -Force | Out-Null
            Remove-ItemProperty -Path $parametersKey -Name DiagTrace -ErrorAction SilentlyContinue
            Write-Log "FnMapping=$fn, LockMapping=$lock and ModifierLayout=$layout restored for the first connection."
        }
        catch { Write-Log "Could not restore FnMapping, LockMapping and ModifierLayout: $($_.Exception.Message)" -Warn; $problems++ }

        Invoke-ReleaseKeys 'after the removal'
        if ($problems -gt 0) {
            # Leave pendingTransport and the task (its start-up trigger) in place, so this runs again.
            Write-Log "Finished with $problems problem(s); the safety task tries again at the next start-up." -Warn
            Exit-With 1
        }
        $state.pendingTransport = $null
        try { $state | ConvertTo-Json | Set-Content -Path $statePath -Encoding UTF8 } catch { Write-Log "Could not update state.json: $($_.Exception.Message)" -Warn }
        Unregister-SafetyTask
        Write-Log "Done: $pendingTransport is back on Windows' own driver; the first connection keeps the confirmed Orchard driver ($keep)."
        Exit-With 0
    }
    Write-Log "state.json names no package to keep ('$keep' is not in the Driver Store); removing everything." -Warn
}

# 0. FnMapping and LockMapping off, keys up (see Set-MappingNone).
Set-MappingNone
Invoke-ReleaseKeys 'before the removal'

# 1. Driver packages (this also takes the driver off the keyboard).
Start-Step 'Remove the driver packages'
$packages = @(Get-OrchardPackages)
foreach ($p in $packages) {
    Write-Log "pnputil /delete-driver $p /uninstall /force"
    # Generous: on 5 December this took 70 s on a busy PC. A slower pnputil is left running, never killed.
    $code = Invoke-Program $pnputil "/delete-driver $p /uninstall /force" 900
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
            $code = Invoke-Program $pnputil "/remove-device `"$instanceId`"" 300
            if ($code -ne 0 -and $code -ne 3010) { Write-Log "pnputil /remove-device exit code $code" -Warn; $problems++ }
        }
    }
    Stop-Step
}

# 2b. Keyboard devices that are not connected right now (for example the cable was plugged in to get
#     typing back, or an Auto install covered both connections) and still name Orchard's stack: remove
#     the device node, so the next connection is detected afresh with Windows' own keyboard driver.
#     Bluetooth keyboard collection and, since 0.3.8, the cable's keyboard interface.
Start-Step 'Check the Bluetooth keyboard collection and the cable''s keyboard interface'
Remove-StaleNodes ($BluetoothKeyboardIds + $KeyboardIds)
Stop-Step

# 3. Make sure the keyboard is back on Windows' own driver (needs the helper's device queries).
if ($script:Helper) {
    Start-Step 'Check the keyboard is back on Windows'' driver'
    $pending = @(Wait-WindowsDriver ($KeyboardIds + $BluetoothKeyboardIds) $packages)
    try {
        foreach ($d in Get-Devices ($KeyboardIds + $BluetoothKeyboardIds + @($Pids | ForEach-Object { "USB\VID_05AC&PID_$_&MI_00" }))) {
            Write-Log ("Interface {0}: {1}, driver {2}, service {3}" -f $d.InstanceId, $d.Status, $d.InfPath, $d.Service)
        }
    }
    catch { Write-Log "Device query: $($_.Exception.Message)" -Warn }
    if ($pending.Count -gt 0) {
        Write-Log 'The keyboard is not back on Windows'' driver yet. Unplug it and plug it in again.' -Warn
        $problems++
    }
    Stop-Step
}
else { [void](Invoke-Program $pnputil '/scan-devices' 300) }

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
