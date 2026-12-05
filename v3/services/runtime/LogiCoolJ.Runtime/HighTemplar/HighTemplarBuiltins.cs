using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Actions;

namespace LogiCoolJ.Runtime.HighTemplar;

public static class HighTemplarIds
{
    public const string Prefix = "high-templar.";
    public const string Show = "high-templar.show";
    public const string RecordToggle = "high-templar.record.toggle";
    public const string RecordHoldStart = "high-templar.record.hold.start";
    public const string RecordHoldStop = "high-templar.record.hold.stop";
    public const string ModeList = "high-templar.mode.list";
    public const string ModeNext = "high-templar.mode.next";
    public const string ModePrevious = "high-templar.mode.previous";
    public const string ModeSelect = "high-templar.mode.select";
    public const string RecentList = "high-templar.transcript.recent.list";
    public const string Slot1 = "high-templar.transcript.slot1";
    public const string Slot2 = "high-templar.transcript.slot2";
    public const string Slot3 = "high-templar.transcript.slot3";
    public const string SlotNext = "high-templar.transcript.next";
    public const string SlotPrevious = "high-templar.transcript.previous";
    public const string TranscriptSelect = "high-templar.transcript.select";
    public const string Transform = "high-templar.transcript.transform";
    public const string Copy = "high-templar.transcript.copy";
    public const string Insert = "high-templar.transcript.insert";
    public const string AppOpen = "high-templar.app.open";
    public const string LogsOpen = "high-templar.logs.open";

    /// <summary>The only actions a dial or roller rotation may invoke: reversible mode and selection changes.</summary>
    public static readonly string[] RotationSafe = { ModeNext, ModePrevious, SlotNext, SlotPrevious };
}

/// <summary>
/// Built-ins mapped 1:1 to the High Templar contract commands (plus mode/slot navigation helpers).
/// Insert is consequential: it needs a deliberate press (never a recipe, routine or rotation) on an explicitly selected transcript.
/// Messages and diagnostics here never include transcript text or summaries.
/// </summary>
public sealed class HighTemplarBuiltins
{
    private readonly IHighTemplarClient _client;
    private readonly Func<string, CancellationToken, Task> _showView;

    public HighTemplarBuiltins(IHighTemplarClient client, Func<string, CancellationToken, Task> showView) { _client = client; _showView = showView; }

    public void Register(BuiltinRegistry r)
    {
        r.Register(HighTemplarIds.Show, async (q, p, ct) => { await _showView(HighTemplarView.ViewId, ct).ConfigureAwait(false); return R(q, InvocationOutcome.Done, "Showing High Templar."); });
        r.Register(HighTemplarIds.RecordToggle, (q, p, ct) => Cmd(q, _client.RecordToggleAsync(ct), "Record toggled."));
        r.Register(HighTemplarIds.RecordHoldStart, (q, p, ct) => Cmd(q, _client.RecordHoldStartAsync(ct), "Recording while held."));
        r.Register(HighTemplarIds.RecordHoldStop, (q, p, ct) => Cmd(q, _client.RecordHoldStopAsync(ct), "Recording stopped."));
        r.Register(HighTemplarIds.ModeList, (q, p, ct) => Cmd(q, _client.ListModesAsync(ct), "Modes refreshed."));
        r.Register(HighTemplarIds.ModeNext, (q, p, ct) => StepModeAsync(q, +1, ct));
        r.Register(HighTemplarIds.ModePrevious, (q, p, ct) => StepModeAsync(q, -1, ct));
        r.Register(HighTemplarIds.ModeSelect, SelectModeAsync);
        r.Register(HighTemplarIds.RecentList, (q, p, ct) => Cmd(q, _client.ListRecentTranscriptsAsync(ct), "Recent transcripts refreshed."));
        r.Register(HighTemplarIds.Slot1, (q, p, ct) => SelectSlotAsync(q, 0, ct));
        r.Register(HighTemplarIds.Slot2, (q, p, ct) => SelectSlotAsync(q, 1, ct));
        r.Register(HighTemplarIds.Slot3, (q, p, ct) => SelectSlotAsync(q, 2, ct));
        r.Register(HighTemplarIds.SlotNext, (q, p, ct) => StepSlotAsync(q, +1, ct));
        r.Register(HighTemplarIds.SlotPrevious, (q, p, ct) => StepSlotAsync(q, -1, ct));
        r.Register(HighTemplarIds.TranscriptSelect, SelectByIdAsync);
        r.Register(HighTemplarIds.Transform, TransformAsync);
        r.Register(HighTemplarIds.Copy, CopyAsync);
        r.Register(HighTemplarIds.Insert, InsertAsync);
        r.Register(HighTemplarIds.AppOpen, OpenAppAsync);
        r.Register(HighTemplarIds.LogsOpen, (q, p, ct) => Cmd(q, _client.OpenLogsAsync(ct), "Opening High Templar logs."));
    }

