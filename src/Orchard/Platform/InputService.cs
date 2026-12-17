using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using Orchard.Core.Battery;
using Orchard.Core.Devices;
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
/// <para>
/// Windows skips a low-level hook that is slow to answer and may remove it without notice, so the hook
/// does as little as possible, the thread runs at high priority, and <see cref="StuckKeyGuard"/> (fed from
/// Raw Input and a 250 ms timer) releases keys whose key-up the hook missed and reinstalls a dead hook.
/// </para>
/// </summary>
internal sealed class InputService : IDisposable
{
    private const int WM_RUN_COMMANDS = User32.WM_APP + 1;
    private const int RawBufferSize = 16 * 1024;
    private const nuint GuardTimerId = 1;
    private const uint GuardTimerMs = 250;
    private const nuint RefreshTimerId = 2;

    private readonly ConcurrentQueue<Action> commands = new();
    private readonly KeyDeviceCorrelator correlator = new();
    private readonly StuckKeyGuard guard = new();
    private readonly RawDeviceRegistry devices = new();
    private readonly User32.LowLevelKeyboardProc hookProc;
    private readonly User32.WndProc wndProc;
    private readonly RawInputMemory rawMemory = new(RawBufferSize);
    private readonly ManualResetEventSlim started = new();
    private readonly Dictionary<nint, AppleKeyState> lastHidState = [];
    private readonly InputDeviceRefreshSchedule refreshSchedule = new();

    // The globe key driver's ModifierLayout (driver 1.7.0.0): already applied to keys from a keyboard on the driver.
    private ModifierLayout driverLayout;

    // Re-read the driver's ModifierLayout every this many guard ticks (1 s).
    private const int DriverLayoutEveryTicks = 4;
    private const int MaxIncompleteRetries = 5;
    private int guardTicks;
    private int incompleteRetries;

    // The Apple devices line last written to orchard.log; a refresh writes again only when it changed.
    private string lastDeviceSummary = string.Empty;

    private readonly KeyRemapEngine engine;
    private readonly KeyHookProcessor processor;
    private Thread? thread;
    private uint threadId;
    private nint hwnd;
    private nint hook;
    private bool paused;
    private bool applyToAll;

    // A hook answer this late may have let Windows pass the key on: KeyHookProcessor.LateAnswerMs, or less when
    // this PC's LowLevelHooksTimeout is shorter.
    private readonly uint lateAnswerMs = LateAnswerMs();

    public InputService(KeyboardSettings settings)
    {
        engine = new KeyRemapEngine(settings);
        applyToAll = settings.ApplyToAllKeyboards;
        processor = new KeyHookProcessor(engine, correlator, guard, SourceOf, vk => (User32.GetAsyncKeyState(vk) & 0x8000) != 0);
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
        // Above normal so a busy PC (builds at normal priority) does not delay the hook past Windows' timeout.
        thread = new Thread(Run) { IsBackground = true, Name = "Orchard input", Priority = ThreadPriority.Highest };
        thread.Start();
        started.Wait(TimeSpan.FromSeconds(5));
    }

    public void Configure(KeyboardSettings settings) => Post(() =>
    {
        engine.Configure(settings);
        applyToAll = settings.ApplyToAllKeyboards;
        driverLayout = KeyboardDriverClient.ReadDriverModifierLayout();
    });

    /// <summary>
    /// Read every input device and the globe key driver's settings again: now, and once more when device changes have
    /// settled. For after a driver install or removal, and the Keyboard tab's refresh.
    /// </summary>
    public void RefreshDevices() => Post(() =>
    {
        RefreshNow("requested");
        ScheduleRefresh();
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
        if (thread is not { IsAlive: true })
        {
            // Only once the input thread is gone: it reads Raw Input into this memory. If it is still stuck, the
            // process is exiting anyway and the memory goes with it.
            rawMemory.Dispose();
        }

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

        (int registered, int wanted) = RegisterRawInput();
        driverLayout = KeyboardDriverClient.ReadDriverModifierLayout();
        PrepareDevices();
        WarmUp();
        hook = User32.SetWindowsHookEx(User32.WH_KEYBOARD_LL, hookProc, instance, 0);
        string hookText = hook != 0 ? "installed" : $"failed to install (error {Marshal.GetLastWin32Error()})";
        if (hook == 0)
        {
            Log("Keyboard hook " + hookText);
        }

        lastDeviceSummary = RawDeviceRegistry.DescribeApple(devices.All);
        FileLog(string.Create(
            CultureInfo.InvariantCulture,
            $"keyboard hook {hookText}, Raw Input {registered} of {wanted} registered, {devices.Count} input devices, driver modifier layout {driverLayout}. {lastDeviceSummary}"));

        User32.SetTimer(hwnd, GuardTimerId, GuardTimerMs, 0);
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
        User32.KillTimer(hwnd, GuardTimerId);
        User32.KillTimer(hwnd, RefreshTimerId);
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
            try
            {
                a();
            }
            catch (Exception ex)
            {
                // An exception here would end the input thread, and with it the whole app.
                AppLog.Error("input command", ex);
                Log("Input command error: " + ex.Message);
            }
        }
    }

