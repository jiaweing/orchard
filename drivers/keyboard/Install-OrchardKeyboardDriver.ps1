<#
.SYNOPSIS
    Installs the Orchard keyboard driver for the Apple Magic Keyboard (USB-C 2024, A3203, PID 0x0320)
    so the Fn/globe key works on Windows (as Left Ctrl by default). Reverts by itself unless you confirm
    from the Apple keyboard within 90 seconds.

.DESCRIPTION
    Run elevated, with the keyboard connected by a USB-C data cable. The script:

      1. checks Windows 11 x64, the keyboard, and conflicting keyboard drivers;
      2. checks the prebuilt OrchardKeyboard.dll against prebuilt\package.json (SHA-256);
      3. signs the driver package on this PC: creates a self-signed code-signing certificate, adds it to
         LocalMachine\Root and TrustedPublisher, signs the DLL and a catalog made with New-FileCatalog,
         then DELETES the private key (and checks the key file is gone), so nothing else can ever be
         signed with it. No WDK, no test signing, no Secure Boot or BCD change;
      4. arms a safety net: a SYSTEM scheduled task that removes everything again in 10 minutes and at
         the next start-up, unless you confirm;
      5. installs with pnputil /add-driver /install (and binds this keyboard's MI_01 interface if Windows
         keeps its own driver), then checks the device runs on the new driver;
      6. waits up to 90 seconds for you to hold globe and press K on the Apple keyboard. It watches only
         for that one combination from that one keyboard (Raw Input), and records no keys.
         Seen: the safety net is removed and the driver stays. Not seen: everything is removed again.

    Uninstall any time with Uninstall-OrchardKeyboardDriver.ps1.

    Works in Windows PowerShell 5.1 and PowerShell 7 (64-bit).

