namespace LogiCoolJ.Contracts.Hardware;

// Hardware Projection: generated, editable views of the Action Library onto physical surfaces.
// Pinned slots never move because of context; suggestions only use slots marked Suggestion.

public enum SlotRole { Pinned, Suggestion, Workspace, Empty }

/// <summary>Visual state shared by tiles, edge glow and the Dashboard preview.</summary>
public enum LiveState { Idle, Current, Stale, Offline, Waiting, Running, Completed, Failed, NeedsReview, NeedsInput, Armed }

public sealed record SlotAssignment(int TileIndex, SlotRole Role, string? ActionId, string? Label, string? Icon, LiveState State, string? Badge);

/// <summary>A view of 9 tiles. Views are named (home, mastershell, workspace, catcher, forge, user-defined) and stacked for Back.</summary>
public sealed record SurfaceView(string ViewId, string Title, IReadOnlyList<SlotAssignment> Slots, bool Temporary);

public sealed record DialpadMapping(
    string? DialAction,        // e.g. "nav.selection"; rotation never commits consequential actions
    string? RollerAction,      // e.g. "nav.scope"
    IReadOnlyList<string?> ButtonActions); // index 0-3

public sealed record HardwareProfile(
    string HomeViewId,
    IReadOnlyList<SurfaceView> Views,
    DialpadMapping Dialpad,
    int Brightness = 80,
    bool EdgeGlowEnabled = true)
{
    /// <summary>"full", "reduced" or "static" (default). Read from hardware.json but unused in v1; reserved for motion on the tiles.</summary>
    public string MotionPreference { get; init; } = "static";
}

/// <summary>Current view plus the armed tile (null when nothing is armed). Armed means a consequential item awaits a second press.</summary>
public sealed record ProjectionState(SurfaceView View, int? ArmedTile);

/// <summary>Runtime side: turns views and live state into render batches and routes gestures to invocations.</summary>
public interface IHardwareProjection
{
    SurfaceView CurrentView { get; }
    IReadOnlyList<string> ViewStack { get; }
    int? SelectedTile { get; }
    /// <summary>Current view and armed tile, for previews and tests.</summary>
    ProjectionState Preview();

    event EventHandler<SurfaceView>? ViewChanged;

    Task ShowViewAsync(string viewId, bool push, CancellationToken cancellationToken);
    Task BackAsync(CancellationToken cancellationToken);
    Task HomeAsync(CancellationToken cancellationToken);
    Task SetLiveStateAsync(string actionId, LiveState state, string? badge, CancellationToken cancellationToken);
    /// <summary>Alert without changing views or window focus: edge glow + badge on the relevant slot.</summary>
    Task AlertAsync(string actionId, LiveState state, CancellationToken cancellationToken);
}
