<#
.SYNOPSIS
    Builds and tests the Orchard keyboard driver (UMDF 2 DLL) with the MSVC command-line tools.

.DESCRIPTION
    Developer script only. End users never need it: the install script signs the prebuilt DLL in
    prebuilt\x64 or prebuilt\arm64 on their PC.

    -Test     builds tests\FnRemapTests.c against src\FnRemap.c (with AddressSanitizer) and runs it.
    -Driver   builds out\<arch>\OrchardKeyboard.dll for each -Arch. Needs the WDK headers and libs:
              either the WDK NuGet package unpacked anywhere (Microsoft.Windows.WDK.x64, matching the
              installed Windows SDK) or an installed WDK. Pass -WdkRoot or set ORCHARD_WDK_ROOT to the
              folder that contains Include\wdf and Lib\wdf.
              ARM64 also needs the MSVC x64-to-ARM64 compiler and the ARM64 WDF library:
              tools\Get-Arm64BuildTools.ps1 downloads both (no admin); pass -Arm64Msvc / -Arm64WdkRoot
              or set ORCHARD_ARM64_MSVC / ORCHARD_ARM64_WDK_ROOT.
    -Arch     x64, arm64 or both (default both).
    -UpdatePrebuilt  copies each DLL to prebuilt\<arch> and records the SHA-256 hashes in
              prebuilt\package.json. Needs both architectures, so the manifest always lists both.

    With no switch it does -Test and -Driver. One build at a time; nothing runs in parallel.

.EXAMPLE
    pwsh drivers/keyboard/build.ps1 -Test
.EXAMPLE
    pwsh drivers/keyboard/build.ps1 -WdkRoot D:\Tools\WDK\10.0.26100.6584\c -UpdatePrebuilt
#>
[CmdletBinding()]
param(
    [switch] $Test,
    [switch] $Driver,
    [switch] $UpdatePrebuilt,
    [ValidateSet('x64', 'arm64')]
    [string[]] $Arch = @('x64', 'arm64'),
    [string] $WdkRoot = $env:ORCHARD_WDK_ROOT,
    [string] $Arm64Msvc = $env:ORCHARD_ARM64_MSVC,
    [string] $Arm64WdkRoot = $env:ORCHARD_ARM64_WDK_ROOT,
    [string] $UmdfVersion = '2.15'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Test -and -not $Driver) { $Test = $true; $Driver = $true }
if ($UpdatePrebuilt) {
    $Driver = $true
    if (@($Arch).Count -lt 2) { throw '-UpdatePrebuilt builds both architectures, so the manifest lists both. Leave out -Arch.' }
}

function Step([string] $Text) { Write-Host "==> $Text" -ForegroundColor Cyan }