.PARAMETER FnMapping
    What globe/Fn becomes: LeftCtrl (default), F24 (for Orchard's "treat F24 as Fn" layer) or None.
    Stored as FnMapping under HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\
    OrchardKeyboard\Parameters; the driver picks up changes without a restart.

.PARAMETER ConfirmSeconds
    Time allowed for the confirmation key press (default 90).

.PARAMETER Force
    Install even if another keyboard driver or filter is bound to the keyboard. Not recommended.

.EXAMPLE
    Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File "D:\Code\orchard\drivers\keyboard\Install-OrchardKeyboardDriver.ps1"'

.NOTES
    Exit codes: 0 installed and confirmed; 1 failure (reverted if anything was installed); 2 package
    hash mismatch; 3 signing failed; 4 conflicting driver found; 5 unsupported Windows or CPU;
    6 administrator rights needed; 8 keyboard not connected over USB; 9 Windows did not start the
    driver (reverted); 10 not confirmed in time (reverted).
#>
[CmdletBinding()]
param(
    [ValidateSet('LeftCtrl', 'F24', 'None')]
    [string] $FnMapping = 'LeftCtrl',
    [ValidateRange(30, 600)]
    [int] $ConfirmSeconds = 90,
    [switch] $Force,
    [string] $StateDir = (Join-Path $env:ProgramData 'Orchard\keyboard-driver')
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$HardwareIds = @('USB\VID_05AC&PID_0320&MI_01')   # keep in step with OrchardKeyboard.inf
$CertSubject = 'CN=Orchard Keyboard Driver (this PC only)'
$TaskName = 'Orchard keyboard driver safety revert'
$ParametersKey = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardKeyboard\Parameters'

$script:LogFile = $null
function Write-Log([string] $Message, [string] $Level = 'info') {
    $line = '{0:HH:mm:ss} {1}' -f (Get-Date), $Message
    if ($script:LogFile) { Add-Content -Path $script:LogFile -Value $line -Encoding UTF8 }
    switch ($Level) {
        'warn' { Write-Host "[Orchard keyboard] $Message" -ForegroundColor Yellow }
        'ok' { Write-Host "[Orchard keyboard] $Message" -ForegroundColor Green }
        'big' { Write-Host ''; Write-Host $Message -ForegroundColor Cyan; Write-Host '' }
        default { Write-Host "[Orchard keyboard] $Message" }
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
function Get-AppleKeyboardInterfaces {
    @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object {
            $id = $_.InstanceId
            @($HardwareIds | Where-Object { $id.StartsWith($_ + '\', [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
        })
}
# Driver Store packages built from OrchardKeyboard.inf (published as oemNN.inf), language-independent.
function Get-OrchardPackages {
    @(Get-ChildItem (Join-Path $env:SystemRoot 'INF') -Filter 'oem*.inf' -ErrorAction SilentlyContinue | Where-Object {
            Select-String -LiteralPath $_.FullName -Pattern '^\s*CatalogFile\s*=\s*OrchardKeyboard\.cat\s*$' -Quiet
        } | ForEach-Object Name)
}

# ---------------------------------------------------------------------------------------------
# Raw Input confirmation probe and the forced-bind helper (C#, compiled in memory)
# ---------------------------------------------------------------------------------------------
$nativeSource = @'
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.IO;

namespace OrchardKeyboardSetup
{
    // Builds a driver catalog with Windows' own MakeCat engine (wintrust.dll CryptCATCDF*, the API that
    // makecat.exe and New-FileCatalog use), laid out like the WDK's Inf2Cat output: SHA-256 member
    // hashes (Authenticode hash for PE files) with OSAttr and File attributes on every member.
    public static class CatalogBuilder
    {
        delegate void ParseError(uint area, uint localError, [MarshalAs(UnmanagedType.LPWStr)] string line);

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CryptCATCDFOpen(string path, ParseError onError);
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CryptCATCDFEnumMembersByCDFTagEx(IntPtr cdf, IntPtr prevTag, ParseError onError, ref IntPtr member, bool continueOnError, IntPtr reserved);
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CryptCATCDFEnumAttributesWithCDFTag(IntPtr cdf, IntPtr memberTag, IntPtr member, IntPtr prevAttr, ParseError onError);
        [DllImport("wintrust.dll", SetLastError = true)]
        static extern IntPtr CryptCATCDFEnumCatAttributes(IntPtr cdf, IntPtr prevAttr, ParseError onError);
        [DllImport("wintrust.dll", SetLastError = true)]
        static extern bool CryptCATCDFClose(IntPtr cdf);

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CryptCATOpen(string path, uint openFlags, IntPtr prov, uint version, uint encoding);
        [DllImport("wintrust.dll", SetLastError = true)]
        static extern bool CryptCATClose(IntPtr cat);
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CryptCATGetMemberInfo(IntPtr cat, string tag);
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CryptCATAdminAcquireContext2(out IntPtr admin, IntPtr subsystem, string hashAlgorithm, IntPtr policy, uint flags);
        [DllImport("wintrust.dll", SetLastError = true)]
        static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr admin, IntPtr file, ref uint size, byte[] hash, uint flags);
        [DllImport("wintrust.dll", SetLastError = true)]
        static extern bool CryptCATAdminReleaseContext(IntPtr admin, uint flags);

        const uint CRYPTCAT_OPEN_EXISTING = 0x2, CRYPTCAT_VERSION_2 = 2, ENCODING = 0x00010001;

        // Returns "" on success, otherwise what the MakeCat engine complained about.
        public static string Create(string catalogPath, string[] files, string osAttr)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(catalogPath));
            string cdf = Path.Combine(dir, Path.GetFileNameWithoutExtension(catalogPath) + ".cdf");
            var sb = new StringBuilder();
            sb.AppendLine("[CatalogHeader]");
            sb.AppendLine("Name=" + Path.GetFullPath(catalogPath));
            sb.AppendLine("PublicVersion=0x0000001");
            sb.AppendLine("EncodingType=0x00010001");
            sb.AppendLine("CatalogVersion=2");
            sb.AppendLine("HashAlgorithms=SHA256");
            sb.AppendLine("CATATTR1=0x10010001:OSAttr:" + osAttr);
            sb.AppendLine("[CatalogFiles]");
            foreach (string f in files)
            {
                string name = Path.GetFileName(f);
                sb.AppendLine("<HASH>" + name + "=" + Path.GetFullPath(f));
                sb.AppendLine("<HASH>" + name + "ATTR1=0x10010001:OSAttr:" + osAttr);
                sb.AppendLine("<HASH>" + name + "ATTR2=0x10010001:File:" + name.ToLowerInvariant());
            }
            File.WriteAllText(cdf, sb.ToString(), Encoding.ASCII);

            var errors = new List<string>();
            ParseError onError = (area, code, line) => errors.Add(string.Format("area {0} error 0x{1:X8}: {2}", area, code, line));
            IntPtr handle = CryptCATCDFOpen(cdf, onError);
            if (handle == IntPtr.Zero)
            {
                errors.Add("CryptCATCDFOpen failed, Win32 error " + Marshal.GetLastWin32Error());
            }
            else
            {
                // Catalog attributes, then each member and its attributes (what makecat.exe does).
                IntPtr attr = IntPtr.Zero;
                while ((attr = CryptCATCDFEnumCatAttributes(handle, attr, onError)) != IntPtr.Zero) { }
                IntPtr member = IntPtr.Zero;
                IntPtr tag = IntPtr.Zero;
                while ((tag = CryptCATCDFEnumMembersByCDFTagEx(handle, tag, onError, ref member, true, IntPtr.Zero)) != IntPtr.Zero)
                {
                    IntPtr memberAttr = IntPtr.Zero;
                    while ((memberAttr = CryptCATCDFEnumAttributesWithCDFTag(handle, tag, member, memberAttr, onError)) != IntPtr.Zero) { }
                }
                if (!CryptCATCDFClose(handle)) errors.Add("CryptCATCDFClose failed, Win32 error " + Marshal.GetLastWin32Error());
            }
            GC.KeepAlive(onError);
            try { File.Delete(cdf); } catch { }
            if (!File.Exists(catalogPath)) errors.Add("No catalog was written.");
            return string.Join("; ", errors.ToArray());
        }

        // True if the catalog holds this file's SHA-256 hash (the lookup Windows does when it verifies).
        public static bool Contains(string catalogPath, string file)
        {
            IntPtr admin;
            if (!CryptCATAdminAcquireContext2(out admin, IntPtr.Zero, "SHA256", IntPtr.Zero, 0)) return false;
            string tag;
            try
            {
                using (var fs = File.OpenRead(file))
                {
                    IntPtr h = fs.SafeFileHandle.DangerousGetHandle();
                    uint size = 0;
                    CryptCATAdminCalcHashFromFileHandle2(admin, h, ref size, null, 0);
                    var hash = new byte[size];
                    if (!CryptCATAdminCalcHashFromFileHandle2(admin, h, ref size, hash, 0)) return false;
                    tag = BitConverter.ToString(hash).Replace("-", "");
                }
            }
            finally { CryptCATAdminReleaseContext(admin, 0); }

            IntPtr cat = CryptCATOpen(catalogPath, CRYPTCAT_OPEN_EXISTING, IntPtr.Zero, CRYPTCAT_VERSION_2, ENCODING);
            if (cat == IntPtr.Zero || cat == new IntPtr(-1)) return false;
            try { return CryptCATGetMemberInfo(cat, tag) != IntPtr.Zero; }
            finally { CryptCATClose(cat); }
        }
    }

    public static class Binder
    {
        [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr hwnd, string hardwareId, string infPath, uint flags, out bool reboot);
        const uint INSTALLFLAG_FORCE = 1;

        // Installs infPath on every present device whose hardware ID is hardwareId, even if Windows
        // ranks its own driver higher. Returns 0 or the Win32 error.
        public static int ForceInstall(string hardwareId, string infPath, out bool reboot)
        {
            if (UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, hardwareId, infPath, INSTALLFLAG_FORCE, out reboot)) return 0;
            return Marshal.GetLastWin32Error();
        }
    }

    // Waits for Left Ctrl + K from one keyboard (matched by its Raw Input device name). It keeps no
    // record of keys: it only tracks whether that keyboard's Left Ctrl is down.
    public sealed class ConfirmProbe
    {
        public bool LeftCtrlDown;
        public bool Confirmed;
        public bool SawAnyKey;
        public bool SawCtrl;

        // flags: RI_KEY_BREAK = 1, RI_KEY_E0 = 2. Left Ctrl = make code 0x1D without E0; K = 0x25.
        public bool Accept(bool fromTarget, ushort makeCode, ushort flags)
        {
            if (!fromTarget || Confirmed) return Confirmed;
            bool up = (flags & 1) != 0;
            bool e0 = (flags & 2) != 0;
            SawAnyKey = true;
            if (makeCode == 0x1D && !e0) { LeftCtrlDown = !up; if (!up) SawCtrl = true; }
            else if (makeCode == 0x25 && !e0 && !up && LeftCtrlDown) Confirmed = true;
            return Confirmed;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RAWINPUTDEVICE { public ushort UsagePage; public ushort Usage; public uint Flags; public IntPtr Target; }
        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public int x; public int y; }
        delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WNDCLASSEX
        {
            public uint cbSize; public uint style; public WndProc lpfnWndProc; public int cbClsExtra; public int cbWndExtra;
            public IntPtr hInstance; public IntPtr hIcon; public IntPtr hCursor; public IntPtr hbrBackground;
            public string lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
        }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WNDCLASSEX wc);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool UnregisterClassW(string cls, IntPtr inst);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
        [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr raw, uint command, IntPtr data, ref uint size, uint headerSize);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint GetRawInputDeviceInfoW(IntPtr device, uint command, StringBuilder data, ref uint size);
        [DllImport("user32.dll")] static extern bool PeekMessageW(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG msg);
        [DllImport("user32.dll")] static extern uint MsgWaitForMultipleObjects(uint count, IntPtr handles, bool waitAll, uint ms, uint mask);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string name);

        const uint WM_INPUT = 0x00FF, RID_INPUT = 0x10000003, RIDI_DEVICENAME = 0x20000007, RIM_TYPEKEYBOARD = 1;
        const uint RIDEV_INPUTSINK = 0x100, RIDEV_REMOVE = 0x1, PM_REMOVE = 1, QS_ALLINPUT = 0x04FF;

        Regex target;
        WndProc proc;
        System.Collections.Generic.Dictionary<IntPtr, bool> deviceCache = new System.Collections.Generic.Dictionary<IntPtr, bool>();

        bool IsTarget(IntPtr device)
        {
            bool known;
            if (device == IntPtr.Zero) return false; // injected input (SendInput) never counts
            if (deviceCache.TryGetValue(device, out known)) return known;
            uint size = 0;
            GetRawInputDeviceInfoW(device, RIDI_DEVICENAME, null, ref size);
            var sb = new StringBuilder((int)size + 1);
            GetRawInputDeviceInfoW(device, RIDI_DEVICENAME, sb, ref size);
            known = target.IsMatch(sb.ToString());
            deviceCache[device] = known;
            return known;
        }

        IntPtr OnMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_INPUT)
            {
                uint headerSize = (uint)(8 + 2 * IntPtr.Size);
                uint size = 0;
                GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, headerSize);
                if (size >= headerSize + 16)
                {
                    IntPtr buf = Marshal.AllocHGlobal((int)size);
                    try
                    {
                        if (GetRawInputData(lParam, RID_INPUT, buf, ref size, headerSize) == size &&
                            (uint)Marshal.ReadInt32(buf, 0) == RIM_TYPEKEYBOARD)
                        {
                            IntPtr device = Marshal.ReadIntPtr(buf, 8);
                            ushort makeCode = (ushort)Marshal.ReadInt16(buf, (int)headerSize);
                            ushort flags = (ushort)Marshal.ReadInt16(buf, (int)headerSize + 2);
                            bool sawKey = SawAnyKey, sawCtrl = SawCtrl;
                            Accept(IsTarget(device), makeCode, flags);
                            if (!sawKey && SawAnyKey) Console.WriteLine("    ... typing from the Apple keyboard detected");
                            if (!sawCtrl && SawCtrl) Console.WriteLine("    ... globe (as Left Ctrl) detected - now press K while holding it");
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        // 0 = confirmed, 1 = timed out, 2 = Raw Input could not be set up.
        public int Run(int seconds, string devicePattern)
        {
            target = new Regex(devicePattern, RegexOptions.IgnoreCase);
            proc = OnMessage;
            IntPtr inst = GetModuleHandleW(null);
            string cls = "OrchardKeyboardConfirm" + Guid.NewGuid().ToString("N");
            var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX)), lpfnWndProc = proc, hInstance = inst, lpszClassName = cls };
            if (RegisterClassExW(ref wc) == 0) return 2;
            IntPtr hwnd = CreateWindowExW(0, cls, "Orchard keyboard confirmation", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) { UnregisterClassW(cls, inst); return 2; }
            var rid = new[] { new RAWINPUTDEVICE { UsagePage = 1, Usage = 6, Flags = RIDEV_INPUTSINK, Target = hwnd } };
            try
            {
                if (!RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)))) return 2;
                DateTime end = DateTime.UtcNow.AddSeconds(seconds);
                int lastShown = -1;
                while (!Confirmed)
                {
                    double left = (end - DateTime.UtcNow).TotalSeconds;
                    if (left <= 0) break;
                    int whole = (int)Math.Ceiling(left);
                    if (whole % 10 == 0 && whole != lastShown) { Console.WriteLine("    " + whole + " s left"); lastShown = whole; }
                    MsgWaitForMultipleObjects(0, IntPtr.Zero, false, (uint)Math.Min(250, Math.Max(1, left * 1000)), QS_ALLINPUT);
                    MSG m;
                    while (PeekMessageW(out m, IntPtr.Zero, 0, 0, PM_REMOVE)) { TranslateMessage(ref m); DispatchMessageW(ref m); }
                }
                return Confirmed ? 0 : 1;
            }
            finally
            {
                rid[0].Flags = RIDEV_REMOVE; rid[0].Target = IntPtr.Zero;
                RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
                DestroyWindow(hwnd);
                UnregisterClassW(cls, inst);
                deviceCache.Clear();
            }
        }
    }
}
'@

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
Write-Log "Orchard keyboard driver install, FnMapping=$FnMapping"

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
$inf = Join-Path $here 'OrchardKeyboard.inf'
$dll = Join-Path $here 'prebuilt\x64\OrchardKeyboard.dll'
$manifestPath = Join-Path $here 'prebuilt\package.json'
$uninstallScript = Join-Path $here 'Uninstall-OrchardKeyboardDriver.ps1'
foreach ($f in @($inf, $dll, $manifestPath, $uninstallScript)) {
    if (-not (Test-Path -LiteralPath $f)) { Exit-With 1 "Missing file: $f" }
}
$manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
$expected = "$($manifest.files.'x64/OrchardKeyboard.dll')".ToUpperInvariant()

