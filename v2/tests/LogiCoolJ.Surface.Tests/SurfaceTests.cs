using System.Text.Json.Nodes;
using Xunit;

namespace LogiCoolJ.Surface.Tests;

public class QuantizerAndTextTests
{
    [Fact]
    public void Dial_bursts_become_steps_with_remainder_kept_and_reset_on_pause_or_reverse()
    {
        var q = new DialQuantizer(3);
        Assert.Equal(0, q.Add(2, 0));
        Assert.Equal(1, q.Add(2, 10));   // 4 ticks: 1 step, 1 left over
        Assert.Equal(4, q.Add(11, 20));  // 1 + 11 = 12 ticks: 4 steps
        Assert.Equal(0, q.Add(-1, 30));  // reversing clears the remainder
        Assert.Equal(-2, q.Add(-6, 40)); // -1 - 6 = -7: 2 steps back, 1 left
        Assert.Equal(0, q.Add(2, 2000)); // after a pause the remainder resets
    }

    [Fact]
    public void Wrap_fits_lines_and_marks_cuts()
    {
        Assert.Equal(["so the dial", "moves"], TileText.Wrap("so the dial moves", 12, 3));
        var cut = TileText.Wrap("one two three four five six seven eight nine ten", 9, 2);
        Assert.Equal(2, cut.Count);
        Assert.EndsWith("…", cut[^1]);
        Assert.All(cut, l => Assert.True(l.Length <= 9));
        var lit = TileText.Wrap("C:/a/very/long/path/name/that/never/ends", 12, 3);
        Assert.All(lit, l => Assert.True(l.Length <= 12));
    }

    [Fact]
    public void Pipe_name_matches_high_templar_derivation() =>
        // Value computed by High Templar's SurfacePipeServer.NameFor for the same SID (see the spike log).
        Assert.Matches("^HighTemplar\\.Surface\\.v1\\.[0-9a-f]{16}$", PipeNames.For("S-1-5-21-123"));

    [Fact]
    public void Display_names_are_generic() =>
        Assert.All(Enumerable.Range(0, 9), i => Assert.Equal($"High Templar key {i + 1}", SurfaceNames.Tile(i)));
}

public sealed class Rig : IAsyncDisposable
{
    public readonly SimServer Server = new();
    public readonly SimLinkFactory Links;
    public readonly SurfaceModel Model = new();
    public readonly SurfaceClient Client;
    public readonly SurfaceController Ctl;
    public readonly List<string> Log = [];

    public Rig(bool down = false, Action<SimServer>? setup = null, TimeSpan? ping = null)
    {
        setup?.Invoke(Server);
        Links = new SimLinkFactory(Server) { Down = down };
        Client = new SurfaceClient(Links, Model, new SurfaceClientOptions
        {
            Log = s => { lock (Log) Log.Add(s); },
            BackoffMin = TimeSpan.FromMilliseconds(30), BackoffMax = TimeSpan.FromMilliseconds(120),
            PingInterval = ping ?? TimeSpan.FromSeconds(5), RequestTimeout = TimeSpan.FromMilliseconds(300),
        });
        Ctl = new SurfaceController(Model, (n, b) => Client.Intent(n, b));
        Client.Start();
    }

    public static async Task Until(Func<bool> cond, int ms = 4000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (!cond()) { if (DateTime.UtcNow > end) throw new TimeoutException("condition not met"); await Task.Delay(10); }
    }

    public Task Ready() => Until(() => Model.Link == LinkState.Ready && Model.Lens.Cells.Count == 9 && Model.Modes.Items.Count > 0 && Model.Takes.Items.Count > 0);
    public int Count(string name) { lock (Server) return Server.Intents.Count(i => i.Name == name); }
    public JsonObject? Last(string name) { lock (Server) return Server.Intents.LastOrDefault(i => i.Name == name).Body; }
    public string Faces() => string.Join(" | ", Enumerable.Range(0, 9).Select(i => string.Join("/", Ctl.Face(i).Lines)));
    public ValueTask DisposeAsync() => Client.DisposeAsync();
}

