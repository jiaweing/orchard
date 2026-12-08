<#
.SYNOPSIS
    Installs the Orchard keyboard driver for the Apple Magic Keyboard (USB-C 2024: A3203 PID 0x0320, and
    the Touch ID models PID 0x0321 and 0x0322) so the Fn/globe key works on Windows (as Left Ctrl by
    default). Reverts by itself unless you confirm from the Apple keyboard within 90 seconds.

.DESCRIPTION
    Run elevated, with the keyboard connected by a USB-C data cable or over Bluetooth. By default (-Transport
    Auto) one run covers both connections: first the one the keyboard uses now, then it asks you to plug in
    or unplug the cable and confirms globe again over the other one. Over Bluetooth the driver goes on the
    keyboard's HID collection in place of Windows' kbdhid (see docs/keyboard-driver.md); if the keyboard
    stops typing during the first part over Bluetooth, plugging the cable in brings it back at once (the
    first package covers Bluetooth only, so USB keeps Windows' driver). The script:

      1. checks Windows 11 (x64 or ARM64), the keyboard, and conflicting keyboard drivers;
      2. checks the prebuilt OrchardKeyboard.dll for this CPU against prebuilt\package.json (SHA-256);
      3. signs the driver package on this PC: creates a self-signed code-signing certificate, adds it to
         LocalMachine\Root and TrustedPublisher, signs the DLL and a catalog, then DELETES the private
         key (and checks the key file is gone), so nothing else can ever be signed with it. No WDK, no
         test signing, no Secure Boot or BCD change;
      4. arms a safety net: a SYSTEM scheduled task that removes everything again in 10 minutes and at
         the next start-up, unless you confirm;
      5. installs with pnputil /add-driver /install (and binds the keyboard's MI_01 interface if Windows
         keeps its own driver), then checks the device runs on the new driver;
      6. waits up to 90 seconds for you to press and release globe, on its own, on the Apple keyboard.
         It reads that one key from that one keyboard through Raw Input (so no app can take it as a
         shortcut) and records no keys. After the release it checks for 1.5 s that Windows really lets
         go of Left Ctrl (GetAsyncKeyState). Seen and released: the safety net is removed and the driver
         stays. Not seen: everything is removed again. Still held: FnMapping is set to None at once (the
         driver then re-sends the last report without Ctrl), every modifier gets a key-up, and the driver
         is removed (exit code 11). Whenever it reverts or fails it sends key-ups for Ctrl, Shift, Alt
         and Win. Closing the window while the driver is unconfirmed does the same and starts the safety
         task at once;
      7. after a confirmed install over the cable, binds the keyboard's MI_00 interface ("Device
         Management", battery reports) to Microsoft's in-box WinUSB so Orchard can read the battery level;
      8. Auto only: asks you to switch the keyboard to the other connection (unplug the cable for Bluetooth,
         plug it in for USB; Esc in the window skips it), checks it types there on Windows' own driver (Left
         Shift), arms the safety task again, adds a second package signed in step 3 with both connections'
         model lines, and waits for globe from the keyboard over that connection. Skipped, not switched in
         time, not confirmed, a stuck key, the window closed or a restart: only that second package is
         removed again (the uninstall script with -IfNotConfirmed), so the first connection keeps its
         confirmed driver and the other one Windows' own (exit code 12).

    A connection whose keyboard device is not there at install time (cable unplugged, or Bluetooth not
    connected) keeps Windows' own driver until it has been confirmed in step 8. A device node an earlier
    Orchard install left on that connection is reset first, so it cannot come back on an old, unconfirmed
    configuration. FnMapping, LockMapping and ModifierLayout are written again after each package is added
    (adding a package can reset the driver's Parameters key).

    Built not to hang: QuickEdit is turned off for this window, console output is written from a
    background thread, device queries use cfgmgr32 directly (no WMI) with time limits, child processes
    have time limits, and every step is written to the log file before and after it runs. It works when
    the window is minimised or hidden; the window is shown again for the confirmation.

    Uninstall any time with Uninstall-OrchardKeyboardDriver.ps1.

    Works in Windows PowerShell 5.1 and PowerShell 7 (64-bit).

.PARAMETER FnMapping
    What globe/Fn becomes: LeftCtrl (default), F24 (for Orchard's "treat F24 as Fn" layer) or None.
    Stored as FnMapping under HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\
    OrchardKeyboard\Parameters; the driver picks up changes without a restart.

.PARAMETER LockMapping
    What the lock key (top right, Consumer 0x019E) becomes, driver 1.6.0.0: Delete (forward delete,
    default) or None. Stored as LockMapping next to FnMapping; the driver picks up changes without a restart.

.PARAMETER ModifierLayout
    Which modifier keys the driver swaps in the keyboard report, driver 1.7.0.0: Native (default, no swap),
    SwapCommandOption (Command = Alt, Option = Windows key) or SwapCommandControl (Command = Ctrl,
    Control = Windows key). The names of Orchard's Modifier layout setting; Orchard's Keyboard tab passes
    its setting. Stored as ModifierLayout next to FnMapping; the driver picks up changes without a restart.

.PARAMETER ConfirmSeconds
    Time allowed for the confirmation key press (default 90).

.PARAMETER Force
    Install even if another keyboard driver or filter is bound to the keyboard. Not recommended.

.PARAMETER SkipWinUsb
    Do not bind the MI_00 battery interface to WinUSB.

.PARAMETER Transport
    Auto (default, what Orchard's Keyboard tab runs): both connections, the cable and Bluetooth, starting
    with the one the keyboard uses now (the cable when it is plugged in). Usb: the cable only. Bluetooth:
    Bluetooth only (run it with the cable unplugged). Every install replaces the previous one.

.PARAMETER Diagnostics
    Turn on the driver's report trace for this install (registry DiagTrace=1) and print it, with the
    key-state guard's counters, at the end of the check. The trace holds only times, report IDs, report
    lengths and the Fn bit as it arrived and as it went to Windows: no key codes, no other key bits.
    Turned off again after a confirmed install.

.EXAMPLE
    Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File "D:\Code\orchard\drivers\keyboard\Install-OrchardKeyboardDriver.ps1"'

.EXAMPLE
    Bluetooth only (cable unplugged):
    Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File "D:\Code\orchard\drivers\keyboard\Install-OrchardKeyboardDriver.ps1" -Transport Bluetooth -Diagnostics'

.NOTES
    Exit codes: 0 installed and confirmed (with Auto: on both connections); 1 failure (reverted if
    anything was installed); 2 package hash mismatch; 3 signing failed; 4 conflicting driver found;
    5 unsupported Windows or CPU; 6 administrator rights needed; 8 keyboard not found (on the cable or
    over Bluetooth); 9 Windows did not start the driver (reverted); 10 not confirmed in time (reverted);
    11 the key stayed held after the release (driver removed at once, keys released); 12 (Auto) installed
    and confirmed on the first connection only, the second was not added or was undone.
#>
[CmdletBinding()]
param(
    [ValidateSet('LeftCtrl', 'F24', 'None')]
    [string] $FnMapping = 'LeftCtrl',
    [ValidateSet('Delete', 'None')]
    [string] $LockMapping = 'Delete',
    [ValidateSet('Native', 'SwapCommandOption', 'SwapCommandControl')]
    [string] $ModifierLayout = 'Native',
    [ValidateRange(30, 600)]
    [int] $ConfirmSeconds = 90,
    [switch] $Force,
    [switch] $SkipWinUsb,
    [switch] $Diagnostics,
    [ValidateSet('Auto', 'Usb', 'Bluetooth')]
    [string] $Transport = 'Auto',
    [string] $StateDir = (Join-Path $env:ProgramData 'Orchard\keyboard-driver')
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
# Keep in step with OrchardKeyboard.inf (MI_01) and Uninstall-OrchardKeyboardDriver.ps1.
$Pids = @('0320', '0321', '0322')
$KeyboardIds = @($Pids | ForEach-Object { "USB\VID_05AC&PID_$_&MI_01" })
$UsbKeyboardIds = $KeyboardIds
$ManagementIds = @($Pids | ForEach-Object { "USB\VID_05AC&PID_$_&MI_00" })
$BluetoothIds = @($Pids | ForEach-Object { "BTHENUM\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&$_" })
# The keyboard collection Windows makes for the Bluetooth keyboard (OrchardKeyboard.inf, Bluetooth lines).
$BluetoothKeyboardIds = @($Pids | ForEach-Object { "HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&$_&COL01" })
$WinUsbInterfaceGuid = '{6E8F2A41-1D7B-4C1E-9B0A-0C4A5F0D3B21}'   # Orchard's battery reader opens this
$KeyboardClass = '{4d36e96b-e325-11ce-bfc1-08002be10318}'
$CertSubject = 'CN=Orchard Keyboard Driver (this PC only)'
$TaskName = 'Orchard keyboard driver safety revert'
$ParametersKey = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardKeyboard\Parameters'
$ParametersSubKey = 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardKeyboard\Parameters'
$WindowsPowerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
# Auto: time to plug in or unplug the cable before the second connection is skipped.
$SwitchSeconds = [Math]::Max(120, $ConfirmSeconds)

# ---------------------------------------------------------------------------------------------
# Logging. Until the native helper is loaded, lines go to the log file only (a console write could
# block if someone clicked into the window); afterwards the helper writes the file synchronously and
# the console from a background thread.
# ---------------------------------------------------------------------------------------------
$script:LogFile = $null
$script:Helper = $false
$script:TrayIcon = $null
function Write-Log([string] $Message, [string] $Level = 'info') {
    if ($script:Helper) { [OrchardKeyboardSetup.Log]::Write($Message, $Level); return }
    if ($script:LogFile) { try { Add-Content -Path $script:LogFile -Value ('{0:HH:mm:ss} {1}' -f (Get-Date), $Message) -Encoding UTF8 } catch { } }
}
function Start-Step([string] $Name) { if ($script:Helper) { [OrchardKeyboardSetup.Log]::BeginStep($Name) } else { Write-Log "Step: $Name" } }
function Stop-Step { if ($script:Helper) { [OrchardKeyboardSetup.Log]::EndStep() } }
function Exit-With([int] $Code, [string] $Message) {
    Stop-Step
    if ($script:TrayIcon) { try { $script:TrayIcon.Dispose() } catch { } }
    if ($Message) { Write-Log $Message $(if ($Code -eq 0) { 'ok' } else { 'warn' }) }
    if ($script:Helper) {
        if ($Code -ne 0) { Invoke-ReleaseKeys "exit code $Code" }
        if ($script:LogFile) { [OrchardKeyboardSetup.Log]::ToConsole("Log: $script:LogFile", $null) }
        Write-Log "Exit code $Code."
        try { [void][OrchardKeyboardSetup.ConsoleWindow]::Show() } catch { }
        [void][OrchardKeyboardSetup.Log]::Flush(3000)
        try { [OrchardKeyboardSetup.ConsoleWindow]::RestoreMode() } catch { }
    }
    else {
        if ($Message) { Write-Host "[Orchard keyboard] $Message" }
        if ($script:LogFile) { Write-Host "Log: $script:LogFile" }
    }
    exit $Code
}

# Sends key-ups for Ctrl, Shift, Alt and Win (and any other key Windows thinks is held), and logs it.
function Invoke-ReleaseKeys([string] $When) {
    if (-not $script:Helper) { return }
    try { Write-Log ("Release stuck keys ($When): " + [OrchardKeyboardSetup.Keys]::ReleaseStuck()) }
    catch { Write-Log "Could not release keys: $($_.Exception.Message)" 'warn' }
}

# Calls the person back to the keyboard: three beeps and a Windows notification (the window is also
# restored and flashed by ConsoleWindow.Show). Never fails the install.
function Invoke-Attention([string] $Title, [string] $Text) {
    try { [OrchardKeyboardSetup.Attention]::Beep(3) } catch { }
    try {
        # Windows PowerShell 5.1 (what the documented command runs) can show a toast through WinRT.
        $null = [Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime]
        $null = [Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime]
        $esc = [Security.SecurityElement]::Escape
        $xml = New-Object Windows.Data.Xml.Dom.XmlDocument
        $xml.LoadXml("<toast duration='long'><visual><binding template='ToastGeneric'><text>$($esc.Invoke($Title))</text><text>$($esc.Invoke($Text))</text></binding></visual><audio src='ms-winsoundevent:Notification.Reminder'/></toast>")
        $appId = '{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe'
        [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($appId).Show((New-Object Windows.UI.Notifications.ToastNotification $xml))
        Write-Log 'Notification shown.'
    }
    catch {
        # PowerShell 7 has no WinRT types: a tray balloon instead (Windows 11 shows it as a notification).
        try {
            Add-Type -AssemblyName System.Windows.Forms, System.Drawing
            if (-not $script:TrayIcon) { $script:TrayIcon = New-Object System.Windows.Forms.NotifyIcon; $script:TrayIcon.Icon = [System.Drawing.SystemIcons]::Information }
            $script:TrayIcon.Visible = $true
            $script:TrayIcon.ShowBalloonTip(60000, $Title, $Text, [System.Windows.Forms.ToolTipIcon]::Warning)
            Write-Log 'Notification shown (tray balloon).'
        }
        catch { Write-Log "No notification shown: $($_.Exception.Message)" }
    }
}

function Test-IsAdmin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# Runs a program with a time limit and logs its output. Returns the exit code (-1 = too slow: stopped,
# or with -LeaveRunning left to finish on its own).
function Invoke-Program([string] $Exe, [string] $Arguments, [int] $Seconds, [switch] $LeaveRunning) {
    $lines = New-Object 'System.Collections.Generic.List[string]'
    $code = [OrchardKeyboardSetup.Proc]::Run($Exe, $Arguments, $Seconds * 1000, $lines, -not $LeaveRunning)
    foreach ($l in $lines) { if ($l.Trim()) { Write-Log "  $l" } }
    $code
}

# Runs a script block in its own runspace with a time limit (for cmdlets that can hang).
function Invoke-Timed([scriptblock] $Block, [int] $Seconds, [object[]] $Arguments = @()) {
    $ps = [PowerShell]::Create()
    try {
        [void]$ps.AddScript($Block.ToString())
        foreach ($a in $Arguments) { [void]$ps.AddArgument($a) }
        $async = $ps.BeginInvoke()
        if (-not $async.AsyncWaitHandle.WaitOne($Seconds * 1000)) { [void]$ps.BeginStop($null, $null); throw "timed out after $Seconds s" }
        $ps.EndInvoke($async)
    }
    finally { if ($async -and $async.IsCompleted) { $ps.Dispose() } }
}

function Get-Devices([string[]] $Prefixes) { @([OrchardKeyboardSetup.Pnp]::Find([string[]]$Prefixes)) }

# Driver Store packages built from OrchardKeyboard.inf (published as oemNN.inf), language-independent.
function Get-OrchardPackages {
    @(Get-ChildItem (Join-Path $env:SystemRoot 'INF') -Filter 'oem*.inf' -ErrorAction SilentlyContinue | Where-Object {
            Select-String -LiteralPath $_.FullName -Pattern '^\s*CatalogFile\s*=\s*OrchardKeyboard\.cat\s*$' -Quiet
        } | ForEach-Object Name)
}

function Write-State($State) {
    $State | ConvertTo-Json | Set-Content -Path (Join-Path $StateDir 'state.json') -Encoding UTF8
}

# ---------------------------------------------------------------------------------------------
# 1. Admin, state folder, log, native helper
# ---------------------------------------------------------------------------------------------
if (-not (Test-IsAdmin)) { Exit-With 6 'Run this script as administrator (it installs a driver).' }
if (-not [Environment]::Is64BitProcess) { Exit-With 5 'Run the 64-bit PowerShell.' }

$logDir = Join-Path $StateDir 'logs'
# The state folder holds the safety-net script that SYSTEM runs, so only administrators may write to it.
if (-not (Test-Path $StateDir)) { New-Item -ItemType Directory -Path $StateDir -Force | Out-Null }
$acl = New-Object System.Security.AccessControl.DirectorySecurity
$acl.SetAccessRuleProtection($true, $false)
$inherit = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
foreach ($rule in @(@('S-1-5-18', 'FullControl'), @('S-1-5-32-544', 'FullControl'), @('S-1-5-32-545', 'ReadAndExecute'))) {
    $sid = New-Object System.Security.Principal.SecurityIdentifier ($rule[0])
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($sid, $rule[1], $inherit, 'None', 'Allow')))
}
$acl.SetOwner((New-Object System.Security.Principal.SecurityIdentifier 'S-1-5-32-544'))
Set-Acl -Path $StateDir -AclObject $acl
if (-not (Test-Path $logDir)) { New-Item -ItemType Directory -Path $logDir | Out-Null }
$script:LogFile = Join-Path $logDir ('install-{0:yyyyMMdd-HHmmss}.log' -f (Get-Date))
Write-Log ("Orchard keyboard driver install, FnMapping=$FnMapping, LockMapping=$LockMapping, ModifierLayout=$ModifierLayout; PowerShell {0} ({1}), process {2}" -f $PSVersionTable.PSVersion, $Host.Name, $PID)

$helperSource = Join-Path $here 'OrchardKeyboardSetup.cs'
Start-Step 'Load the native helper (Add-Type compiles OrchardKeyboardSetup.cs)'
try {
    if (-not (Test-Path -LiteralPath $helperSource)) { throw "Missing file: $helperSource" }
    Add-Type -Path $helperSource
}
catch { Write-Log "Could not load the native helper: $($_.Exception.Message)"; Exit-With 1 "Could not load the native helper: $($_.Exception.Message)" }
[OrchardKeyboardSetup.Log]::Start($script:LogFile)
$script:Helper = $true
Stop-Step
Write-Log ('Console: ' + [OrchardKeyboardSetup.ConsoleWindow]::DisableQuickEdit())
Write-Log "Orchard keyboard driver install, FnMapping=$FnMapping, LockMapping=$LockMapping, ModifierLayout=$ModifierLayout (log: $script:LogFile)"

# ---------------------------------------------------------------------------------------------
# 2. Windows, CPU, package files
# ---------------------------------------------------------------------------------------------
Start-Step 'Check Windows and the CPU'
$cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$build = [int]$cv.CurrentBuildNumber
$arch = [OrchardKeyboardSetup.Machine]::NativeArchitecture()
if ($build -lt 22000) { Exit-With 5 "Windows 11 is needed (this is build $build)." }
if ($arch -ne 'x64' -and $arch -ne 'arm64') { Exit-With 5 "This driver is built for x64 and ARM64 PCs (this CPU: $arch)." }
# Read-only facts for the log: this script never changes Secure Boot, BCD or test signing.
$sb = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\SecureBoot\State' -Name UEFISecureBootEnabled -ErrorAction SilentlyContinue)
$secureBoot = if ($null -eq $sb) { 'unknown (legacy BIOS or no value)' } elseif ($sb.UEFISecureBootEnabled -eq 1) { 'on' } else { 'off' }
$startOptions = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control' -Name SystemStartOptions -ErrorAction SilentlyContinue).SystemStartOptions
$testSigning = if ("$startOptions" -match 'TESTSIGNING') { 'ON' } else { 'off' }
Write-Log "Windows build $build.$($cv.UBR) ($arch); Secure Boot: $secureBoot; test signing: $testSigning"
if ($testSigning -eq 'ON') { Write-Log 'Test signing is on, so this run cannot show that the driver loads without it.' 'warn' }
Stop-Step

Start-Step 'Check the package files'
$inf = Join-Path $here 'OrchardKeyboard.inf'
$dll = Join-Path $here "prebuilt\$arch\OrchardKeyboard.dll"
$manifestPath = Join-Path $here 'prebuilt\package.json'
$uninstallScript = Join-Path $here 'Uninstall-OrchardKeyboardDriver.ps1'
foreach ($f in @($inf, $dll, $manifestPath, $uninstallScript, $helperSource)) {
    if (-not (Test-Path -LiteralPath $f)) { Exit-With 1 "Missing file: $f" }
}
$manifestText = [IO.File]::ReadAllText($manifestPath)
$hashMatch = [regex]::Match($manifestText, '"' + [regex]::Escape("$arch/OrchardKeyboard.dll") + '"\s*:\s*"([0-9A-Fa-f]{64})"')
if (-not $hashMatch.Success) { Exit-With 1 "prebuilt\package.json has no SHA-256 for $arch/OrchardKeyboard.dll." }
$expected = $hashMatch.Groups[1].Value.ToUpperInvariant()
Write-Log "Package for $arch, expected DLL SHA-256 $expected"
Stop-Step

# ---------------------------------------------------------------------------------------------
# 3. The keyboard
# ---------------------------------------------------------------------------------------------
# Per connection: the device the driver goes on, Windows' own driver there, and what to call it.
function Get-InterfaceIds([string] $M) { if ($M -eq 'Bluetooth') { $BluetoothKeyboardIds } else { $UsbKeyboardIds } }
function Get-WindowsInf([string] $M) { if ($M -eq 'Bluetooth') { 'keyboard.inf' } else { 'input.inf' } }
function Get-ConnectionName([string] $M) { if ($M -eq 'Bluetooth') { 'Bluetooth' } else { 'the cable' } }

# Anything but Windows' own driver (input.inf on USB, keyboard.inf on the Bluetooth keyboard collection),
# or extra filters on the keyboard interface.
function Get-DriverConflicts([object[]] $Devs, [string] $M) {
    $windowsInf = Get-WindowsInf $M
    foreach ($d in $Devs) {
        if ($d.InfPath -and $d.InfPath -ne $windowsInf) { "$($d.InstanceId) uses $($d.InfPath) ($($d.Provider))" }
        if ($d.LowerFilters.Count -gt 0) { "$($d.InstanceId) has lower filter driver(s): $($d.LowerFilters -join ', ')" }
        if ($d.UpperFilters.Count -gt 0) { "$($d.InstanceId) has upper filter driver(s): $($d.UpperFilters -join ', ')" }
    }
}

# Left Shift pressed once on the Apple keyboard over connection $M, on whatever driver it has now (Shift on
# its own does nothing anywhere). Run before anything changes for that connection, so a silent check after
# the install can only mean the driver, not a sleeping keyboard, a key never pressed, or the other
# connection taking over. Returns $null when seen, otherwise @{ Code; Message }.
function Test-AppleKeyboardTypes([string] $M, [string] $When) {
    $pre = New-Object OrchardKeyboardSetup.ConfirmProbe
    $pre.KeyMake = 0x2A; $pre.KeyVk = [OrchardKeyboardSetup.Keys]::LeftShift
    if ($M -eq 'Bluetooth') {
        $where = 'over Bluetooth'; $otherWhere = 'over the cable'
        $pre.TargetText = 'the Apple keyboard is typing over Bluetooth'
        $pre.OtherAppleText = 'keys from the Apple keyboard are arriving over the cable, not Bluetooth'
        # With an earlier Orchard Bluetooth driver already on the collection, its keys arrive under the
        # driver's own child collection names (same pattern the after-install check uses), not col01#.
        $target = '_vid&0001004c_pid&032[0-2]&col01(#|&col\d\d)|vid_004c&pid_032[0-2]'
        $other = 'vid_05ac&pid_032[0-2]'
    }
    else {
        $where = 'over the cable'; $otherWhere = 'over Bluetooth'
        $pre.TargetText = 'the Apple keyboard is typing over the cable'
        $pre.OtherAppleText = 'keys from the Apple keyboard are arriving over Bluetooth, not the cable'
        $target = 'vid_05ac&pid_032[0-2]'
        $other = '_vid&0001004c_pid&032[0-2]'
    }
    Write-Log ('Window: ' + [OrchardKeyboardSetup.ConsoleWindow]::Show())
    Write-Log "${When}, ON THE APPLE KEYBOARD: press LEFT SHIFT once and let go, within 60 seconds. Nothing has been changed for $(Get-ConnectionName $M) yet." 'big'
    Invoke-Attention 'Orchard: press Left Shift on the Apple keyboard' ("{0}: press Left Shift once within 60 seconds." -f $When)
    $pre.BeepEverySeconds = 20
    $result = $pre.Run(60, $target, $other)
    try { $Host.UI.RawUI.FlushInputBuffer() } catch { }
    Write-Log ("Key events before the install (counts only): Apple keyboard {0} {1}, Apple keyboard {2} {3}, other keyboards {4}; Left Shift pressed {5} time(s)." -f
        $where, $pre.TargetEvents, $otherWhere, $pre.AppleBluetoothEvents, $pre.OtherEvents, $pre.Presses)
    if ($result -eq 2) { return @{ Code = 1; Message = 'Could not watch the keyboard (Raw Input setup failed).' } }
    if (-not $pre.SawPress) {
        if ($pre.AppleBluetoothEvents -gt 0) { return @{ Code = 8; Message = "The Apple keyboard is typing $otherWhere, not $where." } }
        if ($pre.TargetEvents -gt 0) { return @{ Code = 8; Message = "Keys came from the Apple keyboard $where, but not Left Shift." } }
        return @{ Code = 8; Message = "No key came from the Apple keyboard $where in 60 seconds (asleep, switched off, connected elsewhere, or not pressed)." }
    }
    Write-Log "The Apple keyboard types $where." 'ok'
    $null
}

# Keyboard device nodes that are not connected now but still name Orchard's stack (MsHidUmdf, or WUDFRd as
# lower filter), left by an earlier install whose package is gone (before 0.3.8 the uninstall reset only the
# Bluetooth ones). Such a node would start on that old configuration when the keyboard next connects that
# way, unconfirmed. Removed, so Windows sets the connection up afresh. Connected devices are never touched.
function Reset-AbsentKeyboardNodes {
    foreach ($hwKey in @($UsbKeyboardIds + $BluetoothKeyboardIds)) {
        foreach ($inst in @(Get-ChildItem -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Enum\$hwKey" -ErrorAction SilentlyContinue)) {
            $instanceId = "$hwKey\$($inst.PSChildName)"
            if ([OrchardKeyboardSetup.Pnp]::Get($instanceId)) { continue }   # connected: not touched here
            $props = Get-ItemProperty $inst.PSPath -ErrorAction SilentlyContinue
            $service = if ($props -and $props.PSObject.Properties['Service']) { "$($props.Service)" } else { '' }
            $lower = if ($props -and $props.PSObject.Properties['LowerFilters']) { @($props.LowerFilters) } else { @() }
            if ($service -ne 'MsHidUmdf' -and -not ($lower -contains 'WUDFRd')) { continue }
            Write-Log "$instanceId is not connected and still names the Orchard stack (service $service); removing the device node so Windows sets it up afresh."
            $code = Invoke-Program (Join-Path $env:SystemRoot 'System32\pnputil.exe') "/remove-device `"$instanceId`"" 300
            if ($code -ne 0 -and $code -ne 3010) { Write-Log "pnputil /remove-device exit code $code" 'warn' }
        }
    }
}

# Paired over Bluetooth with this PC, connected or not: Windows keeps the keyboard's Bluetooth HID device
# under Enum\BTHENUM from pairing until it is removed. (While the cable is in, the keyboard is not connected
# over Bluetooth, so its present devices say nothing.)
function Test-BluetoothPaired {
    @(Get-ChildItem -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Enum\BTHENUM' -ErrorAction SilentlyContinue | Where-Object {
            $_.PSChildName -match '^\{00001124-0000-1000-8000-00805f9b34fb\}_VID&0001004c_PID&032[0-2]$' -and $_.SubKeyCount -gt 0
        }).Count -gt 0
}

Start-Step 'Find the keyboard (cfgmgr32, no WMI)'
try {
    $usbDevices = @(Get-Devices $UsbKeyboardIds)
    $bluetooth = @(Get-Devices $BluetoothIds | Where-Object { $_.Ok })
    $btCollections = @(Get-Devices $BluetoothKeyboardIds)
}
catch { Exit-With 1 "Could not list devices: $($_.Exception.Message)" }
foreach ($d in $usbDevices) {
    Write-Log ("Keyboard interface {0}: {1}, driver {2} ({3}), service {4}" -f $d.InstanceId, $d.Status, $d.InfPath, $d.Provider, $d.Service)
}
foreach ($b in $bluetooth) { Write-Log "Bluetooth HID device present: $($b.InstanceId)" }
foreach ($d in $btCollections) {
    Write-Log ("Bluetooth keyboard collection {0}: {1}, driver {2} ({3}), service {4}" -f $d.InstanceId, $d.Status, $d.InfPath, $d.Provider, $d.Service)
}
# Usb and Bluetooth: that one connection. Auto (the default, what the app's Keyboard tab runs): first the
# connection the keyboard uses now (the cable when it is plugged in), then the other one ($Second).
$Mode = $null
if ($Transport -ne 'Bluetooth' -and $usbDevices.Count -gt 0) { $Mode = 'Usb' }
elseif ($Transport -ne 'Usb' -and $btCollections.Count -gt 0) { $Mode = 'Bluetooth' }
if (-not $Mode) {
    if ($Transport -eq 'Bluetooth') {
        Exit-With 8 ('The Magic Keyboard was not found over Bluetooth. Unplug its cable, switch it on, check it is connected in ' +
            'Settings > Bluetooth & devices (type a key on it), and run this again.')
    }
    if ($Transport -eq 'Usb') {
        if ($bluetooth.Count -gt 0 -or $btCollections.Count -gt 0) {
            Exit-With 8 ('The Magic Keyboard is connected over Bluetooth, not the cable. Plug in the USB-C data cable and run this again, ' +
                'or run it without -Transport to start over Bluetooth.')
        }
        Exit-With 8 'Connect the Magic Keyboard with a USB-C data cable first (it was not found on USB).'
    }
    Exit-With 8 ('The Magic Keyboard was found neither on the cable nor over Bluetooth. Plug in its USB-C data cable, or switch it on ' +
        'and check it types over Bluetooth (Settings > Bluetooth & devices), and run this again.')
}
$Second = $null
if ($Transport -eq 'Auto') { $Second = $(if ($Mode -eq 'Usb') { 'Bluetooth' } else { 'Usb' }) }
$firstName = Get-ConnectionName $Mode
$secondName = $(if ($Second) { Get-ConnectionName $Second } else { '' })
# From here on $KeyboardIds and $devices are the first connection's keyboard device.
$KeyboardIds = Get-InterfaceIds $Mode
$devices = $(if ($Mode -eq 'Bluetooth') { $btCollections } else { $usbDevices })
if ($Mode -eq 'Bluetooth') {
    Write-Log ('Installing for Bluetooth: the driver goes on the keyboard collection in place of Windows'' kbdhid. While it ' +
        'installs, the Apple keyboard can stop typing for a moment. If it stays silent, PLUG IN ITS USB-C CABLE: it types over ' +
        'the cable at once (this part installs for Bluetooth only), and the install undoes itself if it is not confirmed.') 'big'
}
elseif ($bluetooth.Count -gt 0 -and -not $Second) {
    Write-Log 'Note: the keyboard is also paired over Bluetooth. -Transport Usb covers the cable only; run this without -Transport to cover Bluetooth too.'
}
if ($Second) {
    Write-Log ("Both connections: first {0} (the keyboard uses it now), then {1}. When {0} is confirmed, the script asks you to {2}." -f
        $firstName, $secondName, $(if ($Second -eq 'Usb') { 'plug in the cable' } else { 'unplug the cable' }))
}
Write-Log ("Transport: $Mode" + $(if ($Second) { ", then $Second" } else { '' }))
Stop-Step

if ($Mode -eq 'Bluetooth') {
    # Before anything changes: prove the keyboard is typing over Bluetooth right now.
    Start-Step 'Check the Apple keyboard types over Bluetooth now'
    $why = Test-AppleKeyboardTypes 'Bluetooth' 'BEFORE THE INSTALL'
    if ($why) {
        if ($why.Code -eq 8) { Exit-With 8 ($why.Message + ' Press a key on it, check it types over Bluetooth (cable unplugged), and run this again. Nothing was changed.') }
        Exit-With $why.Code ($why.Message + ' Nothing was changed.')
    }
    Stop-Step
}

# An earlier Orchard install: remove it cleanly first (new certificate each time).
Start-Step 'Look for an earlier Orchard keyboard driver in the Driver Store'
$earlier = @(Get-OrchardPackages)
Write-Log $(if ($earlier.Count -gt 0) { "Found: $($earlier -join ', ')" } else { 'None.' })
if ($earlier.Count -gt 0 -and -not $Second) {
    Write-Log ("The earlier install is replaced. Over {0} Windows' own driver runs afterwards (run this without -Transport to cover both connections)." -f
        $(if ($Mode -eq 'Usb') { 'Bluetooth' } else { 'the cable' }))
}
Stop-Step
if ($earlier.Count -gt 0) {
    Start-Step 'Remove the earlier Orchard keyboard driver'
    $code = Invoke-Program $WindowsPowerShell ('-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -StateDir "{1}" -KeepLogs -KeepWinUsb' -f $uninstallScript, $StateDir) 600
    Write-Log "Uninstall script exit code $code"
    $devices = @(Get-Devices $KeyboardIds)
    Stop-Step
}

Start-Step 'Reset keyboard device nodes an earlier install left on the Orchard stack (not connected now)'
if (@(Get-OrchardPackages).Count -eq 0) { Reset-AbsentKeyboardNodes }
else { Write-Log 'An Orchard driver package is still in the Driver Store, so no device node is reset here.' 'warn' }
Stop-Step

Start-Step 'Look for other keyboard drivers'
$conflicts = @(Get-DriverConflicts $devices $Mode)
if ($conflicts.Count -gt 0) {
    $conflicts | ForEach-Object { Write-Log $_ 'warn' }
    if (-not $Force) { Exit-With 4 'Another keyboard driver is bound to the Magic Keyboard. Remove it first (or re-run with -Force).' }
    Write-Log '-Force: continuing despite the above.' 'warn'
}
Stop-Step

# ---------------------------------------------------------------------------------------------
# 4. Copy the package to an admin-only folder and check the DLL hash there
# ---------------------------------------------------------------------------------------------
$stage = Join-Path $env:SystemRoot ('Temp\orchard-keyboard-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
$installed = $false
$confirmed = $false
$exitCode = 1
$exitMessage = 'Install failed.'
$certThumbprint = $null
$state = $null
$iface = $null
$publishedName = $null
$bothInf = $null
$script:LastIface = $null
$script:TaskArmed = $false

# Emergency stop while the driver is still on the keyboard: FnMapping=None makes the driver re-send the
# last report without its Left Ctrl at once, then every modifier gets a key-up.
function Invoke-EmergencyStop([string] $Why) {
    try {
        if (-not (Test-Path $ParametersKey)) { New-Item -Path $ParametersKey -Force | Out-Null }
        New-ItemProperty -Path $ParametersKey -Name FnMapping -PropertyType String -Value 'None' -Force | Out-Null
        New-ItemProperty -Path $ParametersKey -Name LockMapping -PropertyType String -Value 'None' -Force | Out-Null
        Write-Log 'FnMapping and LockMapping set to None: the driver stops adding Left Ctrl or Delete and re-sends the keyboard''s last report without them.'
    }
    catch { Write-Log "Could not set FnMapping=None: $($_.Exception.Message)" 'warn' }
    Start-Sleep -Milliseconds 300
    Invoke-ReleaseKeys $Why
}

# FnMapping, LockMapping, ModifierLayout (and DiagTrace for -Diagnostics) under the driver's Parameters key.
# Written before the first package goes on (so the driver never starts without them) and again after each
# package: adding a package can recreate the service key with an empty Parameters key under it (the 7 December
# Bluetooth install ran with no values left, which only went unnoticed because the defaults were asked for).
# The driver opens the key again on every change (1.7.0.0) and applies the values to the next report.
function Write-DriverSettings([string] $When) {
    if (-not (Test-Path $ParametersKey)) { New-Item -Path $ParametersKey -Force | Out-Null }
    New-ItemProperty -Path $ParametersKey -Name FnMapping -PropertyType String -Value $FnMapping -Force | Out-Null
    New-ItemProperty -Path $ParametersKey -Name LockMapping -PropertyType String -Value $LockMapping -Force | Out-Null
    # Driver 1.7.0.0: the modifier swap. It adds no key and every report carries the whole modifier state, so
    # nothing can stay held because of it; the emergency stops leave it as it is.
    New-ItemProperty -Path $ParametersKey -Name ModifierLayout -PropertyType String -Value $ModifierLayout -Force | Out-Null
    if ($Diagnostics) { New-ItemProperty -Path $ParametersKey -Name DiagTrace -PropertyType DWord -Value 1 -Force | Out-Null }
    else { Remove-ItemProperty -Path $ParametersKey -Name DiagTrace -ErrorAction SilentlyContinue }
    $now = Get-ItemProperty -Path $ParametersKey -ErrorAction SilentlyContinue
    $read = foreach ($n in 'FnMapping', 'LockMapping', 'ModifierLayout') { '{0}={1}' -f $n, $(if ($now -and $now.PSObject.Properties[$n]) { $now.$n } else { '(missing)' }) }
    Write-Log ("Driver settings ${When}: " + ($read -join ', ') + $(if ($Diagnostics) { ', DiagTrace=1' } else { '' }))
}

# A value the driver writes under the device's hardware key (OrchardFnLayout, OrchardGuardStats).
function Get-DriverValue([string] $InstanceId, [string] $Name) {
    $item = Get-ChildItem "HKLM:\SYSTEM\CurrentControlSet\Enum\$InstanceId" -Recurse -ErrorAction SilentlyContinue |
        ForEach-Object { Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue } |
        Where-Object { $_.PSObject.Properties[$Name] } | Select-Object -First 1
    if ($item) { $item.$Name } else { $null }
}

# The values an earlier driver run left under the device's hardware key (they stay after a revert), so
# nothing read during this run can be a leftover.
function Clear-DriverValues([string] $InstanceId) {
    $removed = 0
    foreach ($key in @(Get-Item "HKLM:\SYSTEM\CurrentControlSet\Enum\$InstanceId" -ErrorAction SilentlyContinue) +
        @(Get-ChildItem "HKLM:\SYSTEM\CurrentControlSet\Enum\$InstanceId" -Recurse -ErrorAction SilentlyContinue)) {
        foreach ($name in @($key.GetValueNames() | Where-Object { $_ -like 'Orchard*' })) {
            try { Remove-ItemProperty -LiteralPath $key.PSPath -Name $name -ErrorAction Stop; $removed++ } catch { }
        }
    }
    if ($removed -gt 0) { Write-Log "Cleared $removed value(s) an earlier driver run left on $InstanceId." }
}

# Bluetooth: what the driver's read loop did (OrchardBtReader, counts only) and what that means.
function Write-BluetoothReader([string] $InstanceId) {
    $reader = Get-DriverValue $InstanceId 'OrchardBtReader'
    if (-not $reader) { Write-Log 'Driver reads: OrchardBtReader not written (the driver did not get as far as its first read, or is older than 1.5.1.0).' 'warn'; return }
    Write-Log "Driver reads: $reader"
    if ($reader -match 'probe=0x([0-9A-F]{8})/(\d+)') {
        if ($Matches[1] -eq '00000000') { Write-Log "  Start-up self-test: the keyboard answered GET_REPORT through the collection ($($Matches[2]) bytes), so the path down to it works." }
        else { Write-Log "  Start-up self-test: GET_REPORT through the collection failed with 0x$($Matches[1]) (the keyboard did not answer through Windows' Bluetooth stack)." 'warn' }
    }
    $verdict = if ($reader -match 'verdict=(\w+)') { $Matches[1] } else { '' }
    switch ($verdict) {
        'noread' { Write-Log '  The driver never sent a read to the keyboard collection.' 'warn' }
        'silent' { Write-Log '  A read was waiting on the keyboard collection the whole time and no report came: the keyboard sent nothing over Bluetooth while the driver was on it.' 'warn' }
        'failing' { Write-Log '  Every read from the keyboard collection failed (see laststatus).' 'warn' }
        'notreadabove' { Write-Log '  Reports came from the keyboard, but Windows'' keyboard driver above never read them from the driver (upreads/updelivered).' 'warn' }
        'ok' { Write-Log '  Reports came from the keyboard and went up to Windows.' }
    }
}

# -Diagnostics: the driver's report trace (report IDs, lengths, Fn bit only) and guard counters, once per
# connection.
$script:DiagnosticsWritten = $false
function Write-DriverDiagnostics([string] $InstanceId) {
    if (-not $Diagnostics -or $script:DiagnosticsWritten -or -not $InstanceId) { return }
    $script:DiagnosticsWritten = $true
    Start-Sleep -Milliseconds 1500   # the driver writes both values once a second
    foreach ($name in 'OrchardTransport', 'OrchardBtReader', 'OrchardGuardStats', 'OrchardTrace') {
        $value = Get-DriverValue $InstanceId $name
        Write-Log ("Diagnostics {0}: {1}" -f $name, $(if ($value) { $value } else { '(not written)' }))
    }
}

# New lines of a log file another process is still writing.
function Read-NewLines([string] $Path, [ref] $Seen) {
    try {
        $fs = [IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite')
        try { $all = (New-Object IO.StreamReader($fs)).ReadToEnd() -split "`r?`n" } finally { $fs.Dispose() }
    }
    catch { return @() }
    $all = @($all | Where-Object { $_ })
    $new = @(if ($all.Count -gt $Seen.Value) { $all[$Seen.Value..($all.Count - 1)] })
    $Seen.Value = $all.Count
    $new
}

# The removal itself runs as the SYSTEM safety task, so it goes on whatever happens to this window, and
# this script only follows its log. Returns the uninstall script's exit code, -1 if it is still running
# after the time limit (it carries on in the background), or $null if the task did not start.
function Invoke-RevertThroughTask {
    $since = (Get-Date).AddSeconds(-2)
    $code = Invoke-Program (Join-Path $env:SystemRoot 'System32\schtasks.exe') ('/Run /TN "{0}"' -f $TaskName) 180 -LeaveRunning
    if ($code -ne 0) { Write-Log "Could not start the safety task now (schtasks exit code $code)." 'warn'; return $null }
    Write-Log 'The removal runs as the SYSTEM safety task now: closing this window does not stop it. On a busy PC it can take several minutes.' 'big'
    $deadline = (Get-Date).AddMinutes(25)
    $startDeadline = (Get-Date).AddMinutes(8)   # PowerShell took 3.5 minutes just to start on 5 December
    $log = $null
    $seen = 0
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 2
        if (-not $log) {
            $log = Get-ChildItem $logDir -Filter 'uninstall-*.log' -ErrorAction SilentlyContinue |
                Where-Object { $_.CreationTime -ge $since } | Sort-Object CreationTime | Select-Object -First 1
            if (-not $log) {
                if ((Get-Date) -gt $startDeadline) { Write-Log 'The safety task has not started the removal after 8 minutes.' 'warn'; return $null }
                continue
            }
        }
        foreach ($line in Read-NewLines $log.FullName ([ref] $seen)) {
            Write-Log "  [removal] $line"
            if ($line -cmatch '^\d\d:\d\d:\d\d Exit code (-?\d+)\.$') { return [int]$Matches[1] }
        }
    }
    Write-Log 'The removal is still running after 25 minutes; it carries on in the background (log in the same folder).' 'warn'
    -1
}

# -SecondOnly (Auto, second connection not confirmed): the uninstall script runs with -IfNotConfirmed and,
# because state.json names a pendingTransport, removes only the package added for the second connection.
# The first connection keeps its confirmed package; its FnMapping and LockMapping are put back.
function Invoke-Revert([string] $Why, [switch] $SecondOnly) {
    if ($SecondOnly) { Start-Step "Undo $secondName, keep $firstName" } else { Start-Step 'Revert to Windows'' own keyboard driver' }
    Write-Log "Reverting: $Why" 'warn'
    # First what helps at once: FnMapping=None (the driver drops its Ctrl) and key-ups. Then the removal,
    # which on a busy PC can take minutes.
    if ($installed) { Invoke-EmergencyStop 'before the revert' }
    $code = $null
    if ($script:TaskArmed) { $code = Invoke-RevertThroughTask }
    if ($null -eq $code) {
        # No task (failure before it was armed) or it did not start: run the uninstall script here. It is
        # never killed for being slow, and a second removal waits for it (the uninstall script's mutex).
        $revertScript = Join-Path $StateDir 'Uninstall-OrchardKeyboardDriver.ps1'
        if (-not (Test-Path -LiteralPath $revertScript) -or -not (Test-Path -LiteralPath (Join-Path $StateDir 'OrchardKeyboardSetup.cs'))) { $revertScript = $uninstallScript }
        $arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -StateDir "{1}" -KeepLogs -KeepWinUsb' -f $revertScript, $StateDir
        if ($SecondOnly) { $arguments += ' -IfNotConfirmed' }
        $code = Invoke-Program $WindowsPowerShell $arguments 1500 -LeaveRunning
    }
    if ($code -eq 0) {
        if ($SecondOnly) { Write-Log "Undone for ${secondName}: it runs on Windows' own driver again. Over $firstName the confirmed driver stays." 'ok' }
        else { Write-Log 'Reverted to Windows'' own keyboard driver.' 'ok' }
    }
    elseif ($code -eq -1) { Write-Log 'The removal is still running in the background. The safety task stays armed (in 10 minutes and at the next start-up) until it is done.' 'warn' }
    else { Write-Log "Revert script exit code $code. The safety task will try again at the next start-up." 'warn' }
    Invoke-ReleaseKeys 'after the revert'
    if ([OrchardKeyboardSetup.Keys]::IsDown([OrchardKeyboardSetup.Keys]::LeftCtrl)) { Write-Log 'Left Ctrl still reads as held after the revert. Press and release Ctrl on any keyboard.' 'warn' }
    [OrchardKeyboardSetup.Emergency]::Disarm()
    Stop-Step
    $code
}

function Write-WindowsReason([string] $InstanceId) {
    # Everything Windows recorded about why the device or package failed; no key data involved.
    if ($InstanceId) {
        try {
            $dev = [OrchardKeyboardSetup.Pnp]::Get($InstanceId)
            if ($dev) { Write-Log ("Device {0}: {1}; problem code {2}; problem status 0x{3:X8}; driver {4}" -f $InstanceId, $dev.Status, $dev.Problem, $dev.ProblemStatus, $dev.InfPath) 'warn' }
            # What the driver itself recorded when it started (no key data): transport, open status, layout.
            foreach ($name in 'OrchardTransport', 'OrchardFnLayout', 'OrchardBtReader') {
                $value = Get-DriverValue $InstanceId $name
                if ($value) { Write-Log "Driver ${name}: $value" 'warn' }
            }
        }
        catch { Write-Log "Device query failed: $($_.Exception.Message)" 'warn' }
    }
    try {
        $events = Invoke-Timed {
            $since = (Get-Date).AddMinutes(-10)
            foreach ($logName in 'Microsoft-Windows-CodeIntegrity/Operational', 'Microsoft-Windows-DriverFrameworks-UserMode/Operational', 'System') {
                try {
                    Get-WinEvent -FilterHashtable @{ LogName = $logName; StartTime = $since } -MaxEvents 200 -ErrorAction Stop |
                        Where-Object { $_.LevelDisplayName -match 'Error|Warning' -or $_.ProviderName -match 'DriverFrameworks|CodeIntegrity|UserPnp|Kernel-PnP' } |
                        Where-Object { $logName -ne 'System' -or $_.ProviderName -match 'DriverFrameworks|UserPnp|Kernel-PnP|WUDF' } |
                        Select-Object -First 15 | ForEach-Object { '[{0}] {1} {2}: {3}' -f $logName, $_.TimeCreated.ToString('HH:mm:ss'), $_.Id, ($_.Message -replace '\s+', ' ') }
                } catch { }
            }
        } 30
        foreach ($e in @($events)) { Write-Log "  $e" 'warn' }
    }
    catch { Write-Log "Reading the event logs: $($_.Exception.Message)" 'warn' }
    $setupLog = Join-Path $env:SystemRoot 'INF\setupapi.dev.log'
    if (Test-Path $setupLog) {
        $tail = Get-Content $setupLog -Tail 600 -ErrorAction SilentlyContinue
        $tail | Where-Object { $_ -match '(?i)orchardkeyboard|!!!|signer|signature|rank:|catalog' } | Select-Object -Last 40 |
            ForEach-Object { Write-Log "  [setupapi] $($_.Trim())" 'warn' }
    }
}

# The safety task, through schtasks.exe (the ScheduledTasks cmdlets go through WMI).
function Register-SafetyTask {
    $command = $WindowsPowerShell
    $arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -IfNotConfirmed -StateDir "{1}" -KeepLogs -KeepWinUsb' -f (Join-Path $StateDir 'Uninstall-OrchardKeyboardDriver.ps1'), $StateDir
    # 10 minutes, plus whatever a longer -ConfirmSeconds adds, so the task never fires during the check.
    $at = (Get-Date).AddMinutes(10).AddSeconds([Math]::Max(0, $ConfirmSeconds - 90)).ToString('yyyy-MM-ddTHH:mm:ss')
    $esc = { param($s) [Security.SecurityElement]::Escape($s) }
    $xml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>Removes the Orchard keyboard driver unless its install was confirmed from the keyboard.</Description></RegistrationInfo>
  <Triggers>
    <BootTrigger><Enabled>true</Enabled></BootTrigger>
    <TimeTrigger><StartBoundary>$at</StartBoundary><Enabled>true</Enabled></TimeTrigger>
  </Triggers>
  <Principals><Principal id="System"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable>
    <ExecutionTimeLimit>PT1H</ExecutionTimeLimit>
    <Enabled>true</Enabled>
  </Settings>
  <Actions Context="System"><Exec><Command>$(& $esc $command)</Command><Arguments>$(& $esc $arguments)</Arguments></Exec></Actions>
</Task>
"@
    $xmlPath = Join-Path $stage 'safety-task.xml'
    [IO.File]::WriteAllText($xmlPath, $xml, [Text.Encoding]::Unicode)
    $code = Invoke-Program (Join-Path $env:SystemRoot 'System32\schtasks.exe') ('/Create /TN "{0}" /XML "{1}" /F' -f $TaskName, $xmlPath) 60
    if ($code -ne 0) { throw "schtasks /Create failed (exit code $code)." }
}

function Unregister-SafetyTask {
    [void](Invoke-Program (Join-Path $env:SystemRoot 'System32\schtasks.exe') ('/Delete /TN "{0}" /F' -f $TaskName) 60)
}

# Adds a signed package to the Driver Store, puts the keyboard's device for connection $M on it (binding it
# explicitly if Windows keeps its own driver) and waits until the device and its keyboard child run.
# Records the package in state.json right away (publishedName, or pendingPackage for the second
# connection). Returns @{ Published; Iface }; on failure sets the exit code and message and throws.
function Install-OrchardPackage([string] $InfPath, [string] $M, [switch] $SecondConnection) {
    $ids = Get-InterfaceIds $M
    Start-Step 'Add the driver package (pnputil /add-driver /install)'
    $before = @(Get-OrchardPackages)
    $pnpExit = Invoke-Program (Join-Path $env:SystemRoot 'System32\pnputil.exe') ('/add-driver "{0}" /install' -f $InfPath) 300
    Write-Log "pnputil exit code $pnpExit"
    $new = @(Get-OrchardPackages | Where-Object { $before -notcontains $_ })
    if ($new.Count -eq 0) {
        $script:exitCode = 9; $script:exitMessage = "Windows did not accept the driver package (pnputil exit code $pnpExit). See the pnputil output above."
        Write-WindowsReason $null
        throw $script:exitMessage
    }
    $published = $new[0]
    Write-Log "Driver package added to the Driver Store as $published."
    if ($SecondConnection) { $state['pendingPackage'] = $published } else { $state.publishedName = $published }
    Write-State $state
    Stop-Step

    Start-Step 'Bind the keyboard interface if Windows kept its own driver'
    $devs = @(Get-Devices $ids)
    $notOurs = @($devs | Where-Object { $_.InfPath -ne $published })
    if ($notOurs.Count -gt 0) {
        # Windows may rank its own signed driver above a package signed by a local certificate. Bind
        # this keyboard's interface to the package explicitly (same as Device Manager's "Have Disk").
        $hwids = @($notOurs | ForEach-Object { ($_.InstanceId -split '\\')[0..1] -join '\' } | Select-Object -Unique)
        foreach ($hwid in $hwids) {
            $reboot = $false
            $err = [OrchardKeyboardSetup.Binder]::ForceInstall($hwid, $InfPath, 300000, [ref] $reboot)
            $what = if ($err -eq 0) { 'done' } elseif ($err -eq -1) { 'did not finish within 300 s' } else { 'Win32 error 0x{0:X8}' -f $err }
            Write-Log ("Bind {0} to {1}: {2}{3}" -f $hwid, $published, $what, $(if ($reboot) { ' (restart needed)' } else { '' }))
        }
    }
    else { Write-Log 'Windows already put the keyboard interface on the new driver.' }
    Stop-Step

    Start-Step 'Wait for the keyboard to run on the new driver'
    $deadline = (Get-Date).AddSeconds(90)
    $ready = $false
    $iface = $null
    do {
        Start-Sleep -Milliseconds 750
        try {
            $iface = @(Get-Devices $ids | Where-Object { $_.InfPath -eq $published })[0]
            if ($iface) { $script:LastIface = $iface }
            if ($iface -and $iface.Ok) {
                # The keyboard collection HIDClass creates on top of the new driver must be running too.
                $children = @([OrchardKeyboardSetup.Pnp]::Children($iface.InstanceId) | Where-Object { $_.Ok -and $_.ClassGuid -eq $KeyboardClass })
                $ready = $children.Count -gt 0
            }
        }
        catch { Write-Log "Device query: $($_.Exception.Message)" 'warn' }
    } while (-not $ready -and (Get-Date) -lt $deadline)

    if (-not $ready) {
        $script:exitCode = 9
        $script:exitMessage = 'Windows did not start the keyboard on the new driver within 90 seconds.'
        Write-WindowsReason $(if ($iface) { $iface.InstanceId } elseif ($devs.Count -gt 0) { $devs[0].InstanceId } else { $null })
        throw $script:exitMessage
    }
    Write-Log ("Running: {0} on {1}, service {2}, keyboard child OK." -f $iface.InstanceId, $published, $iface.Service) 'ok'
    Write-DriverSettings "after adding $published"

    # What the driver found in the keyboard's report descriptor (written by the driver; no key data).
    $layout = Get-DriverValue $iface.InstanceId 'OrchardFnLayout'
    if ($layout) { Write-Log "Driver found: $layout" } else { Write-Log 'Driver diagnostics not found in the registry (not fatal).' 'warn' }
    $transportInfo = Get-DriverValue $iface.InstanceId 'OrchardTransport'
    if ($transportInfo) { Write-Log "Driver transport: $transportInfo" }
    if ($M -eq 'Bluetooth') {
        # Is the keyboard the driver makes visible to Windows' input (Raw Input) at all?
        $childCount = 0
        Write-Log ('Keyboards Windows reads from: ' + [OrchardKeyboardSetup.ConfirmProbe]::KeyboardSummary('_vid&0001004c_pid&032[0-2]&col01&col\d\d', [ref] $childCount) + ' (the driver''s keyboard ...&Col01&Col01)')
        if ($childCount -eq 0) { Write-Log 'The driver''s keyboard is not among them yet, so no key from it can reach Windows.' 'warn' }
        Start-Sleep -Milliseconds 1200   # the driver writes its counts once a second
        Write-BluetoothReader $iface.InstanceId
    }
    Stop-Step
    @{ Published = $published; Iface = $iface }
}

# Confirmation from the Apple keyboard itself over connection $M: globe pressed and released ON ITS OWN,
# read from that keyboard through Raw Input (so no app can take it as a shortcut), then a check that Windows
# lets go of the key again. If it stays held, FnMapping=None at once and the caller removes the driver.
# Returns the key's name; on failure sets the exit code and message and throws.
function Confirm-GlobeKey([string] $M, $iface) {
    Start-Step 'Wait for the confirmation key press'
    $script:exitCode = 10; $script:exitMessage = "Not confirmed within $ConfirmSeconds seconds."
    Write-Log ('Window: ' + [OrchardKeyboardSetup.ConsoleWindow]::Show())
    $probe = New-Object OrchardKeyboardSetup.ConfirmProbe
    switch ($FnMapping) {
        'LeftCtrl' { $keyName = 'Left Ctrl'; $prompt = $(if ($M -eq 'Bluetooth') { 'press the GLOBE key once and let go (on its own, no other key; press it again if nothing happens)' } else { 'press the GLOBE key once and let go (on its own, no other key)' }) }
        'F24' { $keyName = 'F24'; $probe.KeyMake = 0x76; $probe.KeyVk = [OrchardKeyboardSetup.Keys]::F24; $prompt = 'press the GLOBE key once and let go (on its own, no other key)' }
        # Globe does nothing: the left Control key confirms instead. With Command and Control swapped (driver
        # 1.7.0.0) the left Command key is the one that gives Left Ctrl.
        default { $keyName = 'Left Ctrl'; $prompt = 'press the {0} key once and let go (on its own, no other key)' -f $(if ($ModifierLayout -eq 'SwapCommandControl') { 'left COMMAND' } else { 'left CONTROL' }) }
    }
    Write-Log ("CONFIRM ON THE APPLE KEYBOARD ($((Get-ConnectionName $M).ToUpperInvariant())): $prompt, within $ConfirmSeconds seconds. Then leave every keyboard alone for 2 seconds." + [Environment]::NewLine +
        "If you do nothing, or the key does not come back up, this install undoes itself.") 'big'
    Invoke-Attention 'Orchard: press the globe key now' ("CONFIRM ON THE APPLE KEYBOARD: $prompt, within $ConfirmSeconds seconds.")
    $probe.BeepEverySeconds = 20
    $oldCtrlC = $null
    try { $oldCtrlC = [Console]::TreatControlCAsInput; [Console]::TreatControlCAsInput = $true } catch { }   # a stray Ctrl+C must not abort the check
    try {
        if ($M -eq 'Bluetooth') {
            # Through the driver: the keyboard child HIDClass makes on top of it (...&Col01&Col01, see
            # src/BtHid.h). The cable counts as "the other connection".
            $probe.TargetText = 'the Apple keyboard is typing over Bluetooth through the driver'
            $probe.OtherAppleText = 'keys from the Apple keyboard are arriving over the cable, not Bluetooth'
            $result = $probe.Run($ConfirmSeconds, '_vid&0001004c_pid&032[0-2]&col01&col\d\d|vid_004c&pid_032[0-2]', 'vid_05ac&pid_032[0-2]')
        }
        else {
            $result = $probe.Run($ConfirmSeconds, 'vid_05ac&pid_032[0-2]', '_vid&0001004c_pid&032[0-2]')
        }
    }
    finally {
        if ($null -ne $oldCtrlC) { try { [Console]::TreatControlCAsInput = $oldCtrlC } catch { } }
        try { $Host.UI.RawUI.FlushInputBuffer() } catch { }
    }
    if ($M -eq 'Bluetooth') {
        Write-Log ("Key events during the check (counts only): Apple keyboard over Bluetooth through the driver {0}, Apple keyboard over the cable {1}, other keyboards {2}; {3} press(es) of {4} through the driver." -f
            $probe.TargetEvents, $probe.AppleBluetoothEvents, $probe.OtherEvents, $probe.Presses, $keyName)
        Start-Sleep -Milliseconds 1200   # the driver writes its counts once a second
        Write-BluetoothReader $iface.InstanceId
    }
    else {
        Write-Log ("Key events during the check (counts only): Apple keyboard over the cable {0}, Apple keyboard over Bluetooth {1}, other keyboards {2}; {3} press(es) of {4} from the cable." -f
            $probe.TargetEvents, $probe.AppleBluetoothEvents, $probe.OtherEvents, $probe.Presses, $keyName)
    }
    if ($result -eq 2) { $script:exitCode = 1; $script:exitMessage = 'Could not watch the keyboard (Raw Input setup failed).'; throw $script:exitMessage }
    if ($result -eq 3) {
        # The bug of 4 December: the key stays held in Windows. Stop the driver adding it right away,
        # release every modifier, then the caller removes the driver.
        $how = if ($probe.Failure -eq 'held') { "$keyName did not come back up within $($probe.HoldLimitMs / 1000) s of the press" } else { "Windows still held $keyName after the key was released" }
        Write-Log "STUCK KEY: $how. Removing the driver now." 'warn'
        Invoke-EmergencyStop $how
        $script:exitCode = 11
        $script:exitMessage = "$how, so the driver was removed at once and stuck keys were released."
        throw $script:exitMessage
    }
    if ($result -ne 0) {
        if ($M -eq 'Bluetooth') {
            if ($probe.AppleBluetoothEvents -gt 0 -and $probe.TargetEvents -eq 0) {
                Write-Log 'The Apple keyboard typed over the cable, not over Bluetooth, so the driver never saw a key. Unplug the cable and run this again.' 'warn'
            }
            elseif ($probe.TargetEvents -gt 0 -and -not $probe.SawPress) { Write-Log "Typing from the Apple keyboard was seen through the driver, but no $keyName (globe did not arrive as $keyName)." 'warn' }
            elseif ($probe.TargetEvents -eq 0) { Write-Log 'No key from the Apple keyboard was seen through the driver over Bluetooth at all (see OrchardTransport below).' 'warn' }
        }
        else {
            if ($probe.AppleBluetoothEvents -gt 0 -and $probe.TargetEvents -eq 0) {
                Write-Log 'The Apple keyboard typed over Bluetooth, not over the cable, so the driver never saw a key. Keep the cable in and run this again.' 'warn'
            }
            elseif ($probe.TargetEvents -gt 0 -and -not $probe.SawPress) { Write-Log "Typing from the Apple keyboard was seen, but no $keyName." 'warn' }
            elseif ($probe.TargetEvents -eq 0) { Write-Log 'No key from the Apple keyboard was seen over the cable at all.' 'warn' }
        }
        throw $script:exitMessage
    }
    if ($probe.AppleBluetoothEvents -gt 0) {
        if ($M -eq 'Bluetooth') { Write-Log 'Note: some keys from the Apple keyboard came over the cable during the check; only keys over Bluetooth count here.' 'warn' }
        else { Write-Log 'Note: some keys from the Apple keyboard came over Bluetooth during the check; only keys over the cable count here.' 'warn' }
    }

    # What the driver's key-state guard did (counts only; written once a second).
    Start-Sleep -Milliseconds 1200
    $stats = Get-DriverValue $iface.InstanceId 'OrchardGuardStats'
    if ($stats) {
        Write-Log "Driver guard: $stats"
        if ($stats -match 'corrections=([1-9]\d*)') { Write-Log "The driver had to correct $($Matches[1]) lost key report(s) during the check; it released the keys itself. Keep an eye on the log if Ctrl ever seems held." 'warn' }
        if ($stats -match 'readerfailures=([1-9]\d*)') {
            if ($M -eq 'Bluetooth') { Write-Log "The reads from the Bluetooth keyboard collection failed $($Matches[1]) time(s) and were restarted (Bluetooth link trouble)." 'warn' }
            else { Write-Log "The USB reads from the keyboard failed $($Matches[1]) time(s) and were restarted (USB cable, hub or port trouble)." 'warn' }
        }
    }
    if ($Diagnostics) {
        Write-DriverDiagnostics $iface.InstanceId
        Remove-ItemProperty -Path $ParametersKey -Name DiagTrace -ErrorAction SilentlyContinue
        Write-Log 'Diagnostics off again.'
    }
    Stop-Step
    $keyName
}

# Battery interface (MI_00) on WinUSB, after a confirmed install over the cable only.
function Invoke-WinUsbBind {
    Start-Step 'Bind the battery interface (MI_00) to WinUSB'
    try {
        $management = @(Get-Devices $ManagementIds)
        if ($management.Count -eq 0) { Write-Log 'No MI_00 interface present; battery binding skipped.' 'warn' }
        foreach ($m in $management) {
            $params = "HKLM:\SYSTEM\CurrentControlSet\Enum\$($m.InstanceId)\Device Parameters"
            $guids = @((Get-ItemProperty -Path $params -Name DeviceInterfaceGUIDs -ErrorAction SilentlyContinue).DeviceInterfaceGUIDs)
            $hasGuid = @($guids | Where-Object { $_ -eq $WinUsbInterfaceGuid }).Count -gt 0
            if ($m.InfPath -eq 'winusb.inf' -and $hasGuid -and $m.Ok) {
                Write-Log "$($m.InstanceId) is already on WinUSB with Orchard's interface GUID."
                continue
            }
            Write-Log ("{0}: {1}, driver {2}; binding to WinUSB" -f $m.InstanceId, $m.Status, $m.InfPath)
            if (-not (Test-Path $params)) { New-Item -Path $params -Force | Out-Null }
            New-ItemProperty -Path $params -Name DeviceInterfaceGUIDs -PropertyType MultiString -Value @($WinUsbInterfaceGuid) -Force | Out-Null
            Write-Log ("{0}: {1}" -f $m.InstanceId, [OrchardKeyboardSetup.Binder]::BindWinUsb($m.InstanceId, 180000))
            Start-Sleep -Seconds 2
            $after = [OrchardKeyboardSetup.Pnp]::Get($m.InstanceId)
            if ($after) { Write-Log ("{0}: {1}, driver {2}, class {3}" -f $m.InstanceId, $after.Status, $after.InfPath, $after.ClassGuid) $(if ($after.Ok) { 'ok' } else { 'warn' }) }
            $state['winUsbBound'] = $true
            Write-State $state
        }
    }
    catch { Write-Log "Battery interface not bound (the keyboard driver itself is fine): $($_.Exception.Message)" 'warn' }
    Stop-Step
}

# Auto: waits until the keyboard is up over connection $M (Bluetooth: its keyboard collection running and
# the cable gone; USB: the keyboard interface running). Nothing is changed while waiting.
function Wait-SecondConnection([string] $M) {
    Write-Log ('Window: ' + [OrchardKeyboardSetup.ConsoleWindow]::Show())
    if ($M -eq 'Bluetooth') {
        $text = "Globe works over the cable now. NEXT, FOR BLUETOOTH: UNPLUG THE USB-C CABLE from the Apple keyboard, then press any key on it so it connects over Bluetooth, within $SwitchSeconds seconds."
    }
    else {
        $text = "Globe works over Bluetooth now. NEXT, FOR THE CABLE: PLUG THE APPLE KEYBOARD INTO THIS PC with its USB-C data cable, within $SwitchSeconds seconds."
    }
    Write-Log ($text + [Environment]::NewLine + "To skip it, press Esc in this window. If you skip it or do nothing, only $firstName stays set up (run the install again later to add the other connection).") 'big'
    Invoke-Attention 'Orchard: switch the Apple keyboard over' $text
    try { $Host.UI.RawUI.FlushInputBuffer() } catch { }
    $deadline = (Get-Date).AddSeconds($SwitchSeconds)
    $lastShown = -1
    while ((Get-Date) -lt $deadline) {
        $skip = $false
        try { while ([Console]::KeyAvailable) { if ([Console]::ReadKey($true).Key -eq [ConsoleKey]::Escape) { $skip = $true } } } catch { }
        if ($skip) { Write-Log "Esc pressed: $(Get-ConnectionName $M) skipped." 'warn'; return 'skipped' }
        $up = $false
        try {
            if ($M -eq 'Bluetooth') { $up = @(Get-Devices $BluetoothKeyboardIds | Where-Object { $_.Ok }).Count -gt 0 -and @(Get-Devices $UsbKeyboardIds).Count -eq 0 }
            else { $up = @(Get-Devices $UsbKeyboardIds | Where-Object { $_.Ok }).Count -gt 0 }
        }
        catch { Write-Log "Device query: $($_.Exception.Message)" 'warn' }
        if ($up) {
            Write-Log "The Apple keyboard is connected over $(Get-ConnectionName $M)." 'ok'
            Start-Sleep -Seconds 2   # let Windows finish starting its keyboard device there
            return 'up'
        }
        $tens = [int][Math]::Ceiling(($deadline - (Get-Date)).TotalSeconds / 10)
        if ($tens -ne $lastShown) {
            if ($lastShown -ge 0) { [OrchardKeyboardSetup.Log]::ToConsole("    $($tens * 10) s left", $null) }
            if ($lastShown -ge 0 -and $tens % 3 -eq 0) { [OrchardKeyboardSetup.Attention]::Beep(1) }
            $lastShown = $tens
        }
        Start-Sleep -Milliseconds 1000
    }
    'timeout'
}

try {
    Start-Step 'Stage and check the package'
    Copy-Item -LiteralPath $inf -Destination $stage
    Copy-Item -LiteralPath $dll -Destination $stage
    $stagedDll = Join-Path $stage 'OrchardKeyboard.dll'
    $stagedInf = Join-Path $stage 'OrchardKeyboard.inf'
    # The first package covers the connection in use now only, so it never touches the keyboard on the other
    # one: that one keeps Windows' own driver (and can be plugged in or switched to if typing stops) until
    # it has been confirmed too. Drop the other transport's model lines before the catalog is made.
    $infLines = [IO.File]::ReadAllLines($stagedInf)
    $otherLines = if ($Mode -eq 'Bluetooth') { '^\s*%Kbd\w+\.DeviceDesc%\s*=\s*OrchardKeyboard_Install\s*,' } else { '^\s*%Kbd\w+\.DeviceDesc%\s*=\s*OrchardKeyboardBt_Install\s*,' }
    $kept = @($infLines | Where-Object { $_ -notmatch $otherLines })
    [IO.File]::WriteAllLines($stagedInf, [string[]]$kept, (New-Object System.Text.ASCIIEncoding))
    Write-Log ("Package for {0}: {1} model line(s) for the other transport left out." -f $Mode, ($infLines.Count - $kept.Count))
    if ($Second) {
        # Auto: a second package, the INF exactly as shipped (cable and Bluetooth model lines), signed below
        # with the same certificate. It goes on only after the first connection is confirmed and the
        # keyboard has been switched to the second one.
        $bothDir = Join-Path $stage 'both'
        New-Item -ItemType Directory -Path $bothDir | Out-Null
        Copy-Item -LiteralPath $inf -Destination $bothDir
        $bothInf = Join-Path $bothDir 'OrchardKeyboard.inf'
        Write-Log 'Package for both connections staged as well (every model line).'
    }
    $actual = (Get-FileHash -LiteralPath $stagedDll -Algorithm SHA256).Hash
    if ($actual -ne $expected) {
        $exitCode = 2; $exitMessage = "OrchardKeyboard.dll SHA-256 is $actual, expected $expected. Nothing was installed."
        throw $exitMessage
    }
    Write-Log "Package checked (DLL SHA-256 $actual)."
    Stop-Step

    # -----------------------------------------------------------------------------------------
    # 5. Sign on this PC: per-PC certificate, trust it, sign, delete the private key
    # -----------------------------------------------------------------------------------------
    Start-Step 'Sign the package on this PC'
    $exitCode = 3; $exitMessage = 'Signing failed.'
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $CertSubject `
        -FriendlyName 'Orchard keyboard driver - signs only the driver on this PC; private key deleted after signing' `
        -CertStoreLocation 'Cert:\LocalMachine\My' -Provider 'Microsoft Software Key Storage Provider' `
        -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -KeyExportPolicy NonExportable `
        -NotAfter (Get-Date).AddYears(30)
    $certThumbprint = $cert.Thumbprint
    $keyFile = $null
    try {
        $rsa = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($cert)
        $keyFile = Join-Path $env:ProgramData ('Microsoft\Crypto\Keys\' + $rsa.Key.UniqueName)
        Write-Log "Created certificate $certThumbprint ($CertSubject), valid to $($cert.NotAfter.ToString('yyyy-MM-dd'))."

        # Record it before trusting it, so a revert can always find and remove it.
        $state = [ordered]@{
            confirmed = $false; certThumbprint = $certThumbprint; fnMapping = $FnMapping; lockMapping = $LockMapping; modifierLayout = $ModifierLayout; arch = $arch
            startedUtc = (Get-Date).ToUniversalTime().ToString('o'); publishedName = $null; transport = $Mode
        }
        # Delete before writing, so the files get the folder's admin-only permissions (a file planted
        # earlier would keep its own).
        foreach ($name in 'Uninstall-OrchardKeyboardDriver.ps1', 'OrchardKeyboardSetup.cs', 'state.json') {
            Remove-Item -LiteralPath (Join-Path $StateDir $name) -Force -ErrorAction SilentlyContinue
        }
        Copy-Item -LiteralPath $uninstallScript -Destination (Join-Path $StateDir 'Uninstall-OrchardKeyboardDriver.ps1')
        Copy-Item -LiteralPath $helperSource -Destination (Join-Path $StateDir 'OrchardKeyboardSetup.cs')
        Write-State $state

        $public = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 (, $cert.RawData)
        foreach ($storeName in 'Root', 'TrustedPublisher') {
            $store = New-Object System.Security.Cryptography.X509Certificates.X509Store($storeName, 'LocalMachine')
            $store.Open('ReadWrite')
            try { $store.Add($public) } finally { $store.Close() }
        }
        Write-Log 'Public certificate added to LocalMachine\Root and LocalMachine\TrustedPublisher.'

        $sig = Set-AuthenticodeSignature -FilePath $stagedDll -Certificate $cert -HashAlgorithm SHA256
        if ($sig.Status -ne 'Valid') { throw "Signing the DLL gave status $($sig.Status): $($sig.StatusMessage)" }

        # Catalogs: Windows' own MakeCat engine (wintrust.dll), laid out like the WDK's Inf2Cat output
        # (SHA-256 hashes, OSAttr 2:10.0 and File on each member). New-FileCatalog, which drives the same
        # engine but writes no OSAttr, is the fallback. One catalog per package (Auto: two), all signed
        # before the key is deleted.
        $signList = @(@{ Inf = $stagedInf; Dir = $stage })
        if ($bothInf) {
            Copy-Item -LiteralPath $stagedDll -Destination $bothDir
            $signList += @{ Inf = $bothInf; Dir = $bothDir }
        }
        foreach ($pkg in $signList) {
            $pkgDll = Join-Path $pkg.Dir 'OrchardKeyboard.dll'
            $cat = Join-Path $pkg.Dir 'OrchardKeyboard.cat'
            $catErrors = [OrchardKeyboardSetup.CatalogBuilder]::Create($cat, [string[]]@($pkg.Inf, $pkgDll), '2:10.0')
            if ($catErrors) {
                Write-Log "MakeCat engine: $catErrors. Falling back to New-FileCatalog." 'warn'
                Remove-Item -LiteralPath $cat -Force -ErrorAction SilentlyContinue
                New-FileCatalog -Path $pkg.Inf, $pkgDll -CatalogFilePath $cat -CatalogVersion 2.0 | Out-Null
            }
            $sig = Set-AuthenticodeSignature -FilePath $cat -Certificate $cert -HashAlgorithm SHA256
            if ($sig.Status -ne 'Valid') { throw "Signing the catalog gave status $($sig.Status): $($sig.StatusMessage)" }
            foreach ($f in $pkg.Inf, $pkgDll) {
                if (-not [OrchardKeyboardSetup.CatalogBuilder]::Contains($cat, $f)) { throw "The catalog does not hold the hash of $(Split-Path -Leaf $f)." }
            }
        }
        Write-Log ('Signed OrchardKeyboard.dll and {0} (SHA-256); each catalog holds both file hashes.' -f $(if ($bothInf) { 'two catalogs (first connection, both connections)' } else { 'OrchardKeyboard.cat' }))
    }
    finally {
        # Delete the private key whatever happened above.
        try {
            $k = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($cert)
            if ($k -is [System.Security.Cryptography.RSACng]) { $k.Key.Delete() }
        } catch { }
        $my = New-Object System.Security.Cryptography.X509Certificates.X509Store('My', 'LocalMachine')
        $my.Open('ReadWrite')
        try { foreach ($c in @($my.Certificates.Find('FindByThumbprint', $certThumbprint, $false))) { $my.Remove($c) } } finally { $my.Close() }
    }
    if ($keyFile -and (Test-Path -LiteralPath $keyFile)) { Remove-Item -LiteralPath $keyFile -Force }
    if ($keyFile -and (Test-Path -LiteralPath $keyFile)) { throw "Could not delete the private key file $keyFile." }
    $leftover = @(Get-ChildItem Cert:\LocalMachine\Root, Cert:\LocalMachine\TrustedPublisher, Cert:\LocalMachine\My |
            Where-Object { $_.Thumbprint -eq $certThumbprint -and $_.HasPrivateKey })
    if ($leftover.Count -gt 0) { throw 'A copy of the certificate still has a private key.' }
    Write-Log 'Private key deleted (key file gone, no store copy has a key). Nothing else can be signed with this certificate.' 'ok'
    Stop-Step

    # -----------------------------------------------------------------------------------------
    # 6. Mapping value and the safety net
    # -----------------------------------------------------------------------------------------
    Start-Step 'Write FnMapping, LockMapping and ModifierLayout and arm the safety task'
    $exitCode = 1; $exitMessage = 'Install failed.'
    Write-DriverSettings 'before the install'
    if ($Diagnostics) { Write-Log 'Diagnostics on: the driver records report IDs, lengths and the Fn bit (no key codes) for this check.' }
    Register-SafetyTask
    $script:TaskArmed = $true
    Write-Log "Safety net armed: task '$TaskName' removes the driver in 10 minutes or at the next start-up unless confirmed."
    Stop-Step

    # -----------------------------------------------------------------------------------------
    # 7. Install for the first connection and check the device runs on it
    # -----------------------------------------------------------------------------------------
    foreach ($d in @($devices)) { if ($d -and $d.InstanceId) { Clear-DriverValues $d.InstanceId } }
    $installed = $true
    # From here until the confirmation: closing the window stops the driver adding keys, releases them
    # and starts the safety task at once (see OrchardKeyboardSetup.Emergency).
    [OrchardKeyboardSetup.Emergency]::Arm($TaskName, $ParametersSubKey)
    $first = Install-OrchardPackage $stagedInf $Mode
    $publishedName = $first.Published
    $iface = $first.Iface

    # -----------------------------------------------------------------------------------------
    # 8. Confirmation from the Apple keyboard itself (see Confirm-GlobeKey)
    # -----------------------------------------------------------------------------------------
    $keyName = Confirm-GlobeKey $Mode $iface

    $confirmed = $true
    $state.confirmed = $true
    $state['confirmedUtc'] = (Get-Date).ToUniversalTime().ToString('o')
    $state['transports'] = @($Mode)
    Write-State $state
    Unregister-SafetyTask
    $exitCode = 0
    [OrchardKeyboardSetup.Emergency]::Disarm()
    $exitMessage = "Confirmed: $keyName went down and up again from the Apple keyboard over $firstName. The driver stays installed ($publishedName); safety task removed. Globe = $FnMapping, lock key = $LockMapping, modifiers = $ModifierLayout."
    Write-Log $exitMessage 'ok'
}
catch {
    Stop-Step
    if ($exitMessage -ne $_.Exception.Message) { Write-Log "Error: $($_.Exception.Message)" 'warn' }
}
finally {
    if (-not $confirmed) {
        if ($installed -and $script:LastIface) { Write-DriverDiagnostics $script:LastIface.InstanceId }   # -Diagnostics only
        if ($installed -or $certThumbprint) { [void](Invoke-Revert $exitMessage) }
    }
}

# ---------------------------------------------------------------------------------------------
# 9. Battery interface (MI_00) on WinUSB, after a confirmed install over the cable only
# ---------------------------------------------------------------------------------------------
if ($confirmed -and $Mode -eq 'Bluetooth') { Write-Log 'Battery interface (MI_00): only over the cable; skipped for the Bluetooth part.' }
elseif ($confirmed -and -not $SkipWinUsb) { Invoke-WinUsbBind }

# ---------------------------------------------------------------------------------------------
# 10. Auto: the other connection. The keyboard is switched over (cable unplugged for Bluetooth, plugged
#     in for USB) and must type there on Windows' own driver first. Then the package with both
#     connections goes on and globe is confirmed again over the second connection. Until then the first
#     connection keeps its confirmed package, and anything that goes wrong (not confirmed, a stuck key,
#     the window closed, a restart) removes only that second package: state.json names a
#     pendingTransport, which the uninstall script's -IfNotConfirmed (the safety task) undoes and nothing
#     else. So the keyboard always types on both connections: with the confirmed driver on the first,
#     with Windows' own or the confirmed driver on the second.
# ---------------------------------------------------------------------------------------------
$secondConfirmed = $false
$secondPending = $false
$secondWhy = $null
$secondResult = $null
if ($confirmed -and $Second) {
    $firstMessage = $exitMessage
    $exitCode = 1; $exitMessage = "Adding $secondName failed."
    $script:DiagnosticsWritten = $false
    $script:LastIface = $null
    try {
        Start-Step "Switch the keyboard to $secondName"
        if ($Second -eq 'Bluetooth' -and -not (Test-BluetoothPaired)) {
            $secondWhy = 'The keyboard is not paired with this PC over Bluetooth (Settings > Bluetooth & devices > Add device), so only the cable was set up.'
        }
        else {
            $switched = Wait-SecondConnection $Second
            if ($switched -eq 'skipped') { $secondWhy = "$secondName was skipped (Esc), so only $firstName was set up." }
            elseif ($switched -ne 'up') { $secondWhy = "The keyboard did not come up over $secondName within $SwitchSeconds seconds, so only $firstName was set up." }
        }
        Stop-Step
        if (-not $secondWhy) {
            Start-Step "Check the Apple keyboard types over $secondName now"
            $why = Test-AppleKeyboardTypes $Second "BEFORE ADDING $($secondName.ToUpperInvariant())"
            if ($why) { $secondWhy = $why.Message }
            Stop-Step
        }
        $secondDevices = @()
        if (-not $secondWhy) {
            Start-Step "Look for other keyboard drivers over $secondName"
            $secondDevices = @(Get-Devices (Get-InterfaceIds $Second))
            foreach ($d in $secondDevices) {
                Write-Log ("Keyboard device {0}: {1}, driver {2} ({3}), service {4}" -f $d.InstanceId, $d.Status, $d.InfPath, $d.Provider, $d.Service)
            }
            $conflicts2 = @(Get-DriverConflicts $secondDevices $Second)
            if ($conflicts2.Count -gt 0) {
                $conflicts2 | ForEach-Object { Write-Log $_ 'warn' }
                if (-not $Force) { $secondWhy = "Another keyboard driver is bound to the Magic Keyboard over $secondName. Remove it first (or re-run with -Force)." }
                else { Write-Log '-Force: continuing despite the above.' 'warn' }
            }
            Stop-Step
        }
        if (-not $secondWhy) {
            Start-Step "Arm the safety task for $secondName"
            $state['pendingTransport'] = $Second
            Write-State $state
            Write-DriverSettings "before adding $secondName"
            Register-SafetyTask
            $script:TaskArmed = $true
            Write-Log "Safety net armed again: unless $secondName is confirmed, task '$TaskName' removes what is added for it (in 10 minutes or at the next start-up). Over $firstName the confirmed driver stays."
            Stop-Step
            foreach ($d in $secondDevices) { if ($d -and $d.InstanceId) { Clear-DriverValues $d.InstanceId } }
            $secondPending = $true
            [OrchardKeyboardSetup.Emergency]::Arm($TaskName, $ParametersSubKey)
            $secondResult = Install-OrchardPackage $bothInf $Second -SecondConnection
            $keyName2 = Confirm-GlobeKey $Second $secondResult.Iface
            $secondConfirmed = $true
            $state['packages'] = @($publishedName, $secondResult.Published)
            $state['transports'] = @($Mode, $Second)
            $state['pendingTransport'] = $null
            $state['bothConfirmedUtc'] = (Get-Date).ToUniversalTime().ToString('o')
            Write-State $state
            Unregister-SafetyTask
            [OrchardKeyboardSetup.Emergency]::Disarm()
        }
    }
    catch {
        Stop-Step
        if ($exitMessage -ne $_.Exception.Message) { Write-Log "Error: $($_.Exception.Message)" 'warn' }
        $secondWhy = $exitMessage
    }
    finally {
        if ($secondPending -and -not $secondConfirmed) {
            if ($script:LastIface) { Write-DriverDiagnostics $script:LastIface.InstanceId }   # -Diagnostics only
            $undo = Invoke-Revert $secondWhy -SecondOnly
            $secondWhy = "Over $secondName it was undone: $secondWhy" + $(if ($undo -eq 0) { '' } else { ' (the removal is not finished, see the log; the safety task tries again at the next start-up)' })
        }
    }
    if ($secondConfirmed) {
        if ($Second -eq 'Usb' -and -not $SkipWinUsb) { Invoke-WinUsbBind }
        $exitCode = 0
        $exitMessage = ("Confirmed over both connections: $keyName2 went down and up again from the Apple keyboard over $firstName and over $secondName. " +
            "The driver stays installed ($publishedName for $firstName, $($secondResult.Published) for both); safety task removed. Globe = $FnMapping, lock key = $LockMapping, modifiers = $ModifierLayout.")
    }
    else {
        $exitCode = 12
        $exitMessage = ("Installed and confirmed over $firstName only (globe = $FnMapping, lock key = $LockMapping). $secondWhy " +
            "Over $secondName the keyboard keeps Windows' own driver (it types, globe does nothing); run the install again to add it.")
        Write-Log $firstMessage
    }
}

for ($i = 0; $i -lt 5 -and (Test-Path -LiteralPath $stage); $i++) {
    try { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop } catch { Start-Sleep -Milliseconds 400 }
}

Exit-With $exitCode $exitMessage
