using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Hardware;

namespace LogiCoolJ.Runtime.HighTemplar;

/// <summary>
/// Keypad page for High Templar: Record, Mode, Transform / slots 1-3 / Copy, Insert, Open. Tiles show connection problems honestly
/// (offline, version mismatch, stale) instead of looking usable. Slot labels hold a short transcript summary in memory only.
/// </summary>
public static class HighTemplarView
{
    public const string ViewId = "high-templar";

    public static LiveState StateFor(HighTemplarStatus st, HighTemplarDictationState d) => st.Connection switch
    {
        HighTemplarConnection.Unavailable or HighTemplarConnection.Connecting => LiveState.Offline,
        HighTemplarConnection.VersionMismatch => LiveState.NeedsReview,
        HighTemplarConnection.Stale => LiveState.Stale,
        _ => d switch
        {
            HighTemplarDictationState.Recording => LiveState.Running,
            HighTemplarDictationState.Processing => LiveState.Waiting,
            HighTemplarDictationState.Ready => LiveState.Completed,
            HighTemplarDictationState.Failed => LiveState.Failed,
            _ => LiveState.Idle,
        },
    };

    public static string? ConnectionBadge(HighTemplarStatus st) => st.Connection switch
    {
        HighTemplarConnection.Unavailable => "OFF",
        HighTemplarConnection.Connecting => "...",
        HighTemplarConnection.VersionMismatch => "VER",
        HighTemplarConnection.Stale => "OLD",
        _ => null,
    };

    public static DynamicView Build(IHighTemplarClient client)
    {
        var st = client.Status; var s = client.Snapshot;
        var up = st.Connection == HighTemplarConnection.Connected;
        var badge = ConnectionBadge(st);
        LiveState Base(LiveState live) => up ? live : StateFor(st, s.Dictation);
        var slots = new SlotAssignment[9];

        var recBadge = badge ?? s.Dictation switch { HighTemplarDictationState.Recording => "REC", HighTemplarDictationState.Processing => "...", HighTemplarDictationState.Failed => "ERR", _ => null };
        slots[0] = new SlotAssignment(0, SlotRole.Pinned, HighTemplarIds.RecordToggle, "Record", "R", StateFor(st, s.Dictation), recBadge);

        var mode = s.Modes.FirstOrDefault(m => m.Id == s.CurrentModeId)?.Name;
        slots[1] = new SlotAssignment(1, SlotRole.Pinned, HighTemplarIds.ModeNext, Short(mode ?? "Mode", 10), "M", Base(LiveState.Current), badge);

        slots[2] = new SlotAssignment(2, SlotRole.Pinned, HighTemplarIds.Transform, "Transform", "T", Base(LiveState.Idle), badge);

        for (var i = 0; i < 3; i++)
        {
            var t = i < s.Recent.Count ? s.Recent[i] : null;
            var selected = t is not null && t.Id == s.SelectedTranscriptId;
            var id = i switch { 0 => HighTemplarIds.Slot1, 1 => HighTemplarIds.Slot2, _ => HighTemplarIds.Slot3 };
            slots[3 + i] = new SlotAssignment(3 + i, SlotRole.Pinned, id, t is null ? $"Slot {i + 1}" : Short(t.Summary, 10), (i + 1).ToString(),
                up ? (selected ? LiveState.Current : LiveState.Idle) : StateFor(st, s.Dictation), badge ?? (t is null ? "-" : null));
        }

        slots[6] = new SlotAssignment(6, SlotRole.Pinned, HighTemplarIds.Copy, "Copy", "copy", Base(LiveState.Idle), badge);

        var ins = s.LastInsertion;
        var insState = !up ? StateFor(st, s.Dictation) : ins is { Success: false } ? LiveState.Failed : ins is { Success: true } && ins.TranscriptId == s.SelectedTranscriptId ? LiveState.Completed : LiveState.Idle;
        slots[7] = new SlotAssignment(7, SlotRole.Pinned, HighTemplarIds.Insert, "Insert", "I", insState, badge ?? (ins is { Success: false } ? "ERR" : null));

        slots[8] = new SlotAssignment(8, SlotRole.Pinned, HighTemplarIds.AppOpen, "Open", "O", Base(LiveState.Idle), badge);
        return new DynamicView(new SurfaceView(ViewId, "High Templar", slots, true), new Dictionary<int, IReadOnlyDictionary<string, string>>());
    }

    private static string Short(string s, int n) => s.Length > n ? s[..n] : s;
}
