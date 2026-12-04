<#
.SYNOPSIS
    Builds and tests the Orchard Magic Mouse driver (UMDF 2 DLL) with the MSVC command-line tools.

.DESCRIPTION
    Developer script only. End users never need it: the install script signs the prebuilt DLL in
    prebuilt\x64 on their PC.

    -Test     builds tests\MagicMouseCoreTests.c against src\MagicMouseCore.c (AddressSanitizer) and runs
              it with tests\report-vectors.txt.
    -Driver   builds out\x64\OrchardMagicMouse.dll. Needs the WDK headers and libs: the WDK NuGet package
              unpacked anywhere (Microsoft.Windows.WDK.x64) or an installed WDK. Pass -WdkRoot or set
              ORCHARD_WDK_ROOT to the folder that contains Include\wdf and Lib\wdf.
    -UpdatePrebuilt  copies the DLL to prebuilt\x64 and records its SHA-256 in prebuilt\package.json.
    -LockFile  path of a lock file to hold exclusively (FileShare.None) for the whole build, waiting
              until it is free; for build machines that must run one build at a time.

    With no switch it does -Test and -Driver.

.EXAMPLE
    pwsh drivers/magicmouse/build.ps1 -Test
.EXAMPLE
    pwsh drivers/magicmouse/build.ps1 -WdkRoot D:\Tools\WDK\10.0.26100.6584\c -UpdatePrebuilt -LockFile D:\Tools\orchard-build.lock
#>
[CmdletBinding()]
param(
    [switch] $Test,
    [switch] $Driver,
    [switch] $UpdatePrebuilt,
    [string] $WdkRoot = $env:ORCHARD_WDK_ROOT,
    [string] $UmdfVersion = '2.15',
    [string] $LockFile = $env:ORCHARD_BUILD_LOCK,
    [int] $LockTimeoutMinutes = 60
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Test -and -not $Driver) { $Test = $true; $Driver = $true }
if ($UpdatePrebuilt) { $Driver = $true }

function Step([string] $Text) { Write-Host "==> $Text" -ForegroundColor Cyan }

$lock = $null
if ($LockFile) {
    $deadline = (Get-Date).AddMinutes($LockTimeoutMinutes)
    while ($null -eq $lock) {
        try {
            $lock = [System.IO.File]::Open($LockFile, 'OpenOrCreate', 'ReadWrite', 'None')
        } catch [System.IO.IOException] {
            if ((Get-Date) -gt $deadline) { throw "Build lock $LockFile still busy after $LockTimeoutMinutes minutes." }
            Start-Sleep -Seconds 5
        }
    }
    Step "Holding build lock $LockFile"
}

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

