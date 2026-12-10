using System.Runtime.InteropServices;

namespace Orchard.Native;

/// <summary>
/// The buffer Raw Input is read into: pages of its own (VirtualAlloc), not the process heap, with a spare page behind
/// them filled with a known pattern. Orchard 0.3.0 to 0.3.10 sometimes crashed on exit (heap corruption, 0xC0000374)
/// freeing a heap buffer here, so something wrote past its end. Now such a write lands in the spare page, where
/// <see cref="Dispose"/> sees it and says so in the log, and giving pages back never checks the heap.
/// </summary>
internal sealed class RawInputMemory : IDisposable
{
    private const uint MEM_COMMIT = 0x1000;
    private const uint MEM_RESERVE = 0x2000;
    private const uint MEM_RELEASE = 0x8000;
    private const uint PAGE_READWRITE = 0x04;
    private const int SpareSize = 4096;
    private const byte Pattern = 0xA5;

    private nint pages;

    public RawInputMemory(int size)
    {
        Size = size;
        pages = VirtualAlloc(0, (nuint)(size + SpareSize), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        if (pages == 0)
        {
            throw new OutOfMemoryException("Could not reserve memory for Raw Input (error " + Marshal.GetLastPInvokeError() + ").");
        }

        for (int i = 0; i < SpareSize; i++)
        {
            Marshal.WriteByte(pages, size + i, Pattern);
        }
    }

    public nint Pointer => pages;

    public int Size { get; }

    /// <summary>Bytes of the spare page that something wrote to (0 when nothing wrote past the buffer).</summary>
    public int SpareBytesTouched()
    {
        int touched = 0;
        for (int i = 0; i < SpareSize; i++)
        {
            if (Marshal.ReadByte(pages, Size + i) != Pattern)
            {
                touched++;
            }
        }

        return touched;
    }

    public void Dispose()
    {
        if (pages == 0)
        {
            return;
        }

        if (SpareBytesTouched() is > 0 and int touched)
        {
            Platform.AppLog.Write($"Raw Input wrote past its {Size}-byte buffer ({touched} bytes of the spare page changed).");
        }

        VirtualFree(pages, 0, MEM_RELEASE);
        pages = 0;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint VirtualAlloc(nint lpAddress, nuint dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualFree(nint lpAddress, nuint dwSize, uint dwFreeType);
}
