namespace LogiCoolJ.Surface;

public sealed record Toast(string Text, string Severity, DateTimeOffset Until);

/// <summary>Everything the surface knows. Held in memory only; transcript text lives inside <see cref="Lens"/> and <see cref="Takes"/> and is never written anywhere.</summary>
public sealed class SurfaceModel
{
    readonly object gate = new();
    public LinkState Link { get; private set; } = LinkState.Offline;
    public IReadOnlyDictionary<string, bool> Capabilities { get; private set; } = new Dictionary<string, bool>();
    public int PreviewChars { get; private set; } = 24;
    public SessionView Session { get; private set; } = SessionView.Empty;
    public ModesView Modes { get; private set; } = ModesView.Empty;
    public TakesView Takes { get; private set; } = TakesView.Empty;
    public UsageView Usage { get; private set; } = UsageView.Empty;
    public LensView Lens { get; private set; } = LensView.Empty;
    public SelectionView Selection { get; private set; } = SelectionView.None;
    public Toast? Toast { get; private set; }

    public event Action? Changed;

    public bool Can(string capability) => Capabilities.TryGetValue(capability, out var v) && v;

    public void Update(Action<SurfaceModel> change)
    {
        lock (gate) change(this);
        Changed?.Invoke();
    }

    public void SetLink(LinkState s)
    {
        Link = s;
        if (s != LinkState.Ready) { Lens = LensView.Empty; Selection = SelectionView.None; Takes = TakesView.Empty; }
    }

    public void SetServer(IReadOnlyDictionary<string, bool> caps, int previewChars) { Capabilities = caps; PreviewChars = previewChars; }
    public void SetSession(SessionView v) => Session = v;
    public void SetModes(ModesView v) => Modes = v;
    public void SetTakes(TakesView v) => Takes = v;
    public void SetUsage(UsageView v) => Usage = v;
    public void SetLens(LensView v) => Lens = v;
    public void SetSelection(SelectionView v) => Selection = v;
    public void SetToast(Toast? t) => Toast = t;
}
