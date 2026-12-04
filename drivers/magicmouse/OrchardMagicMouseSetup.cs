// Native helpers for Install-OrchardMagicMouseDriver.ps1 (and its tests, tests\Test-SetupScripts.ps1).
// Loaded with Add-Type, so it must compile with the C# 5 compiler of Windows PowerShell 5.1 as well as
// with PowerShell 7: no string interpolation, no expression-bodied members, no out variables.
//
// Copyright (c) Orchard contributors. MIT licence.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace OrchardMagicMouseSetup
{
    // Which USB interface of the mouse the driver binds to. Linux says the USB Magic Mouse 2 exposes
    // several interfaces (one for battery reports); the mouse reports come on the boot-mouse interface
    // (class 3, subclass 1, protocol 2) if there is one. Pure logic, unit-tested.
    public static class InterfacePicker
    {
        static readonly Regex MouseUsb = new Regex(@"^USB\\VID_05AC&PID_(0269|0323)(&MI_([0-9A-F]{2}))?\\", RegexOptions.IgnoreCase);

        // instanceIds[i] has compatibleIds[i] ('\n'-separated). requested: "Auto" or "MI_00".."MI_FF".
        // Returns the hardware ID to bind (e.g. USB\VID_05AC&PID_0269&MI_00), or null.
        public static string Pick(string[] instanceIds, string[] compatibleIds, string requested)
        {
            string bootMouse = null, mi00 = null, single = null, wanted = null;
            bool anyInterface = false;
            for (int i = 0; i < instanceIds.Length; i++)
            {
                Match m = MouseUsb.Match(instanceIds[i] ?? "");
                if (!m.Success) continue;
                string hwid = instanceIds[i].Substring(0, instanceIds[i].IndexOf('\\', 4)).ToUpperInvariant();
                if (!m.Groups[2].Success) { single = hwid; continue; }
                anyInterface = true;
                string mi = "MI_" + m.Groups[3].Value.ToUpperInvariant();
                string compat = (compatibleIds != null && i < compatibleIds.Length ? compatibleIds[i] : null) ?? "";
                if (requested != null && requested.Equals(mi, StringComparison.OrdinalIgnoreCase)) wanted = hwid;
                if (bootMouse == null && compat.IndexOf(@"USB\Class_03&SubClass_01&Prot_02", StringComparison.OrdinalIgnoreCase) >= 0) bootMouse = hwid;
                if (mi == "MI_00" && mi00 == null) mi00 = hwid;
            }
            if (requested != null && !requested.Equals("Auto", StringComparison.OrdinalIgnoreCase)) return wanted;
            if (anyInterface) return bootMouse ?? mi00;
            return single; // not a composite device: the device itself is the HID interface
        }
    }

    // Narrows the INF's model section to one hardware ID before the package is signed, so the package
    // can bind to nothing else. Pure logic, unit-tested.
    public static class InfTailor
    {
        public static string Narrow(string inf, string hardwareId)
        {
            if (string.IsNullOrEmpty(hardwareId) || hardwareId.IndexOf('\n') >= 0 || hardwareId.IndexOf(',') >= 0)
                throw new ArgumentException("Bad hardware ID.");
            string pid = Regex.Match(hardwareId, @"PID_([0-9A-F]{4})", RegexOptions.IgnoreCase).Groups[1].Value.ToUpperInvariant();
            string desc = pid == "0323" ? "%Mouse0323.DeviceDesc%" : "%Mouse0269.DeviceDesc%";
            var lines = new List<string>(inf.Replace("\r\n", "\n").Split('\n'));
            int start = -1;
            for (int i = 0; i < lines.Count; i++)
                if (lines[i].Trim().StartsWith("[Orchard.NTamd64", StringComparison.OrdinalIgnoreCase)) { start = i; break; }
            if (start < 0) throw new InvalidDataException("Model section not found.");
            int end = start + 1;
            while (end < lines.Count && !lines[end].TrimStart().StartsWith("[")) end++;
            int removed = 0;
            for (int i = end - 1; i > start; i--)
                if (lines[i].IndexOf("OrchardMagicMouse_Install", StringComparison.OrdinalIgnoreCase) >= 0) { lines.RemoveAt(i); removed++; }
            if (removed == 0) throw new InvalidDataException("No model lines found.");
            lines.Insert(start + 1, desc + " = OrchardMagicMouse_Install, " + hardwareId.ToUpperInvariant());
            return string.Join("\r\n", lines.ToArray());
        }
    }

    // Builds a driver catalog with Windows' own MakeCat engine (wintrust.dll CryptCATCDF*, the API that
    // makecat.exe and New-FileCatalog use), laid out like the WDK's Inf2Cat output: SHA-256 member
    // hashes (Authenticode hash for PE files) with OSAttr and File attributes on every member.
    // Same approach as the keyboard driver's install script.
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

    // Waits for scrolling (wheel or horizontal wheel) from the Magic Mouse on USB, matched by its Raw
    // Input device name. Injected input (no device handle) never counts. Keeps only running totals.
    public sealed class ScrollProbe
    {
        public const int NeededDelta = 360;   // three detents' worth (WHEEL_DELTA = 120), either axis
        public const ushort RI_MOUSE_WHEEL = 0x0400, RI_MOUSE_HWHEEL = 0x0800;

        public int Total;          // sum of |wheel| + |hwheel| from the mouse
        public bool SawAnyInput;   // anything at all from the mouse (motion, buttons, wheel)
        public bool SawScroll;
        public bool Confirmed;

        public bool Accept(bool fromTarget, ushort buttonFlags, short buttonData)
        {
            if (!fromTarget || Confirmed) return Confirmed;
            SawAnyInput = true;
            if ((buttonFlags & (RI_MOUSE_WHEEL | RI_MOUSE_HWHEEL)) != 0)
            {
                SawScroll = true;
                Total += Math.Abs((int)buttonData);
                if (Total >= NeededDelta) Confirmed = true;
            }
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

        const uint WM_INPUT = 0x00FF, RID_INPUT = 0x10000003, RIDI_DEVICENAME = 0x20000007, RIM_TYPEMOUSE = 0;
        const uint RIDEV_INPUTSINK = 0x100, RIDEV_REMOVE = 0x1, PM_REMOVE = 1, QS_ALLINPUT = 0x04FF;

        Regex target;
        WndProc proc;
        Dictionary<IntPtr, bool> deviceCache = new Dictionary<IntPtr, bool>();

        bool IsTarget(IntPtr device)
        {
            bool known;
            if (device == IntPtr.Zero) return false;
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
                if (size >= headerSize + 24)
                {
                    IntPtr buf = Marshal.AllocHGlobal((int)size);
                    try
                    {
                        if (GetRawInputData(lParam, RID_INPUT, buf, ref size, headerSize) == size &&
                            (uint)Marshal.ReadInt32(buf, 0) == RIM_TYPEMOUSE)
                        {
                            IntPtr device = Marshal.ReadIntPtr(buf, 8);
                            // RAWMOUSE: usFlags (2 bytes, padded to 4), then usButtonFlags, usButtonData.
                            ushort flags = (ushort)Marshal.ReadInt16(buf, (int)headerSize + 4);
                            short data = Marshal.ReadInt16(buf, (int)headerSize + 6);
                            bool sawAny = SawAnyInput, sawScroll = SawScroll;
                            int before = Total;
                            Accept(IsTarget(device), flags, data);
                            if (!sawAny && SawAnyInput) Console.WriteLine("    ... input from the Magic Mouse detected");
                            if (!sawScroll && SawScroll) Console.WriteLine("    ... scrolling detected - keep going");
                            if (before / 120 != Total / 120 && !Confirmed) Console.WriteLine("    ... " + Math.Min(100, Total * 100 / NeededDelta) + " %");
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
            string cls = "OrchardMagicMouseConfirm" + Guid.NewGuid().ToString("N");
            var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX)), lpfnWndProc = proc, hInstance = inst, lpszClassName = cls };
            if (RegisterClassExW(ref wc) == 0) return 2;
            IntPtr hwnd = CreateWindowExW(0, cls, "Orchard Magic Mouse confirmation", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) { UnregisterClassW(cls, inst); return 2; }
            var rid = new[] { new RAWINPUTDEVICE { UsagePage = 1, Usage = 2, Flags = RIDEV_INPUTSINK, Target = hwnd } };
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
