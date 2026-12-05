using System.Text.Json;
using LogiCoolJ.Contracts.Devices;

namespace LogiCoolJ.Hardware.Settings;

/// <summary>One mutable setting. Implementations only read and write; the engine owns snapshot, readback and rollback.</summary>
public interface IReversibleSetting
{
    SettingDescriptor Descriptor { get; }
    Task<string> ReadAsync(CancellationToken ct = default);
    Task WriteAsync(string value, CancellationToken ct = default);
    /// <summary>True when the value read back satisfies the desired value.</summary>
    bool Validate(string readValue, string desired);
}

/// <summary>Snapshot, write, read back, validate, automatic rollback (Tier 3 rule). Tier 4 is refused without any write.</summary>
public sealed class SettingsEngine
{
    private sealed record Snapshot(string Id, string Original, string? Desired);

    private readonly Dictionary<string, IReversibleSetting> _settings;
    private readonly Dictionary<string, SettingResult> _last = new();
    private readonly string _dir;
    private readonly Action<string> _log;

    public SettingsEngine(IEnumerable<IReversibleSetting> settings, string snapshotDirectory, Action<string>? log = null)
    {
        _settings = settings.ToDictionary(s => s.Descriptor.Id, StringComparer.Ordinal);
        _dir = snapshotDirectory;
        _log = log ?? (_ => { });
    }

    public async Task<IReadOnlyList<SettingState>> ListAsync(CancellationToken ct = default)
    {
        var list = new List<SettingState>();
        foreach (var s in _settings.Values.OrderBy(s => s.Descriptor.Id, StringComparer.Ordinal))
        {
            string? cur;
            try { cur = await s.ReadAsync(ct); } catch (Exception ex) { cur = "unreadable: " + ex.Message; }
            var snap = LoadSnapshot(s.Descriptor.Id);
            _last.TryGetValue(s.Descriptor.Id, out var last);
            list.Add(new SettingState(s.Descriptor, cur, snap?.Original, snap?.Desired, s.Descriptor.Tier != SettingTier.ResearchOnly, last));
        }
        return list;
    }

    public async Task<SettingResult> ApplyAsync(string id, string desired, CancellationToken ct = default)
        => Remember(await ApplyCoreAsync(id, desired, ct));

    private async Task<SettingResult> ApplyCoreAsync(string id, string desired, CancellationToken ct)
    {
        if (!_settings.TryGetValue(id, out var s)) return new(id, SettingOutcome.Failed, "Unknown setting.");
        if (s.Descriptor.Tier == SettingTier.ResearchOnly)
            return new(id, SettingOutcome.Refused, "Tier 4 (research only): never written.");

        string current;
        try { current = await s.ReadAsync(ct); }
        catch (Exception ex) { return new(id, SettingOutcome.Failed, "Read failed, nothing written: " + ex.Message); }

        var existing = LoadSnapshot(id);
        var createdNow = existing is null;
        var original = existing?.Original ?? current;   // the FIRST original is kept until Restore succeeds
        try { SaveSnapshot(new Snapshot(id, original, desired)); _log($"{id}: snapshot saved (original={original})"); }
        catch (Exception ex) { return new(id, SettingOutcome.Failed, "Snapshot failed, nothing written: " + ex.Message); }

        string failure;
        try
        {
            _log($"{id}: write {desired}");
            await s.WriteAsync(desired, ct);
            var back = await s.ReadAsync(ct);
            _log($"{id}: readback {back}");
            if (s.Validate(back, desired)) { _log($"{id}: validated"); return new(id, SettingOutcome.Applied, $"Applied {desired} (was {original})."); }
            failure = $"Validation failed (read {back}, wanted {desired}).";
        }
        catch (Exception ex) { failure = "Write failed: " + ex.Message; }

        _log($"{id}: {failure} rolling back to {original}");
        string? rollbackNote = null;
        try { await s.WriteAsync(original, ct); }
        catch (Exception ex) { rollbackNote = "Rollback write failed: " + ex.Message + "."; }   // may be harmless if the original write never took effect: judged by readback
        try
        {
            var back = await s.ReadAsync(ct);
            _log($"{id}: rollback readback {back}");
            if (s.Validate(back, original))
            {
                if (createdNow) DeleteSnapshot(id);
                return new(id, SettingOutcome.RolledBack, failure + " Original confirmed by readback.");
            }
            return new(id, SettingOutcome.RollbackFailed, failure + $" {rollbackNote} Rollback readback was {back}, expected {original}. Snapshot kept.");
        }
        catch (Exception ex) { return new(id, SettingOutcome.RollbackFailed, failure + $" {rollbackNote} Rollback readback failed: " + ex.Message + " Snapshot kept."); }
    }

    public async Task<SettingResult> RestoreAsync(string id, CancellationToken ct = default)
        => Remember(await RestoreCoreAsync(id, ct));

    private async Task<SettingResult> RestoreCoreAsync(string id, CancellationToken ct)
    {
        var snap = LoadSnapshot(id);
        if (snap is null) return new(id, SettingOutcome.NothingToRestore, "No snapshot held.");
        if (!_settings.TryGetValue(id, out var s))
            return new(id, SettingOutcome.RestoreFailed, "Setting not available on this machine now; snapshot kept.");
        try
        {
            _log($"{id}: restore write {snap.Original}");
            await s.WriteAsync(snap.Original, ct);
            var back = await s.ReadAsync(ct);
            _log($"{id}: readback {back}");
            if (!s.Validate(back, snap.Original))
                return new(id, SettingOutcome.RestoreFailed, $"Readback {back} does not match original {snap.Original}; snapshot kept.");
            DeleteSnapshot(id);
            return new(id, SettingOutcome.Restored, $"Restored {snap.Original}; snapshot cleared.");
        }
        catch (Exception ex) { return new(id, SettingOutcome.RestoreFailed, "Restore failed: " + ex.Message + " Snapshot kept."); }
    }

    /// <summary>Crash recovery / Hand Back: restores every stored snapshot.</summary>
    public async Task<IReadOnlyList<SettingResult>> RestoreAllAsync(CancellationToken ct = default)
    {
        var results = new List<SettingResult>();
        foreach (var id in SnapshotIds()) results.Add(await RestoreAsync(id, ct));
        return results;
    }

    public IReadOnlyList<string> SnapshotIds()
    {
        if (!Directory.Exists(_dir)) return Array.Empty<string>();
        var ids = new List<string>();
        foreach (var f in Directory.GetFiles(_dir, "*.json"))
            try { var s = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(f)); if (s is not null) ids.Add(s.Id); } catch { }
        ids.Sort(StringComparer.Ordinal);
        return ids;
    }

    private SettingResult Remember(SettingResult r) { _last[r.Id] = r; return r; }

    private string PathFor(string id)
    {
        var safe = string.Concat(id.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
        return Path.Combine(_dir, safe + ".json");
    }

    private Snapshot? LoadSnapshot(string id)
    {
        var p = PathFor(id);
        if (!File.Exists(p)) return null;
        try { return JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(p)); } catch { return null; }
    }

    private void SaveSnapshot(Snapshot s)
    {
        Directory.CreateDirectory(_dir);
        var p = PathFor(s.Id);
        var tmp = p + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s));
        File.Move(tmp, p, overwrite: true);
    }

    private void DeleteSnapshot(string id) { var p = PathFor(id); if (File.Exists(p)) File.Delete(p); }
}
