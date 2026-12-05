using System.Management;
using System.Runtime.InteropServices;

namespace Orchard.Platform;

/// <summary>
/// Display brightness: built-in panels through WMI (root\wmi WmiMonitorBrightnessMethods),
/// external monitors through DDC/CI (VCP code 0x10) via dxva2. Calls are slow, so they run on a
/// worker and rapid key presses are coalesced.
/// </summary>
internal sealed class Brightness
{
    private const byte VcpBrightness = 0x10;
    private readonly object gate = new();
    private int pendingSteps;
    private bool running;

    /// <summary>Percent per key press.</summary>
    public int Step { get; set; } = 6;

    public event Action<string>? Error;

    public void Change(int direction)
    {
        lock (gate)
        {
            pendingSteps += Math.Sign(direction);
            if (running)
            {
                return;
            }

            running = true;
        }

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                Worker();
            }
            catch (Exception ex)
            {
                // A thread-pool exception would close Orchard; a failed brightness step is not worth that.
                lock (gate)
                {
                    pendingSteps = 0;
                    running = false;
                }

                AppLog.Error("brightness", ex);
                Error?.Invoke("Brightness error: " + ex.Message);
            }
        });
    }

    private void Worker()
    {
        while (true)
        {
            int steps;
            lock (gate)
            {
                steps = pendingSteps;
                pendingSteps = 0;
                if (steps == 0)
                {
                    running = false;
                    return;
                }
            }

            int delta = steps * Step;
            bool any = false;
            try
            {
                any |= ChangeWmi(delta);
            }
            catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
            {
                // No WMI brightness (desktop PC): fall through to DDC/CI.
            }

            try
            {
                any |= ChangeDdc(delta);
            }
            catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException)
            {
                Error?.Invoke("DDC/CI brightness failed: " + ex.Message);
            }

            if (!any)
            {
                Error?.Invoke("No display supports brightness control from Windows (WMI or DDC/CI).");
            }
        }
    }

    private static bool ChangeWmi(int delta)
    {
        using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\wmi"), new ObjectQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE"));
        byte current = 50;
        bool found = false;
        foreach (ManagementObject o in searcher.Get().Cast<ManagementObject>())
        {
            using (o)
            {
                current = (byte)o["CurrentBrightness"];
                found = true;
            }
        }

        if (!found)
        {
            return false;
        }

        byte target = (byte)Math.Clamp(current + delta, 0, 100);
        using var methods = new ManagementObjectSearcher(new ManagementScope(@"root\wmi"), new ObjectQuery("SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE"));
        foreach (ManagementObject m in methods.Get().Cast<ManagementObject>())
        {
            using (m)
            {
                m.InvokeMethod("WmiSetBrightness", [(uint)1, target]);
            }
        }

        return true;
    }

    private static bool ChangeDdc(int delta)
    {
        bool any = false;
        var monitors = new List<nint>();
        EnumDisplayMonitors(0, 0, (h, _, _, _) =>
        {
            monitors.Add(h);
            return true;
        }, 0);

        foreach (nint hMonitor in monitors)
        {
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
            {
                continue;
            }

            var physical = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, physical))
            {
                continue;
            }

            try
            {
                foreach (PHYSICAL_MONITOR pm in physical)
                {
                    if (GetVCPFeatureAndVCPFeatureReply(pm.hPhysicalMonitor, VcpBrightness, 0, out uint current, out uint max) && max > 0)
                    {
                        int step = (int)Math.Max(1, max * Math.Abs(delta) / 100) * Math.Sign(delta);
                        uint target = (uint)Math.Clamp((int)current + step, 0, (int)max);
                        any |= SetVCPFeature(pm.hPhysicalMonitor, VcpBrightness, target);
                    }
                }
            }
            finally
            {
                DestroyPhysicalMonitors(count, physical);
            }
        }

        return any;
    }

    private delegate bool MonitorEnumProc(nint hMonitor, nint hdc, nint lprcMonitor, nint dwData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public nint hPhysicalMonitor;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(nint hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVCPFeatureAndVCPFeatureReply(nint hMonitor, byte bVCPCode, nint pvct, out uint pdwCurrentValue, out uint pdwMaximumValue);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetVCPFeature(nint hMonitor, byte bVCPCode, uint dwNewValue);
}