# Keyboard on USB.
$devices = Get-AppleKeyboardInterfaces
if ($devices.Count -eq 0) {
    Exit-With 8 'Connect the Magic Keyboard with a USB-C data cable first (it was not found on USB). Over Bluetooth this driver does nothing yet.'
}
foreach ($d in $devices) {
    Write-Log ("Keyboard interface {0}: status {1}, driver {2} ({3}), service {4}" -f $d.InstanceId, $d.Status,
        (Get-DevProp $d.InstanceId 'DEVPKEY_Device_DriverInfPath'), (Get-DevProp $d.InstanceId 'DEVPKEY_Device_DriverProvider'),
        (Get-DevProp $d.InstanceId 'DEVPKEY_Device_Service'))
}

# An earlier Orchard install: remove it cleanly first (new certificate each time).
if ((Get-OrchardPackages).Count -gt 0) {
    Write-Log 'An earlier Orchard keyboard driver is installed; removing it first.'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $uninstallScript -StateDir $StateDir -KeepLogs | ForEach-Object { Write-Log "  $_" }
    $devices = Get-AppleKeyboardInterfaces
}

# Conflicts: anything but Windows' own input.inf, or extra filters on the keyboard interface.
$conflicts = New-Object System.Collections.Generic.List[string]
foreach ($d in $devices) {
    $infPath = Get-DevProp $d.InstanceId 'DEVPKEY_Device_DriverInfPath'
    if ($infPath -and $infPath -ne 'input.inf') { $conflicts.Add("$($d.InstanceId) uses $infPath ($(Get-DevProp $d.InstanceId 'DEVPKEY_Device_DriverProvider'))") }
    foreach ($k in 'DEVPKEY_Device_LowerFilters', 'DEVPKEY_Device_UpperFilters') {
        $filters = @(Get-DevProp $d.InstanceId $k) | Where-Object { $_ }
        if ($filters.Count -gt 0) { $conflicts.Add("$($d.InstanceId) has filter driver(s): $($filters -join ', ')") }
    }
}
if ($conflicts.Count -gt 0) {
    $conflicts | ForEach-Object { Write-Log $_ 'warn' }
    if (-not $Force) { Exit-With 4 'Another keyboard driver is bound to the Magic Keyboard. Remove it first (or re-run with -Force).' }
    Write-Log '-Force: continuing despite the above.' 'warn'
}

