using System.Text.Json.Nodes;

namespace LogiCoolJ.Surface;

public enum DialpadButton { A, B, C, D }

/// <summary>
/// Turns presses, dial and roller input into intents, and the model into nine tile faces, using the page manifests.
/// Holds only navigation state (current page, picked take, Extend toggle, transform mode). Transcript state stays in High Templar.
/// </summary>
public sealed class SurfaceController
{
    // Used only before the first modes snapshot arrives. The ids are the names High Templar matches by (SurfaceHostAdapter.ParseMode),
    // so "codex" and "copilot" would have answered bad_request.
    static readonly ModeItem[] FallbackModes =
    [
        new("raw", "Raw", "", "", "core"), new("clean", "Clean", "", "", "core"), new("Codex / Agent", "Codex", "", "", "core"),
        new("Copilot / Chat", "Copilot", "", "", "core"), new("tight", "Tight", "", "", "core"), new("handoff", "Handoff", "", "", "core"),
    ];

    readonly SurfaceModel model;
    readonly Action<string, JsonObject> send;
    readonly SurfaceMetrics metrics;
    readonly DialQuantizer dial;
    readonly DialQuantizer roller = new(2);
    int pickedTake;
    int transformIndex = -1;

    public SurfaceController(SurfaceModel model, Action<string, JsonObject> send, SurfaceMetrics? metrics = null, int ticksPerStep = 3)
    {
        this.model = model;
        this.send = send;
        this.metrics = metrics ?? new SurfaceMetrics();
        dial = new DialQuantizer(ticksPerStep);
        model.Changed += () => Changed?.Invoke();
    }

    public TimeProvider Time { get; init; } = TimeProvider.System;
    public PageManifest Page { get; private set; } = Pages.ModesPage;
    public bool Extend { get; private set; }
    public event Action? Changed;

    bool Ready => model.Link == LinkState.Ready;
    long NowMs => Time.GetUtcNow().ToUnixTimeMilliseconds();

    public void GoTo(string pageId)
    {
        Page = Pages.Get(pageId);
        if (Page.Id != Pages.Lens && Page.Id != Pages.Selected) Extend = false;
        Changed?.Invoke();
    }

    void Send(string intent, JsonObject? body = null) => send(intent, body ?? new JsonObject());

    void ClearErrorToast()
    {
        if (model.Toast is { Severity: "error" }) model.Update(m => m.SetToast(null));
    }

    // ---- input -------------------------------------------------------------------------------------------------------

    public void Press(int tile)
    {
        ClearErrorToast();
        if (!Ready || tile < 0 || tile >= Page.Tiles.Count) return;
        var b = Page.Tiles[tile];
        Do(b.Press, b.Arg, tile);
    }

    public void DialPress() { ClearErrorToast(); if (Ready && Page.DialPress is { } p) Do(p, null, -1); }

    public void Button(DialpadButton button)
    {
        ClearErrorToast();
        switch (button)
        {
            case DialpadButton.A: DialPress(); break; // the required fallback for every dial-press action
            case DialpadButton.B: GoTo(Pages.Modes); break;
            case DialpadButton.C:
                if (!Ready) return;
                if (Page.ButtonC == "extend" && model.Can("selection.range")) ToggleExtend();
                else Send("app.open", OpenTarget());
                break;
            case DialpadButton.D:
                int i = Pages.Cycle.ToList().FindIndex(p => p.Id == Page.Id);
                GoTo(Pages.Cycle[(i + 1) % Pages.Cycle.Count].Id);
                break;
        }
    }

    public void Dial(int ticks)
    {
        int steps = dial.Add(ticks, NowMs);
        if (steps == 0 || !Ready) return;
        switch (Page.Dial)
        {
            case "mode.step": Send("mode.step", new JsonObject { ["delta"] = steps }); break; // server applies ring order, clamping and soft stop
            case "selection.step": Send("selection.step", new JsonObject { ["delta"] = steps }); break;
            case "take.step":
                int n = Math.Max(1, model.Takes.Items.Count);
                pickedTake = Math.Clamp(pickedTake + steps, 0, n - 1);
                if (PickedTake is { } t) Send("transcript.select", new JsonObject { ["id"] = t.Id });
                Changed?.Invoke();
                break;
            case "transform.mode":
                var modes = CoreModes();
                transformIndex = Math.Clamp(TransformIndex() + steps, 0, modes.Count - 1);
                Changed?.Invoke();
                break;
        }
    }

    public void Roller(int ticks)
    {
        int steps = roller.Add(ticks, NowMs);
        if (steps != 0 && Ready && Page.Roller == "lens.page") Send("lens.page", new JsonObject { ["delta"] = Math.Sign(steps) });
    }

