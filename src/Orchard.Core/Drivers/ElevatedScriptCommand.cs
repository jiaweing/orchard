using System.Text;

namespace Orchard.Core.Drivers;

/// <summary>
/// Builds the PowerShell that Orchard runs elevated to start a driver script: copy the script files from
/// the user's staging folder into a new folder under %SystemRoot%\Temp (not writable by the user), verify
/// each SHA-256 against the value Orchard computed from its embedded copy, run the script, and return its
/// exit code (7 if a file changed).
/// </summary>
public static class ElevatedScriptCommand
{
    /// <summary>PowerShell run elevated: copy to an admin-owned folder, verify hashes, run, return the exit code.</summary>
    public static string Build(string staging, string script, string extraArgs, IReadOnlyDictionary<string, string> hashes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine($"$src = '{Escape(staging)}'");
        sb.AppendLine("$dir = Join-Path $env:SystemRoot ('Temp\\orchard-' + [guid]::NewGuid().ToString('N'))");
        sb.AppendLine("New-Item -ItemType Directory -Path $dir | Out-Null");
        sb.AppendLine("$code = 1");
        sb.AppendLine("try {");
        foreach ((string name, string hash) in hashes)
        {
            sb.AppendLine($"  Copy-Item -LiteralPath (Join-Path $src '{Escape(name)}') -Destination $dir");
            sb.AppendLine($"  if ((Get-FileHash -LiteralPath (Join-Path $dir '{Escape(name)}') -Algorithm SHA256).Hash -ne '{hash}') {{ Write-Warning 'Script changed on disk.'; exit 7 }}");
        }

        sb.AppendLine($"  & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $dir '{Escape(script)}') {extraArgs}");
        sb.AppendLine("  $code = $LASTEXITCODE");
        sb.AppendLine("  if ($code -ne 0 -and $code -ne 3010) { Write-Host ''; Write-Host 'Press Enter to close.'; [void][Console]::ReadLine() }");
        sb.AppendLine("} finally { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }");
        sb.AppendLine("exit $code");
        return sb.ToString();
    }

    private static string Escape(string s) => s.Replace("'", "''", StringComparison.Ordinal);
}
