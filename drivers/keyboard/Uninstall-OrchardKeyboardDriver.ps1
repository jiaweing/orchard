<#
.SYNOPSIS
    Removes the Orchard keyboard driver: the driver from the keyboard, the driver package from the
    Driver Store, the per-PC certificate, its registry settings and the safety-net task. The Magic
    Keyboard goes back to Windows' own driver (input.inf / hidusb).

.DESCRIPTION
    Run elevated. Install-OrchardKeyboardDriver.ps1 also runs it to revert, and so does the SYSTEM
    scheduled task "Orchard keyboard driver safety revert" (with -IfNotConfirmed) when an install was
    never confirmed. Safe to run more than once; it only touches what Orchard created (packages whose
    catalog is OrchardKeyboard.cat, certificates whose subject is "CN=Orchard Keyboard Driver ...").

    Works in Windows PowerShell 5.1 and PowerShell 7.

.PARAMETER IfNotConfirmed
    Do nothing (except remove the safety task) if state.json says the install was confirmed.

.PARAMETER KeepLogs
    Keep the logs folder under the state folder.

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
    [string] $StateDir = (Join-Path $env:ProgramData 'Orchard\keyboard-driver')
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$HardwareIds = @('USB\VID_05AC&PID_0320&MI_01')
$CertSubjectPrefix = 'CN=Orchard Keyboard Driver'
$TaskName = 'Orchard keyboard driver safety revert'
$ServiceKey = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardKeyboard'
$statePath = Join-Path $StateDir 'state.json'
$problems = 0

$logDir = Join-Path $StateDir 'logs'
$script:LogFile = $null
if (Test-Path $StateDir) {
    if (-not (Test-Path $logDir)) { New-Item -ItemType Directory -Path $logDir -Force | Out-Null }
    $script:LogFile = Join-Path $logDir ('uninstall-{0:yyyyMMdd-HHmmss}.log' -f (Get-Date))
}
function Write-Log([string] $Message, [switch] $Warn) {
    $line = '{0:HH:mm:ss} {1}' -f (Get-Date), $Message
    if ($script:LogFile) { try { Add-Content -Path $script:LogFile -Value $line -Encoding UTF8 } catch { } }
    if ($Warn) { Write-Warning $Message } else { Write-Host "[Orchard keyboard] $Message" }
}

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Warning 'Run this script as administrator.'
    exit 6
}

$state = $null
if (Test-Path $statePath) { try { $state = Get-Content -Raw $statePath | ConvertFrom-Json } catch { } }

if ($IfNotConfirmed -and $state -and $state.PSObject.Properties['confirmed'] -and $state.confirmed) {
    Write-Log 'Install was confirmed; the safety net is not needed. Removing the task only.'
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
    exit 0
}

