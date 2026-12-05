using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Actions;
using LogiCoolJ.Runtime.Staging;

namespace LogiCoolJ.Runtime.Hardware;

/// <summary>Temporary MasterShell workspace view: staged items as state tiles, plus capture / copy / return / back.</summary>
public static class MasterShellView
{
    public const string ViewId = "mastershell";

    public static LiveState StateFor(StagingTransaction tx, bool hasGrant) => tx.State switch
    {
        StagingState.Staged => tx.Blockers.Count > 0 ? LiveState.NeedsInput : LiveState.NeedsReview,
        StagingState.Approved => hasGrant ? LiveState.Current : LiveState.Stale,
        StagingState.Running => LiveState.Running,
        StagingState.Succeeded => LiveState.Completed,
        StagingState.Failed => LiveState.Failed,
        StagingState.Expired or StagingState.Invalidated => LiveState.Stale,
        _ => LiveState.Idle,
    };

    public static DynamicView Build(StagingService staging, Privacy.PrivacyRouter? privacy = null)
    {
        var slots = new SlotAssignment[9];
        var args = new Dictionary<int, IReadOnlyDictionary<string, string>>();
        // Stable order (creation time): a passive update or expiry never moves a tile under the dial selection.
        var items = staging.List().Where(t => t.State != StagingState.Cancelled).OrderByDescending(t => t.CreatedAt).ThenBy(t => t.TransactionId, StringComparer.Ordinal).Take(5).ToList();
        for (var i = 0; i < 5; i++)
        {
            if (i < items.Count)
            {
                var tx = items[i];
                var badge = tx.State == StagingState.Staged && tx.Blockers.Count > 0 ? "BLK"
                    : tx.State == StagingState.Failed ? "ERR" : tx.State == StagingState.Succeeded ? "OK"
                    : tx.State == StagingState.Approved ? "RUN?" : null;
                slots[i] = new SlotAssignment(i, SlotRole.Workspace, BuiltinIds.MasterShellRun, Label(tx, privacy), "terminal", StateFor(tx, staging.HasCurrentGrant(tx.TransactionId)), badge);
                args[i] = new Dictionary<string, string> { ["transactionId"] = tx.TransactionId };
            }
            else slots[i] = new SlotAssignment(i, SlotRole.Empty, null, null, null, LiveState.Idle, null);
        }
        slots[5] = new SlotAssignment(5, SlotRole.Pinned, BuiltinIds.MasterShellReturnToSource, "Return", "return", LiveState.Idle, null);
        slots[6] = new SlotAssignment(6, SlotRole.Pinned, BuiltinIds.MasterShellCapture, "Capture", "capture", LiveState.Idle, null);
        slots[7] = new SlotAssignment(7, SlotRole.Pinned, BuiltinIds.MasterShellCopyResult, "Copy", "copy", LiveState.Idle, null);
        slots[8] = new SlotAssignment(8, SlotRole.Pinned, "nav.back", "Back", "back", LiveState.Idle, null);
        return new DynamicView(new SurfaceView(ViewId, "MasterShell", slots, true), args);
    }

    /// <summary>Raw command text is never drawn on a tile: sensitive commands show a fixed label.</summary>
    private static string Label(StagingTransaction tx, Privacy.PrivacyRouter? privacy)
    {
        if (privacy is null) return FirstToken(tx.Command.Text ?? "");
        var d = privacy.Classify(tx.Command.Text ?? "", false, Privacy.PrivacyRouter.LocalDestination);
        return d.Sensitivity is Sensitivity.Secret or Sensitivity.Confidential or Sensitivity.Uncertain ? "CMD (redacted)" : FirstToken(tx.Command.Text ?? "");
    }

    private static string FirstToken(string text)
    {
        var t = (text ?? "").TrimStart().Split(new[] { ' ', '\t', '\r', '\n' }, 2)[0];
        return t.Length == 0 ? "CMD" : t.Length > 10 ? t[..10] : t;
    }
}

public sealed record DynamicView(SurfaceView View, IReadOnlyDictionary<int, IReadOnlyDictionary<string, string>> Arguments);
