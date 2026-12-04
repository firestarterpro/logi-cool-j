using System.Text.Json;

namespace LogiCoolJ.Host;

/// <summary>Desktop-app preferences owned by the host (not the owner profile, which Install-Profile replaces).</summary>
public sealed record AppSettings
{
    /// <summary>When true, the window's close button offers to keep the app running in the tray. Default false: close quits.</summary>
    public bool CloseToTray { get; init; }

    /// <summary>
    /// Remembered on/off state of the keyboard/mouse layer (Settings, tray, kill chord). Default false: even when input.json says
    /// "enabled": true (the layer is available), it starts off until the owner turns it on.
    /// </summary>
    public bool InputLayerOn { get; init; }
}

/// <summary>Stores <see cref="AppSettings"/> as state\app-settings.json. Load never throws; a bad file means defaults.</summary>
public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private readonly string _path;
    private readonly object _gate = new();
    private AppSettings _current;

    public AppSettingsStore(string stateDir)
    {
        _path = Path.Combine(stateDir, "app-settings.json");
        _current = Read();
    }

    public event Action<AppSettings>? Changed;

    public AppSettings Current { get { lock (_gate) return _current; } }

    public AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        AppSettings next;
        lock (_gate)
        {
            next = change(_current);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(next, Json));
            File.Move(tmp, _path, overwrite: true);
            _current = next;
        }
        try { Changed?.Invoke(next); } catch { }
        return next;
    }

    private AppSettings Read()
    {
        try { return File.Exists(_path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Json) ?? new AppSettings() : new AppSettings(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new AppSettings(); }
    }
}