    void ToggleExtend()
    {
        if (Extend && model.Selection.IsRange) Send("selection.collapse");
        Extend = !Extend;
        Changed?.Invoke();
    }

    void Do(string action, string? arg, int tile)
    {
        switch (action)
        {
            case "page": GoTo(arg ?? Pages.Modes); break;
            case "mode.select":
                if (ModeAt(int.Parse(arg ?? "0")) is { } m) Send("mode.select", new JsonObject { ["mode"] = ViewParser.ModeIdNode(m.Id) });
                break;
            case "record.toggle": Send("record.toggle"); break;
            case "transcript.insert" or "transcript.copy":
                if (ActiveTake() is { } it) Send(action, new JsonObject { ["id"] = it.Id });
                else Toast("NO TAKE");
                break;
            case "transcript.transform":
                if (ActiveTake() is { } tt) Send(action, new JsonObject { ["id"] = tt.Id, ["mode"] = ViewParser.ModeIdNode(model.Session.Mode) });
                break;
            case "take.pick":
                pickedTake = int.Parse(arg ?? "0");
                if (PickedTake is { } p) Send("transcript.select", new JsonObject { ["id"] = p.Id });
                Changed?.Invoke();
                break;
            case "take.lens":
                if (PickedTake is { } pt) Send("transcript.select", new JsonObject { ["id"] = pt.Id });
                GoTo(Pages.Lens);
                break;
            case "app.open": Send("app.open", OpenTarget(arg)); break;
            case "logs.open": Send("logs.open"); break;
            case "cell": PressCell(arg!); break;
            case "selection.step": Send("selection.step", new JsonObject { ["delta"] = int.Parse(arg ?? "1") }); break;
            case "selection.open": Send("selection.open"); break;
            case "selection.edit": Send("selection.open", new JsonObject { ["edit"] = true }); break;
            case "selection.copy" or "selection.insert" or "selection.highlight":
                if (model.Selection.Selected) Send(action); else Toast("SELECT TEXT");
                break;
            case "selection.transform":
                // Contract section 7: selection.transform takes the mode NAME (unlike mode.select and transcript.transform, which accept the id).
                if (model.Selection.Selected) Send(action, new JsonObject { ["mode"] = TransformModeName() });
                else Toast("SELECT TEXT");
                break;
            case "pack":
                if (model.Can("pack.set")) Send("pack.set", new JsonObject { ["level"] = "next" });
                else Send("app.open", new JsonObject { ["view"] = "pack" });
                break;
            case "privacy.toggle": Send("privacy.toggle"); break; // contract section 7; High Templar answers {privacyBlank} and advertises it in hello.intents
        }
    }

    void PressCell(string rc)
    {
        var parts = rc.Split(',');
        var cell = model.Lens.CellAt(int.Parse(parts[0]), int.Parse(parts[1]));
        if (cell is null || cell.ChunkId.Length == 0 || cell.Role == "empty") return;
        var sel = model.Selection;
        if (Extend && model.Can("selection.range") && sel.Selected) { Send("selection.extend", new JsonObject { ["chunkId"] = cell.ChunkId }); return; }
        if (sel.Selected && !sel.IsRange && sel.ActiveChunkId == cell.ChunkId) { GoTo(Pages.Selected); return; }
        Send("selection.set", new JsonObject { ["chunkId"] = cell.ChunkId });
    }

    JsonObject OpenTarget(string? view = null)
    {
        var o = new JsonObject();
        switch (Page.Id)
        {
            case Pages.Takes: o["view"] = "takes"; if (PickedTake is { } t) o["id"] = t.Id; break;
            case Pages.Lens or Pages.Selected: o["view"] = "transcript"; if (model.Selection.Selected) o["chunkId"] = model.Selection.ActiveChunkId; break;
            default: if (view is not null) o["view"] = view; break;
        }
        return o;
    }

    void Toast(string text) => model.Update(m => m.SetToast(new Toast(text, "info", Time.GetUtcNow().AddMilliseconds(1500))));

    // ---- data helpers ------------------------------------------------------------------------------------------------

    IReadOnlyList<ModeItem> CoreModes()
    {
        var core = model.Modes.Items.Where(m => m.Tier != "oneshot").ToList();
        return core.Count > 0 ? core : FallbackModes;
    }

    ModeItem? ModeAt(int i) { var c = CoreModes(); return i < c.Count ? c[i] : null; }

    TakeItem? PickedTake => pickedTake < model.Takes.Items.Count ? model.Takes.Items[pickedTake] : null;

    // Insert/Copy on Modes act on the active take; on Takes on the picked one.
    TakeItem? ActiveTake() => Page.Id == Pages.Takes ? PickedTake : model.Takes.Items.FirstOrDefault();

    int TransformIndex()
    {
        if (transformIndex >= 0) return transformIndex;
        var c = CoreModes();
        int i = c.ToList().FindIndex(m => m.Id == model.Session.Mode);
        return Math.Max(0, i);
    }

