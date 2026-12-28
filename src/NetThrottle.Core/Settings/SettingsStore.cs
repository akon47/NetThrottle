using System.Text.Json;

namespace NetThrottle.Core.Settings;

/// <summary>
/// Loads and saves <see cref="AppSettings"/> as JSON at a caller-supplied path.
/// The path is decided by the host (portable build → next to the executable,
/// installed build → %AppData%), keeping this class free of environment logic.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public string Path { get; }

    public SettingsStore(string path) => Path = path;

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(Path)) return new AppSettings();
            string json = File.ReadAllText(Path);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
            settings.Rules = (settings.Rules ?? []).Where(r => !string.IsNullOrWhiteSpace(r?.ProcessName)).ToList();
            return settings;
        }
        catch (JsonException)
        {
            // Start over, but keep the unreadable file: the next save would overwrite it.
            try { File.Copy(Path, Path + ".bad", overwrite: true); } catch { /* best effort */ }
            return new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        string? dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string json = JsonSerializer.Serialize(settings, Options);

        // Written aside and moved into place, so a crash or a full disk cannot leave half a file.
        string temp = Path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, Path, overwrite: true);
    }
}
