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
Check ($install -match '\$exitCode = 11') 'exit code 11 for a stuck key'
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

Write-Host ("{0} checks, {1} failed" -f $script:checks, $script:failures)
if ($script:failures -gt 0) { exit 1 }
