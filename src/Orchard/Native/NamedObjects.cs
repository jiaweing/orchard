using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Orchard.Native;

/// <summary>
/// The single-instance mutex and the "show settings" event. When Orchard runs as administrator, they get a
/// security descriptor that lets the same user's normal (medium integrity) processes open them too, so a second
/// copy started from the Start menu can still find the running one and ask it to show its window.
/// </summary>
internal static class NamedObjects
{
    private const int ErrorAlreadyExists = 183;
    private const int ErrorAccessDenied = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public nint lpSecurityDescriptor;
        public int bInheritHandle;
    }

    /// <summary>
    /// Creates or opens the named mutex. <paramref name="first"/> is true when this call created it. A mutex that
    /// exists but cannot be opened (made by an elevated copy without the shared descriptor) also counts as taken.
    /// </summary>
    public static SafeWaitHandle CreateMutex(string name, string? userSid, out bool first)
    {
        (SafeWaitHandle handle, int error) = WithAttributes(userSid, sa => (CreateMutexW(sa, true, name), Marshal.GetLastPInvokeError()));
        first = !handle.IsInvalid && error != ErrorAlreadyExists;
        if (handle.IsInvalid && error != ErrorAccessDenied)
        {
            throw new IOException("Could not create the single-instance mutex (error " + error + ").");
        }

        return handle;
    }

    /// <summary>An auto-reset event, shared with the user's normal processes when <paramref name="userSid"/> is given.</summary>
    public static EventWaitHandle CreateEvent(string name, string? userSid)
    {
        (SafeWaitHandle handle, _) = WithAttributes(userSid, sa => (CreateEventW(sa, false, false, name), 0));
        if (handle.IsInvalid)
        {
            return new EventWaitHandle(false, EventResetMode.AutoReset, name);
        }

        var e = new EventWaitHandle(false, EventResetMode.AutoReset);
        SafeWaitHandle unused = e.SafeWaitHandle;
        e.SafeWaitHandle = handle;
        unused.Dispose();
        return e;
    }

    private static (SafeWaitHandle Handle, int Error) WithAttributes(string? userSid, Func<nint, (SafeWaitHandle, int)> create)
    {
        if (string.IsNullOrEmpty(userSid))
        {
            return create(0);
        }

        // Full access for SYSTEM, Administrators and this user; medium integrity label so medium processes may signal it.
        string sddl = $"D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;{userSid})S:(ML;;NW;;;ME)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out nint descriptor, out _))
        {
            return create(0);
        }

        nint sa = Marshal.AllocHGlobal(Marshal.SizeOf<SECURITY_ATTRIBUTES>());
        try
        {
            Marshal.StructureToPtr(new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), lpSecurityDescriptor = descriptor }, sa, false);
            return create(sa);
        }
        finally
        {
            Marshal.FreeHGlobal(sa);
            LocalFree(descriptor);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeWaitHandle CreateMutexW(nint lpMutexAttributes, [MarshalAs(UnmanagedType.Bool)] bool bInitialOwner, string lpName);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeWaitHandle CreateEventW(nint lpEventAttributes, [MarshalAs(UnmanagedType.Bool)] bool bManualReset, [MarshalAs(UnmanagedType.Bool)] bool bInitialState, string lpName);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string stringSecurityDescriptor, uint revision, out nint securityDescriptor, out uint size);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint hMem);
}
