<#
.SYNOPSIS
    Installs the Orchard Magic Mouse driver (touch scrolling, middle click, Back/Forward swipes) for the
    Apple Magic Mouse 2 (0x0269) or USB-C Magic Mouse (0x0323) connected by USB cable. Reverts by itself
    unless you scroll on the mouse within 90 seconds.

.DESCRIPTION
    Run elevated, with the mouse connected by a USB data cable. The script:

      1. checks Windows 11 x64, the mouse, and conflicting mouse drivers;
      2. checks the prebuilt OrchardMagicMouse.dll against prebuilt\package.json (SHA-256);
      3. picks the mouse's USB interface (the boot-mouse interface, else MI_00) and narrows the INF to it;
      4. signs the driver package on this PC: creates a self-signed code-signing certificate, adds it to
         LocalMachine\Root and TrustedPublisher, signs the DLL and a catalog built with Windows' MakeCat
         engine, then DELETES the private key (and checks the key file is gone), so nothing else can ever
         be signed with it. No WDK, no test signing, no Secure Boot or BCD change;
      5. arms a safety net: a SYSTEM scheduled task that removes everything again in 10 minutes and at
         the next start-up, unless you confirm;
      6. installs with pnputil /add-driver /install (and binds the chosen interface if Windows keeps its
         own driver), then checks the interface and its mouse device run;
      7. waits up to 90 seconds for you to scroll with one finger on the mouse's top surface. It watches
         only wheel input from that mouse (Raw Input) and records nothing but a running total.
         Seen: the safety net is removed and the driver stays. Not seen: everything is removed again.

    Bluetooth is not supported: a user-mode driver cannot reach the Magic Mouse's touch data over
    Bluetooth (docs/magic-mouse-driver.md). Uninstall any time with Uninstall-OrchardMagicMouseDriver.ps1.

    Works in Windows PowerShell 5.1 and PowerShell 7 (64-bit).

.PARAMETER Interface
    Auto (default), or a USB interface such as MI_00 or MI_01 to bind instead.

.PARAMETER NaturalScrolling
    Content follows the finger (as on a Mac). Default: wheel direction.

.PARAMETER ScrollSpeed
    25-400 percent (default 100).

.PARAMETER MiddleClick
    Tap (default: one-finger tap at the centre), Click (a click with one finger at the centre) or Off.

.PARAMETER NoInertia
    Scrolling stops when the finger lifts.

.PARAMETER NoSwipe
    No two-finger Back/Forward swipe.

.PARAMETER ConfirmSeconds
    Time allowed for the confirmation scroll (default 90).

.PARAMETER Force
    Install even if another driver or filter is bound to the mouse interface. Not recommended.

.EXAMPLE
    Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File "D:\Code\orchard\drivers\magicmouse\Install-OrchardMagicMouseDriver.ps1"'

.NOTES
    Exit codes: 0 installed and confirmed; 1 failure (reverted if anything was installed); 2 package
    hash mismatch; 3 signing failed; 4 conflicting driver found; 5 unsupported Windows or CPU;
    6 administrator rights needed; 8 mouse not connected over USB (or only over Bluetooth); 9 Windows did
    not start the driver (reverted); 10 not confirmed in time (reverted).