function Resolve-Wdk {
    $candidates = @()
    if ($WdkRoot) { $candidates += $WdkRoot }
    $candidates += 'D:\Tools\WDK\10.0.26100.6584\c'
    $candidates += (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10')
    foreach ($c in $candidates) {
        if ($c -and (Test-Path (Join-Path $c "Include\wdf\umdf\$UmdfVersion\wdf.h")) -and
            (Test-Path (Join-Path $c "Lib\wdf\umdf\x64\$UmdfVersion\WdfDriverStubUm.lib"))) {
            return (Resolve-Path $c).Path
        }
    }
    throw "WDK with UMDF $UmdfVersion headers not found. Pass -WdkRoot (folder with Include\wdf and Lib\wdf)."
}

try {
    Import-VsEnvironment
    $out = Join-Path $here 'out\x64'
    New-Item -ItemType Directory -Force $out | Out-Null

    if ($Test) {
        Step 'Build MagicMouseCore tests (AddressSanitizer)'
        $testOut = Join-Path $here 'out\tests'
        New-Item -ItemType Directory -Force $testOut | Out-Null
        $exe = Join-Path $testOut 'MagicMouseCoreTests.exe'
        Push-Location $testOut
        try {
            Invoke-Native 'cl.exe' @('/nologo', '/W4', '/WX', '/Zi', '/Od', '/MD', '/fsanitize=address',
                '/D_CRT_SECURE_NO_WARNINGS',
                (Join-Path $here 'tests\MagicMouseCoreTests.c'), (Join-Path $here 'src\MagicMouseCore.c'), "/Fe:$exe")
            # The core must also build warning-free as optimised code, the way the driver uses it.
            Invoke-Native 'cl.exe' @('/nologo', '/c', '/W4', '/WX', '/O2', '/kernel', (Join-Path $here 'src\MagicMouseCore.c'),
                "/Fo$(Join-Path $testOut 'MagicMouseCore.kernel.obj')")
        }
        finally { Pop-Location }
        Step 'Run MagicMouseCore tests'
        & $exe (Join-Path $here 'tests\report-vectors.txt')
        if ($LASTEXITCODE -ne 0) { throw "MagicMouseCore tests failed (exit $LASTEXITCODE)." }
    }

    if ($Driver) {
        $wdk = Resolve-Wdk
        Step "Build OrchardMagicMouse.dll (UMDF $UmdfVersion, WDK at $wdk)"

        # hidport.h lives in the WDK's kernel-mode folder; copy just that header so no other km header
        # can shadow the user-mode ones.
        $kmInclude = @(Get-ChildItem (Join-Path $wdk 'Include') -Directory | Where-Object Name -match '^10\.' |
                Sort-Object Name -Descending | ForEach-Object { Join-Path $_.FullName 'km' } | Where-Object { Test-Path (Join-Path $_ 'hidport.h') })[0]
        if (-not $kmInclude) { throw 'hidport.h not found in the WDK.' }
        $shim = Join-Path $here 'out\include'
        New-Item -ItemType Directory -Force $shim | Out-Null
        Copy-Item (Join-Path $kmInclude 'hidport.h') $shim -Force

        $obj = Join-Path $here 'out\obj'
        if (Test-Path $obj) { Remove-Item $obj -Recurse -Force }
        New-Item -ItemType Directory -Force $obj | Out-Null
        $minor = $UmdfVersion.Split('.')[1]
        $sources = 'Driver.c', 'Usb.c', 'Hid.c', 'Settings.c', 'MagicMouseCore.c' | ForEach-Object { Join-Path $here "src\$_" }
        # 4201/4214/4324: nameless unions, bit fields and padding in the WDF headers (the WDK disables them too).
        $clArgs = @('/nologo', '/c', '/W4', '/WX', '/wd4201', '/wd4214', '/wd4324', '/O2', '/Zi', '/GS', '/guard:cf', '/MT', '/Gy',
            '/DUNICODE', '/D_UNICODE', '/DUMDF_USING_NTSTATUS', '/DUMDF_VERSION_MAJOR=2', "/DUMDF_VERSION_MINOR=$minor",
            '/D_WIN32_WINNT=0x0A00', '/DWINVER=0x0A00', '/DNTDDI_VERSION=0x0A000000',
            "/I$(Join-Path $wdk "Include\wdf\umdf\$UmdfVersion")", "/I$shim",
            "/Fo$obj\", "/Fd$obj\OrchardMagicMouse.pdb") + $sources
        Invoke-Native 'cl.exe' $clArgs

        $res = Join-Path $obj 'OrchardMagicMouse.res'
        Invoke-Native 'rc.exe' @('/nologo', "/fo$res", (Join-Path $here 'src\OrchardMagicMouse.rc'))

        $dll = Join-Path $out 'OrchardMagicMouse.dll'
        $linkArgs = @('/nologo', '/DLL', "/OUT:$dll", "/PDB:$out\OrchardMagicMouse.pdb", '/DEBUG:FULL', '/OPT:REF', '/OPT:ICF',
            '/guard:cf', '/DYNAMICBASE', '/NXCOMPAT', '/HIGHENTROPYVA', '/MANIFEST:NO',
            "/LIBPATH:$(Join-Path $wdk "Lib\wdf\umdf\x64\$UmdfVersion")",
            'WdfDriverStubUm.lib', 'mincore.lib', 'ntdll.lib', $res) + (Get-ChildItem $obj -Filter *.obj | ForEach-Object FullName)
        Invoke-Native 'link.exe' $linkArgs

        $exports = & dumpbin.exe /nologo /exports $dll | Out-String
        if ($exports -notmatch 'FxDriverEntryUm') { throw 'OrchardMagicMouse.dll does not export FxDriverEntryUm.' }
        $imports = & dumpbin.exe /nologo /dependents $dll | Out-String
        if ($imports -match '(?i)vcruntime|msvcp|ucrtbase') { throw "OrchardMagicMouse.dll depends on a CRT DLL:`n$imports" }
        Step "Built $dll ($((Get-Item $dll).Length) bytes)"

        if ($UpdatePrebuilt) {
            $pre = Join-Path $here 'prebuilt\x64'
            New-Item -ItemType Directory -Force $pre | Out-Null
            Copy-Item $dll $pre -Force
            $hash = (Get-FileHash (Join-Path $pre 'OrchardMagicMouse.dll') -Algorithm SHA256).Hash
            $infVer = (Select-String -Path (Join-Path $here 'OrchardMagicMouse.inf') -Pattern '^\s*DriverVer\s*=\s*(.+)$').Matches[0].Groups[1].Value.Trim()
            $manifest = [ordered]@{
                note        = 'Unsigned build of src\ (build.ps1 -UpdatePrebuilt). Install-OrchardMagicMouseDriver.ps1 checks this hash, then signs the package with a per-PC certificate.'
                driverVer   = $infVer
                umdfVersion = $UmdfVersion
                files       = [ordered]@{ 'x64/OrchardMagicMouse.dll' = $hash }
            }
            $manifest | ConvertTo-Json | Set-Content (Join-Path $here 'prebuilt\package.json') -Encoding utf8
            Step "Updated prebuilt\x64\OrchardMagicMouse.dll (SHA-256 $hash)"
        }
    }
}
finally {
    if ($lock) { $lock.Dispose(); Step 'Released build lock' }
}