    private static InvocationResult R(InvocationRequest q, InvocationOutcome o, string m) => new(q.ActionId, o, m, null, null);

    private static async Task<InvocationResult> Cmd(InvocationRequest q, Task<HighTemplarCommandResult> call, string ok) => Map(q, await call.ConfigureAwait(false), ok);

    /// <summary>Failure text comes only from the reason enum, never from peer-supplied strings (which could echo content).</summary>
    internal static InvocationResult Map(InvocationRequest q, HighTemplarCommandResult res, string ok)
    {
        if (res.Success) return R(q, InvocationOutcome.Done, ok);
        var reason = res.Failure?.Reason ?? HighTemplarFailureReason.Unknown;
        var outcome = reason is HighTemplarFailureReason.Unavailable or HighTemplarFailureReason.VersionMismatch or HighTemplarFailureReason.Stale ? InvocationOutcome.Unavailable : InvocationOutcome.Failed;
        return R(q, outcome, Describe(reason));
    }

    public static string Describe(HighTemplarFailureReason r) => r switch
    {
        HighTemplarFailureReason.Unavailable => "High Templar is not available.",
        HighTemplarFailureReason.VersionMismatch => "High Templar speaks a different contract version.",
        HighTemplarFailureReason.Stale => "High Templar has not reported recently.",
        HighTemplarFailureReason.Timeout => "High Templar did not answer in time.",
        HighTemplarFailureReason.Busy => "High Templar is busy.",
        HighTemplarFailureReason.NotRecording => "Not recording.",
        HighTemplarFailureReason.NoModes => "No dictation modes are available.",
        HighTemplarFailureReason.NoTranscript => "No transcript is available.",
        HighTemplarFailureReason.NoSelection => "Select a transcript first.",
        HighTemplarFailureReason.Rejected => "High Templar rejected the command.",
        HighTemplarFailureReason.InsertFailed => "Insertion failed; nothing was inserted.",
        HighTemplarFailureReason.Unsupported => "High Templar does not support that command.",
        _ => "The command failed.",
    };

    private InvocationResult? Gate(InvocationRequest q)
    {
        var st = _client.Status.Connection;
        return st switch
        {
            HighTemplarConnection.Unavailable or HighTemplarConnection.Connecting => R(q, InvocationOutcome.Unavailable, Describe(HighTemplarFailureReason.Unavailable)),
            HighTemplarConnection.VersionMismatch => R(q, InvocationOutcome.Unavailable, Describe(HighTemplarFailureReason.VersionMismatch)),
            _ => null,
        };
    }

    private async Task<InvocationResult> StepModeAsync(InvocationRequest q, int dir, CancellationToken ct)
    {
        if (Gate(q) is { } g) return g;
        var snap = _client.Snapshot;
        if (snap.Modes.Count == 0) return R(q, InvocationOutcome.Failed, Describe(HighTemplarFailureReason.NoModes));
        var i = snap.CurrentModeId is null ? -1 : snap.Modes.ToList().FindIndex(m => m.Id == snap.CurrentModeId);
        var next = snap.Modes[(((i < 0 ? (dir > 0 ? -1 : 0) : i) + dir) % snap.Modes.Count + snap.Modes.Count) % snap.Modes.Count];
        return Map(q, await _client.SelectModeAsync(next.Id, ct).ConfigureAwait(false), "Mode changed.");
    }

    private async Task<InvocationResult> SelectModeAsync(InvocationRequest q, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        var id = p.GetValueOrDefault("modeId");
        if (string.IsNullOrWhiteSpace(id)) return R(q, InvocationOutcome.Failed, "Choose a mode.");
        return Map(q, await _client.SelectModeAsync(id, ct).ConfigureAwait(false), "Mode changed.");
    }