    /// <summary>The mode NAME the host matches by. A real snapshot carries the full name as the label; the pre-snapshot fallback modes carry it as a non-numeric id.</summary>
    string TransformModeName()
    {
        if (TransformMode() is not { } m) return Label(model.Session.Mode);
        return m.Id.Length > 0 && !m.Id.All(char.IsDigit) ? m.Id : m.Label;
    }

    ModeItem? TransformMode() { var c = CoreModes(); return c.Count == 0 ? null : c[Math.Clamp(TransformIndex(), 0, c.Count - 1)]; }

    // ---- faces -------------------------------------------------------------------------------------------------------

    int PerLine => Math.Max(6, (int)Math.Ceiling(metrics.MaxCharsPerTile / (double)Math.Max(1, metrics.MaxLines)));

    public const int CentreTile = 4;

    public TileFace Face(int tile)
    {
        if (model.Link != LinkState.Ready)
        {
            if (tile != CentreTile) return new TileFace([], TileStyle.Offline);
            return model.Link == LinkState.NeedsUpdate
                ? new TileFace(["High Templar", "needs update"], TileStyle.Warn)
                : new TileFace(["High Templar", "offline"], TileStyle.Offline);
        }

        if (tile == CentreTile && model.Toast is { } toast)
        {
            if (toast.Until > Time.GetUtcNow())
                return new TileFace(TileText.Wrap(toast.Text, PerLine, metrics.MaxLines), toast.Severity == "error" ? TileStyle.Error : toast.Severity == "warn" ? TileStyle.Warn : TileStyle.Toast);
        }

        if (tile < 0 || tile >= Page.Tiles.Count) return TileFace.Blank;
        var b = Page.Tiles[tile];
        var face = b.Face;
        if (face.StartsWith("label:")) return Label(face[6..], tile);
        if (face.StartsWith("session:")) return SessionFace(face[8..]);
        return face switch
        {
            "mode" => ModeFace(int.Parse(b.Arg ?? "0")),
            "record" => RecordFace(),
            "take" => TakeFace(int.Parse(b.Arg ?? "0")),
            "cell" => CellFace(b.Arg!, tile),
            "selected" => SelectedFace(),
            "retransform" => new TileFace(["Retransform", "→ " + (TransformMode()?.Label ?? "")], model.Selection.Selected ? TileStyle.Normal : TileStyle.Dim),
            _ => TileFace.Blank,
        };
    }

    TileFace Label(string text, int tile)
    {
        bool needsSelection = Page.Id == Pages.Selected && text is "Copy" or "Insert" or "Highlight" or "Previous" or "Next" or "Open/Edit";
        bool needsTake = (Page.Id == Pages.Takes && text is "Retransform" or "Copy" or "Insert") || (Page.Id == Pages.Modes && text == "Insert");
        bool dim = (needsSelection && !model.Selection.Selected) || (needsTake && model.Takes.Items.Count == 0);
        return new TileFace([text], dim ? TileStyle.Dim : TileStyle.Normal);
    }

    TileFace ModeFace(int i)
    {
        var m = ModeAt(i);
        if (m is null) return TileFace.Blank;
        bool active = m.Id == model.Session.Mode || (model.Session.Mode.Length == 0 && m.Id == model.Modes.Active);
        string? armed = model.Session.Armed ?? model.Modes.Armed;
        string? badge = active && !string.IsNullOrEmpty(armed) ? "→ " + Label(armed) + " ×1" : null;
        return new TileFace([m.Label], active ? TileStyle.Active : TileStyle.Dim, m.Color, badge);
    }

    string Label(string modeId) => model.Modes.Items.FirstOrDefault(x => x.Id == modeId)?.Label ?? modeId;

    TileFace RecordFace()
    {
        var s = model.Session;
        bool live = s.State is "listening" or "arming";
        string head = (Label(s.Mode) is { Length: > 0 } ml ? ml.ToUpperInvariant() : "—") + (s.Take > 0 ? $" · T{s.Take}" : "");
        return new TileFace([live ? "● Record" : "Record", head, s.State], live ? TileStyle.Warn : s.State == "failed" ? TileStyle.Error : TileStyle.Normal);
    }

    TileFace TakeFace(int i)
    {
        if (i >= model.Takes.Items.Count) return new TileFace([$"Take {i + 1}", "—"], TileStyle.Dim);
        var t = model.Takes.Items[i];
        string preview = model.Session.PrivacyBlank ? "" : t.Preview;
        if (preview.Length > model.PreviewChars) preview = preview[..model.PreviewChars];
        string meta = string.Join(" ", new[] { TileText.Age(t.Captured, Time.GetUtcNow()), Label(t.Mode), Dot(t.Insertion) }.Where(x => x.Length > 0));
        var lines = new List<string> { meta };
        lines.AddRange(TileText.Wrap(preview, PerLine, Math.Max(1, metrics.MaxLines - 1)));
        return new TileFace(lines, i == pickedTake ? TileStyle.Selected : TileStyle.Normal, Badge: t.Target.Length > 0 ? t.Target : null);
    }

