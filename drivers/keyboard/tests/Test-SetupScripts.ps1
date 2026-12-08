<#
.SYNOPSIS
    Tests for the keyboard driver's install and uninstall scripts that need no administrator rights, no
    keyboard and send no input: both scripts parse, the C# helper compiles, the confirmation logic
    (globe pressed and released on its own, then Windows must let go of Left Ctrl), the key-release
    list, and the safety features the scripts must keep (10-minute SYSTEM task, pinned DLL hash).

.EXAMPLE
    pwsh drivers/keyboard/tests/Test-SetupScripts.ps1
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File drivers/keyboard/tests/Test-SetupScripts.ps1
#>
[CmdletBinding()]
param()

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$script:failures = 0
$script:checks = 0
function Check([bool] $Condition, [string] $What) {
    $script:checks++
    if (-not $Condition) { $script:failures++; Write-Host "  FAIL $What" -ForegroundColor Red }
}

Write-Host "PowerShell $($PSVersionTable.PSVersion)"

# 1. Both scripts parse.
foreach ($name in 'Install-OrchardKeyboardDriver.ps1', 'Uninstall-OrchardKeyboardDriver.ps1') {
    $tokens = $null; $errors = $null
    [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $root $name), [ref] $tokens, [ref] $errors) | Out-Null
    Check ($errors.Count -eq 0) "$name parses ($($errors | ForEach-Object { $_.Message }))"
}

# 2. The helper compiles with this PowerShell's C# compiler.
Add-Type -Path (Join-Path $root 'OrchardKeyboardSetup.cs')
Check $true 'helper compiles'

$P = 'OrchardKeyboardSetup.ConfirmProbe'
$Target = [OrchardKeyboardSetup.ConfirmProbe]::SourceTarget
$Bluetooth = [OrchardKeyboardSetup.ConfirmProbe]::SourceAppleBluetooth
$Other = [OrchardKeyboardSetup.ConfirmProbe]::SourceOther
$Ctrl = [uint16]0x1D; $K = [uint16]0x25
$Down = [uint16]0; $Up = [uint16]1

# Feeds events and ticks: each step is @(timeMs, source, make, flags) or @(timeMs, 'tick', ctrlDownInWindows).
function Invoke-Probe($Steps) {
    $p = New-Object $P
    foreach ($s in $Steps) {
        if ($s[1] -eq 'tick') { $p.Tick([long]$s[0], [bool]$s[2]) }
        else { $p.Accept([int]$s[1], [uint16]$s[2], [uint16]$s[3], [long]$s[0]) }
    }
    $p
}

# 3. Globe pressed and released, Windows lets go: confirmed after the settle time, not before.
$p = Invoke-Probe @(@(0, $Target, $Ctrl, $Down), @(120, $Target, $Ctrl, $Up), @(300, 'tick', $false), @(1500, 'tick', $false))
Check (-not $p.Confirmed -and -not $p.Done) 'not confirmed before the 1.5 s settle time'
$p.Tick(1700, $false)
Check ($p.Confirmed -and $null -eq $p.Failure) 'press, release, Ctrl stays up: confirmed'
Check ($p.Presses -eq 1 -and $p.TargetEvents -eq 2) 'counts'

# 4. The bug of 4 December: released, but Windows still holds Left Ctrl -> stuck, not confirmed.
$p = Invoke-Probe @(@(0, $Target, $Ctrl, $Down), @(100, $Target, $Ctrl, $Up), @(200, 'tick', $true), @(400, 'tick', $true))
Check ($p.Failure -eq 'stuck' -and -not $p.Confirmed) 'Ctrl still held in Windows after the release: stuck'
$p = Invoke-Probe @(@(0, $Target, $Ctrl, $Down), @(100, $Target, $Ctrl, $Up), @(150, 'tick', $true), @(250, 'tick', $false), @(2000, 'tick', $false))
Check ($p.Confirmed) 'Windows catching up within the 200 ms grace is fine'

# 5. Released key never arrives (lost release), auto-repeat keeps coming: held -> failure after 5 s.
$p = Invoke-Probe @(@(0, $Target, $Ctrl, $Down), @(500, $Target, $Ctrl, $Down), @(533, $Target, $Ctrl, $Down), @(3000, 'tick', $true))
Check (-not $p.Done) 'still within the hold limit'
$p.Tick(5100, $true)
Check ($p.Failure -eq 'held' -and $p.Presses -eq 1) 'no release within 5 s: held (auto-repeat is not a new press)'

# 6. Globe + K the old way still is not a reason to fail, but K alone never confirms.
$p = Invoke-Probe @(@(0, $Target, $K, $Down), @(80, $Target, $K, $Up), @(5000, 'tick', $false))
Check (-not $p.Done -and -not $p.SawPress) 'other keys from the Apple keyboard do not confirm'
$p = Invoke-Probe @(@(0, $Target, $Ctrl, $Down), @(50, $Target, $K, $Down), @(90, $Target, $K, $Up), @(150, $Target, $Ctrl, $Up), @(2000, 'tick', $false))
Check ($p.Confirmed) 'globe with K in between still confirms on the release'

# 7. Only the Apple keyboard over the cable counts.
$p = Invoke-Probe @(@(0, $Bluetooth, $Ctrl, $Down), @(100, $Bluetooth, $Ctrl, $Up), @(0, $Other, $Ctrl, $Down), @(100, $Other, $Ctrl, $Up), @(3000, 'tick', $false))
Check (-not $p.SawPress -and -not $p.Done) 'Bluetooth and other keyboards never confirm'
Check ($p.AppleBluetoothEvents -eq 2 -and $p.OtherEvents -eq 2 -and $p.TargetEvents -eq 0) 'per-source counts'
$p = Invoke-Probe @(@(0, $Target, $Ctrl, [uint16]2), @(100, $Target, $Ctrl, [uint16]3), @(3000, 'tick', $false))
Check (-not $p.SawPress) 'Right Ctrl (E0) is not the globe key'

