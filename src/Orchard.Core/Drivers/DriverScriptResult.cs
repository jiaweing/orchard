namespace Orchard.Core.Drivers;

/// <summary>Exit codes of drivers/trackpad/Install-OrchardTrackpadDriver.ps1 and Uninstall-OrchardTrackpadDriver.ps1, plus Orchard's own launcher codes.</summary>
public static class DriverScriptResult
{
    public const int Ok = 0;
    public const int Failure = 1;
    public const int HashMismatch = 2;
    public const int SignatureFailed = 3;
    public const int Conflict = 4;
    public const int Unsupported = 5;
    public const int NeedsAdmin = 6;

    /// <summary>Orchard's launcher: the script copied to the elevated folder did not match the hash Orchard embedded.</summary>
    public const int ScriptTampered = 7;

    public const int RebootRequired = 3010;

    /// <summary>Orchard's launcher: the user declined the UAC prompt.</summary>
    public const int Cancelled = -1;

    public static bool Succeeded(int code) => code is Ok or RebootRequired;

    public static string Describe(int code, bool uninstall = false) => code switch
    {
        Ok => uninstall ? "Trackpad driver removed (or nothing to remove)." : "Trackpad driver installed. Connect or pair the trackpad if it is not connected.",
        RebootRequired => uninstall ? "Trackpad driver removed. Restart Windows to finish." : "Trackpad driver installed. Restart Windows to finish.",
        HashMismatch => "The downloaded driver did not match the pinned SHA-256. Nothing was installed.",
        SignatureFailed => "The driver's signature check failed. Nothing was installed.",
        Conflict => "Another trackpad driver or utility is installed (another AmtPtpDevice build, Apple's driver, Magic Utilities or Trackpad++). Remove it first; two drivers on one trackpad can stop it working.",
        Unsupported => "This Windows version or processor is not supported by the driver (Windows 10/11 client, x64 or ARM64; Windows 10 needs consent to trust the maintainer's certificate).",
        NeedsAdmin => "Administrator rights are needed.",
        ScriptTampered => "The installer script changed on disk before it could run, so Orchard stopped. Try again.",
        Cancelled => "Cancelled.",
        _ => $"The script failed (exit code {code}).",
    };
}
