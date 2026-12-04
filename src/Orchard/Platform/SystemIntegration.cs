using System.Runtime.InteropServices;
using Microsoft.Win32;
using Orchard.Core.Gestures;
using Orchard.Native;

namespace Orchard.Platform;

/// <summary>Start with Windows through HKCU\Software\Microsoft\Windows\CurrentVersion\Run.</summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Orchard";

    public static string Command => $"\"{Environment.ProcessPath}\" --background";

    public static bool IsEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string s && s.Length > 0;
    }

    public static void Set(bool enabled)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            key.SetValue(ValueName, Command, RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}

/// <summary>Registry-backed <see cref="IDwordStore"/>.</summary>
internal sealed class RegistryDwordStore(RegistryKey root, string path) : IDwordStore
{
    public int? Get(string name)
    {
        using RegistryKey? key = root.OpenSubKey(path);
        return key?.GetValue(name) is int v ? v : null;
    }

    public void Set(string name, int value)
    {
        using RegistryKey key = root.CreateSubKey(path);
        key.SetValue(name, value, RegistryValueKind.DWord);
    }
}

/// <summary>Reads and applies Windows Precision Touchpad settings for the current user.</summary>
internal static class Touchpad
{
    private const int HWND_BROADCAST = 0xFFFF;
    private const int WM_SETTINGCHANGE = 0x001A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    public static IDwordStore Store { get; } = new RegistryDwordStore(Registry.CurrentUser, TouchpadRegistry.KeyPath);

    public static TouchpadGestureConfig Read() => TouchpadRegistry.Read(Store);

    /// <summary>Windows reports a Precision Touchpad (any vendor).</summary>
    public static bool WindowsHasPrecisionTouchpad()
    {
        if (QueryParameters() is { } p)
        {
            return p.TouchpadPresent;
        }

        foreach (RegistryKey root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using RegistryKey? key = root.OpenSubKey(TouchpadRegistry.StatusKeyPath);
            if (key?.GetValue("Enabled") is int v && v != 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Apply: write the per-user registry values (all settings) and, on Windows 11 24H2+, push the
    /// tap/scroll settings live through SPI_SETTOUCHPADPARAMETERS. Returns a note for the user.
    /// </summary>
    public static string Apply(TouchpadGestureConfig config)
    {
        TouchpadRegistry.Write(config, Store);
        bool live = false;
        if (QueryParameters() is { } p)
        {
            p.Apply(config);
            live = SetParameters(p);
        }

        SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, 0, "PrecisionTouchPad", SMTO_ABORTIFHUNG, 1000, out _);
        return live
            ? "Applied. Tap and scroll settings take effect now; 3- and 4-finger gestures may need you to sign out and back in."
            : "Saved to Windows touchpad settings. Sign out and back in if a change does not take effect.";
    }

    public static TouchpadParameters? QueryParameters()
    {
        var p = TouchpadParameters.CreateForQuery();
        nint mem = Marshal.AllocHGlobal(TouchpadParameters.Size);
        try
        {
            Marshal.Copy(p.Buffer, 0, mem, TouchpadParameters.Size);
            if (!User32.SystemParametersInfo(User32.SPI_GETTOUCHPADPARAMETERS, TouchpadParameters.Size, mem, 0))
            {
                return null; // older than Windows 11 24H2
            }

            var bytes = new byte[TouchpadParameters.Size];
            Marshal.Copy(mem, bytes, 0, bytes.Length);
            return new TouchpadParameters(bytes);
        }
        finally
        {
            Marshal.FreeHGlobal(mem);
        }
    }

    private static bool SetParameters(TouchpadParameters p)
    {
        nint mem = Marshal.AllocHGlobal(TouchpadParameters.Size);
        try
        {
            Marshal.Copy(p.Buffer, 0, mem, TouchpadParameters.Size);
            return User32.SystemParametersInfo(User32.SPI_SETTOUCHPADPARAMETERS, TouchpadParameters.Size, mem, User32.SPIF_UPDATEINIFILE | User32.SPIF_SENDCHANGE);
        }
        finally
        {
            Marshal.FreeHGlobal(mem);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SendMessageTimeout(nint hWnd, int msg, nint wParam, string lParam, uint fuFlags, uint uTimeout, out nint lpdwResult);
}
