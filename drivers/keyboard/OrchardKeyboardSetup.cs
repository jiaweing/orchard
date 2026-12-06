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

    // Child processes with a time limit; output captured, no console of their own (so closing the
    // script's window does not close them).
    public static class Proc
    {
        public static int Run(string exe, string arguments, int milliseconds, List<string> output)
        {
            return Run(exe, arguments, milliseconds, output, true);
        }

        // killOnTimeout = false: a child that takes too long is left to finish on its own (pnputil half-way
        // through removing a driver must not be killed).
        public static int Run(string exe, string arguments, int milliseconds, List<string> output, bool killOnTimeout)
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
                    if (killOnTimeout)
                    {
                        try { p.Kill(); } catch { }
                        lock (output) output.Add("(stopped after " + (milliseconds / 1000) + " s without finishing)");
                    }
                    else lock (output) output.Add("(still running after " + (milliseconds / 1000) + " s; left to finish on its own)");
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
    // Stuck keys: Windows' own view (GetAsyncKeyState) and key-ups through SendInput. Used whenever
    // the installer reverts or fails, so no modifier is left held on any keyboard.
    // ------------------------------------------------------------------------------------------
    public static class Keys
    {
        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)]
        struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public uint type; public INPUTUNION u; }

        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, INPUT[] inputs, int size);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] static extern uint MapVirtualKeyW(uint code, uint type);

        public const int LeftCtrl = 0xA2, F24 = 0x87, LeftShift = 0xA0;
        // Left/right Ctrl, Shift, Alt, Win: always sent a key-up.
        public static readonly int[] Modifiers = { 0xA2, 0xA3, 0xA0, 0xA1, 0xA4, 0xA5, 0x5B, 0x5C };
        static readonly string[] ModifierNames = { "Left Ctrl", "Right Ctrl", "Left Shift", "Right Shift", "Left Alt", "Right Alt", "Left Win", "Right Win" };

        public static bool IsDown(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        public static bool IsExtended(int vk)
        {
            return vk == 0xA3 || vk == 0xA5 || vk == 0x5B || vk == 0x5C || vk == 0x5D || (vk >= 0x21 && vk <= 0x28) ||
                   vk == 0x2D || vk == 0x2E || vk == 0x6F || vk == 0x90 || vk == 0x2C;
        }

        // The keys to release: every modifier, plus any other key in held (mouse buttons, the generic
        // Shift/Ctrl/Alt codes and VK_PACKET left out). Pure, for the tests.
        public static List<int> KeysToRelease(IList<int> held)
        {
            var list = new List<int>(Modifiers);
            foreach (int vk in held)
            {
                if (vk < 0x08 || vk > 0xFE || vk == 0x10 || vk == 0x11 || vk == 0x12 || vk == 0xE7) continue;
                if (list.Contains(vk)) continue;
                list.Add(vk);
            }
            return list;
        }

        // Sends key-ups for every modifier and for any other key Windows thinks is held. Returns what it
        // did, for the log (modifier names only; other keys as a count).
        public static string ReleaseStuck()
        {
            var held = new List<int>();
            for (int vk = 0x08; vk <= 0xFE; vk++) if (IsDown(vk)) held.Add(vk);
            var heldModifiers = new List<string>();
            for (int i = 0; i < Modifiers.Length; i++) if (held.Contains(Modifiers[i])) heldModifiers.Add(ModifierNames[i]);
            List<int> release = KeysToRelease(held);
            int others = release.Count - Modifiers.Length;
            var inputs = new INPUT[release.Count];
            for (int i = 0; i < release.Count; i++)
            {
                int vk = release[i];
                inputs[i].type = 1; // INPUT_KEYBOARD
                inputs[i].u.ki.wVk = (ushort)vk;
                inputs[i].u.ki.wScan = (ushort)MapVirtualKeyW((uint)vk, 0);
                inputs[i].u.ki.dwFlags = 0x0002u | (IsExtended(vk) ? 0x0001u : 0u); // KEYEVENTF_KEYUP, EXTENDEDKEY
            }
            uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
            string what = heldModifiers.Count > 0 ? "held before: " + string.Join(", ", heldModifiers.ToArray()) : "no modifier was held";
            if (others > 0) what += "; " + others + " other key(s) held";
            what += "; sent " + sent + " of " + inputs.Length + " key-ups";
            if (sent != inputs.Length) what += " (error " + Marshal.GetLastWin32Error() + ")";
            bool stillCtrl = IsDown(LeftCtrl);
            if (stillCtrl) what += "; Left Ctrl still reads as held";
            return what;
        }
    }

    // ------------------------------------------------------------------------------------------
    // Emergency stop while an unconfirmed driver is on the keyboard: if the window is closed (or the
    // session ends), set FnMapping=None (the driver then re-sends the last report without its Ctrl),
    // release stuck keys, and start the SYSTEM safety task now instead of in 10 minutes.
    // Ctrl+C and Ctrl+Break are ignored meanwhile: with Ctrl held, a stray C must not kill the install.
    // ------------------------------------------------------------------------------------------
    public static class Emergency
    {
        delegate bool HandlerRoutine(uint ctrlType);
        [DllImport("kernel32.dll")] static extern bool SetConsoleCtrlHandler(HandlerRoutine handler, bool add);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegSetKeyValueW(IntPtr key, string subKey, string valueName, uint type, byte[] data, uint size);

        static readonly IntPtr HKEY_LOCAL_MACHINE = new IntPtr(unchecked((int)0x80000002));
        static HandlerRoutine handler;
        static string taskName;
        static string parametersSubKey;
        static volatile bool armed;
        static int stopped;

        public static void Arm(string task, string parametersKey)
        {
            taskName = task;
            parametersSubKey = parametersKey;
            Interlocked.Exchange(ref stopped, 0);
            armed = true;
            if (handler == null)
            {
                handler = OnControl;
                SetConsoleCtrlHandler(handler, true);
            }
        }

        public static void Disarm() { armed = false; }

        static bool OnControl(uint type)
        {
            if (type == 0 || type == 1) return armed;       // CTRL_C, CTRL_BREAK: ignored while armed
            if (armed) Stop("the window was closed or the session is ending (console event " + type + ")");
            return false;
        }

        // FnMapping=None (and, for driver 1.6.0.0, LockMapping=None: no added Delete either) under
        // HKLM\<parametersKey>. Returns 0 or a Win32 error (of FnMapping, the one that matters most).
        public static int SetMappingNone(string parametersKey)
        {
            byte[] data = Encoding.Unicode.GetBytes("None\0");
            RegSetKeyValueW(HKEY_LOCAL_MACHINE, parametersKey, "LockMapping", 1 /* REG_SZ */, data, (uint)data.Length);
            return RegSetKeyValueW(HKEY_LOCAL_MACHINE, parametersKey, "FnMapping", 1 /* REG_SZ */, data, (uint)data.Length);
        }

        public static void Stop(string why)
        {
            if (Interlocked.Exchange(ref stopped, 1) == 1) return;
            Log.ToFile(DateTime.Now.ToString("HH:mm:ss") + " EMERGENCY STOP: " + why);
            try { Log.ToFile(DateTime.Now.ToString("HH:mm:ss") + " FnMapping=None: " + (SetMappingNone(parametersSubKey) == 0 ? "done" : "failed")); } catch { }
            // Start the safety task before anything slow: Windows ends this process a few seconds after a
            // window close. schtasks is never killed (on a busy PC it can take longer than that) and has
            // no console of its own, so it finishes after this process is gone. The task's 10-minute and
            // start-up triggers stay armed whatever happens here.
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/Run /TN \"" + taskName + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                using (Process.Start(psi)) { }
                Log.ToFile(DateTime.Now.ToString("HH:mm:ss") + " Safety task asked to start now (its triggers stay armed as well)");
            }
            catch (Exception e) { try { Log.ToFile(DateTime.Now.ToString("HH:mm:ss") + " Could not start the safety task now: " + e.Message + " (its triggers stay armed)"); } catch { } }
            try { Thread.Sleep(200); Log.ToFile(DateTime.Now.ToString("HH:mm:ss") + " Release keys: " + Keys.ReleaseStuck()); } catch { }
        }
    }

    // ------------------------------------------------------------------------------------------
    // Confirmation: one key pressed and released on the Apple keyboard itself (globe, seen as Left Ctrl
    // or F24), matched by its Raw Input device name, then a short check that Windows really lets go of
    // it. Keeps no record of keys: only whether that one key is down, and counts of events per source.
    // ------------------------------------------------------------------------------------------
    // Sound to call the person back to the keyboard when the installer needs a key press (the install can
    // take a quarter of an hour on a busy PC). Plays on a pool thread, so the Raw Input loop never waits.
    public static class Attention
    {
        [DllImport("user32.dll")] static extern bool MessageBeep(uint type);
        public static int Played;   // for the tests

        public static void Beep(int times)
        {
            Interlocked.Increment(ref Played);
            ThreadPool.QueueUserWorkItem(delegate
            {
                for (int i = 0; i < times; i++)
                {
                    try { MessageBeep(0x30); } catch { }          // MB_ICONEXCLAMATION: the system sound
                    try { Console.Beep(1000, 250); } catch { }   // and a tone, in case sounds are muted per app
                    Thread.Sleep(200);
                }
            });
        }
    }

    public sealed class ConfirmProbe
    {
        public const int SourceTarget = 0, SourceAppleBluetooth = 1, SourceOther = 2;

        // The key that confirms: make code and E0 flag as Raw Input reports them, and its virtual key.
        public ushort KeyMake = 0x1D;       // Left Ctrl (globe with FnMapping=LeftCtrl)
        public bool KeyE0 = false;
        public int KeyVk = Keys.LeftCtrl;
        public int HoldLimitMs = 5000;      // pressed longer than this: treated as stuck
        public int SettleMs = 1500;         // after the release the key must stay up this long
        public int GraceMs = 200;           // before Windows' view is checked after the release
        public int BeepEverySeconds = 0;    // reminder beep while waiting for the press (multiple of 10; 0 = off)

        // Log lines for the first key from the target and from the Apple keyboard's other connection.
        // (SourceAppleBluetooth means "the Apple keyboard, not through the driver": Bluetooth for a cable
        // install, the cable for a Bluetooth install.)
        public string TargetText = "the Apple keyboard is typing over the cable";
        public string OtherAppleText = "keys from the Apple keyboard are also arriving over Bluetooth, not the cable";

        public int TargetEvents, AppleBluetoothEvents, OtherEvents, Presses;
        public bool SawPress, SawRelease, Pressed, Confirmed;
        public string Failure;              // null while fine
        long pressAt = -1, releaseAt = -1;

        public bool Done { get { return Confirmed || Failure != null; } }

        // flags: RI_KEY_BREAK = 1, RI_KEY_E0 = 2.
        public void Accept(int source, ushort makeCode, ushort flags, long nowMs)
        {
            if (Done) return;
            if (source == SourceAppleBluetooth) { AppleBluetoothEvents++; return; }
            if (source != SourceTarget) { OtherEvents++; return; }
            TargetEvents++;
            bool up = (flags & 1) != 0;
            bool e0 = (flags & 2) != 0;
            if (makeCode != KeyMake || e0 != KeyE0) return; // other keys from the Apple keyboard do not matter
            if (!up)
            {
                if (Pressed) return;                        // auto-repeat while held
                Pressed = true;
                SawPress = true;
                Presses++;
                pressAt = nowMs;
                releaseAt = -1;                             // pressed again: wait for a new release
            }
            else if (Pressed)
            {
                Pressed = false;
                SawRelease = true;
                releaseAt = nowMs;
            }
        }

        // Called about every 100 ms with Windows' own view of the key (GetAsyncKeyState).
        public void Tick(long nowMs, bool keyDownInWindows)
        {
            if (Done) return;
            if (Pressed)
            {
                if (nowMs - pressAt > HoldLimitMs) Failure = "held";
                return;
            }
            if (releaseAt < 0) return;
            if (nowMs - releaseAt >= GraceMs && keyDownInWindows) { Failure = "stuck"; return; }
            if (nowMs - releaseAt >= SettleMs) Confirmed = true;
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
        Regex appleBluetooth;
        WndProc proc;
        Stopwatch clock;
        Dictionary<IntPtr, int> deviceCache = new Dictionary<IntPtr, int>();

        int SourceOf(IntPtr device)
        {
            int known;
            if (device == IntPtr.Zero) return SourceOther; // injected input (SendInput) never counts
            if (deviceCache.TryGetValue(device, out known)) return known;
            uint size = 0;
            GetRawInputDeviceInfoW(device, RIDI_DEVICENAME, null, ref size);
            var sb = new StringBuilder((int)size + 1);
            GetRawInputDeviceInfoW(device, RIDI_DEVICENAME, sb, ref size);
            string name = sb.ToString();
            known = target.IsMatch(name) ? SourceTarget : (appleBluetooth.IsMatch(name) ? SourceAppleBluetooth : SourceOther);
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
                            int source = SourceOf(device);
                            int targetBefore = TargetEvents, bluetoothBefore = AppleBluetoothEvents, otherBefore = OtherEvents;
                            bool pressBefore = SawPress, releaseBefore = SawRelease;
                            Accept(source, makeCode, flags, clock.ElapsedMilliseconds);
                            if (targetBefore == 0 && TargetEvents > 0) Log.Write("    ... " + TargetText, "info");
                            // So a failed check shows whether anyone typed at all (counts only, no key).
                            if (otherBefore == 0 && OtherEvents > 0) Log.Write("    ... a key from another keyboard (does not count)", "info");
                            if (bluetoothBefore == 0 && AppleBluetoothEvents > 0)
                                Log.Write("    ... " + OtherAppleText, "warn");
                            if (!pressBefore && SawPress) Log.Write("    ... key down seen from the Apple keyboard", "info");
                            if (!releaseBefore && SawRelease) Log.Write("    ... key released; checking that Windows lets go of it", "info");
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RAWINPUTDEVICELIST { public IntPtr Device; public uint Type; }
        [DllImport("user32.dll", SetLastError = true)] static extern uint GetRawInputDeviceList([In, Out] RAWINPUTDEVICELIST[] list, ref uint count, uint size);

        // The keyboards Windows' Raw Input knows now, and how many of them match a pattern (for example
        // the driver's own keyboard ...&Col01&Col01). Device names only; no input is read.
        public static string KeyboardSummary(string devicePattern, out int matching)
        {
            matching = 0;
            var re = new Regex(devicePattern, RegexOptions.IgnoreCase);
            uint count = 0, size = (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICELIST));
            if (GetRawInputDeviceList(null, ref count, size) != 0 || count == 0) return "no Raw Input devices listed";
            var list = new RAWINPUTDEVICELIST[count + 8];
            count = (uint)list.Length;
            uint got = GetRawInputDeviceList(list, ref count, size);
            if (got == uint.MaxValue) return "Raw Input device list failed";
            int keyboards = 0;
            for (int i = 0; i < got; i++)
            {
                if (list[i].Type != RIM_TYPEKEYBOARD) continue;
                keyboards++;
                uint n = 0;
                GetRawInputDeviceInfoW(list[i].Device, RIDI_DEVICENAME, null, ref n);
                var sb = new StringBuilder((int)n + 1);
                GetRawInputDeviceInfoW(list[i].Device, RIDI_DEVICENAME, sb, ref n);
                if (re.IsMatch(sb.ToString())) matching++;
            }
            return keyboards + " keyboard(s) in Raw Input, " + matching + " of them matching";
        }

        // 0 = confirmed, 1 = timed out, 2 = Raw Input could not be set up, 3 = the key stayed held
        // (Failure says "stuck" or "held").
        public int Run(int seconds, string devicePattern, string bluetoothPattern)
        {
            target = new Regex(devicePattern, RegexOptions.IgnoreCase);
            appleBluetooth = new Regex(bluetoothPattern, RegexOptions.IgnoreCase);
            clock = Stopwatch.StartNew();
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
                long end = (long)seconds * 1000;
                int lastShown = -1;
                while (!Done)
                {
                    long now = clock.ElapsedMilliseconds;
                    // The time limit only ends the wait for the press; a press in progress is seen through.
                    if (now >= end && !SawPress) break;
                    if (now >= end + HoldLimitMs + SettleMs + 1000) break;
                    int whole = (int)Math.Ceiling((end - now) / 1000.0);
                    if (!SawPress && whole > 0 && whole % 10 == 0 && whole != lastShown)
                    {
                        Log.ToConsole("    " + whole + " s left", null);
                        lastShown = whole;
                        // A short beep every BeepEverySeconds while nobody has pressed yet (0 = never).
                        if (BeepEverySeconds > 0 && whole % BeepEverySeconds == 0 && now > 0) Attention.Beep(1);
                    }
                    MsgWaitForMultipleObjects(0, IntPtr.Zero, false, 100, QS_ALLINPUT);
                    MSG m;
                    while (PeekMessageW(out m, IntPtr.Zero, 0, 0, PM_REMOVE)) { TranslateMessage(ref m); DispatchMessageW(ref m); }
                    Tick(clock.ElapsedMilliseconds, Keys.IsDown(KeyVk));
                }
                if (Confirmed) return 0;
                if (Failure != null) return 3;
                if (Pressed) { Failure = "held"; return 3; }
                return 1;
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
