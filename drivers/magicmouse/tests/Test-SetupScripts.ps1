<#
.SYNOPSIS
    Tests for the Magic Mouse install and uninstall scripts that need no administrator rights and no mouse:
    both scripts parse, the C# helpers compile, the interface picker, the INF narrowing (and that the
    narrowed INF still passes InfVerif when the WDK is available), the catalog builder, the scroll
    confirmation logic, and the not-admin exit code.

.EXAMPLE
    pwsh drivers/magicmouse/tests/Test-SetupScripts.ps1
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File drivers/magicmouse/tests/Test-SetupScripts.ps1
#>
[CmdletBinding()]
param([string] $InfVerif = 'D:\Tools\WDK\10.0.26100.6584\c\tools\10.0.26100.0\x64\infverif.exe')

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
foreach ($name in 'Install-OrchardMagicMouseDriver.ps1', 'Uninstall-OrchardMagicMouseDriver.ps1') {
    $tokens = $null; $errors = $null
    [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $root $name), [ref] $tokens, [ref] $errors) | Out-Null
    Check ($errors.Count -eq 0) "$name parses ($($errors | ForEach-Object { $_.Message }))"
}

# 2. Helpers compile with this PowerShell's C# compiler.
Add-Type -Path (Join-Path $root 'OrchardMagicMouseSetup.cs')
Check $true 'helpers compile'

# 3. Interface picker.
$P = [OrchardMagicMouseSetup.InterfacePicker]
$ids = [string[]]@('USB\VID_05AC&PID_0269\C02ABC', 'USB\VID_05AC&PID_0269&MI_00\7&1&0', 'USB\VID_05AC&PID_0269&MI_01\7&1&1')
$compat = [string[]]@("USB\DevClass_00`nUSB\COMPOSITE", "USB\Class_03&SubClass_00&Prot_00`nUSB\Class_03", "USB\Class_03&SubClass_01&Prot_02`nUSB\Class_03")
Check ($P::Pick($ids, $compat, 'Auto') -eq 'USB\VID_05AC&PID_0269&MI_01') 'boot-mouse interface wins'
$compat2 = [string[]]@('', 'USB\Class_03', 'USB\Class_FF')
Check ($P::Pick($ids, $compat2, 'Auto') -eq 'USB\VID_05AC&PID_0269&MI_00') 'MI_00 when no boot mouse'
Check ($P::Pick($ids, $compat2, 'MI_01') -eq 'USB\VID_05AC&PID_0269&MI_01') 'explicit interface'
Check ($null -eq $P::Pick($ids, $compat2, 'MI_02')) 'missing explicit interface'
Check ($P::Pick([string[]]@('USB\VID_05AC&PID_0323\XYZ'), [string[]]@('USB\Class_03&SubClass_01&Prot_02'), 'Auto') -eq 'USB\VID_05AC&PID_0323') 'single-interface device'
Check ($null -eq $P::Pick([string[]]@('USB\VID_05AC&PID_0265&MI_01\1', 'HID\VID_05AC&PID_0269\1'), [string[]]@('', ''), 'Auto')) 'other devices ignored'
Check ($P::Pick([string[]]@('usb\vid_05ac&pid_0323&mi_00\x'), [string[]]@(''), 'Auto') -eq 'USB\VID_05AC&PID_0323&MI_00') 'case-insensitive'

# 4. INF narrowing.
$infText = Get-Content -Raw (Join-Path $root 'OrchardMagicMouse.inf')
$T = [OrchardMagicMouseSetup.InfTailor]
$n = $T::Narrow($infText, 'USB\VID_05AC&PID_0323&MI_01')
$models = @($n -split "`r`n" | Where-Object { $_ -match 'OrchardMagicMouse_Install,' })
Check ($models.Count -eq 1) 'one model line left'
Check ($models[0] -eq '%Mouse0323.DeviceDesc% = OrchardMagicMouse_Install, USB\VID_05AC&PID_0323&MI_01') "model line ($($models[0]))"
Check ($n -match '\[OrchardMagicMouse_Install\.NT\.Wdf\]') 'rest of the INF kept'
$n2 = $T::Narrow($infText, 'USB\VID_05AC&PID_0269')
Check (@($n2 -split "`r`n" | Where-Object { $_ -match 'OrchardMagicMouse_Install,' })[0] -match 'Mouse0269.*PID_0269$') 'MM2 description'
$threw = $false; try { $T::Narrow($infText, "USB\X`n[Evil]") | Out-Null } catch { $threw = $true }
Check $threw 'rejects a hardware ID with a newline'
$threw = $false; try { $T::Narrow('[Version]', 'USB\VID_05AC&PID_0269') | Out-Null } catch { $threw = $true }
Check $threw 'rejects an INF without the model section'

