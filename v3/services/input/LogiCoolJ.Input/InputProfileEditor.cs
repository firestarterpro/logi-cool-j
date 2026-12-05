using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using LogiCoolJ.Contracts.Input;

namespace LogiCoolJ.Input;

public sealed record InputSaveResult(bool Saved, IReadOnlyList<string> Issues, string? BackupFile);
public sealed record InputRestoreResult(bool Restored, string Message, string? BackupFile);

/// <summary>
/// Reads, validates and writes input.json for the "Keys &amp; Buttons" editor. Writes are atomic and the previous file is kept as
/// <c>input.json.bak-yyyyMMdd-HHmmss</c> (backups are never deleted). After a write <c>reload</c> makes the host rebuild the
/// input layer, the gesture listener and the claim service.
/// </summary>
public sealed class InputProfileEditor
{
    public const string FileName = "input.json";
    public const string BackupMarker = ".bak-";

    private static readonly JsonSerializerOptions Read = new()
    {
        PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    };
    private static readonly JsonSerializerOptions Write = new()
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _dir;
    private readonly Func<string, bool> _actionExists;
    private readonly Action _reload;
    private readonly object _lock = new();

    public InputProfileEditor(string profileDirectory, Func<string, bool> actionExists, Action reload)
    { _dir = profileDirectory; _actionExists = actionExists; _reload = reload; }

    public string Path => System.IO.Path.Combine(_dir, FileName);
    public bool Exists => File.Exists(Path);

    /// <summary>The file as stored, or a fresh profile (layer available, nothing bound) when there is none.</summary>
    public InputProfile Load()
    {
        if (!File.Exists(Path)) return new InputProfile { Enabled = true };
        try { return JsonSerializer.Deserialize<InputProfile>(File.ReadAllText(Path), Read) ?? new InputProfile { Enabled = true }; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new InputProfile { Enabled = true }; }
    }

    public IReadOnlyList<string> Backups() =>
        Directory.Exists(_dir)
            ? Directory.GetFiles(_dir, FileName + BackupMarker + "*").Select(f => System.IO.Path.GetFileName(f)).OrderBy(f => f, StringComparer.Ordinal).ToList()
            : new List<string>();

    /// <summary>All problems of a profile: engine issues (duplicate scope, bad chord, kill chord bound...) plus action, hex and argument checks.</summary>
    public IReadOnlyList<string> Validate(InputProfile p)
    {
        var issues = new List<string>();
        try { issues.AddRange(new RemapEngine(p).Issues); }
        catch (Exception ex) { issues.Add("The profile could not be checked: " + ex.Message); }
        foreach (var b in p.Bindings)
            CheckAction(issues, $"binding '{b.Id ?? b.Trigger}'", b.ActionId, b.Arguments);
        var seen = new HashSet<(ushort, ushort)>();
        foreach (var d in p.DeviceGestures)
        {
            var name = $"device control '{d.Id}'";
            if (!ushort.TryParse(d.ProductId, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var pid) ||
                !ushort.TryParse(d.Control, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var cid))
            { issues.Add($"{name}: productId and control must be hex (e.g. B031, 0053)."); continue; }
            if (!seen.Add((pid, cid))) issues.Add($"{name}: {d.ProductId}/{d.Control} is assigned twice.");
            foreach (var (slotName, slot) in new[] { ("click", d.Click), ("up", d.Up), ("down", d.Down), ("left", d.Left), ("right", d.Right) })
                if (slot is { ActionId.Length: > 0 }) CheckAction(issues, $"{name} {slotName}", slot.ActionId, slot.Arguments);
        }
        return issues;
    }

    private void CheckAction(List<string> issues, string where, string actionId, IReadOnlyDictionary<string, string>? args)
    {
        if (string.IsNullOrWhiteSpace(actionId)) return; // the engine reports a missing actionId itself
        if (actionId == "input.keys")
        {
            string? keys = null; args?.TryGetValue("keys", out keys);
            if (!ChordInjection.TryBuild(keys, out _, out var err)) issues.Add($"{where}: shortcut is not valid ({err}).");
        }
        else if (actionId == "input.text")
        {
            string? text = null; args?.TryGetValue("text", out text);
            if (!ChordInjection.TryBuildText(text, out _, out var err)) issues.Add($"{where}: text is not valid ({err}).");
        }
        else if (!_actionExists(actionId)) issues.Add($"{where}: unknown action '{actionId}'.");
    }

    /// <summary>Saves unless the edit adds a problem the stored profile did not already have. Problems already in the file never block a save.</summary>
    public InputSaveResult Save(InputProfile profile)
    {
        lock (_lock)
        {
            var issues = Validate(profile);
            var existing = Exists ? Validate(Load()).ToHashSet() : new HashSet<string>();
            var blocking = issues.Where(i => !existing.Contains(i)).ToList();
            if (blocking.Count > 0) return new InputSaveResult(false, issues, null);
            string? backup = null;
            if (Exists) backup = Backup();
            WriteAtomic(Path, JsonSerializer.Serialize(profile, Write));
            _reload();
            return new InputSaveResult(true, issues, backup);
        }
    }

    /// <summary>Puts back the newest backup. The current file is kept as a new backup first, so a restore can itself be undone.</summary>
    public InputRestoreResult Restore()
    {
        lock (_lock)
        {
            var newest = Backups().LastOrDefault();
            if (newest == null) return new InputRestoreResult(false, "There is no earlier version to go back to.", null);
            var text = File.ReadAllText(System.IO.Path.Combine(_dir, newest));
            string? kept = Exists ? Backup() : null;
            WriteAtomic(Path, text);
            _reload();
            return new InputRestoreResult(true, "Went back to the version saved before your last change.", kept ?? newest);
        }
    }

    private string Backup()
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var name = FileName + BackupMarker + stamp;
        var n = 1;
        while (File.Exists(System.IO.Path.Combine(_dir, name))) name = FileName + BackupMarker + stamp + "-" + n++;
        File.Copy(Path, System.IO.Path.Combine(_dir, name));
        return name;
    }

    private static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new System.Text.UTF8Encoding(false));
        if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
    }
}