public class ClientAndPageTests
{
    [Fact]
    public async Task Handshake_subscribes_every_view_and_pages_render_from_them()
    {
        await using var r = new Rig();
        await r.Ready();
        Assert.Equal(1, r.Count("hello"));
        Assert.Equal(7, r.Count("view.subscribe"));
        var hello = r.Server.Intents.First(i => i.Name == "hello").Body;
        Assert.Equal(34, hello["surface"]!["maxCharsPerTile"]!.GetValue<int>());
        Assert.Equal(116, hello["surface"]!["tilePx"]!.GetValue<int>());

        // Modes: six core modes, the active one inverted, then Record / Takes / Insert.
        Assert.Equal("Clean", r.Ctl.Face(1).Lines[0]);
        Assert.Equal(TileStyle.Active, r.Ctl.Face(1).Style);
        Assert.Equal(TileStyle.Dim, r.Ctl.Face(0).Style);
        Assert.StartsWith("Record", r.Ctl.Face(6).Lines[0]);
        r.Ctl.Press(2);
        await Rig.Until(() => r.Last("mode.select")?["mode"]?.GetValue<int>() == 8);
        await Rig.Until(() => r.Ctl.Face(2).Style == TileStyle.Active);
        r.Ctl.Press(6);
        await Rig.Until(() => r.Count("record.toggle") == 1);
        r.Ctl.Button(DialpadButton.A); // required fallback for dial press: same action
        await Rig.Until(() => r.Count("record.toggle") == 2);
        r.Ctl.Dial(7); // 7 ticks -> 2 steps
        await Rig.Until(() => r.Last("mode.step")?["delta"]?.GetValue<int>() == 2);

        // Takes
        r.Ctl.Press(7);
        Assert.Equal(Pages.Takes, r.Ctl.Page.Id);
        Assert.Contains("take 0", string.Join(" ", r.Ctl.Face(0).Lines));
        r.Ctl.Press(1);
        await Rig.Until(() => r.Last("transcript.select")?["id"]?.GetValue<string>() == "22222222-2222-2222-2222-222222222221");
        r.Ctl.Press(4);
        await Rig.Until(() => r.Last("transcript.copy")?["id"]?.GetValue<string>() == "22222222-2222-2222-2222-222222222221");
        Assert.Equal(TileStyle.Dim, r.Ctl.Face(2).Style); // empty third slot
        r.Ctl.DialPress();
        Assert.Equal(Pages.Lens, r.Ctl.Page.Id);

        // Storm Lens: nine chunks, cues, progress, selection, paging
        Assert.Contains("chunk 01", string.Join(" ", r.Ctl.Face(0).Lines));
        Assert.True(r.Ctl.Face(8).CueRight);
        Assert.False(r.Ctl.Face(0).CueLeft);
        Assert.NotNull(r.Ctl.Face(6).Progress);
        r.Ctl.Press(3);
        await Rig.Until(() => r.Model.Selection.Selected && r.Model.Selection.StartIndex == 3);
        await Rig.Until(() => r.Ctl.Face(3).Style == TileStyle.Selected);
        r.Ctl.Dial(3);
        await Rig.Until(() => r.Model.Selection.StartIndex == 4);
        r.Ctl.Roller(2);
        await Rig.Until(() => r.Model.Lens.PageIndex == 1);
        Assert.True(r.Ctl.Face(0).CueLeft);
        Assert.Contains("chunk 10", string.Join(" ", r.Ctl.Face(0).Lines));
        r.Ctl.Roller(-2);
        await Rig.Until(() => r.Model.Lens.PageIndex == 0);

        // Range Lens via button C (capability offered)
        r.Ctl.Button(DialpadButton.C);
        Assert.True(r.Ctl.Extend);
        r.Ctl.Press(7);
        await Rig.Until(() => r.Model.Selection.IsRange && r.Model.Selection.EndIndex == 7);
        await Rig.Until(() => r.Ctl.Face(5).Style == TileStyle.InRange);
        r.Ctl.Button(DialpadButton.C);
        await Rig.Until(() => r.Count("selection.collapse") == 1 && !r.Model.Selection.IsRange);

        // press the selected tile again -> Selected Text page
        int sel = r.Model.Selection.StartIndex;
        r.Ctl.Press(sel);
        Assert.Equal(Pages.Selected, r.Ctl.Page.Id);
        Assert.StartsWith($"{sel + 1}/20", r.Ctl.Face(4).Lines[0]);
        r.Ctl.Dial(3);
        Assert.Contains("Copilot", string.Join(" ", r.Ctl.Face(2).Lines)); // dial picks the retransform mode (codex -> copilot)
        r.Ctl.Press(2);
        await Rig.Until(() => r.Last("selection.transform")?["mode"]?.GetValue<string>() == "Copilot / Chat"); // contract 7: the mode NAME
        r.Ctl.Press(0); r.Ctl.Press(1); r.Ctl.Press(3); r.Ctl.Press(6); r.Ctl.Press(7);
        await Rig.Until(() => r.Count("selection.copy") == 1 && r.Count("selection.insert") == 1 && r.Count("selection.highlight") == 1);
        await Rig.Until(() => r.Last("selection.open")?["edit"]?.GetValue<bool>() == true);

        // Session page via the cycle button, then Home
        r.Ctl.Button(DialpadButton.D);
        Assert.Equal(Pages.Session, r.Ctl.Page.Id);
        Assert.Equal("CAP 78%", r.Ctl.Face(5).Lines[0]);
        Assert.Equal(TileStyle.Warn, r.Ctl.Face(5).Style);
        Assert.Equal("Notepad", r.Ctl.Face(0).Lines[1]);
        r.Ctl.Press(8);
        await Rig.Until(() => r.Count("logs.open") == 1);
        r.Ctl.Button(DialpadButton.B);
        Assert.Equal(Pages.Modes, r.Ctl.Page.Id);
    }