function Import-VsEnvironment {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path $vswhere)) { throw 'vswhere.exe not found. Install Visual Studio (Build Tools) with the C++ workload.' }
    $vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (-not $vs) { throw 'No Visual Studio with the x64 C++ tools found.' }
    $vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvarsall.bat'
    $env:PATH = (Split-Path $vswhere) + ';' + $env:PATH   # vcvarsall calls vswhere itself
    $lines = & cmd.exe /d /c "`"$vcvars`" x64 >nul && set"
    foreach ($line in $lines) {
        $i = $line.IndexOf('=')
        if ($i -gt 0) { [Environment]::SetEnvironmentVariable($line.Substring(0, $i), $line.Substring($i + 1)) }
    }
    if (-not (Get-Command cl.exe -ErrorAction SilentlyContinue)) { throw 'cl.exe not on PATH after vcvarsall.' }
}

function Invoke-Native([string] $Exe, [string[]] $Arguments) {
    & $Exe @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Exe failed with exit code $LASTEXITCODE" }
}

function Resolve-Wdk([string] $Preferred, [string] $LibArch, [string[]] $Defaults) {
    $candidates = @()
    if ($Preferred) { $candidates += $Preferred }
    $candidates += $Defaults
    $candidates += (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10')
    foreach ($c in $candidates) {
        if ($c -and (Test-Path (Join-Path $c "Lib\wdf\umdf\$LibArch\$UmdfVersion\WdfDriverStubUm.lib"))) {
            return (Resolve-Path $c).Path
        }
    }
    throw "WDK UMDF $UmdfVersion library for $LibArch not found. Pass -WdkRoot / -Arm64WdkRoot (folder with Lib\wdf)."
}

# Switches the environment from vcvarsall's x64 setup to the ARM64 cross tools: the ARM64 compiler and
# linker first on PATH (the x64-hosted DLLs they load stay on PATH), ARM64 libraries instead of x64 ones.
function Use-Arm64Tools {
    $root = $Arm64Msvc
    if (-not $root) { $root = 'D:\Tools\arm64\MSVC\VC\Tools\MSVC' }
    if (Test-Path (Join-Path $root 'bin\Hostx64\arm64\cl.exe')) { $msvc = $root }
    else { $msvc = @(Get-ChildItem $root -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending | Where-Object { Test-Path (Join-Path $_.FullName 'bin\Hostx64\arm64\cl.exe') } | ForEach-Object FullName)[0] }
    if (-not $msvc) { throw 'ARM64 cross compiler not found. Run tools\Get-Arm64BuildTools.ps1 or pass -Arm64Msvc.' }
    if (-not (Test-Path (Join-Path $msvc 'lib\arm64\libcmt.lib'))) { throw "No ARM64 static C runtime in $msvc\lib\arm64." }
    $env:PATH = (Join-Path $msvc 'bin\Hostx64\arm64') + ';' + (Join-Path $msvc 'bin\Hostx64\x64') + ';' + $env:PATH
    $libs = @((Join-Path $msvc 'lib\arm64'))
    foreach ($l in $env:LIB.Split(';')) {
        if (-not $l) { continue }
        if ($l -match '\\(um|ucrt)\\x64\\?$') { $libs += ($l -replace '\\x64(\\?)$', '\arm64$1') }   # Windows SDK
    }
    $env:LIB = $libs -join ';'
    $includes = @((Join-Path $msvc 'include')) + @($env:INCLUDE.Split(';') | Where-Object { $_ -and $_ -notmatch '\\VC\\Tools\\MSVC\\' })
    $env:INCLUDE = $includes -join ';'
    Step "ARM64 tools: $msvc"
}

$baseEnv = @{}
Import-VsEnvironment
foreach ($name in 'PATH', 'LIB', 'INCLUDE', 'LIBPATH') { $baseEnv[$name] = [Environment]::GetEnvironmentVariable($name) }

if ($Test) {
    Step 'Build FnRemap tests (AddressSanitizer)'
    $testOut = Join-Path $here 'out\tests'
    New-Item -ItemType Directory -Force $testOut | Out-Null
    $exe = Join-Path $testOut 'FnRemapTests.exe'
    Push-Location $testOut
    try {
        Invoke-Native 'cl.exe' @('/nologo', '/W4', '/WX', '/Zi', '/Od', '/MD', '/fsanitize=address',
            (Join-Path $here 'tests\FnRemapTests.c'), (Join-Path $here 'src\FnRemap.c'), "/Fe:$exe")
    }
    finally { Pop-Location }
    Step 'Run FnRemap tests'
    & $exe
    if ($LASTEXITCODE -ne 0) { throw "FnRemap tests failed (exit $LASTEXITCODE)." }

    Step 'Build BtHid tests (AddressSanitizer)'
    $btExe = Join-Path $testOut 'BtHidTests.exe'
    Push-Location $testOut
    try {
        Invoke-Native 'cl.exe' @('/nologo', '/W4', '/WX', '/Zi', '/Od', '/MD', '/fsanitize=address',
            (Join-Path $here 'tests\BtHidTests.c'), (Join-Path $here 'src\BtHid.c'), (Join-Path $here 'src\FnRemap.c'), "/Fe:$btExe")
    }
    finally { Pop-Location }
    Step 'Run BtHid tests'
    & $btExe
    if ($LASTEXITCODE -ne 0) { throw "BtHid tests failed (exit $LASTEXITCODE)." }
}

if ($Driver) {
    $hashes = [ordered]@{}
    foreach ($a in $Arch) {
        foreach ($name in $baseEnv.Keys) { [Environment]::SetEnvironmentVariable($name, $baseEnv[$name]) }
        if ($a -eq 'arm64') {
            Use-Arm64Tools
            $wdk = Resolve-Wdk $Arm64WdkRoot 'arm64' @('D:\Tools\arm64\WDK-ARM64\10.0.26100.6584\c')
            $headers = Resolve-Wdk $WdkRoot 'x64' @('D:\Tools\WDK\10.0.26100.6584\c')   # headers are the same for every CPU
        }
        else {
            $wdk = Resolve-Wdk $WdkRoot 'x64' @('D:\Tools\WDK\10.0.26100.6584\c')
            $headers = $wdk
        }
        if (-not (Test-Path (Join-Path $headers "Include\wdf\umdf\$UmdfVersion\wdf.h"))) { throw "UMDF $UmdfVersion headers not found under $headers." }
        Step "Build OrchardKeyboard.dll for $a (UMDF $UmdfVersion, WDK libraries at $wdk)"

        # hidport.h lives in the WDK's kernel-mode folder; copy just that header so no other km header
        # can shadow the user-mode ones.
        $kmInclude = @(Get-ChildItem (Join-Path $headers 'Include') -Directory | Where-Object Name -match '^10\.' |
                Sort-Object Name -Descending | ForEach-Object { Join-Path $_.FullName 'km' } | Where-Object { Test-Path (Join-Path $_ 'hidport.h') })[0]
        if (-not $kmInclude) { throw 'hidport.h not found in the WDK.' }
        $shim = Join-Path $here 'out\include'
        New-Item -ItemType Directory -Force $shim | Out-Null
        Copy-Item (Join-Path $kmInclude 'hidport.h') $shim -Force

        $out = Join-Path $here "out\$a"
        $obj = Join-Path $here "out\obj\$a"
        New-Item -ItemType Directory -Force $out, $obj | Out-Null
        Get-ChildItem $obj -Filter *.obj | Remove-Item -Force
        $minor = $UmdfVersion.Split('.')[1]
        $sources = 'Driver.c', 'Usb.c', 'Hid.c', 'Settings.c', 'Bluetooth.c', 'FnRemap.c', 'BtHid.c' | ForEach-Object { Join-Path $here "src\$_" }
        # 4201/4214/4324: nameless unions, bit fields and padding in the WDF headers (the WDK disables them too).
        $clArgs = @('/nologo', '/c', '/W4', '/WX', '/wd4201', '/wd4214', '/wd4324', '/O2', '/Zi', '/GS', '/guard:cf', '/MT', '/Gy',
            '/DUNICODE', '/D_UNICODE', '/DUMDF_USING_NTSTATUS', '/DUMDF_VERSION_MAJOR=2', "/DUMDF_VERSION_MINOR=$minor",
            '/D_WIN32_WINNT=0x0A00', '/DWINVER=0x0A00', '/DNTDDI_VERSION=0x0A000000',
            "/I$(Join-Path $headers "Include\wdf\umdf\$UmdfVersion")", "/I$shim",
            "/Fo$obj\", "/Fd$obj\OrchardKeyboard.pdb") + $sources
        Invoke-Native 'cl.exe' $clArgs

        $res = Join-Path $obj 'OrchardKeyboard.res'
        Invoke-Native 'rc.exe' @('/nologo', "/fo$res", (Join-Path $here 'src\OrchardKeyboard.rc'))

        $dll = Join-Path $out 'OrchardKeyboard.dll'
        $machine = if ($a -eq 'arm64') { 'ARM64' } else { 'X64' }
        $linkArgs = @('/nologo', '/DLL', "/MACHINE:$machine", "/OUT:$dll", "/PDB:$out\OrchardKeyboard.pdb", '/DEBUG:FULL', '/OPT:REF', '/OPT:ICF',
            '/guard:cf', '/DYNAMICBASE', '/NXCOMPAT', '/HIGHENTROPYVA', '/MANIFEST:NO',
            "/LIBPATH:$(Join-Path $wdk "Lib\wdf\umdf\$a\$UmdfVersion")",
            'WdfDriverStubUm.lib', 'mincore.lib', 'ntdll.lib', $res) + (Get-ChildItem $obj -Filter *.obj | ForEach-Object FullName)
        Invoke-Native 'link.exe' $linkArgs

        $headersText = & dumpbin.exe /nologo /headers $dll | Out-String
        $wantMachine = if ($a -eq 'arm64') { 'AA64 machine \(ARM64\)' } else { '8664 machine \(x64\)' }
        if ($headersText -notmatch $wantMachine) { throw "OrchardKeyboard.dll for $a has the wrong machine type." }
        $exports = & dumpbin.exe /nologo /exports $dll | Out-String
        if ($exports -notmatch 'FxDriverEntryUm') { throw 'OrchardKeyboard.dll does not export FxDriverEntryUm.' }
        $imports = & dumpbin.exe /nologo /dependents $dll | Out-String
        if ($imports -match '(?i)vcruntime|msvcp|ucrtbase') { throw "OrchardKeyboard.dll depends on a CRT DLL:`n$imports" }
        Step "Built $dll ($((Get-Item $dll).Length) bytes)"

        if ($UpdatePrebuilt) {
            $pre = Join-Path $here "prebuilt\$a"
            New-Item -ItemType Directory -Force $pre | Out-Null
            Copy-Item $dll $pre -Force
            $hashes["$a/OrchardKeyboard.dll"] = (Get-FileHash (Join-Path $pre 'OrchardKeyboard.dll') -Algorithm SHA256).Hash
        }
    }

    if ($UpdatePrebuilt) {
        $infVer = (Select-String -Path (Join-Path $here 'OrchardKeyboard.inf') -Pattern '^\s*DriverVer\s*=\s*(.+)$').Matches[0].Groups[1].Value.Trim()
        $manifest = [ordered]@{
            note        = 'Unsigned builds of src\ (build.ps1 -UpdatePrebuilt). Install-OrchardKeyboardDriver.ps1 checks the hash for this PC''s CPU, then signs the package with a per-PC certificate.'
            driverVer   = $infVer
            umdfVersion = $UmdfVersion
            files       = $hashes
        }
        $manifest | ConvertTo-Json | Set-Content (Join-Path $here 'prebuilt\package.json') -Encoding utf8
        foreach ($k in $hashes.Keys) { Step "Updated prebuilt\$k (SHA-256 $($hashes[$k]))" }
    }
}
