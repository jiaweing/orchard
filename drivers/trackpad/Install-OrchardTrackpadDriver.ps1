<#
.SYNOPSIS
    Downloads the pinned, Microsoft-signed Magic Trackpad Precision Touchpad driver
    (vitoplantamura/MagicTrackpad2ForWindows, GPL-2.0) from its official GitHub release,
    checks its SHA-256 and signatures, and installs it with pnputil.

.DESCRIPTION
    Orchard does not redistribute the driver; it fetches the exact release pinned in
    driver-pins.json and refuses anything whose hash or signer does not match.

    Supports: Magic Trackpad 2 (PID 0x0265) and the USB-C Magic Trackpad (PID 0x0324),
    over USB and Bluetooth.

    Windows 11 (x64, ARM64): installs the Microsoft attestation-signed package. No Test Mode.
    Windows 10 (x64 only): only with -AllowWindows10SelfSigned. That package's driver binaries
    are Microsoft-signed, but its catalog is signed by the maintainer's own certificate, which
    this script must add to the machine's Trusted Root and Trusted Publishers stores.
    The certificate is limited to code signing, and its thumbprint is pinned.

    Works in Windows PowerShell 5.1 and PowerShell 7.

.PARAMETER Release
    A key in driver-pins.json. Defaults to the "default" entry.

.PARAMETER DownloadOnly
    Download and verify only. Installs nothing, changes nothing, and does not need admin rights.

.PARAMETER Force
    Install even if a conflicting trackpad driver or app (another AmtPtpDevice build, Apple's
    own trackpad driver, Magic Utilities, Trackpad++) is found. Not recommended.

.EXAMPLE
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File Install-OrchardTrackpadDriver.ps1 -DownloadOnly
.EXAMPLE
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File Install-OrchardTrackpadDriver.ps1

.NOTES
    Exit codes: 0 installed / already installed / verified, 3010 installed and reboot required,
    1 failure, 2 hash mismatch, 3 signature check failed, 4 conflict found, 5 unsupported OS or CPU,
    6 administrator rights needed.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string] $Release,
    [ValidateSet('auto', 'amd64', 'arm64')]
    [string] $Arch = 'auto',
    [switch] $AllowWindows10SelfSigned,
    [switch] $DownloadOnly,
    [switch] $Force,
    [string] $PinsFile,
    [string] $StateDir = (Join-Path $env:ProgramData 'Orchard')
)

Set-StrictMode -Version 2.0
# $PSScriptRoot is empty inside param() defaults on Windows PowerShell 5.1, so resolve here.
if (-not $PinsFile) { $PinsFile = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) 'driver-pins.json' }
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # Invoke-WebRequest is very slow with the progress bar in 5.1

function Write-Step([string] $Message) { Write-Host "[Orchard trackpad] $Message" }
function Exit-With([int] $Code, [string] $Message) {
    if ($Message) { if ($Code -eq 0 -or $Code -eq 3010) { Write-Step $Message } else { Write-Warning $Message } }
    exit $Code
}

function Test-IsAdmin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-PnpUtilPath {
    # A 32-bit host on 64-bit Windows must use Sysnative to reach the real System32.
    $sysnative = Join-Path $env:SystemRoot 'Sysnative\pnputil.exe'
    if (-not [Environment]::Is64BitProcess -and (Test-Path $sysnative)) { return $sysnative }
    return (Join-Path $env:SystemRoot 'System32\pnputil.exe')
}

function Get-AmtPtpPackages {
    # Driver Store packages built from AmtPtpDevice.inf (any fork), language-independent.
    Get-WindowsDriver -Online -ErrorAction Stop |
        Where-Object { $_.OriginalFileName -like '*\amtptpdevice.inf' }
}

