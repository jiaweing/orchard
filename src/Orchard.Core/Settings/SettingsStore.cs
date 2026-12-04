using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orchard.Core.Settings;

/// <summary>Loads and saves settings as JSON (default: %APPDATA%\Orchard\settings.json).</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public SettingsStore(string filePath)
    {
        FilePath = filePath;
    }

    public string FilePath { get; }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Orchard", "settings.json");

    public static string Serialize(OrchardSettings settings) => JsonSerializer.Serialize(settings, Options);

    public static OrchardSettings Deserialize(string json) =>
        (JsonSerializer.Deserialize<OrchardSettings>(json, Options) ?? new OrchardSettings()).Normalize();

    /// <summary>Load settings; a missing or unreadable file gives defaults (a broken file is kept as settings.json.bad).</summary>
    public OrchardSettings Load()
    {
        if (!File.Exists(FilePath))
        {
            return new OrchardSettings();
        }

        try
        {
            return Deserialize(File.ReadAllText(FilePath));
        }
        catch (JsonException)
        {
            TryBackupBrokenFile();
            return new OrchardSettings();
        }
        catch (IOException)
        {
            return new OrchardSettings();
        }
    }

    public void Save(OrchardSettings settings)
    {
        string? dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string temp = FilePath + ".tmp";
        File.WriteAllText(temp, Serialize(settings));
        File.Move(temp, FilePath, overwrite: true);
    }

    private void TryBackupBrokenFile()
    {
        try
        {
            File.Copy(FilePath, FilePath + ".bad", overwrite: true);
        }
        catch (IOException)
        {
            // Best effort only.
        }
    }
}