    private async Task<InvocationResult> SelectSlotAsync(InvocationRequest q, int index, CancellationToken ct)
    {
        if (Gate(q) is { } g) return g;
        var recent = _client.Snapshot.Recent;
        if (index >= recent.Count) return R(q, InvocationOutcome.Failed, Describe(HighTemplarFailureReason.NoTranscript));
        return Map(q, await _client.SelectTranscriptAsync(recent[index].Id, ct).ConfigureAwait(false), "Transcript selected.");
    }

    private async Task<InvocationResult> StepSlotAsync(InvocationRequest q, int dir, CancellationToken ct)
    {
        if (Gate(q) is { } g) return g;
        var recent = _client.Snapshot.Recent;
        if (recent.Count == 0) return R(q, InvocationOutcome.Failed, Describe(HighTemplarFailureReason.NoTranscript));
        var cur = _client.Snapshot.SelectedTranscriptId;
        var i = cur is null ? -1 : recent.ToList().FindIndex(t => t.Id == cur);
        var next = recent[(((i < 0 ? (dir > 0 ? -1 : 0) : i) + dir) % recent.Count + recent.Count) % recent.Count];
        return Map(q, await _client.SelectTranscriptAsync(next.Id, ct).ConfigureAwait(false), "Transcript selected.");
    }

    private async Task<InvocationResult> SelectByIdAsync(InvocationRequest q, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        var id = p.GetValueOrDefault("transcriptId");
        if (string.IsNullOrWhiteSpace(id)) return R(q, InvocationOutcome.Failed, Describe(HighTemplarFailureReason.NoSelection));
        return Map(q, await _client.SelectTranscriptAsync(id, ct).ConfigureAwait(false), "Transcript selected.");
    }

    /// <summary>Explicit id argument, else the selected transcript, else (when allowed) the active one.</summary>
    private string? Target(IReadOnlyDictionary<string, string> p, bool allowActive)
    {
        if (p.GetValueOrDefault("transcriptId") is { Length: > 0 } id) return id;
        var s = _client.Snapshot;
        return s.SelectedTranscriptId ?? (allowActive ? s.ActiveTranscriptId : null);
    }

    private async Task<InvocationResult> TransformAsync(InvocationRequest q, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        if (Gate(q) is { } g) return g;
        if (Target(p, true) is not { } id) return R(q, InvocationOutcome.Failed, Describe(HighTemplarFailureReason.NoSelection));
        return Map(q, await _client.TransformTranscriptAsync(id, p.GetValueOrDefault("transformId"), ct).ConfigureAwait(false), "Transform requested.");
    }

    private async Task<InvocationResult> CopyAsync(InvocationRequest q, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        if (Gate(q) is { } g) return g;
        if (Target(p, true) is not { } id) return R(q, InvocationOutcome.Failed, Describe(HighTemplarFailureReason.NoSelection));
        return Map(q, await _client.CopyTranscriptAsync(id, ct).ConfigureAwait(false), "Transcript copied.");
    }

    private async Task<InvocationResult> InsertAsync(InvocationRequest q, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        // Consequential: only a deliberate press on a selected transcript. Never a recipe, a routine, or a rotation.
        if (q.Source is InvocationSource.Recipe or InvocationSource.Routine)
            return R(q, InvocationOutcome.Blocked, "Insert needs a deliberate press; a recipe or routine can never insert.");
        if (p.GetValueOrDefault("trigger") is "rotation" or "dial" or "roller")
            return R(q, InvocationOutcome.Blocked, "Insert needs a deliberate press; rotation never inserts.");
        if (Gate(q) is { } g) return g;
        var id = p.GetValueOrDefault("transcriptId") ?? _client.Snapshot.SelectedTranscriptId;
        if (string.IsNullOrWhiteSpace(id)) return R(q, InvocationOutcome.Failed, Describe(HighTemplarFailureReason.NoSelection));
        return Map(q, await _client.InsertTranscriptAsync(id, ct).ConfigureAwait(false), "Insertion requested.");
    }

    private async Task<InvocationResult> OpenAppAsync(InvocationRequest q, IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        if (Gate(q) is { } g) return g;
        return Map(q, await _client.OpenAppAsync(Target(p, true), ct).ConfigureAwait(false), "Opening High Templar.");
    }
}