#>
[CmdletBinding()]
param(
    [ValidatePattern('^(Auto|MI_[0-9A-Fa-f]{2})$')]
    [string] $Interface = 'Auto',
    [switch] $NaturalScrolling,
    [ValidateRange(25, 400)]
    [int] $ScrollSpeed = 100,
    [ValidateSet('Tap', 'Click', 'Off')]
    [string] $MiddleClick = 'Tap',
    [switch] $NoInertia,
    [switch] $NoSwipe,
    [ValidateRange(30, 600)]
    [int] $ConfirmSeconds = 90,
    [switch] $Force,
    [string] $StateDir = (Join-Path $env:ProgramData 'Orchard\magicmouse-driver')
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$UsbPrefixes = @('USB\VID_05AC&PID_0269', 'USB\VID_05AC&PID_0323')
# Bluetooth classic HID IDs (BTHENUM / HID children) of the Magic Mouse 1, 2 and USB-C, for the message only.
$BluetoothPattern = '(?i)\{00001124-0000-1000-8000-00805f9b34fb\}_VID&(0001004c_PID&(0269|0323)|000205ac_PID&030d)'
$CertSubject = 'CN=Orchard Magic Mouse Driver (this PC only)'
$TaskName = 'Orchard Magic Mouse driver safety revert'
$ParametersKey = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardMagicMouse\Parameters'

$script:LogFile = $null
function Write-Log([string] $Message, [string] $Level = 'info') {
    $line = '{0:HH:mm:ss} {1}' -f (Get-Date), $Message
    if ($script:LogFile) { Add-Content -Path $script:LogFile -Value $line -Encoding UTF8 }
    switch ($Level) {
        'warn' { Write-Host "[Orchard Magic Mouse] $Message" -ForegroundColor Yellow }
        'ok' { Write-Host "[Orchard Magic Mouse] $Message" -ForegroundColor Green }
        'big' { Write-Host ''; Write-Host $Message -ForegroundColor Cyan; Write-Host '' }
        default { Write-Host "[Orchard Magic Mouse] $Message" }
    }
}
function Exit-With([int] $Code, [string] $Message) {
    if ($Message) { Write-Log $Message $(if ($Code -eq 0) { 'ok' } else { 'warn' }) }
    if ($script:LogFile) { Write-Host "Log: $script:LogFile" }
    exit $Code
}

function Test-IsAdmin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}
function Get-PnpUtil {
    $sysnative = Join-Path $env:SystemRoot 'Sysnative\pnputil.exe'
    if (-not [Environment]::Is64BitProcess -and (Test-Path $sysnative)) { return $sysnative }
    Join-Path $env:SystemRoot 'System32\pnputil.exe'
}
function Get-DevProp([string] $InstanceId, [string] $Key) {
    try { (Get-PnpDeviceProperty -InstanceId $InstanceId -KeyName $Key -ErrorAction Stop).Data } catch { $null }
}
function Get-MouseUsbDevices {
    @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object {
            $id = $_.InstanceId
            @($UsbPrefixes | Where-Object { $id.StartsWith($_ + '\', [StringComparison]::OrdinalIgnoreCase) -or
                    $id.StartsWith($_ + '&', [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
        })
}
function Get-BoundInterfaces([string] $HardwareId) {
    @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object {
            $_.InstanceId.StartsWith($HardwareId + '\', [StringComparison]::OrdinalIgnoreCase) })
}
# Driver Store packages built from OrchardMagicMouse.inf (published as oemNN.inf), language-independent.
function Get-OrchardPackages {
    @(Get-ChildItem (Join-Path $env:SystemRoot 'INF') -Filter 'oem*.inf' -ErrorAction SilentlyContinue | Where-Object {
            Select-String -LiteralPath $_.FullName -Pattern '^\s*CatalogFile\s*=\s*OrchardMagicMouse\.cat\s*$' -Quiet
        } | ForEach-Object Name)
}
# What the driver wrote about the mouse (report counts and lengths, mode-switch result; no report contents).
function Write-DriverDiagnostics([string] $InstanceId) {
    if (-not $InstanceId) { return }
    $props = Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Enum\$InstanceId\Device Parameters" -ErrorAction SilentlyContinue
    if ($props -and $props.PSObject.Properties['OrchardMouseInfo']) {
        Write-Log "Driver diagnostics: $($props.OrchardMouseInfo)"
        if ($props.PSObject.Properties['OrchardDeviceReportDescriptor']) {
            Write-Log ("Mouse's own report descriptor ({0} bytes): {1}" -f $props.OrchardDeviceReportDescriptor.Length,
                (($props.OrchardDeviceReportDescriptor | ForEach-Object { '{0:X2}' -f $_ }) -join ' '))
        }
    } else { Write-Log 'Driver diagnostics not found in the registry (not fatal).' 'warn' }
}

# ---------------------------------------------------------------------------------------------
# 1. Preconditions
# ---------------------------------------------------------------------------------------------
if (-not (Test-IsAdmin)) { Exit-With 6 'Run this script as administrator (it installs a driver).' }
if (-not [Environment]::Is64BitProcess) { Exit-With 5 'Run the 64-bit PowerShell.' }

$logDir = Join-Path $StateDir 'logs'
# The state folder holds the safety-net script that SYSTEM runs, so only administrators may write to it.
if (-not (Test-Path $StateDir)) { New-Item -ItemType Directory -Path $StateDir -Force | Out-Null }
$acl = New-Object System.Security.AccessControl.DirectorySecurity
$acl.SetAccessRuleProtection($true, $false)
$inherit = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
foreach ($rule in @(
        @('*S-1-5-18', 'FullControl'), @('*S-1-5-32-544', 'FullControl'), @('*S-1-5-32-545', 'ReadAndExecute'))) {
    $sid = New-Object System.Security.Principal.SecurityIdentifier ($rule[0].TrimStart('*'))
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($sid, $rule[1], $inherit, 'None', 'Allow')))
}
$acl.SetOwner((New-Object System.Security.Principal.SecurityIdentifier 'S-1-5-32-544'))
Set-Acl -Path $StateDir -AclObject $acl
if (-not (Test-Path $logDir)) { New-Item -ItemType Directory -Path $logDir | Out-Null }
$script:LogFile = Join-Path $logDir ('install-{0:yyyyMMdd-HHmmss}.log' -f (Get-Date))
Write-Log "Orchard Magic Mouse driver install (interface $Interface)"

$os = Get-CimInstance Win32_OperatingSystem
if ([int]$os.BuildNumber -lt 22000) { Exit-With 5 "Windows 11 is needed (this is build $($os.BuildNumber))." }
$cpu = @(Get-CimInstance Win32_Processor)[0].Architecture
if ($cpu -ne 9) { Exit-With 5 "Only x64 is built so far (CPU architecture code $cpu)." }

# Read-only facts for the log: this script never changes Secure Boot, BCD or test signing.
$secureBoot = try { if (Confirm-SecureBootUEFI) { 'on' } else { 'off' } } catch { "unknown ($($_.Exception.Message))" }
$startOptions = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control' -Name SystemStartOptions -ErrorAction SilentlyContinue).SystemStartOptions
$testSigning = if ("$startOptions" -match 'TESTSIGNING') { 'ON' } else { 'off' }
Write-Log "Windows build $($os.BuildNumber); Secure Boot: $secureBoot; test signing: $testSigning"
if ($testSigning -eq 'ON') { Write-Log 'Test signing is on, so this run cannot show that the driver loads without it.' 'warn' }

# Package files.
$inf = Join-Path $here 'OrchardMagicMouse.inf'
$dll = Join-Path $here 'prebuilt\x64\OrchardMagicMouse.dll'
$manifestPath = Join-Path $here 'prebuilt\package.json'
$helpers = Join-Path $here 'OrchardMagicMouseSetup.cs'
$uninstallScript = Join-Path $here 'Uninstall-OrchardMagicMouseDriver.ps1'
foreach ($f in @($inf, $dll, $manifestPath, $helpers, $uninstallScript)) {
    if (-not (Test-Path -LiteralPath $f)) { Exit-With 1 "Missing file: $f" }
}
$manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
$expected = "$($manifest.files.'x64/OrchardMagicMouse.dll')".ToUpperInvariant()
Add-Type -Path $helpers

# An earlier Orchard install: remove it cleanly first (new certificate each time).
if ((Get-OrchardPackages).Count -gt 0) {
    Write-Log 'An earlier Orchard Magic Mouse driver is installed; removing it first.'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $uninstallScript -StateDir $StateDir -KeepLogs | ForEach-Object { Write-Log "  $_" }
}

# The mouse on USB, and which interface carries its reports.
$devices = Get-MouseUsbDevices
foreach ($d in $devices) {
    Write-Log ("USB device {0}: status {1}, driver {2}, service {3}, compatible IDs {4}" -f $d.InstanceId, $d.Status,
        (Get-DevProp $d.InstanceId 'DEVPKEY_Device_DriverInfPath'), (Get-DevProp $d.InstanceId 'DEVPKEY_Device_Service'),
        ((@(Get-DevProp $d.InstanceId 'DEVPKEY_Device_CompatibleIds') | Where-Object { $_ }) -join ', '))
}
if ($devices.Count -eq 0) {
    $bluetooth = @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match $BluetoothPattern })
    if ($bluetooth.Count -gt 0) {
        Exit-With 8 ('The Magic Mouse is connected over Bluetooth only. This driver works over USB: over Bluetooth the touch data ' +
            'cannot be reached without a kernel-mode driver (see docs/magic-mouse-driver.md). Connect it with a USB cable to use it.')
    }
    Exit-With 8 'Connect the Magic Mouse 2 or USB-C Magic Mouse with a USB data cable first (it was not found on USB).'
}
$ids = [string[]]@($devices | ForEach-Object { $_.InstanceId })
$compat = [string[]]@($devices | ForEach-Object { (@(Get-DevProp $_.InstanceId 'DEVPKEY_Device_CompatibleIds') | Where-Object { $_ }) -join "`n" })
$HardwareId = [OrchardMagicMouseSetup.InterfacePicker]::Pick($ids, $compat, $Interface)
if (-not $HardwareId) { Exit-With 8 "No USB interface of the Magic Mouse matches '$Interface'. The interfaces found are listed above." }
Write-Log "Driver will bind to $HardwareId."
$targets = Get-BoundInterfaces $HardwareId

# Conflicts: anything but Windows' own input.inf, or extra filters on the chosen interface.
$conflicts = New-Object System.Collections.Generic.List[string]
foreach ($d in $targets) {
    $infPath = Get-DevProp $d.InstanceId 'DEVPKEY_Device_DriverInfPath'
    if ($infPath -and $infPath -ne 'input.inf') { $conflicts.Add("$($d.InstanceId) uses $infPath ($(Get-DevProp $d.InstanceId 'DEVPKEY_Device_DriverProvider'))") }
    foreach ($k in 'DEVPKEY_Device_LowerFilters', 'DEVPKEY_Device_UpperFilters') {
        $filters = @(Get-DevProp $d.InstanceId $k) | Where-Object { $_ }
        if ($filters.Count -gt 0) { $conflicts.Add("$($d.InstanceId) has filter driver(s): $($filters -join ', ')") }
    }
}
if ($conflicts.Count -gt 0) {
    $conflicts | ForEach-Object { Write-Log $_ 'warn' }
    if (-not $Force) { Exit-With 4 'Another driver is bound to the Magic Mouse interface (Magic Utilities, Apple, MagicMouse tools?). Remove it first (or re-run with -Force).' }
    Write-Log '-Force: continuing despite the above.' 'warn'
}

# ---------------------------------------------------------------------------------------------
# 2. Copy the package to an admin-only folder, check the DLL hash, narrow the INF
# ---------------------------------------------------------------------------------------------
$stage = Join-Path $env:SystemRoot ('Temp\orchard-magicmouse-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
$installed = $false
$confirmed = $false
$exitCode = 1
$exitMessage = 'Install failed.'
$certThumbprint = $null
$iface = $null

function Invoke-Revert([string] $Why) {
    Write-Log "Reverting: $Why" 'warn'
    $revertScript = Join-Path $StateDir 'Uninstall-OrchardMagicMouseDriver.ps1'
    if (-not (Test-Path -LiteralPath $revertScript)) { $revertScript = $uninstallScript }
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $revertScript -StateDir $StateDir -KeepLogs 2>&1 |
        ForEach-Object { Write-Log "  $_" }
    if ($LASTEXITCODE -eq 0) { Write-Log 'Reverted to Windows'' own mouse driver.' 'ok' }
    else { Write-Log "Revert script exit code $LASTEXITCODE. The safety task will try again at the next start-up." 'warn' }
}

function Write-WindowsReason([string] $InstanceId) {
    if ($InstanceId) {
        $problemStatus = Get-DevProp $InstanceId 'DEVPKEY_Device_ProblemStatus'
        Write-Log ("Device status: {0}; problem code {1}; problem status {2}" -f
            (Get-PnpDevice -InstanceId $InstanceId -ErrorAction SilentlyContinue).Status,
            (Get-DevProp $InstanceId 'DEVPKEY_Device_ProblemCode'),
            $(if ($null -ne $problemStatus) { '0x{0:X8}' -f $problemStatus } else { 'none' })) 'warn'
    }
    $since = (Get-Date).AddMinutes(-10)
    foreach ($logName in 'Microsoft-Windows-CodeIntegrity/Operational', 'Microsoft-Windows-DriverFrameworks-UserMode/Operational', 'System') {
        try {
            Get-WinEvent -FilterHashtable @{ LogName = $logName; StartTime = $since } -ErrorAction Stop |
                Where-Object { $_.LevelDisplayName -match 'Error|Warning' -or $_.ProviderName -match 'DriverFrameworks|CodeIntegrity|UserPnp|Kernel-PnP' } |
                Where-Object { $logName -ne 'System' -or $_.ProviderName -match 'DriverFrameworks|UserPnp|Kernel-PnP|WUDF' } |
                Select-Object -First 15 | ForEach-Object { Write-Log ("  [{0}] {1} {2}: {3}" -f $logName, $_.TimeCreated.ToString('HH:mm:ss'), $_.Id, ($_.Message -replace '\s+', ' ')) 'warn' }
        } catch { }
    }
    $setupLog = Join-Path $env:SystemRoot 'INF\setupapi.dev.log'
    if (Test-Path $setupLog) {
        $tail = Get-Content $setupLog -Tail 600 -ErrorAction SilentlyContinue
        $tail | Where-Object { $_ -match '(?i)orchardmagicmouse|!!!|signer|signature|rank:|catalog' } | Select-Object -Last 40 |
            ForEach-Object { Write-Log "  [setupapi] $($_.Trim())" 'warn' }
    }
}

try {
    Copy-Item -LiteralPath $dll -Destination $stage
    $stagedDll = Join-Path $stage 'OrchardMagicMouse.dll'
    $stagedInf = Join-Path $stage 'OrchardMagicMouse.inf'
    $actual = (Get-FileHash -LiteralPath $stagedDll -Algorithm SHA256).Hash
    if ($actual -ne $expected) {
        $exitCode = 2; $exitMessage = "OrchardMagicMouse.dll SHA-256 is $actual, expected $expected. Nothing was installed."
        throw $exitMessage
    }
    # The package may bind only to the interface chosen above.
    $narrowed = [OrchardMagicMouseSetup.InfTailor]::Narrow((Get-Content -Raw -LiteralPath $inf), $HardwareId)
    [System.IO.File]::WriteAllText($stagedInf, $narrowed, (New-Object System.Text.UTF8Encoding($false)))
    Write-Log "Package checked (DLL SHA-256 $actual); INF narrowed to $HardwareId."

    # -----------------------------------------------------------------------------------------
    # 3. Sign on this PC: per-PC certificate, trust it, sign, delete the private key
    # -----------------------------------------------------------------------------------------
    $exitCode = 3; $exitMessage = 'Signing failed.'
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $CertSubject `
        -FriendlyName 'Orchard Magic Mouse driver - signs only the driver on this PC; private key deleted after signing' `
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
            confirmed = $false; certThumbprint = $certThumbprint; hardwareId = $HardwareId
            startedUtc = (Get-Date).ToUniversalTime().ToString('o'); publishedName = $null
        }
        # Delete before writing, so the files get the folder's admin-only permissions.
        foreach ($name in 'Uninstall-OrchardMagicMouseDriver.ps1', 'state.json') {
            Remove-Item -LiteralPath (Join-Path $StateDir $name) -Force -ErrorAction SilentlyContinue
        }
        Copy-Item -LiteralPath $uninstallScript -Destination (Join-Path $StateDir 'Uninstall-OrchardMagicMouseDriver.ps1')
        $state | ConvertTo-Json | Set-Content -Path (Join-Path $StateDir 'state.json') -Encoding UTF8

        $public = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 (, $cert.RawData)
        foreach ($storeName in 'Root', 'TrustedPublisher') {
            $store = New-Object System.Security.Cryptography.X509Certificates.X509Store($storeName, 'LocalMachine')
            $store.Open('ReadWrite')
            try { $store.Add($public) } finally { $store.Close() }
        }
        Write-Log 'Public certificate added to LocalMachine\Root and LocalMachine\TrustedPublisher.'

        $sig = Set-AuthenticodeSignature -FilePath $stagedDll -Certificate $cert -HashAlgorithm SHA256
        if ($sig.Status -ne 'Valid') { throw "Signing the DLL gave status $($sig.Status): $($sig.StatusMessage)" }

        $cat = Join-Path $stage 'OrchardMagicMouse.cat'
        $catErrors = [OrchardMagicMouseSetup.CatalogBuilder]::Create($cat, [string[]]@($stagedInf, $stagedDll), '2:10.0')
        if ($catErrors) {
            Write-Log "MakeCat engine: $catErrors. Falling back to New-FileCatalog." 'warn'
            Remove-Item -LiteralPath $cat -Force -ErrorAction SilentlyContinue
            New-FileCatalog -Path $stagedInf, $stagedDll -CatalogFilePath $cat -CatalogVersion 2.0 | Out-Null
        }
        $sig = Set-AuthenticodeSignature -FilePath $cat -Certificate $cert -HashAlgorithm SHA256
        if ($sig.Status -ne 'Valid') { throw "Signing the catalog gave status $($sig.Status): $($sig.StatusMessage)" }
        foreach ($f in $stagedInf, $stagedDll) {
            if (-not [OrchardMagicMouseSetup.CatalogBuilder]::Contains($cat, $f)) { throw "The catalog does not hold the hash of $(Split-Path -Leaf $f)." }
        }
        Write-Log 'Signed OrchardMagicMouse.dll and OrchardMagicMouse.cat (SHA-256); catalog holds both file hashes.'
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

    # -----------------------------------------------------------------------------------------
    # 4. Settings and the safety net
    # -----------------------------------------------------------------------------------------
    $exitCode = 1; $exitMessage = 'Install failed.'
    if (-not (Test-Path $ParametersKey)) { New-Item -Path $ParametersKey -Force | Out-Null }
    $values = [ordered]@{
        NaturalScrolling = [int][bool]$NaturalScrolling; ScrollSpeed = $ScrollSpeed
        MiddleClick = $(switch ($MiddleClick) { 'Off' { 0 } 'Click' { 2 } default { 1 } })
        Inertia = [int](-not $NoInertia); SwipeNavigation = [int](-not $NoSwipe)
    }
    foreach ($name in $values.Keys) { New-ItemProperty -Path $ParametersKey -Name $name -PropertyType DWord -Value $values[$name] -Force | Out-Null }
    Write-Log ('Settings: ' + (($values.Keys | ForEach-Object { "$_=$($values[$_])" }) -join ', '))

    $action = New-ScheduledTaskAction -Execute (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') `
        -Argument ('-NoProfile -ExecutionPolicy Bypass -File "{0}" -IfNotConfirmed -StateDir "{1}" -KeepLogs' -f (Join-Path $StateDir 'Uninstall-OrchardMagicMouseDriver.ps1'), $StateDir)
    $triggers = @((New-ScheduledTaskTrigger -AtStartup), (New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(10)))
    $principal = New-ScheduledTaskPrincipal -UserId 'S-1-5-18' -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 15)
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $triggers -Principal $principal -Settings $settings `
        -Description 'Removes the Orchard Magic Mouse driver unless its install was confirmed by scrolling on the mouse.' -Force | Out-Null
    Write-Log "Safety net armed: task '$TaskName' removes the driver in 10 minutes or at the next start-up unless confirmed."

    # -----------------------------------------------------------------------------------------
    # 5. Install and check the device runs on it
    # -----------------------------------------------------------------------------------------
    $installed = $true
    $pnputil = Get-PnpUtil
    Write-Log "pnputil /add-driver `"$stagedInf`" /install"
    $out = & $pnputil /add-driver "$stagedInf" /install 2>&1
    $pnpExit = $LASTEXITCODE
    $out | ForEach-Object { Write-Log "  $_" }
    Write-Log "pnputil exit code $pnpExit"
    $published = @(Get-OrchardPackages)
    if ($published.Count -eq 0) {
        $exitCode = 9; $exitMessage = "Windows did not accept the driver package (pnputil exit code $pnpExit). See the pnputil output above."
        Write-WindowsReason $null
        throw $exitMessage
    }
    $publishedName = $published[0]
    Write-Log "Driver package added to the Driver Store as $publishedName."

    $notOurs = @(Get-BoundInterfaces $HardwareId | Where-Object { (Get-DevProp $_.InstanceId 'DEVPKEY_Device_DriverInfPath') -ne $publishedName })
    if ($notOurs.Count -gt 0) {
        # Windows ranks its own signed driver above a package signed by a local certificate. Bind the
        # chosen interface to the package explicitly (same as Device Manager's "Have Disk").
        $reboot = $false
        $err = [OrchardMagicMouseSetup.Binder]::ForceInstall($HardwareId, $stagedInf, [ref] $reboot)
        Write-Log ("Bind {0} to {1}: {2}{3}" -f $HardwareId, $publishedName, $(if ($err -eq 0) { 'done' } else { 'Win32 error 0x{0:X8}' -f $err }), $(if ($reboot) { ' (restart needed)' } else { '' }))
    }

    $deadline = (Get-Date).AddSeconds(45)
    $ready = $false
    do {
        Start-Sleep -Milliseconds 750
        $iface = @(Get-BoundInterfaces $HardwareId | Where-Object { (Get-DevProp $_.InstanceId 'DEVPKEY_Device_DriverInfPath') -eq $publishedName })[0]
        if ($iface -and $iface.Status -eq 'OK') {
            # The mouse device HIDClass creates on top of the new driver must be running too.
            $children = @(Get-PnpDevice -PresentOnly -Class Mouse -ErrorAction SilentlyContinue | Where-Object {
                    $_.Status -eq 'OK' -and (Get-DevProp $_.InstanceId 'DEVPKEY_Device_Parent') -eq $iface.InstanceId })
            $ready = $children.Count -gt 0
        }
    } while (-not $ready -and (Get-Date) -lt $deadline)

    if (-not $ready) {
        $exitCode = 9
        $exitMessage = 'Windows did not start the mouse on the new driver within 45 seconds.'
        Write-WindowsReason $(if ($iface) { $iface.InstanceId } else { @($targets)[0].InstanceId })
        throw $exitMessage
    }
    Write-Log ("Running: {0} on {1}, service {2}, mouse child OK." -f $iface.InstanceId, $publishedName, (Get-DevProp $iface.InstanceId 'DEVPKEY_Device_Service')) 'ok'
    $state.publishedName = $publishedName
    $state | ConvertTo-Json | Set-Content -Path (Join-Path $StateDir 'state.json') -Encoding UTF8
    Write-DriverDiagnostics $iface.InstanceId

    # -----------------------------------------------------------------------------------------
    # 6. Confirmation from the mouse itself
    # -----------------------------------------------------------------------------------------
    $exitCode = 10; $exitMessage = "Not confirmed within $ConfirmSeconds seconds."
    Write-Log ("CONFIRM ON THE MAGIC MOUSE: slide one finger up and down on its top surface (scroll), within $ConfirmSeconds seconds." +
        [Environment]::NewLine + "If you do nothing, or scrolling does not work, Windows' own driver comes back by itself.") 'big'
    $probe = New-Object OrchardMagicMouseSetup.ScrollProbe
    $result = $probe.Run($ConfirmSeconds, 'vid_05ac&pid_(0269|0323)')
    Write-DriverDiagnostics $iface.InstanceId
    if ($result -eq 2) { $exitCode = 1; $exitMessage = 'Could not watch the mouse (Raw Input setup failed).'; throw $exitMessage }
    if ($result -ne 0) {
        if ($probe.SawAnyInput -and -not $probe.SawScroll) { Write-Log 'Input from the Magic Mouse was seen, but no scrolling.' 'warn' }
        elseif (-not $probe.SawAnyInput) { Write-Log 'No input from the Magic Mouse was seen at all.' 'warn' }
        throw $exitMessage
    }

    $confirmed = $true
    $state.confirmed = $true
    $state['confirmedUtc'] = (Get-Date).ToUniversalTime().ToString('o')
    $state | ConvertTo-Json | Set-Content -Path (Join-Path $StateDir 'state.json') -Encoding UTF8
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
    $exitCode = 0
    $exitMessage = "Confirmed: scrolling arrived from the Magic Mouse. The driver stays installed ($publishedName on $HardwareId); safety task removed."
}
catch {
    if ($exitMessage -ne $_.Exception.Message) { Write-Log "Error: $($_.Exception.Message)" 'warn' }
}
finally {
    if (-not $confirmed) {
        if ($installed -or $certThumbprint) { Invoke-Revert $exitMessage }
    }
    for ($i = 0; $i -lt 5 -and (Test-Path -LiteralPath $stage); $i++) {
        try { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop } catch { Start-Sleep -Milliseconds 400 }
    }
}
Exit-With $exitCode $exitMessage
