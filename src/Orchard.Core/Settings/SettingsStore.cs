using System.Diagnostics.CodeAnalysis;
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

    /// <summary>What the last <see cref="Load"/> found, for orchard.log: the file, no file, or a file it could not use.</summary>
    public string LoadNote { get; private set; } = "not loaded yet";

    /// <summary>The last <see cref="Load"/> used the file (not defaults).</summary>
    public bool LoadedFromFile { get; private set; }

    /// <summary>Load settings; a missing or unreadable file gives defaults (a broken file is kept as settings.json.bad).</summary>
    public OrchardSettings Load()
    {
        LoadedFromFile = false;
        if (!File.Exists(FilePath))
        {
            LoadNote = "no settings file yet, using defaults";
            return new OrchardSettings();
        }

        try
        {
            OrchardSettings settings = Deserialize(File.ReadAllText(FilePath));
            LoadedFromFile = true;
            LoadNote = "loaded from the settings file";
            return settings;
        }
        catch (JsonException ex)
        {
            TryBackupBrokenFile();
            LoadNote = $"settings file is not valid ({ex.Message}), kept as settings.json.bad, using defaults";
            return new OrchardSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LoadNote = $"settings file could not be opened ({ex.GetType().Name}), using defaults";
            return new OrchardSettings();
        }
    }

    /// <summary>
    /// Read the file again while Orchard runs (it appeared or changed on disk). Unlike <see cref="Load"/> this never falls
    /// back to defaults and never keeps a .bad copy: a file still being copied in is simply read again once it changes.
    /// </summary>
    public bool TryReload([NotNullWhen(true)] out OrchardSettings? settings, out string? problem)
    {
        settings = null;
        problem = null;
        try
        {
            settings = Deserialize(File.ReadAllText(FilePath));
            return true;
        }
        catch (JsonException ex)
        {
            problem = "not valid: " + ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = "could not be opened: " + ex.GetType().Name;
        }

        return false;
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