# ---------------------------------------------------------------------------------------------
# 1. Pins, OS and CPU
# ---------------------------------------------------------------------------------------------
if (-not (Test-Path $PinsFile)) { Exit-With 1 "Pins file not found: $PinsFile" }
$pins = Get-Content -Raw -Path $PinsFile | ConvertFrom-Json
if (-not $Release) { $Release = $pins.default }
$relProp = $pins.releases.PSObject.Properties[$Release]
if (-not $relProp) { Exit-With 1 "Release '$Release' is not in $PinsFile." }
$rel = $relProp.Value

$os = Get-CimInstance Win32_OperatingSystem
$build = [int]$os.BuildNumber
if ($os.ProductType -ne 1) { Exit-With 5 'Only Windows 10/11 client editions are supported.' }
if ($build -lt 17134) { Exit-With 5 "Windows build $build is too old (the driver needs 17134 or later)." }
$osKey = if ($build -ge 22000) { 'win11' } else { 'win10' }

if ($Arch -eq 'auto') {
    # Win32_Processor.Architecture: 9 = x64, 12 = ARM64. Correct even under x64 emulation on ARM64.
    $cpu = @(Get-CimInstance Win32_Processor)[0].Architecture
    switch ($cpu) {
        9 { $Arch = 'amd64' }
        12 { $Arch = 'arm64' }
        default { Exit-With 5 "Unsupported CPU architecture code $cpu (x64 and ARM64 only)." }
    }
}

$pkg = @($rel.packages | Where-Object { $_.os -eq $osKey -and $_.arch -eq $Arch })[0]
if (-not $pkg) { Exit-With 5 "No pinned package for $osKey/$Arch in release $Release." }
if ($pkg.signing -eq 'self-signed-catalog' -and -not $AllowWindows10SelfSigned -and -not $DownloadOnly) {
    Exit-With 5 ('On Windows 10 the driver package is signed with the maintainer''s own certificate. ' +
        'Re-run with -AllowWindows10SelfSigned to trust that certificate (code signing only, pinned thumbprint ' +
        "$($pkg.certificateThumbprint)).")
}
Write-Step "Release $Release ($($rel.driverVersion)) for $osKey/$Arch, signing: $($pkg.signing)."

