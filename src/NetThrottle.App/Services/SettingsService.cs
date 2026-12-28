using System.IO;
using NetThrottle.Core.Settings;

namespace NetThrottle.App.Services;

public interface ISettingsService
{
    AppSettings Current { get; }
    string Path { get; }
    void Save();
}

/// <summary>
/// Holds the loaded <see cref="AppSettings"/> and persists them to the location
/// chosen by <see cref="SettingsPaths"/> (next to the exe when portable).
/// </summary>
public sealed class SettingsService : ISettingsService
{
    private readonly SettingsStore _store;

    public SettingsService()
    {
        _store = new SettingsStore(SettingsPaths.SettingsFile);
        Current = _store.Load();
    }

    public AppSettings Current { get; }

    public string Path => _store.Path;

    /// <summary>Saves the settings. A disk that cannot be written to must not take the app down
    /// while it is shaping traffic; the next change tries again.</summary>
    public void Save()
    {
        try
        {
            _store.Save(Current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Saving the settings failed: " + ex.Message);
        }
    }
}