    /// <summary>
    /// Glyph for a take's insertion outcome, using High Templar's InsertionOutcome names: nothing for NotAttempted, a filled dot for
    /// Confirmed, an open dot for Unconfirmed, a copy glyph for CopiedOnly, and a cross for every outcome that did not put the text in
    /// (Failed, Refused, Held). An unknown name gets the open dot rather than a claim either way.
    /// </summary>
    static string Dot(string insertion) => insertion switch
    {
        "" or "NotAttempted" => "",
        "Confirmed" => "●",
        "Unconfirmed" => "○",
        "CopiedOnly" => "⧉",
        "Failed" or "Refused" or "Held" => "✕",
        _ => "○",
    };

    TileFace CellFace(string rc, int tile)
    {
        var lens = model.Lens;
        var p = rc.Split(',');
        int r = int.Parse(p[0]), c = int.Parse(p[1]);
        var cell = lens.CellAt(r, c);
        bool cueL = tile == 0 && lens.HasPrevious, cueR = tile == 8 && lens.HasNext;
        double? progress = null;
        if (r == metrics.Rows - 1 && lens.PageCount > 1)
        {
            double f = (lens.PageIndex + 1) / (double)lens.PageCount;
            progress = Math.Clamp(f * metrics.Cols - c, 0, 1);
        }
        if (cell is null || cell.Role == "empty" || cell.ChunkId.Length == 0)
            return new TileFace([], TileStyle.Empty, CueLeft: cueL, CueRight: cueR, Progress: progress);
        var style = cell.Role switch
        {
            "selected" => TileStyle.Selected,
            "rangeStart" or "rangeEnd" or "inRange" => TileStyle.InRange,
            "context" => TileStyle.Context,
            _ => TileStyle.Normal,
        };
        string text = (cell.From ? "…" : "") + cell.Text + (cell.To ? "…" : "");
        return new TileFace(TileText.Wrap(text, PerLine, metrics.MaxLines), style, Badge: lens.Live ? "live" : null, CueLeft: cueL, CueRight: cueR, Progress: progress);
    }

    TileFace SelectedFace()
    {
        var s = model.Selection;
        if (!s.Selected) return new TileFace(["No", "selection"], TileStyle.Dim);
        string pos = s.IsRange ? $"{s.StartIndex + 1}–{s.EndIndex + 1}/{s.ChunkCount}" : $"{s.StartIndex + 1}/{s.ChunkCount}";
        var active = model.Lens.Cells.FirstOrDefault(c => c.ChunkId == s.ActiveChunkId);
        var lines = new List<string> { pos };
        if (active is not null) lines.AddRange(TileText.Wrap(active.Text, PerLine, Math.Max(1, metrics.MaxLines - 1)));
        return new TileFace(lines, TileStyle.Selected, Large: true);
    }

    TileFace SessionFace(string field)
    {
        var s = model.Session;
        return field switch
        {
            "target" => new TileFace(["Target", s.Target.Length > 0 ? s.Target : "—"]),
            "mode" => new TileFace(["Mode", Label(s.Mode) is { Length: > 0 } l ? l : "—"], Badge: s.Armed is { Length: > 0 } a ? "→ " + Label(a) + " ×1" : null),
            "recording" => RecordFace() with { Lines = ["Recording", s.State] },
            "provider" => new TileFace(["Provider", s.Provider.Length > 0 ? s.Provider : "—"]),
            "pack" => new TileFace(["Pack", s.Pack.Length > 0 ? s.Pack : "—"], model.Can("pack.set") ? TileStyle.Normal : TileStyle.Dim),
            "usage" => UsageFace(),
            "clipboard" => new TileFace(["Clipboard", s.Clipboard.Length > 0 ? s.Clipboard : "—"], TileStyle.Dim),
            "insertion" => new TileFace(["Insert", s.Insertion.Length > 0 ? s.Insertion : "—"], s.Failure is { Length: > 0 } ? TileStyle.Error : TileStyle.Normal),
            _ => TileFace.Blank,
        };
    }

    TileFace UsageFace()
    {
        // The host's atCap / warn flags are authoritative (they follow the owner's caps and warn fraction); the percentage is display only.
        var u = model.Usage;
        return new TileFace([$"CAP {u.CapPercent}%"], u.Status == "CAP" ? TileStyle.Error : u.Status == "WARN" ? TileStyle.Warn : TileStyle.Normal);
    }
}
