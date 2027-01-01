using System.IO.Pipes;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using OpenMagicMouse.Backend;
using OpenMagicMouse.Gestures;
using OpenMagicMouse.Models;
using OpenMagicMouse.Scrolling;

namespace Orchard.Platform;

/// <summary>Runs the mouse input engine in Orchard's interactive session.</summary>
internal sealed class MagicMouseRuntime : IDisposable
{
    private readonly Mutex sessionOwner;
    private readonly LowLevelWheelFilter wheelFilter = new();
    private readonly MacScrollPhysicsEngine scrolling;
    private readonly MultiTouchGestureEngine gestures;
    private readonly CancellationTokenSource stop = new();
    private readonly Task reader;
    private readonly object engineLock = new();

    private readonly Action batteryChanged;
    private int batteryPercent = -1;
    private bool disposed;

    private MagicMouseRuntime(Mutex sessionOwner, Action batteryChanged)
    {
        this.sessionOwner = sessionOwner;
        this.batteryChanged = batteryChanged;
        Config = GestureConfig.LoadOrDefault();
        scrolling = new(Config, wheelFilter: wheelFilter);
        gestures = new(Config, (action, _) => ActionExecutor.Execute(action));
        reader = Task.Run(() => ReadFramesAsync(stop.Token));
    }

    public GestureConfig Config { get; }

    public int BatteryPercent => Volatile.Read(ref batteryPercent);

    public static MagicMouseRuntime? TryStart(Action batteryChanged)
    {
        if (!OpenMagicMouseCompanion.IsInstalled)
        {
            return null;
        }

        // Shared with the legacy tray so it and Orchard cannot both generate input.
        var owner = new Mutex(true, @"Local\OpenMagicMouseTrayUI", out bool created);
        if (created)
        {
            return new MagicMouseRuntime(owner, batteryChanged);
        }

        owner.Dispose();
        return null;
    }

    public void ApplySettings()
    {
        Config.Save();
        lock (engineLock)
        {
            scrolling.UpdateConfig(Config);
            gestures.UpdateConfig(Config);
        }
    }

    private async Task ReadFramesAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", "OpenMagicMouseTouch",
                    PipeDirection.In, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
                await pipe.ConnectAsync(1500, token);
                if (!IsServicePipe(pipe.SafePipeHandle))
                {
                    await Task.Delay(1000, token);
                    continue;
                }

                AppLog.Write("Magic Mouse: connected to the Bluetooth mouse service.");
                using var stream = new StreamReader(pipe);
                bool firstFrame = true;
                while (await stream.ReadLineAsync(token) is { } line)
                {
                    if (TouchWireProtocol.TryParseHello(line, out int percent, out bool mouseConnected))
                    {
                        if (mouseConnected)
                        {
                            ReadBattery(percent);
                        }
                    }
                    else if (TouchWireProtocol.TryParseFrame(line, out TouchFrame? frame) && frame is not null)
                    {
                        if (firstFrame)
                        {
                            AppLog.Write("Magic Mouse: received Bluetooth touch data from the background service.");
                            firstFrame = false;
                        }

                        ReadBattery(frame.BatteryPercent);
                        lock (engineLock)
                        {
                            scrolling.ProcessFrame(frame);
                            gestures.ProcessFrame(frame);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or ManagementException or UnauthorizedAccessException)
            {
                // The service may be starting or the connection may have been interrupted.
            }

            await Task.Delay(1000, token);
        }
    }

    private void ReadBattery(int percent)
    {
        if (percent is >= 0 and <= 100 && Interlocked.Exchange(ref batteryPercent, percent) != percent)
        {
            batteryChanged();
        }
    }

    private static bool IsServicePipe(SafePipeHandle pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe, out uint server))
        {
            return false;
        }

        using var query = new ManagementObjectSearcher(
            "SELECT ProcessId FROM Win32_Service WHERE Name='OpenMagicMouseService' AND State='Running'");
        using var matches = query.Get();
        foreach (ManagementObject service in matches)
        {
            using (service)
            {
                if (service["ProcessId"] is uint pid && pid == server)
                {
                    return true;
                }
            }
        }

        return false;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        stop.Cancel();
        try
        {
            reader.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            scrolling.Dispose();
            wheelFilter.Dispose();
            stop.Dispose();
            sessionOwner.Dispose();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);
}
