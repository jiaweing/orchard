// Native helpers for Install-OrchardKeyboardDriver.ps1 and Uninstall-OrchardKeyboardDriver.ps1.
// Loaded with Add-Type, so it must compile with the C# 5 compiler of Windows PowerShell 5.1 as well as
// with PowerShell 7: no string interpolation, no expression-bodied members, no LINQ.
//
// Everything that can block (device queries, driver installs, child processes, console output) runs
// here with a time limit, and every step is written to the log file before and after it runs, so a
// stuck step shows up in the log by name instead of freezing the window.
//
// Copyright (c) Orchard contributors. MIT licence.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace OrchardKeyboardSetup
{
    // ------------------------------------------------------------------------------------------
    // Log: file first (synchronous, flushed), console second (from a background thread, so a console
    // that is paused by a text selection, minimised or hidden can never hold up the script).
    // ------------------------------------------------------------------------------------------
    public static class Log
    {
        sealed class Line { public string Text; public ConsoleColor? Color; }

        static readonly object fileLock = new object();
        static readonly object queueLock = new object();
        static readonly Queue<Line> pending = new Queue<Line>();
        static readonly AutoResetEvent wake = new AutoResetEvent(false);
        static readonly ManualResetEvent idle = new ManualResetEvent(true);
        static string path;
        static Thread writer;
        static Timer heartbeat;
        static string step;
        static DateTime stepStart;

        public static string FilePath { get { return path; } }

        public static void Start(string logPath)
        {
            path = logPath;
            if (writer == null)
            {
                writer = new Thread(WriterLoop);
                writer.IsBackground = true;
                writer.Name = "Orchard log console writer";
                writer.Start();
            }
            if (heartbeat == null) heartbeat = new Timer(Beat, null, 10000, 10000);
        }

        public static void ToFile(string line)
        {
            lock (fileLock)
            {
                if (path == null) return;
                try
                {
                    using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    using (var sw = new StreamWriter(fs, new UTF8Encoding(false)))
                    {
                        sw.WriteLine(line);
                    }
                }
                catch { }
            }
        }

        // level: info, warn, ok, big
        public static void Write(string message, string level)
        {
            ToFile(DateTime.Now.ToString("HH:mm:ss") + " " + message);
            if (level == "big") { ToConsole("", null); ToConsole(message, ConsoleColor.Cyan); ToConsole("", null); return; }
            ConsoleColor? color = null;
            if (level == "warn") color = ConsoleColor.Yellow;
            else if (level == "ok") color = ConsoleColor.Green;
            ToConsole("[Orchard keyboard] " + message, color);
        }

        public static void ToConsole(string text, ConsoleColor? color)
        {
            lock (queueLock)
            {
                pending.Enqueue(new Line { Text = text, Color = color });
                idle.Reset();
            }
            wake.Set();
        }

        static void WriterLoop()
        {
            for (;;)
            {
                Line next = null;
                lock (queueLock)
                {
                    if (pending.Count > 0) next = pending.Dequeue();
                    else idle.Set();
                }
                if (next == null) { wake.WaitOne(); continue; }
                try
                {
                    if (next.Color.HasValue)
                    {
                        ConsoleColor old = Console.ForegroundColor;
                        Console.ForegroundColor = next.Color.Value;
                        Console.WriteLine(next.Text);
                        Console.ForegroundColor = old;
                    }
                    else Console.WriteLine(next.Text);
                }
                catch { } // no console at all: the log file has everything
            }
        }

        // Waits (bounded) for the console to catch up, so the last lines show before the script exits.
        public static bool Flush(int milliseconds) { return idle.WaitOne(milliseconds); }

        public static void BeginStep(string name)
        {
            step = name;
            stepStart = DateTime.UtcNow;
            Write("Step: " + name, "info");
        }

        public static void EndStep()
        {
            if (step == null) return;
            ToFile(DateTime.Now.ToString("HH:mm:ss") + " Step done: " + step + " (" + (DateTime.UtcNow - stepStart).TotalSeconds.ToString("0.0") + " s)");
            step = null;
        }

        public static string CurrentStep { get { return step; } }

        static void Beat(object state)
        {
            string s = step;
            if (s == null) return;
            double seconds = (DateTime.UtcNow - stepStart).TotalSeconds;
            if (seconds >= 10) ToFile(DateTime.Now.ToString("HH:mm:ss") + " ... still on step '" + s + "' after " + (int)seconds + " s");
        }
    }

    // ------------------------------------------------------------------------------------------
    // The script's own console window: QuickEdit off, and visible again for the confirmation.
    // ------------------------------------------------------------------------------------------
    public static class ConsoleWindow
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetConsoleMode(IntPtr handle, out uint mode);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetConsoleMode(IntPtr handle, uint mode);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [StructLayout(LayoutKind.Sequential)]
        struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }
        [DllImport("user32.dll")] static extern bool FlashWindowEx(ref FLASHWINFO info);

        const uint ENABLE_QUICK_EDIT_MODE = 0x40, ENABLE_EXTENDED_FLAGS = 0x80;
        static uint savedMode;
        static bool changed;

        static IntPtr OpenInput()
        {
            // CONIN$ is this window's input buffer even when standard input is redirected.
            return CreateFileW("CONIN$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        }

        // A click in a console with QuickEdit on starts a text selection, and while it lasts every write
        // to the console blocks. Turn QuickEdit off for this window (and only this window).
        public static string DisableQuickEdit()
        {
            IntPtr h = OpenInput();
            if (h == new IntPtr(-1)) return "no console input buffer (error " + Marshal.GetLastWin32Error() + ")";
            try
            {
                uint mode;
                if (!GetConsoleMode(h, out mode)) return "GetConsoleMode failed (error " + Marshal.GetLastWin32Error() + ")";
                if ((mode & ENABLE_QUICK_EDIT_MODE) == 0) return "QuickEdit already off (mode 0x" + mode.ToString("X") + ")";
                if (!SetConsoleMode(h, (mode | ENABLE_EXTENDED_FLAGS) & ~ENABLE_QUICK_EDIT_MODE))
                    return "SetConsoleMode failed (error " + Marshal.GetLastWin32Error() + ")";
                savedMode = mode;
                changed = true;
                return "QuickEdit turned off for this window";
            }
            finally { CloseHandle(h); }
        }

        public static void RestoreMode()
        {
            if (!changed) return;
            IntPtr h = OpenInput();
            if (h == new IntPtr(-1)) return;
            try { SetConsoleMode(h, savedMode); changed = false; } finally { CloseHandle(h); }
        }

        // Shows the window if it was started minimised or hidden, brings it forward and flashes it.
        public static string Show()
        {
            IntPtr hwnd = GetConsoleWindow();
            if (hwnd == IntPtr.Zero) return "no console window";
            string what = "visible";
            if (!IsWindowVisible(hwnd)) { ShowWindow(hwnd, 5); what = "was hidden, shown"; }        // SW_SHOW
            if (IsIconic(hwnd)) { ShowWindow(hwnd, 9); what = "was minimised, restored"; }           // SW_RESTORE
            SetForegroundWindow(hwnd);
            var info = new FLASHWINFO { hwnd = hwnd, dwFlags = 3 | 0xC, uCount = 5, dwTimeout = 0 };  // FLASHW_ALL | FLASHW_TIMERNOFG
            info.cbSize = (uint)Marshal.SizeOf(typeof(FLASHWINFO));
            FlashWindowEx(ref info);
            return what;
        }
    }

    // ------------------------------------------------------------------------------------------
    // Time limits
    // ------------------------------------------------------------------------------------------
    public static class Timed
    {
        // Runs f on a background thread and gives up after the time limit. A call that never returns
        // keeps its thread, but the script carries on (and reverts) instead of hanging.
        public static T Run<T>(string what, int milliseconds, Func<T> f)
        {
            T result = default(T);
            Exception error = null;
            var t = new Thread(delegate () { try { result = f(); } catch (Exception e) { error = e; } });
            t.IsBackground = true;
            t.Start();
            if (!t.Join(milliseconds)) throw new TimeoutException(what + " did not finish within " + (milliseconds / 1000) + " s.");
            if (error != null) throw new Exception(what + ": " + error.Message, error);
            return result;
        }
    }

    // Child processes with a time limit; output captured, no console of their own.
    public static class Proc
    {
        public static int Run(string exe, string arguments, int milliseconds, List<string> output)
        {
            var psi = new ProcessStartInfo(exe, arguments);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.RedirectStandardInput = true;
            using (var p = new Process())
            {
                p.StartInfo = psi;
                DataReceivedEventHandler onData = delegate (object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) lock (output) output.Add(e.Data);
                };
                p.OutputDataReceived += onData;
                p.ErrorDataReceived += onData;
                p.Start();
                p.StandardInput.Close();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(milliseconds))
                {
                    try { p.Kill(); } catch { }
                    lock (output) output.Add("(stopped after " + (milliseconds / 1000) + " s without finishing)");
                    return -1;
                }
                p.WaitForExit(); // let the output readers finish
                return p.ExitCode;
            }
        }
    }

    // ------------------------------------------------------------------------------------------
    // Machine facts without WMI
    // ------------------------------------------------------------------------------------------
    public static class Machine
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool IsWow64Process2(IntPtr process, out ushort processMachine, out ushort nativeMachine);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();

        // "x64", "arm64" or something else (the native CPU, also when this process is emulated).
        public static string NativeArchitecture()
        {
            try
            {
                ushort proc, native;
                if (IsWow64Process2(GetCurrentProcess(), out proc, out native))
                {
                    if (native == 0x8664) return "x64";
                    if (native == 0xAA64) return "arm64";
                    return "machine 0x" + native.ToString("X4");
                }
            }
            catch (EntryPointNotFoundException) { }
            string env = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "";
            if (env.Equals("AMD64", StringComparison.OrdinalIgnoreCase)) return "x64";
            if (env.Equals("ARM64", StringComparison.OrdinalIgnoreCase)) return "arm64";
            return env;
        }
    }

    // ------------------------------------------------------------------------------------------
    // Devices through cfgmgr32 (what Get-PnpDevice does, minus WMI), every call with a time limit
    // ------------------------------------------------------------------------------------------
    public sealed class Device
    {
        public string InstanceId;
        public bool Started;
        public uint Problem;
        public bool HasProblem;
        public string InfPath;
        public string Provider;
        public string Service;
        public string ClassGuid;
        public string Parent;
        public string Name;
        public int ProblemStatus;
        public string[] LowerFilters = new string[0];
        public string[] UpperFilters = new string[0];
        public bool Ok { get { return Started && !HasProblem; } }
        public string Status { get { return Ok ? "OK" : (HasProblem ? "problem " + Problem : "not started"); } }
    }

    public static class Pnp
    {
        [StructLayout(LayoutKind.Sequential)]
        struct DEVPROPKEY { public Guid fmtid; public uint pid; public DEVPROPKEY(string g, uint p) { fmtid = new Guid(g); pid = p; } }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_ID_ListW(string filter, char[] buffer, uint length, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Locate_DevNodeW(out uint devInst, string id, uint flags);
        [DllImport("cfgmgr32.dll")] static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_DevNode_PropertyW(uint devInst, ref DEVPROPKEY key, out uint type, byte[] buffer, ref uint size, uint flags);
        [DllImport("cfgmgr32.dll")] static extern uint CM_Get_Child(out uint child, uint devInst, uint flags);
        [DllImport("cfgmgr32.dll")] static extern uint CM_Get_Sibling(out uint sibling, uint devInst, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_IDW(uint devInst, StringBuilder buffer, uint length, uint flags);

        const uint CM_GETIDLIST_FILTER_ENUMERATOR = 0x1, CM_GETIDLIST_FILTER_PRESENT = 0x100;
        const uint DN_STARTED = 0x8, DN_HAS_PROBLEM = 0x400;
        const uint CR_SUCCESS = 0, CR_BUFFER_SMALL = 0x1A;

        static DEVPROPKEY InfPathKey = new DEVPROPKEY("a8b865dd-2e3d-4094-ad97-e593a70c75d6", 5);
        static DEVPROPKEY ProviderKey = new DEVPROPKEY("a8b865dd-2e3d-4094-ad97-e593a70c75d6", 9);
        static DEVPROPKEY ServiceKey = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 6);
        static DEVPROPKEY ClassGuidKey = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 10);
        static DEVPROPKEY UpperFiltersKey = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 19);
        static DEVPROPKEY LowerFiltersKey = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 20);
        static DEVPROPKEY FriendlyNameKey = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
        static DEVPROPKEY DeviceDescKey = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
        static DEVPROPKEY ParentKey = new DEVPROPKEY("4340a6c5-93fa-4706-972c-7b648008a5a7", 8);
        static DEVPROPKEY ProblemStatusKey = new DEVPROPKEY("4340a6c5-93fa-4706-972c-7b648008a5a7", 12);

        public const int DefaultTimeout = 20000;

        static byte[] Property(uint devInst, DEVPROPKEY key, out uint type)
        {
            uint size = 0;
            type = 0;
            uint cr = CM_Get_DevNode_PropertyW(devInst, ref key, out type, null, ref size, 0);
            if (cr != CR_BUFFER_SMALL || size == 0) return null;
            var buffer = new byte[size];
            if (CM_Get_DevNode_PropertyW(devInst, ref key, out type, buffer, ref size, 0) != CR_SUCCESS) return null;
            return buffer;
        }

        static string StringProperty(uint devInst, DEVPROPKEY key)
        {
            uint type;
            byte[] b = Property(devInst, key, out type);
            if (b == null || type != 0x12) return null; // DEVPROP_TYPE_STRING
            return Encoding.Unicode.GetString(b).TrimEnd('\0');
        }

        static string[] ListProperty(uint devInst, DEVPROPKEY key)
        {
            uint type;
            byte[] b = Property(devInst, key, out type);
            if (b == null || type != 0x2012) return new string[0]; // DEVPROP_TYPE_STRING_LIST
            var list = new List<string>();
            foreach (string s in Encoding.Unicode.GetString(b).Split('\0')) if (s.Length > 0) list.Add(s);
            return list.ToArray();
        }

        static Device Read(uint devInst, string id)
        {
            var d = new Device { InstanceId = id };
            uint status, problem;
            if (CM_Get_DevNode_Status(out status, out problem, devInst, 0) == CR_SUCCESS)
            {
                d.Started = (status & DN_STARTED) != 0;
                d.HasProblem = (status & DN_HAS_PROBLEM) != 0;
                d.Problem = problem;
            }
            d.InfPath = StringProperty(devInst, InfPathKey);
            d.Provider = StringProperty(devInst, ProviderKey);
            d.Service = StringProperty(devInst, ServiceKey);
            d.Parent = StringProperty(devInst, ParentKey);
            d.Name = StringProperty(devInst, FriendlyNameKey) ?? StringProperty(devInst, DeviceDescKey);
            d.LowerFilters = ListProperty(devInst, LowerFiltersKey);
            d.UpperFilters = ListProperty(devInst, UpperFiltersKey);
            uint type;
            byte[] g = Property(devInst, ClassGuidKey, out type);
            if (g != null && g.Length == 16) d.ClassGuid = new Guid(g).ToString("B");
            byte[] ps = Property(devInst, ProblemStatusKey, out type);
            if (ps != null && ps.Length == 4) d.ProblemStatus = BitConverter.ToInt32(ps, 0);
            return d;
        }

        static Device[] FindNow(string[] prefixes)
        {
            var found = new List<Device>();
            var enumerators = new List<string>();
            foreach (string p in prefixes)
            {
                string e = p.Split('\\')[0].ToUpperInvariant();
                if (!enumerators.Contains(e)) enumerators.Add(e);
            }
            foreach (string e in enumerators)
            {
                uint flags = CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT;
                uint length;
                if (CM_Get_Device_ID_List_SizeW(out length, e, flags) != CR_SUCCESS || length == 0) continue;
                var buffer = new char[length];
                if (CM_Get_Device_ID_ListW(e, buffer, length, flags) != CR_SUCCESS) continue;
                foreach (string id in new string(buffer).Split('\0'))
                {
                    if (id.Length == 0) continue;
                    bool match = false;
                    foreach (string p in prefixes)
                        if (id.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)) { match = true; break; }
                    if (!match) continue;
                    uint devInst;
                    if (CM_Locate_DevNodeW(out devInst, id, 0) != CR_SUCCESS) continue; // not present
                    found.Add(Read(devInst, id));
                }
            }
            return found.ToArray();
        }

        // Present devices whose instance ID starts with one of the prefixes (for example
        // USB\VID_05AC&PID_0320&MI_01) followed by a backslash.
        public static Device[] Find(string[] prefixes)
        {
            return Timed.Run("Device query", DefaultTimeout, delegate () { return FindNow(prefixes); });
        }

        public static Device Get(string instanceId)
        {
            return Timed.Run("Device query", DefaultTimeout, delegate ()
            {
                uint devInst;
                if (CM_Locate_DevNodeW(out devInst, instanceId, 0) != CR_SUCCESS) return null;
                return Read(devInst, instanceId);
            });
        }

        public static Device[] Children(string instanceId)
        {
            return Timed.Run("Device query", DefaultTimeout, delegate ()
            {
                var list = new List<Device>();
                uint devInst, child;
                if (CM_Locate_DevNodeW(out devInst, instanceId, 0) != CR_SUCCESS) return list.ToArray();
                if (CM_Get_Child(out child, devInst, 0) != CR_SUCCESS) return list.ToArray();
                for (int guard = 0; guard < 64; guard++)
                {
                    var sb = new StringBuilder(512);
                    if (CM_Get_Device_IDW(child, sb, (uint)sb.Capacity, 0) == CR_SUCCESS) list.Add(Read(child, sb.ToString()));
                    uint next;
                    if (CM_Get_Sibling(out next, child, 0) != CR_SUCCESS) break;
                    child = next;
                }
                return list.ToArray();
            });
        }
    }

    // ------------------------------------------------------------------------------------------
    // Catalog: Windows' own MakeCat engine (wintrust.dll CryptCATCDF*, the API that makecat.exe and
    // New-FileCatalog use), laid out like the WDK's Inf2Cat output: SHA-256 member hashes (Authenticode
    // hash for PE files) with OSAttr and File attributes on every member.
    // ------------------------------------------------------------------------------------------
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
            ParseError onError = delegate (uint area, uint code, string line) { errors.Add(string.Format("area {0} error 0x{1:X8}: {2}", area, code, line)); };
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

    // ------------------------------------------------------------------------------------------
    // Driver binding
    // ------------------------------------------------------------------------------------------
    public static class Binder
    {
        [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr hwnd, string hardwareId, string infPath, uint flags, out bool reboot);
        const uint INSTALLFLAG_FORCE = 1;

        // Installs infPath on every present device whose hardware ID is hardwareId, even if Windows
        // ranks its own driver higher. Returns 0 or the Win32 error; -1 if it did not finish in time.
        public static int ForceInstall(string hardwareId, string infPath, int milliseconds, out bool reboot)
        {
            bool r = false;
            int result;
            try
            {
                result = Timed.Run("Driver install", milliseconds, delegate ()
                {
                    bool rb;
                    if (UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, hardwareId, infPath, INSTALLFLAG_FORCE, out rb)) { r = rb; return 0; }
                    return Marshal.GetLastWin32Error();
                });
            }
            catch (TimeoutException) { result = -1; }
            reboot = r;
            return result;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SP_DEVINSTALL_PARAMS
        {
            public int cbSize; public int Flags; public int FlagsEx; public IntPtr hwndParent;
            public IntPtr InstallMsgHandler; public IntPtr InstallMsgHandlerContext; public IntPtr FileQueue;
            public UIntPtr ClassInstallReserved; public int Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DriverPath;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SP_DRVINFO_DATA
        {
            public int cbSize; public int DriverType; public UIntPtr Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string MfgName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string ProviderName;
            public uint DriverDateLow; public uint DriverDateHigh; public ulong DriverVersion;
        }

        [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr hwnd);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string id, IntPtr hwnd, int flags, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, int prop, byte[] buf, int size);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInstallParamsW(IntPtr set, ref SP_DEVINFO_DATA data, ref SP_DEVINSTALL_PARAMS p);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiSetDeviceInstallParamsW(IntPtr set, ref SP_DEVINFO_DATA data, ref SP_DEVINSTALL_PARAMS p);
        [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiBuildDriverInfoList(IntPtr set, ref SP_DEVINFO_DATA data, int type);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiEnumDriverInfoW(IntPtr set, ref SP_DEVINFO_DATA data, int type, int index, ref SP_DRVINFO_DATA drv);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiSetSelectedDriverW(IntPtr set, ref SP_DEVINFO_DATA data, ref SP_DRVINFO_DATA drv);
        [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool DiInstallDevice(IntPtr hwnd, IntPtr set, ref SP_DEVINFO_DATA data, ref SP_DRVINFO_DATA drv, int flags, out bool reboot);

        const int SPDRP_CLASSGUID = 0x8, SPDIT_CLASSDRIVER = 1, DI_ENUMSINGLEINF = 0x10000, DI_FLAGSEX_ALLOWEXCLUDEDDRVS = 0x800;
        public const string UsbDeviceClass = "{88BAE032-5A81-49f0-BC3D-A4FF138216D6}";

        static void Check(bool ok, string what) { if (!ok) throw new Exception(what + " failed, Win32 error " + Marshal.GetLastWin32Error()); }

        // Binds one device to Microsoft's in-box WinUSB (winusb.inf, signed by Microsoft): class set to
        // USBDevice so winusb.inf's class driver list applies, then DiInstallDevice with its "WinUsb
        // Device" driver. The caller writes DeviceInterfaceGUIDs under Device Parameters first.
        public static string BindWinUsb(string instanceId, int milliseconds)
        {
            return Timed.Run("WinUSB bind", milliseconds, delegate () { return BindWinUsbNow(instanceId); });
        }

        static string BindWinUsbNow(string instanceId)
        {
            IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
            try
            {
                var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                Check(SetupDiOpenDeviceInfoW(set, instanceId, IntPtr.Zero, 0, ref dev), "SetupDiOpenDeviceInfo");
                byte[] cls = Encoding.Unicode.GetBytes(UsbDeviceClass + "\0");
                Check(SetupDiSetDeviceRegistryPropertyW(set, ref dev, SPDRP_CLASSGUID, cls, cls.Length), "Set device class");
                var p = new SP_DEVINSTALL_PARAMS { cbSize = Marshal.SizeOf(typeof(SP_DEVINSTALL_PARAMS)) };
                Check(SetupDiGetDeviceInstallParamsW(set, ref dev, ref p), "SetupDiGetDeviceInstallParams");
                p.DriverPath = Environment.ExpandEnvironmentVariables(@"%SystemRoot%\INF\winusb.inf");
                p.Flags |= DI_ENUMSINGLEINF;
                p.FlagsEx |= DI_FLAGSEX_ALLOWEXCLUDEDDRVS;
                Check(SetupDiSetDeviceInstallParamsW(set, ref dev, ref p), "SetupDiSetDeviceInstallParams");
                Check(SetupDiBuildDriverInfoList(set, ref dev, SPDIT_CLASSDRIVER), "SetupDiBuildDriverInfoList");
                var seen = new StringBuilder();
                for (int i = 0; ; i++)
                {
                    var drv = new SP_DRVINFO_DATA { cbSize = Marshal.SizeOf(typeof(SP_DRVINFO_DATA)) };
                    if (!SetupDiEnumDriverInfoW(set, ref dev, SPDIT_CLASSDRIVER, i, ref drv)) break;
                    seen.Append(drv.Description + " (" + drv.ProviderName + "); ");
                    if (drv.Description.IndexOf("WinUsb", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        Check(SetupDiSetSelectedDriverW(set, ref dev, ref drv), "SetupDiSetSelectedDriver");
                        bool reboot;
                        Check(DiInstallDevice(IntPtr.Zero, set, ref dev, ref drv, 0, out reboot), "DiInstallDevice");
                        return "installed '" + drv.Description + "' (" + drv.ProviderName + ")" + (reboot ? ", restart needed" : "");
                    }
                }
                throw new Exception("No WinUsb driver in winusb.inf. Drivers seen: " + seen);
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }
    }

    // ------------------------------------------------------------------------------------------
    // Waits for Left Ctrl + K from one keyboard (matched by its Raw Input device name). It keeps no
    // record of keys: it only tracks whether that keyboard's Left Ctrl is down.
    // ------------------------------------------------------------------------------------------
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
        Dictionary<IntPtr, bool> deviceCache = new Dictionary<IntPtr, bool>();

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
                            if (!sawKey && SawAnyKey) Log.Write("    ... typing from the Apple keyboard detected", "info");
                            if (!sawCtrl && SawCtrl) Log.Write("    ... globe (as Left Ctrl) detected, now press K while holding it", "info");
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
                    if (whole % 10 == 0 && whole != lastShown) { Log.ToConsole("    " + whole + " s left", null); lastShown = whole; }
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
