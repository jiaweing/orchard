using System.Diagnostics;
using Orchard.Core.Drivers;

namespace Orchard.Core.Tests;

public class ElevatedScriptCommandTests
{
    private static readonly Dictionary<string, string> Hashes = new()
    {
        ["Install-OrchardTrackpadDriver.ps1"] = "AA11",
        ["driver-pins.json"] = "BB22",
    };

    [Fact]
    public void CopiesToAdminFolderAndChecksEveryHashBeforeRunning()
    {
        string cmd = ElevatedScriptCommand.Build(@"C:\Users\o'brien\AppData\Local\Temp\x", "Install-OrchardTrackpadDriver.ps1", "-AllowWindows10SelfSigned", Hashes);
        Assert.Contains("$env:SystemRoot", cmd, StringComparison.Ordinal);
        Assert.Contains("'AA11'", cmd, StringComparison.Ordinal);
        Assert.Contains("'BB22'", cmd, StringComparison.Ordinal);
        Assert.Contains("exit 7", cmd, StringComparison.Ordinal);
        Assert.Contains(@"o''brien", cmd, StringComparison.Ordinal); // quote escaped
        int lastHashCheck = cmd.LastIndexOf("Get-FileHash", StringComparison.Ordinal);
        int run = cmd.IndexOf("-File (Join-Path $dir 'Install-OrchardTrackpadDriver.ps1') -AllowWindows10SelfSigned", StringComparison.Ordinal);
        Assert.True(run > lastHashCheck, "script must run only after all hashes are checked");
    }

    [Fact]
    public void GeneratedPowerShellParses()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string cmd = ElevatedScriptCommand.Build(@"C:\Temp\stage", "Uninstall-OrchardTrackpadDriver.ps1", string.Empty, Hashes);
        string file = Path.Combine(Path.GetTempPath(), "orchard-parse-" + Guid.NewGuid().ToString("N") + ".ps1");
        File.WriteAllText(file, cmd);
        try
        {
            // Parse only; nothing is executed.
            string check = "$e=$null; [void][System.Management.Automation.Language.Parser]::ParseFile('" + file + "',[ref]$null,[ref]$e); if ($e.Count) { $e | % { $_.Message }; exit 1 }";
            using var p = Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", check]) { RedirectStandardOutput = true, UseShellExecute = false })!;
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, output);
        }
        finally
        {
            File.Delete(file);
        }
    }
}