    [Fact]
    public async Task Without_range_capability_extend_is_hidden_and_C_opens_High_Templar()
    {
        await using var r = new Rig(setup: s => s.Range = false);
        await r.Ready();
        r.Ctl.GoTo(Pages.Lens);
        r.Ctl.Button(DialpadButton.C);
        Assert.False(r.Ctl.Extend);
        await Rig.Until(() => r.Last("app.open")?["view"]?.GetValue<string>() == "transcript");
    }

    [Fact]
    public async Task Toast_overlays_the_centre_tile_then_restores_it()
    {
        await using var r = new Rig();
        await r.Ready();
        var before = r.Ctl.Face(4);
        await r.Client.RequestAsync("toast.test");
        await Rig.Until(() => r.Model.Toast is not null);
        Assert.Equal("INSERTED", r.Ctl.Face(4).Lines[0]);
        r.Model.Update(m => m.SetToast(m.Toast! with { Until = DateTimeOffset.UtcNow.AddMilliseconds(-1) }));
        Assert.Equal(before.Lines, r.Ctl.Face(4).Lines);
    }

    [Fact]
    public async Task Stale_selection_response_re_renders_with_the_servers_selection()
    {
        await using var r = new Rig();
        await r.Ready();
        r.Ctl.GoTo(Pages.Lens);
        r.Ctl.Press(2);
        await Rig.Until(() => r.Model.Selection.StartIndex == 2);
        lock (r.Server) r.Server.Version = "v2"; // text changed under us
        var res = await r.Client.RequestAsync("selection.set", new JsonObject { ["chunkId"] = "v1-c5" });
        Assert.Equal("stale_selection", res!.Code);
        Assert.Equal("v2", r.Model.Selection.Version);
    }
}

public class ReconnectAndVersionTests
{
    [Fact]
    public async Task Offline_tile_until_High_Templar_starts_then_restart_reconnects_and_resubscribes()
    {
        await using var r = new Rig(down: true);
        await Task.Delay(150);
        Assert.NotEqual(LinkState.Ready, r.Model.Link);
        Assert.Equal(["High Templar", "offline"], r.Ctl.Face(4).Lines);
        r.Ctl.Press(6); // presses do nothing while offline
        Assert.Equal(0, r.Count("record.toggle"));

        r.Links.Down = false;
        await r.Ready();
        r.Links.Down = true; r.Links.Drop(); // High Templar exits
        await Rig.Until(() => r.Model.Link != LinkState.Ready);
        Assert.Equal("offline", r.Ctl.Face(4).Lines[1]);
        Assert.Empty(r.Model.Lens.Cells); // no transcript text kept while disconnected
        r.Links.Down = false;              // High Templar restarts
        await r.Ready();
        Assert.Equal(2, r.Count("hello"));
        Assert.Equal(14, r.Count("view.subscribe"));
    }