Add-Type -TypeDefinition $nativeSource -Language CSharp

# ---------------------------------------------------------------------------------------------
# 2. Copy the package to an admin-only folder and check the DLL hash there
# ---------------------------------------------------------------------------------------------
$stage = Join-Path $env:SystemRoot ('Temp\orchard-keyboard-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
$installed = $false
$confirmed = $false
$exitCode = 1
$exitMessage = 'Install failed.'
$certThumbprint = $null

function Invoke-Revert([string] $Why) {
    Write-Log "Reverting: $Why" 'warn'
    $revertScript = Join-Path $StateDir 'Uninstall-OrchardKeyboardDriver.ps1'
    if (-not (Test-Path -LiteralPath $revertScript)) { $revertScript = $uninstallScript }
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $revertScript -StateDir $StateDir -KeepLogs 2>&1 |
        ForEach-Object { Write-Log "  $_" }
    if ($LASTEXITCODE -eq 0) { Write-Log 'Reverted to Windows'' own keyboard driver.' 'ok' }
    else { Write-Log "Revert script exit code $LASTEXITCODE. The safety task will try again at the next start-up." 'warn' }
}

function Write-WindowsReason([string] $InstanceId) {
    # Everything Windows recorded about why the device or package failed; no key data involved.
    if ($InstanceId) {
        $problemStatus = Get-DevProp $InstanceId 'DEVPKEY_Device_ProblemStatus'   # NTSTATUS, may be negative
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
        $tail | Where-Object { $_ -match '(?i)orchardkeyboard|!!!|signer|signature|rank:|catalog' } | Select-Object -Last 40 |
            ForEach-Object { Write-Log "  [setupapi] $($_.Trim())" 'warn' }
    }
}

try {
    Copy-Item -LiteralPath $inf -Destination $stage
    Copy-Item -LiteralPath $dll -Destination $stage
    $stagedDll = Join-Path $stage 'OrchardKeyboard.dll'
    $stagedInf = Join-Path $stage 'OrchardKeyboard.inf'
    $actual = (Get-FileHash -LiteralPath $stagedDll -Algorithm SHA256).Hash
    if ($actual -ne $expected) {
        $exitCode = 2; $exitMessage = "OrchardKeyboard.dll SHA-256 is $actual, expected $expected. Nothing was installed."
        throw $exitMessage
    }
    Write-Log "Package checked (DLL SHA-256 $actual)."

    # -----------------------------------------------------------------------------------------
    # 3. Sign on this PC: per-PC certificate, trust it, sign, delete the private key
    # -----------------------------------------------------------------------------------------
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
            confirmed = $false; certThumbprint = $certThumbprint; fnMapping = $FnMapping
            startedUtc = (Get-Date).ToUniversalTime().ToString('o'); publishedName = $null
        }
        # Delete before writing, so the files get the folder's admin-only permissions (a file planted
        # earlier would keep its own).
        foreach ($name in 'Uninstall-OrchardKeyboardDriver.ps1', 'state.json') {
            Remove-Item -LiteralPath (Join-Path $StateDir $name) -Force -ErrorAction SilentlyContinue
        }
        Copy-Item -LiteralPath $uninstallScript -Destination (Join-Path $StateDir 'Uninstall-OrchardKeyboardDriver.ps1')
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

        # Catalog: Windows' own MakeCat engine (wintrust.dll), laid out like the WDK's Inf2Cat output
        # (SHA-256 hashes, OSAttr 2:10.0 and File on each member). New-FileCatalog, which drives the same
        # engine but writes no OSAttr, is the fallback.
        $cat = Join-Path $stage 'OrchardKeyboard.cat'
        $catErrors = [OrchardKeyboardSetup.CatalogBuilder]::Create($cat, [string[]]@($stagedInf, $stagedDll), '2:10.0')
        if ($catErrors) {
            Write-Log "MakeCat engine: $catErrors. Falling back to New-FileCatalog." 'warn'
            Remove-Item -LiteralPath $cat -Force -ErrorAction SilentlyContinue
            New-FileCatalog -Path $stagedInf, $stagedDll -CatalogFilePath $cat -CatalogVersion 2.0 | Out-Null
        }
        $sig = Set-AuthenticodeSignature -FilePath $cat -Certificate $cert -HashAlgorithm SHA256
        if ($sig.Status -ne 'Valid') { throw "Signing the catalog gave status $($sig.Status): $($sig.StatusMessage)" }
        foreach ($f in $stagedInf, $stagedDll) {
            if (-not [OrchardKeyboardSetup.CatalogBuilder]::Contains($cat, $f)) { throw "The catalog does not hold the hash of $(Split-Path -Leaf $f)." }
        }
        Write-Log 'Signed OrchardKeyboard.dll and OrchardKeyboard.cat (SHA-256); catalog holds both file hashes.'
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
    # 4. Mapping value and the safety net
    # -----------------------------------------------------------------------------------------
    $exitCode = 1; $exitMessage = 'Install failed.'
    if (-not (Test-Path $ParametersKey)) { New-Item -Path $ParametersKey -Force | Out-Null }
    New-ItemProperty -Path $ParametersKey -Name FnMapping -PropertyType String -Value $FnMapping -Force | Out-Null

    $action = New-ScheduledTaskAction -Execute (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') `
        -Argument ('-NoProfile -ExecutionPolicy Bypass -File "{0}" -IfNotConfirmed -StateDir "{1}" -KeepLogs' -f (Join-Path $StateDir 'Uninstall-OrchardKeyboardDriver.ps1'), $StateDir)
    $triggers = @((New-ScheduledTaskTrigger -AtStartup), (New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(10)))
    $principal = New-ScheduledTaskPrincipal -UserId 'S-1-5-18' -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 15)
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $triggers -Principal $principal -Settings $settings `
        -Description 'Removes the Orchard keyboard driver unless its install was confirmed from the keyboard.' -Force | Out-Null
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

    $devices = Get-AppleKeyboardInterfaces
    $notOurs = @($devices | Where-Object { (Get-DevProp $_.InstanceId 'DEVPKEY_Device_DriverInfPath') -ne $publishedName })
    if ($notOurs.Count -gt 0) {
        # Windows may rank its own signed driver above a package signed by a local certificate. Bind
        # this keyboard's interface to the package explicitly (same as Device Manager's "Have Disk").
        foreach ($hwid in $HardwareIds) {
            $reboot = $false
            $err = [OrchardKeyboardSetup.Binder]::ForceInstall($hwid, $stagedInf, [ref] $reboot)
            Write-Log ("Bind {0} to {1}: {2}{3}" -f $hwid, $publishedName, $(if ($err -eq 0) { 'done' } else { 'Win32 error 0x{0:X8}' -f $err }), $(if ($reboot) { ' (restart needed)' } else { '' }))
        }
    }

    $deadline = (Get-Date).AddSeconds(45)
    $ready = $false
    $iface = $null
    do {
        Start-Sleep -Milliseconds 750
        $devices = Get-AppleKeyboardInterfaces
        $iface = @($devices | Where-Object { (Get-DevProp $_.InstanceId 'DEVPKEY_Device_DriverInfPath') -eq $publishedName })[0]
        if ($iface -and $iface.Status -eq 'OK') {
            # The keyboard collection HIDClass creates on top of the new driver must be running too.
            $children = @(Get-PnpDevice -PresentOnly -Class Keyboard -ErrorAction SilentlyContinue | Where-Object {
                    $_.Status -eq 'OK' -and (Get-DevProp $_.InstanceId 'DEVPKEY_Device_Parent') -eq $iface.InstanceId })
            $ready = $children.Count -gt 0
        }
    } while (-not $ready -and (Get-Date) -lt $deadline)

    if (-not $ready) {
        $exitCode = 9
        $exitMessage = 'Windows did not start the keyboard on the new driver within 45 seconds.'
        Write-WindowsReason $(if ($iface) { $iface.InstanceId } else { @($devices)[0].InstanceId })
        throw $exitMessage
    }
    Write-Log ("Running: {0} on {1}, service {2}, keyboard child OK." -f $iface.InstanceId, $publishedName, (Get-DevProp $iface.InstanceId 'DEVPKEY_Device_Service')) 'ok'
    $state.publishedName = $publishedName
    $state | ConvertTo-Json | Set-Content -Path (Join-Path $StateDir 'state.json') -Encoding UTF8

    # What the driver found in the keyboard's report descriptor (written by the driver; no key data).
    $diag = Get-ChildItem "HKLM:\SYSTEM\CurrentControlSet\Enum\$($iface.InstanceId)" -Recurse -ErrorAction SilentlyContinue |
        ForEach-Object { Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue } |
        Where-Object { $_.PSObject.Properties['OrchardFnLayout'] } | Select-Object -First 1
    if ($diag) { Write-Log "Driver found: $($diag.OrchardFnLayout)" } else { Write-Log 'Driver diagnostics not found in the registry (not fatal).' 'warn' }

    # -----------------------------------------------------------------------------------------
    # 6. Confirmation from the Apple keyboard itself
    # -----------------------------------------------------------------------------------------
    $exitCode = 10; $exitMessage = "Not confirmed within $ConfirmSeconds seconds."
    $combo = switch ($FnMapping) { 'LeftCtrl' { 'hold the globe key and press K' } default { 'hold Left Ctrl (control) and press K' } }
    Write-Log ("CONFIRM ON THE APPLE KEYBOARD: $combo, within $ConfirmSeconds seconds." + [Environment]::NewLine +
        "If you do nothing, or the keyboard does not type, Windows' own driver comes back by itself.") 'big'
    $oldCtrlC = [Console]::TreatControlCAsInput
    [Console]::TreatControlCAsInput = $true   # a stray globe+C must not abort the script mid-check
    try {
        $probe = New-Object OrchardKeyboardSetup.ConfirmProbe
        $result = $probe.Run($ConfirmSeconds, 'vid_05ac&pid_032[0-2]')
    }
    finally {
        [Console]::TreatControlCAsInput = $oldCtrlC
        try { $Host.UI.RawUI.FlushInputBuffer() } catch { }
    }
    if ($result -eq 2) { $exitCode = 1; $exitMessage = 'Could not watch the keyboard (Raw Input setup failed).'; throw $exitMessage }
    if ($result -ne 0) {
        if ($probe.SawAnyKey -and -not $probe.SawCtrl) { Write-Log 'Typing from the Apple keyboard was seen, but no globe/Left Ctrl.' 'warn' }
        elseif (-not $probe.SawAnyKey) { Write-Log 'No key from the Apple keyboard was seen at all.' 'warn' }
        throw $exitMessage
    }

    $confirmed = $true
    $state.confirmed = $true
    $state['confirmedUtc'] = (Get-Date).ToUniversalTime().ToString('o')
    $state | ConvertTo-Json | Set-Content -Path (Join-Path $StateDir 'state.json') -Encoding UTF8
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
    $exitCode = 0
    $exitMessage = "Confirmed: Ctrl+K arrived from the Apple keyboard. The driver stays installed ($publishedName); safety task removed. Globe = $FnMapping."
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
