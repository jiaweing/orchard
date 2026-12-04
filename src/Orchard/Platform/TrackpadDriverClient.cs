using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Orchard.Core.Drivers;
using Orchard.Core.Gestures;
using Orchard.Native;

namespace Orchard.Platform;

/// <summary>
/// Talks to an installed MagicTrackpad2ForWindows driver through its public interfaces only
/// (Parameters registry values, the USB named pipe and the Bluetooth control device).
/// </summary>
internal static class TrackpadDriverClient
{
    public static bool IsInstalled()
    {
        using RegistryKey? usb = Registry.LocalMachine.OpenSubKey(TrackpadDriverSettings.UsbServiceKey);
        using RegistryKey? bt = Registry.LocalMachine.OpenSubKey(TrackpadDriverSettings.BluetoothServiceKey);
        return usb is not null || bt is not null;
    }

    public static TrackpadDriverSettings ReadSettings() =>
        TrackpadDriverSettings.FromStores(
            new RegistryDwordStore(Registry.LocalMachine, TrackpadDriverSettings.UsbParametersKey),
            new RegistryDwordStore(Registry.LocalMachine, TrackpadDriverSettings.BluetoothParametersKey));

    /// <summary>Battery from the driver: USB pipe first, then the Bluetooth control device. Null if unavailable.</summary>
    public static int? ReadBattery()
    {
        if (PipeCommand(TrackpadDriverControl.PipeGetBattery) is { } usb)
        {
            return TrackpadDriverControl.BatteryPercent(usb);
        }

        return Ioctl(TrackpadDriverControl.IoctlGetBattery, wantOutput: true, out uint bt)
            ? TrackpadDriverControl.BatteryPercent(bt)
            : null;
    }

    /// <summary>Ask both driver halves to re-read their Parameters (best effort).</summary>
    public static void Reload()
    {
        PipeCommand(TrackpadDriverControl.PipeReload);
        Ioctl(TrackpadDriverControl.IoctlReload, wantOutput: false, out _);
    }

    /// <summary>
    /// Save settings by starting Orchard elevated with --apply-trackpad-driver-settings
    /// (the values live under HKLM). Returns the helper's exit code, or -1 if UAC was declined.
    /// </summary>
    public static Task<int> SaveElevatedAsync(TrackpadDriverSettings settings) => Task.Run(() =>
    {
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                Arguments = "--apply-trackpad-driver-settings \"" + settings.ToArgument() + "\"",
                Verb = "runas",
                UseShellExecute = true,
            });
            if (p is null)
            {
                return 1;
            }

            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return -1;
        }
    });

    /// <summary>Runs in the elevated helper process: write both Parameters keys that exist, then reload.</summary>
    public static int ApplyFromArgument(string? argument)
    {
        if (!TrackpadDriverSettings.TryParseArgument(argument, out Dictionary<string, int> values))
        {
            return 2;
        }

        int written = 0;
        foreach ((string service, string parameters) in new[]
                 {
                     (TrackpadDriverSettings.UsbServiceKey, TrackpadDriverSettings.UsbParametersKey),
                     (TrackpadDriverSettings.BluetoothServiceKey, TrackpadDriverSettings.BluetoothParametersKey),
                 })
        {
            using RegistryKey? serviceKey = Registry.LocalMachine.OpenSubKey(service);
            if (serviceKey is null)
            {
                continue; // that half of the driver is not installed
            }

            using RegistryKey key = Registry.LocalMachine.CreateSubKey(parameters);
            foreach ((string name, int value) in values)
            {
                key.SetValue(name, value, RegistryValueKind.DWord);
            }

            written++;
        }

        if (written == 0)
        {
            return 3;
        }

        Reload();
        return 0;
    }

    private static uint? PipeCommand(byte command)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", TrackpadDriverControl.UsbPipeName, PipeDirection.InOut);
            pipe.Connect(250);
            pipe.WriteByte(command);
            pipe.Flush();
            var reply = new byte[2];
            int read = 0;
            while (read < reply.Length)
            {
                int n = pipe.Read(reply, read, reply.Length - read);
                if (n <= 0)
                {
                    return null;
                }

                read += n;
            }

            return TrackpadDriverControl.TryParsePipeReply(reply, out byte payload) ? payload : null;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool Ioctl(uint code, bool wantOutput, out uint value)
    {
        value = 0;
        using SafeFileHandle h = Kernel32.OpenReadWrite(TrackpadDriverControl.BluetoothControlDevice);
        if (h.IsInvalid)
        {
            return false;
        }

        uint[] output = new uint[1];
        bool ok = DeviceIoControl(h, code, 0, 0, wantOutput ? output : null, wantOutput ? 4u : 0u, out _, 0);
        value = output[0];
        return ok;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle hDevice, uint dwIoControlCode, nint lpInBuffer, uint nInBufferSize, [Out] uint[]? lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, nint lpOverlapped);
}