# ---------------------------------------------------------------------------------------------
# 2. Admin rights, already-installed check and conflicts (skipped for -DownloadOnly)
# ---------------------------------------------------------------------------------------------
if (-not $DownloadOnly) {
    if (-not (Test-IsAdmin)) { Exit-With 6 'Run this script as administrator.' }

    $existing = @(Get-AmtPtpPackages)
    $same = @($existing | Where-Object { $_.ProviderName -match $pins.providerMatch -and "$($_.Version)" -eq $rel.driverVersion })
    if ($same.Count -gt 0) {
        Exit-With 0 "Already installed ($($same[0].Driver), version $($rel.driverVersion))."
    }

    $conflicts = New-Object System.Collections.Generic.List[string]

    # Other AmtPtpDevice builds (imbushuo upstream or other forks). Older MagicTrackpad2ForWindows
    # v2.x builds upgrade in place, as the maintainer documents.
    foreach ($d in $existing) {
        if ($d.ProviderName -notmatch $pins.providerMatch) {
            $conflicts.Add("Driver package $($d.Driver): AmtPtpDevice from '$($d.ProviderName)' version $($d.Version)")
        }
    }

    # Apple's own trackpad driver, or any other package claiming the Magic Trackpad hardware IDs.
    foreach ($d in (Get-WindowsDriver -Online | Where-Object { $_.ClassName -in @('HIDClass', 'Mouse') -and $_.OriginalFileName -notlike '*\amtptpdevice.inf' })) {
        if ((Test-Path $d.OriginalFileName) -and
            (Select-String -Path $d.OriginalFileName -Pattern 'PID[_&]0265|PID[_&]0324' -Quiet)) {
            $conflicts.Add("Driver package $($d.Driver): '$($d.ProviderName)' also claims the Magic Trackpad")
        }
    }

    # Paid utilities that install their own trackpad drivers.
    $uninstallKeys = @(
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*')
    foreach ($app in (Get-ItemProperty $uninstallKeys -ErrorAction SilentlyContinue)) {
        $name = $app.PSObject.Properties['DisplayName']
        if ($name -and "$($name.Value)" -match 'Magic Utilities|Magic Trackpad Utilities|Trackpad\+\+') {
            $conflicts.Add("Installed app: $($name.Value)")
        }
    }

    if ($conflicts.Count -gt 0) {
        $conflicts | ForEach-Object { Write-Warning $_ }
        if (-not $Force) {
            Exit-With 4 'Remove the items above first (or re-run with -Force). Two trackpad drivers on one device can stop it working.'
        }
        Write-Warning '-Force given: continuing despite conflicts.'
    }
}

# ---------------------------------------------------------------------------------------------
# 3. Download into a new empty folder and check the pinned SHA-256
# ---------------------------------------------------------------------------------------------
$work = Join-Path ([IO.Path]::GetTempPath()) ("orchard-trackpad-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $zip = Join-Path $work 'driver.zip'
    Write-Step "Downloading $($pkg.url) ($([math]::Round($pkg.sizeBytes / 1MB, 1)) MB)..."
    Invoke-WebRequest -Uri $pkg.url -OutFile $zip -UseBasicParsing

    $hash = (Get-FileHash -Path $zip -Algorithm SHA256).Hash
    if ($hash -ne $pkg.sha256.ToUpperInvariant()) {
        Exit-With 2 "SHA-256 mismatch. Expected $($pkg.sha256), got $hash. Nothing was installed."
    }
    Write-Step "SHA-256 OK ($hash)."

    $extract = Join-Path $work 'x'
    Expand-Archive -Path $zip -DestinationPath $extract

    $inf = @(Get-ChildItem -Path $extract -Recurse -Filter $pins.infFileName |
            Where-Object { $_.Directory.Name -eq $pkg.infFolder })[0]
    if (-not $inf) { Exit-With 1 "Could not find $($pkg.infFolder)\$($pins.infFileName) in the package." }
    $driverDir = $inf.Directory.FullName

    # -----------------------------------------------------------------------------------------
    # 4. Signature checks
    # -----------------------------------------------------------------------------------------
    $binaries = @(Get-ChildItem -Path $driverDir -Include '*.sys', '*.dll' -Recurse)
    if ($binaries.Count -eq 0) { Exit-With 3 'No driver binaries found in the package.' }
    foreach ($b in $binaries) {
        $sig = Get-AuthenticodeSignature -FilePath $b.FullName
        if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notlike "$($pins.expectedMicrosoftSigner)*") {
            Exit-With 3 "$($b.Name) is not signed by Microsoft (status $($sig.Status), signer $($sig.SignerCertificate.Subject))."
        }
    }

    $cat = @(Get-ChildItem -Path $driverDir -Filter '*.cat')[0]
    if (-not $cat) { Exit-With 3 'No catalog (.cat) in the package.' }
    $catSig = Get-AuthenticodeSignature -FilePath $cat.FullName
    $certToImport = $null

    if ($pkg.signing -eq 'microsoft-attestation') {
        if ($catSig.Status -ne 'Valid' -or $catSig.SignerCertificate.Subject -notlike "$($pins.expectedMicrosoftSigner)*") {
            Exit-With 3 "Catalog is not Microsoft-signed (status $($catSig.Status), signer $($catSig.SignerCertificate.Subject))."
        }
    }
    else {
        # Windows 10 self-signed catalog: the signer must be the pinned certificate.
        if (-not $catSig.SignerCertificate -or $catSig.SignerCertificate.Thumbprint -ne $pkg.certificateThumbprint) {
            Exit-With 3 "Catalog signer thumbprint is not the pinned $($pkg.certificateThumbprint)."
        }
        $cerFile = @(Get-ChildItem -Path $extract -Recurse -Filter $pkg.certificateFile)[0]
        if (-not $cerFile) { Exit-With 3 "Certificate file $($pkg.certificateFile) missing from the package." }
        $certToImport = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $cerFile.FullName
        if ($certToImport.Thumbprint -ne $pkg.certificateThumbprint) {
            Exit-With 3 "Certificate thumbprint $($certToImport.Thumbprint) is not the pinned $($pkg.certificateThumbprint)."
        }
    }
    Write-Step 'Signatures OK.'

    if ($DownloadOnly) {
        Exit-With 0 "Verified only (-DownloadOnly). Driver folder was: $driverDir (deleted on exit)."
    }

    # -----------------------------------------------------------------------------------------
    # 5. Install
    # -----------------------------------------------------------------------------------------
    $importedThumbprint = $null
    if ($certToImport) {
        if ($PSCmdlet.ShouldProcess('LocalMachine\Root and LocalMachine\TrustedPublisher', "Add certificate $($certToImport.Subject)")) {
            foreach ($storeName in @('Root', 'TrustedPublisher')) {
                $store = New-Object System.Security.Cryptography.X509Certificates.X509Store($storeName, 'LocalMachine')
                $store.Open('ReadWrite')
                try { $store.Add($certToImport) } finally { $store.Close() }
            }
            $importedThumbprint = $certToImport.Thumbprint
        }
    }

    $exit = 0
    if ($PSCmdlet.ShouldProcess($inf.FullName, 'pnputil /add-driver /install')) {
        $pnputil = Get-PnpUtilPath
        Write-Step "Running pnputil /add-driver `"$($inf.FullName)`" /install"
        & $pnputil /add-driver "$($inf.FullName)" /install | ForEach-Object { Write-Verbose $_ }
        $exit = $LASTEXITCODE
        # 0 = installed; 3010 = installed, reboot needed;
        # 259 (ERROR_NO_MORE_ITEMS) = added to the Driver Store, but no trackpad is connected now.
        # It installs automatically when the trackpad is plugged in or paired.
        if ($exit -ne 0 -and $exit -ne 3010 -and $exit -ne 259) {
            Exit-With 1 "pnputil failed with exit code $exit."
        }
    }
    else {
        Exit-With 0 'WhatIf: nothing installed.'
    }

    $installed = @(Get-AmtPtpPackages | Where-Object { "$($_.Version)" -eq $rel.driverVersion -and $_.ProviderName -match $pins.providerMatch })[0]
    if (-not (Test-Path $StateDir)) { New-Item -ItemType Directory -Path $StateDir | Out-Null }
    $state = [ordered]@{
        release                 = $Release
        driverVersion           = $rel.driverVersion
        publishedName           = if ($installed) { $installed.Driver } else { $null }
        importedCertThumbprint  = $importedThumbprint
        installedUtc            = (Get-Date).ToUniversalTime().ToString('o')
    }
    $state | ConvertTo-Json | Set-Content -Path (Join-Path $StateDir 'trackpad-driver.json') -Encoding UTF8

    if ($exit -eq 3010) { Exit-With 3010 "Installed $($state.publishedName). Restart Windows to finish." }
    if ($exit -eq 259) { Exit-With 0 "Added $($state.publishedName) to the Driver Store. It installs when the trackpad is connected or paired." }
    Exit-With 0 "Installed $($state.publishedName). Gestures are set in Settings > Bluetooth & devices > Touchpad."
}
finally {
    # Antivirus can briefly hold the extracted .sys files; retry, and never let cleanup change the exit code.
    for ($i = 0; $i -lt 5 -and (Test-Path -LiteralPath $work); $i++) {
        try { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction Stop }
        catch { Start-Sleep -Milliseconds 400 }
    }
    if (Test-Path -LiteralPath $work) { Write-Warning "Could not delete temporary folder $work" }
}