$tmp = Join-Path ([IO.Path]::GetTempPath()) ('mm-setup-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $tmp | Out-Null
try {
    $narrowedInf = Join-Path $tmp 'OrchardMagicMouse.inf'
    [IO.File]::WriteAllText($narrowedInf, $n, (New-Object Text.UTF8Encoding($false)))
    if (Test-Path $InfVerif) {
        $out = & $InfVerif /w /v $narrowedInf 2>&1 | Out-String
        Check ($LASTEXITCODE -eq 0 -and $out -match 'INF is VALID') "narrowed INF passes InfVerif ($out)"
    } else { Write-Host '  (InfVerif not found; skipped)' }

    # 5. Catalog builder: holds both hashes, rejects a changed file.
    $dll = Join-Path $root 'prebuilt\x64\OrchardMagicMouse.dll'
    if (-not (Test-Path $dll)) { $dll = Join-Path $root 'out\x64\OrchardMagicMouse.dll' }
    if (Test-Path $dll) {
        Copy-Item $dll $tmp
        $stagedDll = Join-Path $tmp 'OrchardMagicMouse.dll'
        $cat = Join-Path $tmp 'OrchardMagicMouse.cat'
        $err = [OrchardMagicMouseSetup.CatalogBuilder]::Create($cat, [string[]]@($narrowedInf, $stagedDll), '2:10.0')
        Check ($err -eq '') "catalog built ($err)"
        Check ([OrchardMagicMouseSetup.CatalogBuilder]::Contains($cat, $narrowedInf)) 'catalog holds the INF hash'
        Check ([OrchardMagicMouseSetup.CatalogBuilder]::Contains($cat, $stagedDll)) 'catalog holds the DLL hash'
        Add-Content -LiteralPath $narrowedInf -Value '; changed'
        Check (-not [OrchardMagicMouseSetup.CatalogBuilder]::Contains($cat, $narrowedInf)) 'catalog rejects a changed INF'
    } else { Write-Host '  (no DLL built; catalog test skipped)' }
}
finally {
    # A virus scanner may hold the fresh DLL copy for a moment; a leftover temp folder is not a failure.
    for ($i = 0; $i -lt 6 -and (Test-Path $tmp); $i++) { try { Remove-Item $tmp -Recurse -Force -ErrorAction Stop } catch { Start-Sleep -Milliseconds 500 } }
}

# 6. Scroll confirmation logic.
$p = New-Object OrchardMagicMouseSetup.ScrollProbe
Check (-not $p.Accept($false, 0x0400, 1200)) 'other devices never count'
Check (-not $p.SawAnyInput) 'nothing seen from other devices'
Check (-not $p.Accept($true, 0x0000, 0)) 'motion alone does not confirm'
Check ($p.SawAnyInput -and -not $p.SawScroll) 'motion seen'
Check (-not $p.Accept($true, 0x0400, -120)) 'one detent is not enough'
Check (-not $p.Accept($true, 0x0800, 15)) 'small horizontal steps count but do not confirm'
Check ($p.Total -eq 135) "running total ($($p.Total))"
for ($i = 0; $i -lt 14; $i++) { [void]$p.Accept($true, 0x0400, -15) }   # high-resolution steps
Check ($p.Total -eq 345 -and -not $p.Confirmed) "345 is below the threshold ($($p.Total))"
Check ($p.Accept($true, 0x0400, -15)) 'three detents in total confirm'
Check ($p.Accept($true, 0x0001, 0)) 'stays confirmed'

# 7. Without administrator rights both scripts stop with exit code 6 and change nothing.
$isAdmin = (New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $exe = (Get-Process -Id $PID).Path
    $state = Join-Path ([IO.Path]::GetTempPath()) ('mm-state-' + [Guid]::NewGuid().ToString('N'))
    & $exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Install-OrchardMagicMouseDriver.ps1') -StateDir $state *> $null
    Check ($LASTEXITCODE -eq 6) "install without admin exits 6 (got $LASTEXITCODE)"
    & $exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Uninstall-OrchardMagicMouseDriver.ps1') -StateDir $state *> $null
    Check ($LASTEXITCODE -eq 6) "uninstall without admin exits 6 (got $LASTEXITCODE)"
    Check (-not (Test-Path $state)) 'no state folder created'
} else { Write-Host '  (running elevated; not-admin test skipped)' }

Write-Host ''
Write-Host "$script:checks checks, $script:failures failure(s)"
exit $(if ($script:failures -eq 0) { 0 } else { 1 })
