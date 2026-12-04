<#
.SYNOPSIS
    Downloads what build.ps1 needs to build the ARM64 driver DLL on an x64 PC, without admin rights
    and without changing the Visual Studio install.

.DESCRIPTION
    Developer script only. It fetches, from Microsoft's own download servers, and checks every file
    against the SHA-256 (Visual Studio packages) or SHA-512 (NuGet) hash that the publisher's manifest
    lists:

      - the MSVC x64-to-ARM64 cross compiler, the ARM64 static C runtime and the CRT headers, from the
        Visual Studio channel manifest (the same packages the Visual Studio Installer would add);
      - the WDK NuGet package Microsoft.Windows.WDK.ARM64 (for WdfDriverStubUm.lib, ARM64).

    The ARM64 Windows SDK libraries (mincore.lib, ntdll.lib, ucrt) come from the installed Windows SDK.

    Output: <Root>\MSVC (a VC\Tools\MSVC\<version> tree) and <Root>\WDK-ARM64\<version>. Point
    build.ps1 at them with -Arm64Msvc and -Arm64WdkRoot, or the ORCHARD_ARM64_MSVC and
    ORCHARD_ARM64_WDK_ROOT environment variables.

.EXAMPLE
    pwsh drivers/keyboard/tools/Get-Arm64BuildTools.ps1 -Root D:\Tools\arm64
#>
[CmdletBinding()]
param(
    [string] $Root = 'D:\Tools\arm64',
    [string] $Channel = 'https://aka.ms/vs/18/stable/channel',
    [string] $MsvcSeries = '14.51',
    [string] $WdkVersion = '10.0.26100.6584'
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$dl = Join-Path $Root 'downloads'
New-Item -ItemType Directory -Force $dl | Out-Null

function Get-Checked([string] $Url, [string] $Path, [string] $Hash, [string] $Algorithm) {
    if (-not (Test-Path $Path) -or (Get-FileHash $Path -Algorithm $Algorithm).Hash -ne $Hash.ToUpperInvariant()) {
        Write-Host "download $Url"
        Invoke-WebRequest -UseBasicParsing $Url -OutFile $Path
    }
    $actual = (Get-FileHash $Path -Algorithm $Algorithm).Hash
    if ($actual -ne $Hash.ToUpperInvariant()) { throw "$Path has $Algorithm $actual, the manifest says $Hash." }
}

# --- MSVC packages from the Visual Studio channel ---------------------------------------------
$channelPath = Join-Path $dl 'channel.json'
Invoke-WebRequest -UseBasicParsing $Channel -OutFile $channelPath
$item = (Get-Content -Raw $channelPath | ConvertFrom-Json).channelItems | Where-Object id -eq 'Microsoft.VisualStudio.Manifests.VisualStudio'
$manifestPath = Join-Path $dl 'vs.json'
Invoke-WebRequest -UseBasicParsing $item.payloads[0].url -OutFile $manifestPath
$packages = (Get-Content -Raw $manifestPath | ConvertFrom-Json).packages

$msvc = Join-Path $Root 'MSVC'
# CRT.ARM64.Store.base holds the libraries shared by every ARM64 CRT flavour (oldnames.lib and others).
$wanted = 'Tools.HostX64.TargetARM64.base', 'Tools.HostX64.TargetX64.base', 'CRT.Headers.base', 'CRT.ARM64.Desktop.base', 'CRT.ARM64.Store.base'
foreach ($w in $wanted) {
    $id = "Microsoft.VC.$MsvcSeries.$w"
    $p = @($packages | Where-Object { $_.id -eq $id })[0]
    if (-not $p) { throw "Package $id is not in the channel manifest." }
    foreach ($payload in $p.payloads) {
        $file = Join-Path $dl $payload.fileName
        Get-Checked $payload.url $file $payload.sha256 'SHA256'
        # A .vsix is a zip; its Contents folder maps onto the Visual Studio folder.
        $zip = [IO.Compression.ZipFile]::OpenRead($file)
        try {
            foreach ($e in $zip.Entries) {
                $name = [Uri]::UnescapeDataString($e.FullName)
                if (-not $name.StartsWith('Contents/VC/', [StringComparison]::OrdinalIgnoreCase) -or $name.EndsWith('/')) { continue }
                $target = Join-Path $msvc ($name.Substring('Contents/'.Length).Replace('/', '\'))
                if ((Test-Path $target) -and (Get-Item $target).Length -eq $e.Length) { continue }   # already there (may be in use)
                New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
                [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $target, $true)
            }
        }
        finally { $zip.Dispose() }
        Write-Host "extracted $id $($p.version)"
    }
}

# --- WDK ARM64 NuGet package -------------------------------------------------------------------
$nupkgId = 'microsoft.windows.wdk.arm64'
$reg = Invoke-RestMethod "https://api.nuget.org/v3/registration5-semver1/$nupkgId/$WdkVersion.json"
$entry = Invoke-RestMethod $reg.catalogEntry
if ($entry.packageHashAlgorithm -ne 'SHA512') { throw "Unexpected NuGet hash algorithm $($entry.packageHashAlgorithm)." }
$hashHex = ([BitConverter]::ToString([Convert]::FromBase64String($entry.packageHash))).Replace('-', '')
$nupkg = Join-Path $dl "$nupkgId.$WdkVersion.nupkg"
Get-Checked $reg.packageContent $nupkg $hashHex 'SHA512'
$wdk = Join-Path $Root "WDK-ARM64\$WdkVersion"
$zip = [IO.Compression.ZipFile]::OpenRead($nupkg)
try {
    foreach ($e in $zip.Entries) {
        $name = [Uri]::UnescapeDataString($e.FullName)
        # Only the user-mode WDF libraries are needed.
        if ($name -notmatch '^c/Lib/wdf/umdf/arm64/' -or $name.EndsWith('/')) { continue }
        $target = Join-Path $wdk $name.Replace('/', '\')
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $target, $true)
    }
}
finally { $zip.Dispose() }

$ver = @(Get-ChildItem (Join-Path $msvc 'VC\Tools\MSVC') -Directory | Sort-Object Name -Descending)[0].FullName
Write-Host "ARM64 MSVC: $ver"
Write-Host "ARM64 WDK:  $(Join-Path $wdk 'c')"