# 8. Pressed again during the settle check (double tap): needs a new release, then confirms.
$p = Invoke-Probe @(@(0, $Target, $Ctrl, $Down), @(100, $Target, $Ctrl, $Up), @(400, 'tick', $false), @(500, $Target, $Ctrl, $Down),
    @(1700, 'tick', $true), @(1800, $Target, $Ctrl, $Up), @(2500, 'tick', $false))
Check (-not $p.Done) 'second press restarts the check'
$p.Tick(3400, $false)
Check ($p.Confirmed -and $p.Presses -eq 2) 'double tap confirms after the second release'

# 9. F24 mode: the probe watches F24 (scan code 0x76) instead.
$p = New-Object $P
$p.KeyMake = 0x76; $p.KeyVk = [OrchardKeyboardSetup.Keys]::F24
$p.Accept($Target, $Ctrl, $Down, 0); $p.Accept($Target, $Ctrl, $Up, 50)
Check (-not $p.SawPress) 'F24 mode ignores Ctrl'
$p.Accept($Target, 0x76, $Down, 100); $p.Accept($Target, 0x76, $Up, 200); $p.Tick(1800, $false)
Check ($p.Confirmed) 'F24 mode confirms on F24 down and up'

# 10. Keys to release: every modifier always, plus anything else held; no mouse buttons, no generic codes.
$K_ = [OrchardKeyboardSetup.Keys]
$list = $K_::KeysToRelease([System.Collections.Generic.List[int]]@())
Check ($list.Count -eq 8) 'all eight modifiers always get a key-up'
foreach ($vk in 0xA2, 0xA3, 0xA0, 0xA1, 0xA4, 0xA5, 0x5B, 0x5C) { Check ($list.Contains($vk)) ("modifier 0x{0:X2} released" -f $vk) }
$list = $K_::KeysToRelease([System.Collections.Generic.List[int]]@(0x01, 0x02, 0x11, 0x10, 0x12, 0x41, 0x58, 0xA2, 0xE7, 0xFF))
Check ($list.Contains(0x41) -and $list.Contains(0x58)) 'A and X (stuck on 4 December) are released'
Check (-not $list.Contains(0x01) -and -not $list.Contains(0x02) -and -not $list.Contains(0x11) -and -not $list.Contains(0xE7) -and -not $list.Contains(0xFF)) 'mouse buttons, generic Ctrl, VK_PACKET left out'
Check (@($list | Where-Object { $_ -eq 0xA2 }).Count -eq 1) 'no duplicates'
Check ($K_::IsExtended(0xA3) -and $K_::IsExtended(0xA5) -and -not $K_::IsExtended(0xA2) -and -not $K_::IsExtended(0x41)) 'extended-key flag for right Ctrl/Alt only'

# 11. What the scripts must keep and do.
$install = Get-Content -Raw (Join-Path $root 'Install-OrchardKeyboardDriver.ps1')
$uninstall = Get-Content -Raw (Join-Path $root 'Uninstall-OrchardKeyboardDriver.ps1')
Check ($install -match 'AddMinutes\(10\)' -and $install -match 'S-1-5-18' -and $install -match '-IfNotConfirmed') '10-minute SYSTEM safety task kept'
Check ($install -match 'Get-FileHash' -and $install -match 'package\.json' -and $install -match '\$actual -ne \$expected') 'pinned DLL hash still checked'
Check ($install -match "ConfirmProbe" -and $install -match "_vid&0001004c_pid&032\[0-2\]") 'confirmation reads the cable keyboard and counts Bluetooth'
Check ($install -notmatch 'press K') 'no globe+K confirmation any more'
Check ($install -match 'Invoke-EmergencyStop' -and $install -match "Value 'None'") 'stuck key: FnMapping=None at once'
Check ($install -match 'Emergency\]::Arm' -and $install -match 'Emergency\]::Disarm') 'window-close emergency stop armed and disarmed'
Check ($install -match 'Invoke-ReleaseKeys ''after the revert''') 'keys released after a revert'
Check ($install -match '\$(script:)?exitCode = 11') 'exit code 11 for a stuck key'
Check ($uninstall -match "Value 'None'" -and $uninstall -match 'ReleaseStuck') 'uninstall stops the remap first and releases keys'

# 11b. Revert on a busy PC (5 December): the removal runs as the safety task and is never killed for
#      being slow; a second or late uninstall waits for the first and exits 0 when nothing is left.
Check ($install -match 'function Invoke-RevertThroughTask' -and $install -match "/Run /TN") 'revert hands the removal to the SYSTEM safety task'
Check ($install -match '<ExecutionTimeLimit>PT1H</ExecutionTimeLimit>') 'safety task may run for an hour'
Check ($install -match '1500 -LeaveRunning') 'direct revert fallback is not killed for being slow'
Check ($install -match '\[switch\] \$Diagnostics' -and $install -match 'DiagTrace' -and $install -match "'OrchardTrace'") '-Diagnostics turns the trace on and prints it'
Check ($uninstall -match 'Global\\OrchardKeyboardDriverUninstall' -and $uninstall -match 'Nothing left to remove') 'uninstall: one at a time, nothing left = exit 0'
Check ($uninstall -notmatch 'Run the uninstall script from the folder it came with') 'uninstall no longer fails when the helper file is gone'
Check ($uninstall -match '/delete-driver \$p /uninstall /force" 900') 'pnputil removal gets 15 minutes'
$emergency = Get-Content -Raw (Join-Path $root 'OrchardKeyboardSetup.cs')
Check ($emergency -match 'using \(Process\.Start\(psi\)\) \{ \}' -and $emergency -notmatch '"/Run /TN \\"" \+ taskName \+ "\\"", 2500') 'window close starts the safety task without a time limit that kills it'