    [Fact]
    public async Task Three_missed_pings_mean_disconnected_like_after_sleep()
    {
        await using var r = new Rig(ping: TimeSpan.FromMilliseconds(60));
        await r.Ready();
        r.Links.Mute = true; // the far end stops answering, as after Windows sleep
        await Rig.Until(() => r.Model.Link != LinkState.Ready);
        r.Links.Mute = false;
        await r.Ready();
        Assert.True(r.Client.ConnectCount >= 2);
    }

    [Fact]
    public async Task Major_mismatch_shows_needs_update_and_sends_nothing_else()
    {
        await using var r = new Rig(setup: s => s.Major = 2);
        await Rig.Until(() => r.Model.Link == LinkState.NeedsUpdate);
        Assert.Equal(["High Templar", "needs update"], r.Ctl.Face(4).Lines);
        await Task.Delay(100);
        lock (r.Server) Assert.All(r.Server.Intents, i => Assert.Equal("hello", i.Name));
    }
}

public class PrivacyTests
{
    [Fact]
    public async Task No_synthetic_transcript_text_reaches_any_log_line()
    {
        await using var r = new Rig();
        await r.Ready();
        r.Ctl.GoTo(Pages.Lens);
        for (int i = 0; i < 9; i++) r.Ctl.Press(i);
        r.Ctl.Dial(9); r.Ctl.Roller(2); r.Ctl.Roller(-2);
        r.Ctl.GoTo(Pages.Takes); r.Ctl.Press(0); r.Ctl.Press(4);
        await Task.Delay(200);
        // the wire did carry the text (so the scan is meaningful) ...
        lock (r.Links.Wire) Assert.DoesNotContain(r.Links.Wire, l => l.Contains(SimServer.Marker)); // client->server never carries text
        Assert.Contains(r.Model.Lens.Cells, c => c.Text.Contains(SimServer.Marker));
        // ... but no log line has it
        lock (r.Log)
        {
            Assert.NotEmpty(r.Log);
            Assert.DoesNotContain(r.Log, l => l.Contains(SimServer.Marker, StringComparison.OrdinalIgnoreCase) || l.Contains("chunk 0") || l.Contains("take 0"));
        }
    }

    [Fact]
    public void Safe_log_strips_anything_that_is_not_a_short_token()
    {
        var lines = new List<string>();
        var log = new SafeLog(lines.Add);
        log.Message("<-", new Envelope(1, "evt", "x SYNTHZQX secret words", "view.changed SYNTHZQX hello", true, new JsonObject { ["t"] = SimServer.Marker }), 10);
        Assert.DoesNotContain(" secret", lines[0]);
        Assert.DoesNotContain(" hello", lines[0]);
    }
}

public class RealPipeTests
{
    [Fact]
    public async Task Client_talks_over_a_current_user_named_pipe_and_survives_a_server_restart()
    {
        string name = "lcj-test-" + Guid.NewGuid().ToString("N")[..8];
        var server = new SimServer();
        var host = new SimPipeHost(server, name);
        host.Start();
        var model = new SurfaceModel();
        var log = new List<string>();
        await using var client = new SurfaceClient(new PipeLinkFactory(name), model, new SurfaceClientOptions
        { Log = s => { lock (log) log.Add(s); }, BackoffMin = TimeSpan.FromMilliseconds(50), BackoffMax = TimeSpan.FromMilliseconds(200) });
        client.Start();
        await Rig.Until(() => model.Link == LinkState.Ready && model.Lens.Cells.Count == 9, 8000);

        await host.DisposeAsync(); // High Templar quits
        await Rig.Until(() => model.Link != LinkState.Ready, 8000);
        await using var again = new SimPipeHost(server, name);
        again.Start();             // and starts again
        await Rig.Until(() => model.Link == LinkState.Ready && model.Lens.Cells.Count == 9, 8000);
        lock (log) Assert.DoesNotContain(log, l => l.Contains(SimServer.Marker));
    }
}
