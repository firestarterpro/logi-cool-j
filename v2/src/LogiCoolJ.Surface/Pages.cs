namespace LogiCoolJ.Surface;

/// <summary>A key's binding: what it shows (<see cref="Face"/>) and what pressing it does (<see cref="Press"/>), both by name.</summary>
public sealed record TileBinding(string Face, string Press, string? Arg = null);

/// <summary>
/// A page as data (brief item 2). Faces and presses are names resolved by <see cref="SurfaceController"/>; a new page that uses existing
/// views and intents is a new manifest, not a protocol change.
/// </summary>
public sealed record PageManifest(string Id, string Title, IReadOnlyList<TileBinding> Tiles, string? Dial, string? DialPress, string? Roller, string? ButtonC);

public static class Pages
{
    public const string Modes = "modes", Takes = "takes", Lens = "lens", Selected = "selected", Session = "session";

    public static readonly PageManifest ModesPage = new(Modes, "Modes",
    [
        new("mode", "mode.select", "0"), new("mode", "mode.select", "1"), new("mode", "mode.select", "2"),
        new("mode", "mode.select", "3"), new("mode", "mode.select", "4"), new("mode", "mode.select", "5"),
        new("record", "record.toggle"), new("label:Takes", "page", Takes), new("label:Insert", "transcript.insert"),
    ], Dial: "mode.step", DialPress: "record.toggle", Roller: null, ButtonC: "app.open");

    public static readonly PageManifest TakesPage = new(Takes, "Takes",
    [
        new("take", "take.pick", "0"), new("take", "take.pick", "1"), new("take", "take.pick", "2"),
        new("label:Retransform", "transcript.transform"), new("label:Copy", "transcript.copy"), new("label:Insert", "transcript.insert"),
        new("label:High Templar", "app.open"), new("label:Logs", "logs.open"), new("label:Back", "page", Modes),
    ], Dial: "take.step", DialPress: "take.lens", Roller: null, ButtonC: "app.open");

    public static readonly PageManifest LensPage = new(Lens, "Storm Lens",
    [
        new("cell", "cell", "0,0"), new("cell", "cell", "0,1"), new("cell", "cell", "0,2"),
        new("cell", "cell", "1,0"), new("cell", "cell", "1,1"), new("cell", "cell", "1,2"),
        new("cell", "cell", "2,0"), new("cell", "cell", "2,1"), new("cell", "cell", "2,2"),
    ], Dial: "selection.step", DialPress: "selection.open", Roller: "lens.page", ButtonC: "extend");

    public static readonly PageManifest SelectedPage = new(Selected, "Selected Text",
    [
        new("label:Copy", "selection.copy"), new("label:Insert", "selection.insert"), new("retransform", "selection.transform"),
        new("label:Previous", "selection.step", "-1"), new("selected", "selection.open"), new("label:Next", "selection.step", "1"),
        new("label:Highlight", "selection.highlight"), new("label:Open/Edit", "selection.edit"), new("label:Back", "page", Lens),
    ], Dial: "transform.mode", DialPress: "selection.open", Roller: "lens.page", ButtonC: "extend");

    public static readonly PageManifest SessionPage = new(Session, "Session",
    [
        new("session:target", "app.open", "target"), new("session:mode", "app.open", "modes"), new("session:recording", "record.toggle"),
        new("session:provider", "app.open", "provider"), new("session:pack", "pack", "pack"), new("session:usage", "app.open", "usage"),
        new("session:clipboard", "app.open", "clipboard"), new("session:insertion", "app.open", "history"), new("label:Diagnostics", "logs.open"),
    ], Dial: null, DialPress: "privacy.toggle", Roller: null, ButtonC: "app.open");

    public static readonly IReadOnlyList<PageManifest> Cycle = [ModesPage, TakesPage, LensPage, SelectedPage, SessionPage];

    public static PageManifest Get(string id) => Cycle.FirstOrDefault(p => p.Id == id) ?? ModesPage;
}