$marker = Join-Path ([IO.Path]::GetTempPath()) ('orchard-proc-test-' + [Guid]::NewGuid().ToString('N'))
$cmd = Join-Path $env:SystemRoot 'System32\cmd.exe'
$lines = New-Object 'System.Collections.Generic.List[string]'
$code = [OrchardKeyboardSetup.Proc]::Run($cmd, "/c ping -n 3 127.0.0.1 >nul & echo done>`"$marker.a`"", 300, $lines, $false)
$code2 = [OrchardKeyboardSetup.Proc]::Run($cmd, "/c ping -n 3 127.0.0.1 >nul & echo done>`"$marker.b`"", 300, $lines, $true)
for ($i = 0; $i -lt 100 -and -not (Test-Path "$marker.a"); $i++) { Start-Sleep -Milliseconds 100 }
Start-Sleep -Milliseconds 500
Check ($code -eq -1 -and (Test-Path "$marker.a")) 'Proc.Run(killOnTimeout: false) leaves a slow child to finish'
Check ($code2 -eq -1 -and -not (Test-Path "$marker.b")) 'Proc.Run(killOnTimeout: true) stops a slow child'
Remove-Item "$marker.a", "$marker.b" -Force -ErrorAction SilentlyContinue

# 12. The manifest has a hash for both DLLs, and they match the files.
$manifest = Get-Content -Raw (Join-Path $root 'prebuilt\package.json') | ConvertFrom-Json
foreach ($a in 'x64', 'arm64') {
    $dll = Join-Path $root "prebuilt\$a\OrchardKeyboard.dll"
    $want = $manifest.files."$a/OrchardKeyboard.dll"
    Check ((Test-Path $dll) -and $want -and ((Get-FileHash $dll -Algorithm SHA256).Hash -eq $want)) "prebuilt $a DLL matches package.json"
}

# 13. INF: USB exactly as in 1.4.0.0, Bluetooth (1.5.0.0) beside it; 1.6.0.0 and 1.7.0.0 change only the DLL.
$infPath = Join-Path $root 'OrchardKeyboard.inf'
$infLines = [IO.File]::ReadAllLines($infPath)
function Get-InfSections([string[]] $Lines) {
    $sections = @{}; $current = $null
    foreach ($l in $Lines) {
        $t = ($l -replace ';.*$', '').Trim()
        if (-not $t) { continue }
        if ($t -match '^\[(.+)\]$') { $current = $Matches[1]; $sections[$current] = New-Object System.Collections.Generic.List[string]; continue }
        if ($current) { $sections[$current].Add(($t -replace '\s*=\s*', ' = ' -replace '\s+', ' ')) }
    }
    $sections
}
$sec = Get-InfSections $infLines
$usb14 = @{
    'OrchardKeyboard_Install.NT'          = @('CopyFiles = OrchardKeyboard_CopyFiles', 'Include = MsHidUmdf.inf', 'Needs = MsHidUmdf.NT', 'Include = WUDFRD.inf', 'Needs = WUDFRD_LowerFilter.NT')
    'OrchardKeyboard_Install.NT.HW'       = @('Include = MsHidUmdf.inf', 'Needs = MsHidUmdf.NT.HW', 'Include = WUDFRD.inf', 'Needs = WUDFRD_LowerFilter.NT.HW')
    'OrchardKeyboard_Install.NT.Services' = @('Include = MsHidUmdf.inf', 'Needs = MsHidUmdf.NT.Services', 'Include = WUDFRD.inf', 'Needs = WUDFRD_LowerFilter.NT.Services')
    'OrchardKeyboard_Install.NT.Filters'  = @('Include = WUDFRD.inf', 'Needs = WUDFRD_LowerFilter.NT.Filters')
    'OrchardKeyboard_Install.NT.Wdf'      = @('UmdfService = OrchardKeyboard, OrchardKeyboard_UmdfInstall', 'UmdfServiceOrder = OrchardKeyboard', 'UmdfDispatcher = NativeUSB',
        'UmdfHostProcessSharing = ProcessSharingDisabled', 'UmdfKernelModeClientPolicy = AllowKernelModeClients', 'UmdfFileObjectPolicy = AllowNullAndUnknownFileObjects',
        'UmdfMethodNeitherAction = Copy', 'UmdfFsContextUsePolicy = CanUseFsContext2')
    'OrchardKeyboard_UmdfInstall'         = @('UmdfLibraryVersion = 2.15.0', 'ServiceBinary = %13%\OrchardKeyboard.dll')
}
foreach ($name in $usb14.Keys) {
    Check ($sec.ContainsKey($name) -and (($sec[$name] -join '|') -eq ($usb14[$name] -join '|'))) "INF [$name] unchanged from 1.4.0.0"
}
foreach ($models in 'Orchard.NTamd64.10.0...22000', 'Orchard.NTarm64.10.0...22000') {
    $usbModels = @($sec[$models] | Where-Object { $_ -match 'OrchardKeyboard_Install,' })
    $btModels = @($sec[$models] | Where-Object { $_ -match 'OrchardKeyboardBt_Install,' })
    Check ((($usbModels | ForEach-Object { ($_ -split ', ')[-1] }) -join '|') -eq 'USB\VID_05AC&PID_0320&MI_01|USB\VID_05AC&PID_0321&MI_01|USB\VID_05AC&PID_0322&MI_01') "[$models] USB lines as in 1.4.0.0"
    Check ($btModels.Count -eq 3 -and @($btModels | Where-Object { $_ -match ', HID\\\{00001124-0000-1000-8000-00805f9b34fb\}_VID&0001004c_PID&032[0-2]&Col01$' }).Count -eq 3) "[$models] Bluetooth lines on the Col01 keyboard collection"
    Check ($sec[$models].Count -eq 6) "[$models] nothing else"
}
$btWdf = @($sec['OrchardKeyboardBt_Install.NT.Wdf'])
Check ($btWdf.Count -gt 0 -and @($btWdf | Where-Object { $_ -match 'UmdfDispatcher' }).Count -eq 0) 'Bluetooth section has no UmdfDispatcher'
Check ((($btWdf | Where-Object { $_ -notmatch 'UmdfDispatcher' }) -join '|') -eq (($usb14['OrchardKeyboard_Install.NT.Wdf'] | Where-Object { $_ -notmatch 'UmdfDispatcher' }) -join '|')) 'Bluetooth WDF settings otherwise the same as USB'
foreach ($suffix in '.NT', '.NT.HW', '.NT.Services', '.NT.Filters') {
    Check ((($sec["OrchardKeyboardBt_Install$suffix"]) -join '|') -eq (($usb14["OrchardKeyboard_Install$suffix"]) -join '|')) "Bluetooth [$suffix] the same as USB"
}
$driverVer = @($sec['Version'] | Where-Object { $_ -match '^DriverVer = ' })[0] -replace '^DriverVer = ', ''
Check ($driverVer -eq $manifest.driverVer -and $driverVer -match ',1\.7\.0\.0$') "INF DriverVer ($driverVer) matches package.json"
$rcText = Get-Content -Raw (Join-Path $root 'src\OrchardKeyboard.rc')
Check ($rcText -match 'FILEVERSION\s+1,7,0,0' -and $rcText -match '"FileVersion",\s+"1\.7\.0\.0"') 'DLL version resource is 1.7.0.0 like the INF'

# 13b. Driver 1.6.0.0: the lock key. The installer writes LockMapping (Delete by default), and every
#      emergency stop (installer, window close, uninstall) turns the added Delete off with FnMapping.
Check ($install -match "\[ValidateSet\('Delete', 'None'\)\]" -and $install -match '\[string\] \$LockMapping = ''Delete''') '-LockMapping Delete|None, default Delete'
Check ($install -match '-Name LockMapping -PropertyType String -Value \$LockMapping') 'installer writes LockMapping'
Check ($install -match "-Name LockMapping -PropertyType String -Value 'None'") 'installer emergency stop: LockMapping=None'
Check ($uninstall -match "-Name LockMapping -PropertyType String -Value 'None'") 'uninstall: LockMapping=None before the removal'
Check ($emergency -match '"LockMapping", 1 /\* REG_SZ \*/') 'window-close emergency stop: LockMapping=None'

# 14. Installer and uninstaller over Bluetooth. The staged INF keeps one transport only (same filters as
#     the installer), so a cable install never binds the Bluetooth keyboard.
Check ($install -match "\[ValidateSet\('Auto', 'Usb', 'Bluetooth'\)\]" -and $install -match '\[string\] \$Transport = ''Auto''') '-Transport Auto|Usb|Bluetooth'
Check ($install -match [regex]::Escape("if (`$Transport -ne 'Bluetooth' -and `$usbDevices.Count -gt 0) { `$Mode = 'Usb' }")) 'Auto and Usb take the cable'
Check ($install -match [regex]::Escape("elseif (`$Transport -ne 'Usb' -and `$btCollections.Count -gt 0) { `$Mode = 'Bluetooth' }")) 'Auto and Bluetooth start over Bluetooth when there is no cable'
Check ($install -match 'HID\\\{00001124-0000-1000-8000-00805F9B34FB\}_VID&0001004C_PID&\$_&COL01') 'installer knows the Bluetooth keyboard collection'
Check ($uninstall -match 'HID\\\{00001124-0000-1000-8000-00805F9B34FB\}_VID&0001004C_PID&\$_&COL01' -and $uninstall -match '\$KeyboardIds \+ \$BluetoothKeyboardIds') 'uninstall checks the Bluetooth keyboard collection'
Check ($uninstall -match "'MsHidUmdf'" -and $uninstall -match '/remove-device') 'uninstall resets a disconnected Bluetooth collection still on the Orchard stack'
Check ($install -match [regex]::Escape("if (`$confirmed -and `$Mode -eq 'Bluetooth')")) 'no WinUSB step for a Bluetooth install'
Check ($install -match "'keyboard\.inf' \} else \{ 'input\.inf' \}") 'conflict check: Windows'' own driver per transport'
$dropForUsb = '^\s*%Kbd\w+\.DeviceDesc%\s*=\s*OrchardKeyboardBt_Install\s*,'
$dropForBt = '^\s*%Kbd\w+\.DeviceDesc%\s*=\s*OrchardKeyboard_Install\s*,'
Check ($install.Contains("'$dropForUsb'") -and $install.Contains("'$dropForBt'")) 'installer uses the tested model-line filters'
$usbInf = @($infLines | Where-Object { $_ -notmatch $dropForUsb })
$btInf = @($infLines | Where-Object { $_ -notmatch $dropForBt })
Check (@($usbInf | Where-Object { $_ -match 'HID\\\{00001124' }).Count -eq 0 -and @($usbInf | Where-Object { $_ -match '= OrchardKeyboard_Install, USB\\' }).Count -eq 6) 'cable package: USB lines only'
Check (($infLines.Count - $usbInf.Count) -eq 6) 'cable package: only the six Bluetooth model lines dropped'
Check (@($btInf | Where-Object { $_ -match '= OrchardKeyboard_Install, USB\\' }).Count -eq 0 -and @($btInf | Where-Object { $_ -match '= OrchardKeyboardBt_Install, HID\\' }).Count -eq 6) 'Bluetooth package: Bluetooth lines only'
$usbSec = Get-InfSections $usbInf
foreach ($name in $usb14.Keys) { Check ((($usbSec[$name]) -join '|') -eq ($usb14[$name] -join '|')) "cable package [$name] unchanged" }

# 15. Confirmation over Bluetooth: the driver's own keyboard child (...&Col01&Col01) is the target, the
#     cable is "the other connection"; the cable install keeps its patterns.
$btTarget = '_vid&0001004c_pid&032[0-2]&col01&col\d\d|vid_004c&pid_032[0-2]'
$btOther = 'vid_05ac&pid_032[0-2]'
Check ($install.Contains("'$btTarget', '$btOther'")) 'installer uses the tested Bluetooth patterns'
Check ($install.Contains("`$probe.Run(`$ConfirmSeconds, 'vid_05ac&pid_032[0-2]', '_vid&0001004c_pid&032[0-2]')")) 'cable confirmation patterns unchanged'
$kbd = '{884b96c3-56ef-11d1-bc8c-00a0c91405dd}'
$nested = "\\?\HID#{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0320&Col01&Col01#9&2b3c4d5e&0&0000#$kbd"
$original = "\\?\HID#{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0320&Col01#8&1a9f02e7&0&0000#$kbd"
$cable = "\\?\HID#VID_05AC&PID_0320&MI_01&Col01#8&334e3295&0&0000#$kbd"
$opt = [Text.RegularExpressions.RegexOptions]::IgnoreCase
Check ([regex]::IsMatch($nested, $btTarget, $opt)) 'Bluetooth target: the keyboard child on the driver'
Check (-not [regex]::IsMatch($original, $btTarget, $opt)) 'Bluetooth target: not the collection Windows'' kbdhid reads without the driver'
Check (-not [regex]::IsMatch($cable, $btTarget, $opt) -and [regex]::IsMatch($cable, $btOther, $opt)) 'Bluetooth install: the cable is the other connection'
Check ([regex]::IsMatch($cable, 'vid_05ac&pid_032[0-2]', $opt) -and [regex]::IsMatch($original, '_vid&0001004c_pid&032[0-2]', $opt)) 'cable install: cable is the target, Bluetooth the other'
$p = New-Object $P
Check ($p.TargetText -eq 'the Apple keyboard is typing over the cable' -and $p.OtherAppleText -match 'over Bluetooth, not the cable') 'probe log texts default to the cable install'

# 16. Driver 1.5.1.0 diagnostics (6 December: the Bluetooth check saw no key and could not say why).
#     Before anything changes, Left Shift from the Apple keyboard over Bluetooth on Windows' own driver.
#     0.3.8: keys through an earlier Orchard Bluetooth driver (its ...&Col01&Col01 child) count as well.
$preTarget = '_vid&0001004c_pid&032[0-2]&col01(#|&col\d\d)|vid_004c&pid_032[0-2]'
Check ($install.Contains("`$target = '$preTarget'") -and $install.Contains("`$other = '$btOther'") -and $install.Contains('$pre.Run(60, $target, $other)')) 'pre-install check uses the tested patterns'
Check ([regex]::IsMatch($original, $preTarget, $opt)) 'pre-install check: the collection Windows'' kbdhid reads'
Check ([regex]::IsMatch($nested, $preTarget, $opt)) 'pre-install check: also keys through an earlier Orchard driver'
Check (-not [regex]::IsMatch($cable, $preTarget, $opt)) 'pre-install check: not the cable'
Check ($install.Contains("`$target = 'vid_05ac&pid_032[0-2]'") -and $install.Contains("`$other = '_vid&0001004c_pid&032[0-2]'")) 'pre-check before adding the cable: cable target, Bluetooth the other'
$preIdx = $install.IndexOf('Check the Apple keyboard types over Bluetooth now')
$removeIdx = $install.IndexOf("Start-Step 'Remove the earlier Orchard keyboard driver'")
Check ($preIdx -gt 0 -and $removeIdx -gt $preIdx) 'pre-install check runs before anything is removed or installed'
Check ($install -match 'No key came from the Apple keyboard \$where in 60 seconds' -and $install -match 'if \(\$why\.Code -eq 8\) \{ Exit-With 8 \(\$why\.Message') 'no key before the install: exit 8, nothing changed'
$p = New-Object $P
$p.KeyMake = 0x2A; $p.KeyVk = [OrchardKeyboardSetup.Keys]::LeftShift
$p.Accept($Target, [uint16]0x2A, $Down, 100); $p.Accept($Target, [uint16]0x2A, $Up, 200)
Check ($p.SawPress -and $p.SawRelease -and [OrchardKeyboardSetup.Keys]::LeftShift -eq 0xA0) 'pre-install probe sees Left Shift'
$p = New-Object $P
$p.KeyMake = 0x2A
$p.Accept($Bluetooth, [uint16]0x2A, $Down, 100); $p.Accept($Other, [uint16]0x2A, $Down, 150)
Check (-not $p.SawPress -and $p.AppleBluetoothEvents -eq 1 -and $p.OtherEvents -eq 1) 'pre-install probe: cable and other keyboards do not count'
# Leftover values of an earlier run are cleared before the driver goes on, and the reader counts are logged.
$clearIdx = $install.IndexOf('foreach ($d in @($devices)) { if ($d -and $d.InstanceId) { Clear-DriverValues $d.InstanceId } }')
$pnpIdx = $install.IndexOf('$first = Install-OrchardPackage $stagedInf $Mode')
$clear2Idx = $install.IndexOf('foreach ($d in $secondDevices) { if ($d -and $d.InstanceId) { Clear-DriverValues $d.InstanceId } }')
$pnp2Idx = $install.IndexOf('$secondResult = Install-OrchardPackage $bothInf $Second -SecondConnection')
Check ($clearIdx -gt 0 -and $pnpIdx -gt $clearIdx -and $clear2Idx -gt 0 -and $pnp2Idx -gt $clear2Idx) 'earlier driver values cleared before pnputil (both connections)'
Check ($install.IndexOf("Start-Step 'Add the driver package (pnputil /add-driver /install)'") -gt $install.IndexOf('function Install-OrchardPackage')) 'pnputil runs inside Install-OrchardPackage'
Check ($install -match "\`$_ -like 'Orchard\*'") 'only Orchard* values are cleared'
Check (([regex]::Matches($install, 'Write-BluetoothReader \$iface\.InstanceId')).Count -eq 2) 'reader counts logged before and after the Bluetooth check'
Check ($install -match "'OrchardTransport', 'OrchardBtReader', 'OrchardGuardStats', 'OrchardTrace'") '-Diagnostics prints OrchardBtReader'
foreach ($v in 'noread', 'silent', 'failing', 'notreadabove', 'ok') { Check ($install -match "'$v' \{ Write-Log") "verdict '$v' explained" }
# Calling the person back: beep and notification at both prompts, reminder beeps, a longer wait that
# keeps the safety task out of the check.
Check (([regex]::Matches($install, '(?m)^\s*Invoke-Attention ''Orchard: ')).Count -eq 3) 'beep and notification at the Shift prompt, the globe prompt and the switch to the other connection'
Check (([regex]::Matches($install, 'BeepEverySeconds = 20')).Count -eq 2) 'reminder beep every 20 s while waiting'
Check ($null -ne [OrchardKeyboardSetup.Attention].GetMethod('Beep') -and (New-Object $P).BeepEverySeconds -eq 0) 'Attention.Beep exists; probes are silent unless asked'
Check ($install -match 'ToastNotificationManager' -and $install -match 'ShowBalloonTip') 'notification: toast, tray balloon as fallback'
Check ($install -match [regex]::Escape('AddMinutes(10).AddSeconds([Math]::Max(0, $ConfirmSeconds - 90))') -and $install -match '\[ValidateRange\(30, 600\)\]') '-ConfirmSeconds up to 600; the safety task moves out by the extra time'
$m = 0
$summary = [OrchardKeyboardSetup.ConfirmProbe]::KeyboardSummary('_vid&0001004c_pid&032[0-2]&col01&col\d\d', [ref] $m)
Check ($summary -match 'keyboard\(s\) in Raw Input|no Raw Input devices' -and $m -ge 0) "Raw Input keyboard list works without admin ($summary)"

# 17. Orchard 0.3.8: one install for both connections (-Transport Auto). The first connection uses a package
#     with its own model lines only; after it is confirmed, the second gets the full INF (both connections),
#     signed with the same certificate before the private key is deleted. A failure there removes only the
#     second package (uninstall -IfNotConfirmed with pendingTransport), so the keyboard always types.
Check ($install -match 'function Wait-SecondConnection' -and $install -match 'UNPLUG THE USB-C CABLE' -and $install -match 'PLUG THE APPLE KEYBOARD INTO THIS PC') 'Auto asks to switch the keyboard to the other connection'
Check ($install.Contains('Copy-Item -LiteralPath $inf -Destination $bothDir')) 'second package: the INF exactly as shipped'
Check ($install.Contains('$signList += @{ Inf = $bothInf; Dir = $bothDir }') -and $install.Contains('foreach ($pkg in $signList)')) 'both catalogs signed with the one certificate'
$signIdx = $install.IndexOf('foreach ($pkg in $signList)')
$keyGoneIdx = $install.IndexOf("Write-Log 'Private key deleted")
Check ($signIdx -gt 0 -and $keyGoneIdx -gt $signIdx) 'private key deleted only after both catalogs are signed'
$confirm1Idx = $install.IndexOf('$keyName = Confirm-GlobeKey $Mode $iface')
$phaseBIdx = $install.IndexOf('if ($confirmed -and $Second) {')
Check ($confirm1Idx -gt 0 -and $phaseBIdx -gt $confirm1Idx -and $pnp2Idx -gt $phaseBIdx) 'second connection only after the first is confirmed'
$pendingIdx = $install.IndexOf("`$state['pendingTransport'] = `$Second")
$taskIdx = $install.IndexOf('Register-SafetyTask', $pendingIdx)
Check ($pendingIdx -gt $phaseBIdx -and $taskIdx -gt $pendingIdx -and $pnp2Idx -gt $taskIdx) 'pendingTransport written and safety task armed before the second package'
Check ($install.Contains('$undo = Invoke-Revert $secondWhy -SecondOnly') -and $install.Contains("if (`$SecondOnly) { `$arguments += ' -IfNotConfirmed' }")) 'second connection not confirmed: undo only it'
Check ($install -match '\$exitCode = 12' -and $install -match "run the install again to add it") 'exit 12: confirmed on the first connection only'
Check ($install.Contains("`$state['transports'] = @(`$Mode, `$Second)") -and $install.Contains("`$state['transports'] = @(`$Mode)")) 'state.json lists the confirmed connections'
Check ($uninstall -match 'pendingTransport' -and $uninstall -match '\$removed = @\(\$all \| Where-Object \{ \$_ -ne \$keep \}\)') 'uninstall -IfNotConfirmed after a confirmed first connection removes only the second package'
Check ($uninstall -match 'DriverDatabase\\DriverInfFiles\\\$keep' -and $uninstall -match 'Set-ItemProperty -Path \$ServiceKey -Name ImagePath') 'shared UMDF service file pointed back at the kept package'
Check ($uninstall -match 'Leave pendingTransport and the task') 'a partial undo that did not finish runs again'
Check ($uninstall.Contains('Remove-StaleNodes ($BluetoothKeyboardIds + $KeyboardIds)')) 'full uninstall resets stale nodes for both connections'
Check ($install.Contains('$SwitchSeconds = [Math]::Max(120, $ConfirmSeconds)')) 'at least two minutes to switch the keyboard over'
Check ($install -match '\[ConsoleKey\]::Escape' -and $install -match "return 'skipped'" -and $install -match "\(Esc\), so only \`$firstName was set up") 'Esc in the window skips the second connection (exit 12, first one kept)'
Check ($install.Contains("if (`$Second -eq 'Bluetooth' -and -not (Test-BluetoothPaired))")) 'not paired over Bluetooth: no wait for a switch that cannot happen'
Check ($install -match "Enum\\BTHENUM" -and $install -match '\$_\.SubKeyCount -gt 0') 'pairing read from the registry (the cable keeps Bluetooth disconnected)'

# 17b. A connection whose device node is not there at install time: a node an earlier install left on the Orchard
#      stack is reset before anything is installed (only nodes that are not connected, and only when no Orchard
#      package is left), and the second connection's device must be up before its package goes on.
$resetIdx = $install.IndexOf('if (@(Get-OrchardPackages).Count -eq 0) { Reset-AbsentKeyboardNodes }')
$removeEarlierIdx = $install.IndexOf("Start-Step 'Remove the earlier Orchard keyboard driver'")
$firstPkgIdx = $install.IndexOf('$first = Install-OrchardPackage $stagedInf $Mode')
Check ($resetIdx -gt $removeEarlierIdx -and $firstPkgIdx -gt $resetIdx) 'absent nodes reset after the earlier package is removed and before the install'
Check ($install.IndexOf('function Reset-AbsentKeyboardNodes') -lt $resetIdx -and $install.IndexOf('function Test-BluetoothPaired') -lt $install.IndexOf('if ($confirmed -and $Second) {')) 'helpers defined before they run'
Check ($install -match "if \(\[OrchardKeyboardSetup\.Pnp\]::Get\(\`$instanceId\)\) \{ continue \}") 'a connected device is never reset by the installer'
Check ($install -match '\$UsbKeyboardIds \+ \$BluetoothKeyboardIds') 'absent nodes of both connections are checked'
$waitIdx = $install.IndexOf('$switched = Wait-SecondConnection $Second')
Check ($waitIdx -gt $phaseBIdx -and $pnp2Idx -gt $waitIdx) 'second package only once the keyboard is up over the second connection'

# 17c. The driver settings are written again after every package (adding a package can empty the Parameters key;
#      the 7 December install ran with no values). Run Write-DriverSettings itself against a test key.
Check (([regex]::Matches($install, 'Write-DriverSettings "after adding \$published"')).Count -eq 1 -and $install.IndexOf('Write-DriverSettings "after adding $published"') -gt $install.IndexOf('function Install-OrchardPackage')) 'settings written again inside Install-OrchardPackage (both packages)'
Check ($install.Contains("Write-DriverSettings 'before the install'") -and $install.Contains('Write-DriverSettings "before adding $secondName"')) 'settings written before each package too'
$ast = [System.Management.Automation.Language.Parser]::ParseInput($install, [ref] $null, [ref] $null)
$fn = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Write-DriverSettings' }, $true)
$testKey = 'HKCU:\Software\OrchardSetupTest-' + [Guid]::NewGuid().ToString('N')
$script:logged = New-Object 'System.Collections.Generic.List[string]'
try {
    & {
        function Write-Log([string] $Message, [string] $Level = 'info') { $script:logged.Add($Message) }
        $ParametersKey = Join-Path $testKey 'Parameters'
        $FnMapping = 'F24'; $LockMapping = 'None'; $ModifierLayout = 'SwapCommandOption'; $Diagnostics = $true
        . ([scriptblock]::Create($fn.Extent.Text))
        Write-DriverSettings 'test'
        $v = Get-ItemProperty $ParametersKey
        Check ($v.FnMapping -eq 'F24' -and $v.LockMapping -eq 'None' -and $v.ModifierLayout -eq 'SwapCommandOption' -and $v.DiagTrace -eq 1) 'Write-DriverSettings writes all four values'
        Remove-ItemProperty $ParametersKey -Name FnMapping, ModifierLayout   # what adding a package can do
        $Diagnostics = $false
        Write-DriverSettings 'again'
        $v = Get-ItemProperty $ParametersKey
        Check ($v.FnMapping -eq 'F24' -and $v.ModifierLayout -eq 'SwapCommandOption' -and -not $v.PSObject.Properties['DiagTrace']) 'written again after they were lost; DiagTrace only with -Diagnostics'
        Check (($script:logged | Select-Object -Last 1) -eq 'Driver settings again: FnMapping=F24, LockMapping=None, ModifierLayout=SwapCommandOption') 'the values read back are logged'
    }
}
finally { Remove-Item $testKey -Recurse -Force -ErrorAction SilentlyContinue }
Check ($uninstall -match "New-ItemProperty -Path \`$parametersKey -Name ModifierLayout -PropertyType String -Value \`$layout" -and $uninstall -match "\`$state\.PSObject\.Properties\['modifierLayout'\]") 'undoing the second connection restores ModifierLayout of the confirmed install'

# 18. Driver 1.7.0.0: the modifier layout. The installer writes ModifierLayout (Native by default); a swap
#     adds no key, so the emergency stops leave it alone.
Check ($install -match "\[ValidateSet\('Native', 'SwapCommandOption', 'SwapCommandControl'\)\]" -and $install -match '\[string\] \$ModifierLayout = ''Native''') '-ModifierLayout Native|SwapCommandOption|SwapCommandControl, default Native'
Check ($install -match '-Name ModifierLayout -PropertyType String -Value \$ModifierLayout') 'installer writes ModifierLayout'
Check ($install -match 'modifierLayout = \$ModifierLayout')'state.json records the modifier layout (restored if the second connection is undone)'
Check ($install -notmatch "-Name ModifierLayout -PropertyType String -Value 'Native'") 'emergency stops do not touch ModifierLayout'
$driverH = Get-Content -Raw (Join-Path $root 'src\Driver.h')
Check ($driverH -match 'ORCHARD_MODIFIER_VALUE L"ModifierLayout"') 'the driver reads the same value name'
# FnMapping None: the left Control key confirms, or the left Command key when Command and Control are swapped.
Check ($install -match "if \(\`$ModifierLayout -eq 'SwapCommandControl'\) \{ 'left COMMAND' \} else \{ 'left CONTROL' \}") 'globe None: the confirmation names the key that gives Left Ctrl under the swap'
$settingsC = Get-Content -Raw (Join-Path $root 'src\Settings.c')
Check ($settingsC -match 'CreateThreadpoolTimer\(OnSettingsRetry' -and $settingsC -match 'ScheduleRetry\(Context\)' -and $driverH -match 'ORCHARD_SETTINGS_RETRY_MS 2000') 'driver looks for a missing Parameters key again every 2 s'

# 19. Undoing the second connection keeps the first one's driver loadable: the shared UMDF service key is saved
#     and put back if it went with the removed package, and ImagePath is pointed at the kept package's folder in the
#     style it had.
$uast = [System.Management.Automation.Language.Parser]::ParseInput($uninstall, [ref] $null, [ref] $null)
foreach ($n in 'Resolve-ServiceImage', 'Get-RepointedImage') {
    $f = $uast.Find({ param($x) $x -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $x.Name -eq $n }, $true)
    Check ($null -ne $f) "uninstall defines $n"
    if ($f) { . ([scriptblock]::Create($f.Extent.Text)) }
}
$img = '\SystemRoot\System32\DriverStore\FileRepository\orchardkeyboard.inf_amd64_aaaa\OrchardKeyboard.dll'
Check ((Resolve-ServiceImage $img) -eq (Join-Path $env:SystemRoot 'System32\DriverStore\FileRepository\orchardkeyboard.inf_amd64_aaaa\OrchardKeyboard.dll')) 'ImagePath \SystemRoot\ resolved'
Check ((Resolve-ServiceImage '%SystemRoot%\x.dll') -eq (Join-Path $env:SystemRoot 'x.dll') -and (Resolve-ServiceImage '\??\C:\x.dll') -eq 'C:\x.dll' -and $null -eq (Resolve-ServiceImage '')) 'ImagePath %SystemRoot%, \??\ and empty'
Check ((Get-RepointedImage $img 'orchardkeyboard.inf_amd64_bbbb') -eq '\SystemRoot\System32\DriverStore\FileRepository\orchardkeyboard.inf_amd64_bbbb\OrchardKeyboard.dll') 'ImagePath re-pointed at the kept package, same style'
Check ((Get-RepointedImage $null 'f') -eq '\SystemRoot\System32\DriverStore\FileRepository\f\OrchardKeyboard.dll') 'missing ImagePath gets the Driver Store form'
$saveIdx = $uninstall.IndexOf('$serviceBackup = @(foreach')
$delIdx = $uninstall.IndexOf('/delete-driver $p /uninstall /force" 900')
$restoreIdx = $uninstall.IndexOf('The driver service key went with the removed package')
Check ($saveIdx -gt 0 -and $delIdx -gt $saveIdx -and $restoreIdx -gt $delIdx) 'service key saved before the second package is removed and put back after'

# 20. InfVerif (when the WDK is there): the INF as shipped (the both-connections package) and the two
#     one-connection INFs the installer makes for the first package, with the installer's own line filters.
$infVerif = 'D:\Tools\WDK\10.0.26100.6584\c\tools\10.0.26100.0\x64\infverif.exe'
if (Test-Path $infVerif) {
    $usbOnly = '^\s*%Kbd\w+\.DeviceDesc%\s*=\s*OrchardKeyboardBt_Install\s*,'
    $btOnly = '^\s*%Kbd\w+\.DeviceDesc%\s*=\s*OrchardKeyboard_Install\s*,'
    Check ($install.Contains("'$btOnly' } else { '$usbOnly' }")) 'InfVerif uses the installer''s model-line filters'
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ('orchard-inf-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    try {
        $variants = [ordered]@{ 'both connections (as shipped)' = $null; 'cable only' = $usbOnly; 'Bluetooth only' = $btOnly }
        foreach ($name in $variants.Keys) {
            $dir = Join-Path $tmp ([Guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $dir | Out-Null
            $path = Join-Path $dir 'OrchardKeyboard.inf'
            $lines = [IO.File]::ReadAllLines($infPath)
            if ($variants[$name]) { $lines = @($lines | Where-Object { $_ -notmatch $variants[$name] }) }
            [IO.File]::WriteAllLines($path, [string[]]$lines, (New-Object System.Text.ASCIIEncoding))
            $models = @($lines | Where-Object { $_ -match '^\s*%Kbd\w+\.DeviceDesc%\s*=' }).Count
            foreach ($mode in '/w', '/h') {
                $out = & $infVerif $mode /v $path 2>&1 | Out-String
                Check ($LASTEXITCODE -eq 0 -and $out -match 'INF is VALID') "InfVerif $mode, $name, $models model line(s)"
            }
        }
    }
    finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
}
else { Write-Host '  (InfVerif not found: skipped)' }

Write-Host ("{0} checks, {1} failed" -f $script:checks, $script:failures)
if ($script:failures -gt 0) { exit 1 }