    private (int Registered, int Wanted) RegisterRawInput()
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
        int registered = 0;
        foreach (User32.RAWINPUTDEVICE d in list)
        {
            if (User32.RegisterRawInputDevices([d], 1, (uint)Marshal.SizeOf<User32.RAWINPUTDEVICE>()))
            {
                registered++;
            }
            else
            {
                string line = $"Raw Input registration failed for {d.usUsagePage:X4}:{d.usUsage:X4} (error {Marshal.GetLastWin32Error()})";
                Log(line);
                FileLog(line);
            }
        }

        return (registered, list.Length);
    }

    /// <summary>Read every device's details now, so the hook never has to on a first key press.</summary>
    private void PrepareDevices()
    {
        try
        {
            uint count = 0;
            uint size = (uint)Marshal.SizeOf<User32.RAWINPUTDEVICELIST>();
            if (User32.GetRawInputDeviceList(null, ref count, size) == uint.MaxValue || count == 0)
            {
                return;
            }

            var list = new User32.RAWINPUTDEVICELIST[count];
            uint got = User32.GetRawInputDeviceList(list, ref count, size);
            if (got == uint.MaxValue)
            {
                return;
            }

            for (int i = 0; i < got; i++)
            {
                devices.Get(list[i].hDevice);
            }
        }
        catch (Exception ex)
        {
            Log("Device list error: " + ex.Message);
        }
    }

    /// <summary>Run the remap and guard code once on throwaway objects, so the first real key press does not wait for the JIT.</summary>
    private void WarmUp()
    {
        try
        {
            var e = new KeyRemapEngine(engine.Settings);
            var g = new StuckKeyGuard();
            g.OnRawKey(new RawKeyEvent(1, 0x5B, VirtualKeys.LWin, false, 1) { E0 = true });
            g.OnHookKey(KeyInput.Down(VirtualKeys.LWin), 1);
            e.Process(KeyInput.Down(VirtualKeys.LWin), KeySource.Apple);
            e.Process(KeyInput.Down(VirtualKeys.Tab), KeySource.Apple);
            g.OnRawKey(new RawKeyEvent(1, 0x5B, VirtualKeys.LWin, true, 2) { E0 = true });
            g.CheckBeforeEvent(e, g.LastSequence + 1);
            g.CheckOnTimer(e, 10_000);
            e.ReleaseAll();
            new KeyDeviceCorrelator().Resolve(0x5B, VirtualKeys.LWin, false, 0);

            // The hook's own path, order guard included.
            var p = new KeyHookProcessor(new KeyRemapEngine(engine.Settings), new KeyDeviceCorrelator(), new StuckKeyGuard(), _ => KeySource.Apple, _ => false);
            p.OnRaw(new RawKeyEvent(1, 0x5B, VirtualKeys.LWin, false, 1) { E0 = true });
            p.OnHook(KeyInput.Down(VirtualKeys.LWin, 0x5B), 1);
            p.OnHook(KeyInput.Down(VirtualKeys.Tab, 0x0F), 2);
            p.OnHook(KeyInput.Up(VirtualKeys.Tab, 0x0F), 3);
            p.OnHook(KeyInput.Up(VirtualKeys.LWin, 0x5B), 4);
        }
        catch (Exception ex)
        {
            Log("Warm-up error: " + ex.Message);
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
                case User32.WM_TIMER when wParam == (nint)GuardTimerId:
                    OnGuardTimer();
                    return 0;
                case User32.WM_TIMER when wParam == (nint)RefreshTimerId:
                    OnRefreshTimer();
                    return 0;
                case User32.WM_INPUT_DEVICE_CHANGE:
                    devices.Invalidate(lParam);
                    lastHidState.Remove(lParam);
                    if (wParam == User32.GIDC_REMOVAL)
                    {
                        guard.OnDeviceRemoved(lParam, Environment.TickCount64);
                    }
                    else
                    {
                        devices.Get(lParam); // read it now, not in the hook
                    }

                    // A keyboard that just arrived may not have answered every query yet, and a driver install
                    // restarts it on another driver: read everything again once the changes settle.
                    incompleteRetries = 0;
                    ScheduleRefresh();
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
        nint rawBuffer = rawMemory.Pointer;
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
        nint rawBuffer = rawMemory.Pointer;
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
            var raw = new RawKeyEvent(header.hDevice, kb.MakeCode, kb.VKey, (kb.Flags & User32.RI_KEY_BREAK) != 0, Environment.TickCount64)
            {
                E0 = (kb.Flags & User32.RI_KEY_E0) != 0,
            };
            processor.OnRaw(raw);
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
        // The reports must lie inside the Raw Input memory (data points into it, after this one's header).
        long end = (long)(data - rawMemory.Pointer) + 8 + ((long)sizeHid * count);
        if (sizeHid <= 0 || count <= 0 || end > rawMemory.Size)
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

        if (info.CanReportLock && state.Lock != previous.Lock)
        {
            Log("Lock key " + (state.Lock ? "down" : "up"));
            Inject(engine.LockKey(state.Lock).Keys);
        }
    }

    /// <summary>
    /// Apple keyboard or not, for a Raw Input device; also picks the top-row layout of that keyboard and the modifier swap
    /// its driver already applies.
    /// </summary>
    private KeySource SourceOf(nint device)
    {
        RawDeviceInfo? info = devices.Get(device);
        if (info?.IsAppleKeyboard == true)
        {
            engine.ActiveProductId = info.Id?.ProductId;
            engine.HardwareLayout = info.ThroughOrchardDriver ? driverLayout : ModifierLayout.Native;
            return KeySource.Apple;
        }

        engine.HardwareLayout = ModifierLayout.Native;
        return applyToAll ? KeySource.Apple : KeySource.Other;
    }

    private void ScheduleRefresh()
    {
        long wait = refreshSchedule.Request(Environment.TickCount64);
        User32.SetTimer(hwnd, RefreshTimerId, (uint)Math.Max(10, wait), 0);
    }

    private void OnRefreshTimer()
    {
        long now = Environment.TickCount64;
        User32.KillTimer(hwnd, RefreshTimerId);
        if (refreshSchedule.TakeDue(now))
        {
            RefreshNow("devices changed");
        }
        else if (refreshSchedule.RemainingMs(now) is { } wait)
        {
            User32.SetTimer(hwnd, RefreshTimerId, (uint)Math.Max(10, wait), 0);
        }
    }

    /// <summary>Forget every cached device and read them all again, with the driver's ModifierLayout.</summary>
    private void RefreshNow(string why)
    {
        devices.Clear();
        driverLayout = KeyboardDriverClient.ReadDriverModifierLayout();
        PrepareDevices();
        Log($"Devices read again ({why}): {devices.Count} devices, driver modifier layout {driverLayout}");
        string summary = RawDeviceRegistry.DescribeApple(devices.All);
        if (summary != lastDeviceSummary)
        {
            lastDeviceSummary = summary;
            FileLog($"devices changed ({why}): {devices.Count} input devices, driver modifier layout {driverLayout}. {summary}");
        }

        // A keyboard still starting (its driver not known yet): once more after the settle time, a few times at most.
        if (devices.HasIncomplete && incompleteRetries < MaxIncompleteRetries)
        {
            incompleteRetries++;
            ScheduleRefresh();
        }
        else
        {
            incompleteRetries = 0;
        }
    }

    /// <summary>
    /// The globe key driver's ModifierLayout as the registry has it now. The Keyboard tab, the install script or the uninstall
    /// can change it while Orchard runs; the driver applies a change within a moment, so Orchard follows within a second.
    /// </summary>
    private void FollowDriverLayout()
    {
        ModifierLayout now = KeyboardDriverClient.ReadDriverModifierLayout();
        if (now != driverLayout)
        {
            Log($"Driver modifier layout changed: {driverLayout} -> {now}");
            FileLog($"globe key driver modifier layout changed: {driverLayout} -> {now}");
            driverLayout = now;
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
            long now = Environment.TickCount64;

            if (paused)
            {
                processor.OnHookWhilePaused(input, now);
                return User32.CallNextHookEx(hook, nCode, wParam, lParam);
            }

            if (!injected)
            {
                DrainRawInputBuffer();
            }

            HookOutcome outcome = processor.OnHook(input, now);
            if (outcome.Released.Count > 0)
            {
                Inject(outcome.Released);
                Log("Stuck-key guard: the hook missed a key-up, released " + string.Join(" ", outcome.Released));
            }

            RemapResult result = outcome.Result;
            if (DiagnosticsEnabled && !injected)
            {
                RawDeviceInfo? info = devices.Get(outcome.Device);
                Log($"Key {VirtualKeys.Name(input.Vk)}{(up ? "↑" : "↓")} scan {k.scanCode:X3} from {(info?.Id?.ToString() ?? "unknown device")} as {outcome.Source} -> {result}"
                    + (outcome.Reordered ? " (order guard: sent after Orchard's own keys)" : string.Empty));
            }

            Inject(result.Keys);
            foreach (MacAction action in result.Actions)
            {
                ActionRequested?.Invoke(action);
            }

            // How long after the key happened the hook answers: only a late answer lets Windows pass the original on.
            processor.OnAnswered(input, unchecked((uint)Environment.TickCount - k.time) >= lateAnswerMs);
            if (result.Suppress)
            {
                return 1;
            }
        }
        catch (Exception ex)
        {
            Log("Hook error: " + ex.Message); // no file write here: the hook must answer Windows fast
        }

        return User32.CallNextHookEx(hook, nCode, wParam, lParam);
    }

    private void OnGuardTimer()
    {
        long now = Environment.TickCount64;
        if (++guardTicks % DriverLayoutEveryTicks == 0)
        {
            FollowDriverLayout();
        }

        if (!paused)
        {
            IReadOnlyList<KeyOutput> missed = guard.CheckOnTimer(engine, now);
            if (missed.Count > 0)
            {
                Inject(missed);
                Log("Stuck-key guard: the hook missed a key-up, released " + string.Join(" ", missed));
            }

            IReadOnlyList<KeyOutput> stray = processor.ReleaseStrayDowns();
            if (stray.Count > 0)
            {
                Inject(stray);
                Log("Stuck-key guard: Windows got a key-down Orchard meant to swallow (hook too slow), released " + string.Join(" ", stray));
            }
        }

        if (guard.HookLooksDead(now))
        {
            ReinstallHook(now);
        }
    }

    /// <summary>
    /// Key events reach Raw Input but not the hook: Windows removed it (it does that, without notice, to
    /// a hook that answers too slowly) or it never installed. Let go of everything Orchard holds, then hook again.
    /// </summary>
    private void ReinstallHook(long now)
    {
        Inject(engine.ReleaseAll(hookMissedEvents: true));
        if (hook != 0)
        {
            User32.UnhookWindowsHookEx(hook); // fails quietly if Windows already removed it
        }

        hook = User32.SetWindowsHookEx(User32.WH_KEYBOARD_LL, hookProc, User32.GetModuleHandle(null), 0);
        guard.OnHookReinstalled(now);
        string line = hook != 0
            ? "Keyboard hook got no events while keys were typed (Windows may have removed it); released all keys and reinstalled it"
            : $"Keyboard hook reinstall failed (error {Marshal.GetLastWin32Error()})";
        Log(line);
        FileLog(line);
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

        // Counted before SendInput: called from the hook, SendInput can run the hook for these keys before it returns.
        processor.OnSent(inputs.Length, Environment.TickCount64); // each comes back through the hook, tagged
        uint sent = User32.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<User32.INPUT>());
        if (sent != inputs.Length)
        {
            processor.OnNotSent(inputs.Length - (int)sent);
            Log(string.Create(CultureInfo.InvariantCulture, $"SendInput sent {sent}/{inputs.Length} (blocked by UIPI or another app?)"));
        }
    }

    private static uint LateAnswerMs()
    {
        uint ms = (uint)KeyHookProcessor.LateAnswerMs;
        try
        {
            using Microsoft.Win32.RegistryKey? desktop = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            if (desktop?.GetValue("LowLevelHooksTimeout") is { } value
                && uint.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out uint timeout)
                && timeout > 0)
            {
                ms = Math.Min(ms, Math.Max(10u, timeout / 2));
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // keep the default
        }

        return ms;
    }

    /// <summary>
    /// A line for orchard.log: hook state, devices found, driver changes. Never keys. Written off this thread, so a slow
    /// disk never delays the hook.
    /// </summary>
    private static void FileLog(string line) => ThreadPool.QueueUserWorkItem(static l => AppLog.Write("Input: " + l), line, preferLocal: false);

    private void Log(string line)
    {
        if (DiagnosticsEnabled || line.Contains("error", StringComparison.OrdinalIgnoreCase) || line.Contains("failed", StringComparison.OrdinalIgnoreCase))
        {
            Diagnostic?.Invoke(DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + line);
        }
    }
}
