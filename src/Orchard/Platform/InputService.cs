using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using Orchard.Core.Battery;
using Orchard.Core.Hid;
using Orchard.Core.Input;
using Orchard.Core.Settings;
using Orchard.Native;

namespace Orchard.Platform;

/// <summary>
/// The input engine. Runs on its own thread with a message loop that owns a message-only window
/// (Raw Input target) and the WH_KEYBOARD_LL hook, so a busy UI thread never delays typing.
/// Keys are attributed to a device by matching hook events with Raw Input events, remapped by
/// <see cref="KeyRemapEngine"/> and re-injected with SendInput tagged with <see cref="KeyInput.OrchardSignature"/>.
/// </summary>
internal sealed class InputService : IDisposable
{
    private const int WM_RUN_COMMANDS = User32.WM_APP + 1;
    private const int RawBufferSize = 16 * 1024;

    private readonly ConcurrentQueue<Action> commands = new();
    private readonly KeyDeviceCorrelator correlator = new();
    private readonly RawDeviceRegistry devices = new();
    private readonly User32.LowLevelKeyboardProc hookProc;
    private readonly User32.WndProc wndProc;
    private readonly nint rawBuffer = Marshal.AllocHGlobal(RawBufferSize);
    private readonly ManualResetEventSlim started = new();
    private readonly Dictionary<nint, AppleKeyState> lastHidState = [];

    private KeyRemapEngine engine;
    private Thread? thread;
    private uint threadId;
    private nint hwnd;
    private nint hook;
    private bool paused;
    private bool applyToAll;

    public InputService(KeyboardSettings settings)
    {
        engine = new KeyRemapEngine(settings);
        applyToAll = settings.ApplyToAllKeyboards;
        hookProc = HookCallback;
        wndProc = WindowProc;
    }

    /// <summary>A Mac function that is not a key press (brightness). Raised on the input thread.</summary>
    public event Action<MacAction>? ActionRequested;

    /// <summary>Battery value seen in a Raw Input report (device name, reading). Raised on the input thread.</summary>
    public event Action<string, BatteryReading>? BatteryReport;

    /// <summary>A device was added or removed. Raised on the input thread.</summary>
    public event Action? DevicesChanged;

    /// <summary>Diagnostic lines (only produced while <see cref="DiagnosticsEnabled"/>). Raised on the input thread.</summary>
    public event Action<string>? Diagnostic;

    public bool DiagnosticsEnabled { get; set; }

    /// <summary>True when Orchard saw an Fn state from a HID report at least once (shown on the Keyboard page).</summary>
    public bool FnSeen { get; private set; }

    public bool HookInstalled => hook != 0;

