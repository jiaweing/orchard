namespace Orchard.Core.Updates;

/// <summary>Reads SHA256SUMS.txt as tools/release.ps1 writes it: "&lt;64 hex digits&gt;  &lt;file name&gt;" per line.</summary>
public static class Sha256Sums
{
    /// <summary>The lower-case SHA-256 listed for <paramref name="fileName"/>, or null if it is missing or listed twice.</summary>
    public static string? Find(string text, string fileName)
    {
        string? found = null;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            int space = line.IndexOf(' ', StringComparison.Ordinal);
            if (space != 64)
            {
                continue;
            }

            // "hash  name" (text mode) or "hash *name" (binary mode, sha256sum -b).
            string name = line[space..].TrimStart(' ');
            if (name.StartsWith('*'))
            {
                name = name[1..];
            }

            string hash = line[..64];
            if (!IsHash(hash) || !string.Equals(name, fileName, StringComparison.Ordinal))
            {
                continue;
            }

            if (found is not null)
            {
                return null;
            }

            found = hash.ToLowerInvariant();
        }

        return found;
    }

    public static bool IsHash(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);
}
