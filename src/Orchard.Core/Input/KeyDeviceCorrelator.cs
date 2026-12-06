namespace Orchard.Core.Input;

/// <summary>A keyboard event as reported by Raw Input (WM_INPUT), which carries the device handle.</summary>
/// <param name="Device">RAWINPUTHEADER.hDevice.</param>
/// <param name="MakeCode">RAWKEYBOARD.MakeCode.</param>
/// <param name="Vk">RAWKEYBOARD.VKey (generic, e.g. VK_SHIFT rather than VK_LSHIFT).</param>
/// <param name="IsUp">RI_KEY_BREAK was set.</param>
/// <param name="Time">Tick count (ms) when it was read.</param>
public readonly record struct RawKeyEvent(nint Device, ushort MakeCode, ushort Vk, bool IsUp, long Time)
{
    /// <summary>RI_KEY_E0 was set (tells right Ctrl and right Alt from the left ones).</summary>
    public bool E0 { get; init; }

    /// <summary>Order number given by <see cref="StuckKeyGuard.OnRawKey"/> (0 when not counted).</summary>
    public long Sequence { get; init; }
}

/// <summary>
/// Works out which keyboard produced a WH_KEYBOARD_LL event. The low-level hook has no device
/// handle, Raw Input does; the two streams describe the same keystrokes, so Orchard matches them by
/// scan code and direction within a short time window. When no raw event matches (Windows may call
/// the hook before the raw input message is queued), the most recently active keyboard is used.
/// </summary>
public sealed class KeyDeviceCorrelator
{
    private readonly LinkedList<RawKeyEvent> pending = new();
    private readonly int capacity;
    private readonly long windowMs;

    public KeyDeviceCorrelator(int capacity = 64, long windowMs = 250)
    {
        this.capacity = capacity;
        this.windowMs = windowMs;
    }

    /// <summary>Keyboard that produced the most recent raw input, or 0 if none yet.</summary>
    public nint LastDevice { get; private set; }

    public int PendingCount => pending.Count;

    /// <summary><see cref="RawKeyEvent.Sequence"/> of the raw event the last <see cref="Resolve"/> matched, or 0 when it fell back.</summary>
    public long LastMatchSequence { get; private set; }

    /// <summary>
    /// A Raw Input key event. Injected input (Orchard's own SendInput keys, or another app's) comes with no device
    /// and is ignored: it must neither become the "most recently active keyboard" nor match a real key later.
    /// Until 0.3.5 it did both, so a Command key pressed right after Orchard sent Alt counted as a key from an
    /// unknown keyboard and reached Windows unchanged, as the Windows key (Command + Tab became Windows + Tab).
    /// </summary>
    public void AddRaw(RawKeyEvent raw)
    {
        if (raw.Device == 0)
        {
            return;
        }

        LastDevice = raw.Device;
        pending.AddLast(raw);
        while (pending.Count > capacity)
        {
            pending.RemoveFirst();
        }
    }

    /// <summary>Find (and consume) the raw event matching a hook event; falls back to the last active device.</summary>
    /// <param name="scanCode">KBDLLHOOKSTRUCT.scanCode (low byte is the make code).</param>
    /// <param name="vk">KBDLLHOOKSTRUCT.vkCode.</param>
    public nint Resolve(ushort scanCode, ushort vk, bool isUp, long now)
    {
        Expire(now);
        ushort make = (ushort)(scanCode & 0xFF);
        ushort genericVk = Generic(vk);
        for (LinkedListNode<RawKeyEvent>? node = pending.First; node != null; node = node.Next)
        {
            RawKeyEvent r = node.Value;
            bool sameKey = make != 0 ? r.MakeCode == make : Generic(r.Vk) == genericVk;
            if (sameKey && r.IsUp == isUp)
            {
                pending.Remove(node);
                LastMatchSequence = r.Sequence;
                return r.Device;
            }
        }

        LastMatchSequence = 0;
        return LastDevice;
    }

    public void Clear()
    {
        pending.Clear();
        LastDevice = 0;
    }

    private void Expire(long now)
    {
        while (pending.First is { } first && now - first.Value.Time > windowMs)
        {
            pending.RemoveFirst();
        }
    }

    private static ushort Generic(ushort vk) => vk switch
    {
        VirtualKeys.LShift or VirtualKeys.RShift => VirtualKeys.Shift,
        VirtualKeys.LControl or VirtualKeys.RControl => VirtualKeys.Control,
        VirtualKeys.LMenu or VirtualKeys.RMenu => VirtualKeys.Menu,
        _ => vk,
    };
}