function Get-PnpUtil {
    $sysnative = Join-Path $env:SystemRoot 'Sysnative\pnputil.exe'
    if (-not [Environment]::Is64BitProcess -and (Test-Path $sysnative)) { return $sysnative }
    Join-Path $env:SystemRoot 'System32\pnputil.exe'
}
function Get-DevProp([string] $InstanceId, [string] $Key) {
    try { (Get-PnpDeviceProperty -InstanceId $InstanceId -KeyName $Key -ErrorAction Stop).Data } catch { $null }
}
function Get-AppleKeyboardInterfaces {
    @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object {
            $iid = $_.InstanceId
            @($HardwareIds | Where-Object { $iid.StartsWith($_ + '\', [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
        })
}
function Get-OrchardPackages {
    @(Get-ChildItem (Join-Path $env:SystemRoot 'INF') -Filter 'oem*.inf' -ErrorAction SilentlyContinue | Where-Object {
            Select-String -LiteralPath $_.FullName -Pattern '^\s*CatalogFile\s*=\s*OrchardKeyboard\.cat\s*$' -Quiet
        } | ForEach-Object Name)
}

$pnputil = Get-PnpUtil

# 1. Driver packages (this also takes the driver off the keyboard).
$packages = Get-OrchardPackages
foreach ($p in $packages) {
    Write-Log "pnputil /delete-driver $p /uninstall /force"
    $out = & $pnputil /delete-driver $p /uninstall /force 2>&1
    $code = $LASTEXITCODE
    $out | ForEach-Object { Write-Log "  $_" }
    if ($code -ne 0 -and $code -ne 3010) { Write-Log "pnputil exit code $code for $p" -Warn; $problems++ }
}
if ($packages.Count -eq 0) { Write-Log 'No Orchard keyboard driver package in the Driver Store.' }

# 2. Make sure the keyboard is back on Windows' own driver.
& $pnputil /scan-devices 2>&1 | Out-Null
$deadline = (Get-Date).AddSeconds(30)
$retried = $false
do {
    Start-Sleep -Milliseconds 750
    $pending = @(Get-AppleKeyboardInterfaces | Where-Object {
            $inf = Get-DevProp $_.InstanceId 'DEVPKEY_Device_DriverInfPath'
            $_.Status -ne 'OK' -or ($inf -and $packages -contains $inf)
        })
    if ($pending.Count -gt 0 -and -not $retried -and (Get-Date) -gt $deadline.AddSeconds(-15)) {
        # Still not settled after 15 s: remove the device node and let Windows enumerate it afresh.
        foreach ($d in $pending) {
            Write-Log "Re-enumerating $($d.InstanceId)"
            & $pnputil /remove-device "$($d.InstanceId)" 2>&1 | ForEach-Object { Write-Log "  $_" }
        }
        & $pnputil /scan-devices 2>&1 | Out-Null
        $retried = $true
    }
} while ($pending.Count -gt 0 -and (Get-Date) -lt $deadline)
foreach ($d in Get-AppleKeyboardInterfaces) {
    Write-Log ("Keyboard interface {0}: status {1}, driver {2}, service {3}" -f $d.InstanceId, $d.Status,
        (Get-DevProp $d.InstanceId 'DEVPKEY_Device_DriverInfPath'), (Get-DevProp $d.InstanceId 'DEVPKEY_Device_Service'))
}
if ($pending.Count -gt 0) {
    Write-Log 'The keyboard is not back on Windows'' driver yet. Unplug it and plug it in again.' -Warn
    $problems++
}

# 3. Certificates Orchard created (public parts in Root and TrustedPublisher; My only if a run was cut short).
$thumbs = New-Object System.Collections.Generic.List[string]
if ($state -and $state.PSObject.Properties['certThumbprint'] -and $state.certThumbprint) { $thumbs.Add([string]$state.certThumbprint) }
foreach ($storeName in 'Root', 'TrustedPublisher', 'My') {
    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store($storeName, 'LocalMachine')
    $store.Open('ReadWrite')
    try {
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

# 4. Settings and the UMDF service entry.
if ((Get-OrchardPackages).Count -eq 0 -and (Test-Path $ServiceKey)) {
    try { Remove-Item -Path $ServiceKey -Recurse -Force; Write-Log 'Removed the OrchardKeyboard UMDF service settings.' }
    catch { Write-Log "Could not remove ${ServiceKey}: $($_.Exception.Message)" -Warn; $problems++ }
}

# 5. Safety task and state.
Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
if (Test-Path $StateDir) {
    Get-ChildItem $StateDir -Force | Where-Object { -not ($KeepLogs -and $_.Name -eq 'logs') } |
        ForEach-Object { try { Remove-Item $_.FullName -Recurse -Force -ErrorAction Stop } catch { } }
}

if ($problems -gt 0) { Write-Log "Finished with $problems problem(s)." -Warn; exit 1 }
Write-Log 'Orchard keyboard driver removed. The Magic Keyboard uses Windows'' own driver.'
exit 0
