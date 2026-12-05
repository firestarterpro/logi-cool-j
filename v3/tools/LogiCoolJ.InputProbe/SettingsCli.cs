using LogiCoolJ.Hardware.Settings;

/// <summary>`settings list | apply-power-fix | restore [id|all]`. list is read-only; the others change Windows power settings with snapshot, readback and automatic rollback.</summary>
internal static class SettingsCli
{
    public static async Task<int> RunAsync(string[] a)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogiCoolJ", "state", "settings-snapshots");
        var sub = a.Length > 0 ? a[0] : "list";
        var settings = await WindowsPowerSettings.CreateAsync(new PowerCfgWmiBackend());
        var engine = new SettingsEngine(settings, dir, m => Console.WriteLine("  " + m));
        switch (sub)
        {
            case "list":
                foreach (var s in await engine.ListAsync())
                    Console.WriteLine($"{s.Descriptor.Id}  tier={(int)s.Descriptor.Tier}  current={s.Current}  original={s.Original ?? "-"}  desired={s.Desired ?? "-"}  writable={s.Writable}  | {s.Descriptor.Label}");
                foreach (var id in engine.SnapshotIds().Except(settings.Select(x => x.Descriptor.Id)))
                    Console.WriteLine($"{id}  (snapshot held, setting not present now)");
                return 0;
            case "apply-power-fix":
                Console.WriteLine("# apply-power-fix: USB selective suspend off (AC and DC), allow-turn-off off per Logitech device. Device writes need an elevated shell.");
                var worst = 0;
                foreach (var (id, v) in WindowsPowerSettings.FixValues(settings))
                {
                    Console.WriteLine(id);
                    var r = await engine.ApplyAsync(id, v);
                    Console.WriteLine($"  => {r.Outcome}: {r.Message}");
                    if (r.Outcome is LogiCoolJ.Contracts.Devices.SettingOutcome.RollbackFailed or LogiCoolJ.Contracts.Devices.SettingOutcome.Failed) worst = 1;
                }
                return worst;
            case "restore":
                var target = a.Length > 1 ? a[1] : "all";
                var results = target == "all" ? await engine.RestoreAllAsync() : new[] { await engine.RestoreAsync(target) };
                if (results.Count == 0) Console.WriteLine("No snapshots held.");
                foreach (var r in results) Console.WriteLine($"{r.Id} => {r.Outcome}: {r.Message}");
                return results.Any(r => r.Outcome == LogiCoolJ.Contracts.Devices.SettingOutcome.RestoreFailed) ? 1 : 0;
            default:
                Console.WriteLine("usage: settings list | apply-power-fix | restore [id|all]");
                return 2;
        }
    }
}