    public void Start()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "Orchard input" };
        thread.Start();
        started.Wait(TimeSpan.FromSeconds(5));
    }

    public void Configure(KeyboardSettings settings) => Post(() =>
    {
        engine.Configure(settings);
        applyToAll = settings.ApplyToAllKeyboards;
    });

    public void SetPaused(bool value) => Post(() =>
    {
        if (value && !paused)
        {
            Inject(engine.ReleaseAll());
        }

        paused = value;
    });

    public void Dispose()
    {
        if (thread is { IsAlive: true })
        {
            Post(() =>
            {
                Inject(engine.ReleaseAll());
                User32.PostThreadMessage(threadId, User32.WM_QUIT, 0, 0);
            });
            thread.Join(TimeSpan.FromSeconds(3));
        }

        devices.Dispose();
        Marshal.FreeHGlobal(rawBuffer);
        started.Dispose();
    }

    private void Post(Action action)
    {
        commands.Enqueue(action);
        if (threadId != 0)
        {
            User32.PostThreadMessage(threadId, WM_RUN_COMMANDS, 0, 0);
        }
    }

    private void Run()
    {
        threadId = User32.GetCurrentThreadId();
        nint instance = User32.GetModuleHandle(null);
        const string className = "OrchardInputWindow";
        var wc = new User32.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<User32.WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc),
            hInstance = instance,
            lpszClassName = className,
        };
        User32.RegisterClassEx(ref wc);
        hwnd = User32.CreateWindowEx(0, className, "Orchard", 0, 0, 0, 0, 0, User32.HWND_MESSAGE, 0, instance, 0);

        RegisterRawInput();
        hook = User32.SetWindowsHookEx(User32.WH_KEYBOARD_LL, hookProc, instance, 0);
        started.Set();

        while (User32.GetMessage(out User32.MSG msg, 0, 0, 0) > 0)
        {
            if (msg.message == WM_RUN_COMMANDS && msg.hwnd == 0)
            {
                RunCommands();
                continue;
            }

            User32.TranslateMessage(ref msg);
            User32.DispatchMessage(ref msg);
        }

        RunCommands();
        if (hook != 0)
        {
            User32.UnhookWindowsHookEx(hook);
            hook = 0;
        }

        User32.DestroyWindow(hwnd);
    }

    private void RunCommands()
    {
        while (commands.TryDequeue(out Action? a))
        {
            a();
        }
    }

    private void RegisterRawInput()
    {
        uint sink = User32.RIDEV_INPUTSINK;
        User32.RAWINPUTDEVICE[] list =
        [
            new() { usUsagePage = 0x01, usUsage = 0x06, dwFlags = sink | User32.RIDEV_DEVNOTIFY, hwndTarget = hwnd },
            new() { usUsagePage = AppleHidReports.PageVendorFF00, usUsage = 0, dwFlags = sink | User32.RIDEV_PAGEONLY, hwndTarget = hwnd },
            new() { usUsagePage = AppleHidReports.PageAppleVendorTopCase, usUsage = 0, dwFlags = sink | User32.RIDEV_PAGEONLY, hwndTarget = hwnd },
            new() { usUsagePage = AppleHidReports.PageVendorFF01, usUsage = 0, dwFlags = sink | User32.RIDEV_PAGEONLY, hwndTarget = hwnd },
            new() { usUsagePage = AppleHidReports.PageConsumer, usUsage = 0x01, dwFlags = sink, hwndTarget = hwnd },
        ];

        // Register one by one so a refused collection does not block the others.
        foreach (User32.RAWINPUTDEVICE d in list)
        {
            if (!User32.RegisterRawInputDevices([d], 1, (uint)Marshal.SizeOf<User32.RAWINPUTDEVICE>()))
            {
                Log($"Raw Input registration failed for {d.usUsagePage:X4}:{d.usUsage:X4} (error {Marshal.GetLastWin32Error()})");
            }
        }
    }

    private nint WindowProc(nint h, uint msg, nint wParam, nint lParam)
    {
        try
        {
            switch (msg)
            {
                case User32.WM_INPUT:
                    ReadRawInput(lParam);
                    break;
                case User32.WM_INPUT_DEVICE_CHANGE:
                    devices.Invalidate(lParam);
                    lastHidState.Remove(lParam);
                    DevicesChanged?.Invoke();
                    return 0;
            }
        }
        catch (Exception ex)
        {
            Log("Input error: " + ex.Message);
        }

        return User32.DefWindowProc(h, msg, wParam, lParam);
    }

    private void ReadRawInput(nint hRawInput)
    {
        uint size = RawBufferSize;
        uint read = User32.GetRawInputData(hRawInput, User32.RID_INPUT, rawBuffer, ref size, (uint)Marshal.SizeOf<User32.RAWINPUTHEADER>());
        if (read != uint.MaxValue && read > 0)
        {
            HandleRaw(rawBuffer);
        }
    }

    /// <summary>Pull raw input that is already queued (called from the hook so attribution sees it first).</summary>
    private void DrainRawInputBuffer()
    {
        uint headerSize = (uint)Marshal.SizeOf<User32.RAWINPUTHEADER>();
        for (int guard = 0; guard < 8; guard++)
        {
            uint size = RawBufferSize;
            uint count = User32.GetRawInputBuffer(rawBuffer, ref size, headerSize);
            if (count == 0 || count == uint.MaxValue)
            {
                return;
            }

            nint p = rawBuffer;
            for (uint i = 0; i < count; i++)
            {
                HandleRaw(p);
                uint dwSize = (uint)Marshal.ReadInt32(p, 4);
                int align = nint.Size; // NEXTRAWINPUTBLOCK aligns to QWORD on 64-bit
                p += (nint)((dwSize + (uint)align - 1) & ~((uint)align - 1));
            }
        }
    }

    private void HandleRaw(nint p)
    {
        var header = Marshal.PtrToStructure<User32.RAWINPUTHEADER>(p);
        nint data = p + Marshal.SizeOf<User32.RAWINPUTHEADER>();
        if (header.dwType == User32.RIM_TYPEKEYBOARD)
        {
            var kb = Marshal.PtrToStructure<User32.RAWKEYBOARD>(data);
            correlator.AddRaw(new RawKeyEvent(header.hDevice, kb.MakeCode, kb.VKey, (kb.Flags & User32.RI_KEY_BREAK) != 0, Environment.TickCount64));
        }
        else if (header.dwType == User32.RIM_TYPEHID)
        {
            HandleHid(header.hDevice, data);
        }
    }

    private void HandleHid(nint device, nint data)
    {
        RawDeviceInfo? info = devices.Get(device);
        if (info is null || !info.IsApple)
        {
            return;
        }

        int sizeHid = Marshal.ReadInt32(data);
        int count = Marshal.ReadInt32(data, 4);
        if (sizeHid <= 0 || count <= 0 || sizeHid * count > RawBufferSize)
        {
            return;
        }

        for (int i = 0; i < count; i++)
        {
            var report = new byte[sizeHid];
            Marshal.Copy(data + 8 + (i * sizeHid), report, 0, sizeHid);
            if (DiagnosticsEnabled)
            {
                Log($"HID {info.UsagePage:X4}:{info.Usage:X4} {info.Id}: {Convert.ToHexString(report)}");
            }

            HandleAppleReport(info, report);
        }
    }

    private void HandleAppleReport(RawDeviceInfo info, byte[] report)
    {
        if (AppleHidReports.TryParseBatteryReport(report, out BatteryReading battery))
        {
            if (info.Decoder is { } dec && AppleHidReports.BatteryFromUsages(dec.AbsoluteStateOfCharge(report), dec.Charging(report)) is { } decoded)
            {
                battery = decoded;
            }

            BatteryReport?.Invoke(info.Name, battery);
            return;
        }

        AppleKeyState state;
        if (info.Decoder is { } decoder)
        {
            state = AppleHidReports.FromUsages(decoder.UsagesOn(report));
            if (!state.Fn && AppleHidReports.TryParseA1314FnReport(report, out AppleKeyState legacy) && report[0] == AppleHidReports.A1314FnReportId)
            {
                state = legacy;
            }
        }
        else if (!AppleHidReports.TryParseA1314FnReport(report, out state))
        {
            return;
        }

        lastHidState.TryGetValue(info.Handle, out AppleKeyState previous);
        lastHidState[info.Handle] = state;

        if (paused)
        {
            return;
        }

        if (info.CanReportFn && state.Fn != previous.Fn)
        {
            FnSeen = true;
            engine.SetFn(state.Fn);
            Log("Fn " + (state.Fn ? "down" : "up"));
        }

        if (info.CanReportEject && state.Eject != previous.Eject)
        {
            RemapResult r = engine.Eject(state.Eject);
            Inject(r.Keys);
        }
    }

    private nint HookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode != User32.HC_ACTION)
        {
            return User32.CallNextHookEx(hook, nCode, wParam, lParam);
        }

        try
        {
            var k = Marshal.PtrToStructure<User32.KBDLLHOOKSTRUCT>(lParam);
            bool up = (k.flags & User32.LLKHF_UP) != 0;
            bool injected = (k.flags & User32.LLKHF_INJECTED) != 0;
            var input = new KeyInput((ushort)k.vkCode, (ushort)k.scanCode, up, injected, k.dwExtraInfo);

            if (paused)
            {
                return User32.CallNextHookEx(hook, nCode, wParam, lParam);
            }

            KeySource source = KeySource.Other;
            RawDeviceInfo? info = null;
            if (!injected)
            {
                DrainRawInputBuffer();
                nint device = correlator.Resolve((ushort)k.scanCode, (ushort)k.vkCode, up, Environment.TickCount64);
                info = devices.Get(device);
                if (info?.IsAppleKeyboard == true)
                {
                    source = KeySource.Apple;
                    engine.ActiveProductId = info.Id?.ProductId;
                }
                else if (applyToAll)
                {
                    source = KeySource.Apple;
                }
            }

            RemapResult result = engine.Process(input, source);
            if (DiagnosticsEnabled && !injected)
            {
                Log($"Key {VirtualKeys.Name(input.Vk)}{(up ? "↑" : "↓")} scan {k.scanCode:X3} from {(info?.Id?.ToString() ?? "unknown device")} as {source} -> {result}");
            }

            Inject(result.Keys);
            foreach (MacAction action in result.Actions)
            {
                ActionRequested?.Invoke(action);
            }

            if (result.Suppress)
            {
                return 1;
            }
        }
        catch (Exception ex)
        {
            Log("Hook error: " + ex.Message);
        }

        return User32.CallNextHookEx(hook, nCode, wParam, lParam);
    }

    private void Inject(IReadOnlyList<KeyOutput> keys)
    {
        if (keys.Count == 0)
        {
            return;
        }

        var inputs = new User32.INPUT[keys.Count];
        for (int i = 0; i < keys.Count; i++)
        {
            KeyOutput key = keys[i];
            uint flags = key.IsUp ? User32.KEYEVENTF_KEYUP : 0;
            if (VirtualKeys.IsExtended(key.Vk))
            {
                flags |= User32.KEYEVENTF_EXTENDEDKEY;
            }

            inputs[i] = new User32.INPUT
            {
                type = User32.INPUT_KEYBOARD,
                u = new User32.INPUTUNION
                {
                    ki = new User32.KEYBDINPUT
                    {
                        wVk = key.Vk,
                        wScan = key.Vk == VirtualKeys.MenuMask ? (ushort)0 : (ushort)User32.MapVirtualKey(key.Vk, 0),
                        dwFlags = flags,
                        dwExtraInfo = KeyInput.OrchardSignature,
                    },
                },
            };
        }

        uint sent = User32.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<User32.INPUT>());
        if (sent != inputs.Length)
        {
            Log(string.Create(CultureInfo.InvariantCulture, $"SendInput sent {sent}/{inputs.Length} (blocked by UIPI or another app?)"));
        }
    }

    private void Log(string line)
    {
        if (DiagnosticsEnabled || line.Contains("error", StringComparison.OrdinalIgnoreCase) || line.Contains("failed", StringComparison.OrdinalIgnoreCase))
        {
            Diagnostic?.Invoke(DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + line);
        }
    }
}
