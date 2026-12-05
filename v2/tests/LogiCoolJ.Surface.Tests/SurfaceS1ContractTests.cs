using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace LogiCoolJ.Surface.Tests;

/// <summary>
/// Contract cluster S1: what the device does with the host's refusals, the exact request shapes Logi sends, how it reads the host's
/// insertion and usage vocabulary, and that the two copies of the contract fixtures stay identical.
/// </summary>
public class SurfaceS1RefusalToastTests
{
    [Theory]
    [InlineData("protected_target", "PROTECTED", "warn")]
    [InlineData("unavailable", "NOT AVAILABLE", "info")]
    [InlineData("unsupported", "NOT AVAILABLE", "info")]
    [InlineData("not_found", "NO TAKE", "info")]
    [InlineData("bad_request", "FAILED", "error")]
    [InlineData("internal", "FAILED", "error")]
    [InlineData("something_new", "FAILED", "error")]
    public async Task A_refused_intent_shows_a_fixed_short_toast_and_never_host_text(string code, string text, string severity)
    {
        await using var r = new Rig();
        await r.Ready();
        lock (r.Server) r.Server.Refuse["selection.insert"] = code;
        Assert.Null(r.Model.Toast);

        r.Client.Intent("selection.insert");

        await Rig.Until(() => r.Model.Toast is not null);
        var t = r.Model.Toast!;
        Assert.Equal(text, t.Text);
        Assert.Equal(severity, t.Severity);
        Assert.DoesNotContain(SimServer.Marker, t.Text); // the host's own message text is never shown
        // errors wait for the next press; the others fade
        if (severity == "error") Assert.Equal(DateTimeOffset.MaxValue, t.Until); else Assert.True(t.Until < DateTimeOffset.UtcNow.AddSeconds(5));
        // and it reaches the centre tile
        Assert.Equal(text, string.Join(" ", r.Ctl.Face(RigCentre).Lines));
    }

    const int RigCentre = SurfaceController.CentreTile;

    [Fact]
    public async Task The_always_unavailable_Highlight_tile_tells_the_user_instead_of_doing_nothing()
    {
        await using var r = new Rig();
        await r.Ready();
        lock (r.Server) r.Server.Refuse["selection.highlight"] = "unavailable";
        r.Ctl.GoTo(Pages.Lens);
        r.Ctl.Press(2);
        await Rig.Until(() => r.Model.Selection.Selected);
        r.Ctl.GoTo(Pages.Selected);

        r.Ctl.Press(6); // Highlight

        await Rig.Until(() => r.Model.Toast is { Text: "NOT AVAILABLE" });
        Assert.Equal(TileStyle.Toast, r.Ctl.Face(RigCentre).Style);
    }

    [Fact]
    public async Task Insert_into_a_protected_target_warns_from_the_Modes_page()
    {
        await using var r = new Rig();
        await r.Ready();
        lock (r.Server) r.Server.Refuse["transcript.insert"] = "protected_target";

        r.Ctl.Press(8); // Insert on the Modes page

        await Rig.Until(() => r.Model.Toast is { Text: "PROTECTED", Severity: "warn" });
        Assert.Equal(TileStyle.Warn, r.Ctl.Face(RigCentre).Style);
    }

    [Fact]
    public async Task A_failure_toast_is_cleared_by_the_next_press()
    {
        await using var r = new Rig();
        await r.Ready();
        lock (r.Server) r.Server.Refuse["record.toggle"] = "internal";
        r.Ctl.Press(6);
        await Rig.Until(() => r.Model.Toast is { Severity: "error" });

        lock (r.Server) r.Server.Refuse.Clear();
        r.Ctl.Press(6);

        await Rig.Until(() => r.Count("record.toggle") == 2);
        Assert.Null(r.Model.Toast);
    }

    [Fact]
    public async Task Stale_selection_keeps_its_own_behaviour_and_shows_no_toast()
    {
        await using var r = new Rig();
        await r.Ready();
        r.Ctl.GoTo(Pages.Lens);
        r.Ctl.Press(2);
        await Rig.Until(() => r.Model.Selection.StartIndex == 2);
        lock (r.Server) r.Server.Version = "v2"; // the chunk ids the lens still holds are now stale

        r.Ctl.Press(4);

        await Rig.Until(() => r.Count("selection.set") == 2);
        await Rig.Until(() => r.Model.Selection.Version == "v2"); // re-rendered from the host's answer
        await Task.Delay(100);
        Assert.Null(r.Model.Toast);
    }

    [Fact]
    public async Task Accepted_intents_and_dropped_answers_stay_silent()
    {
        await using var r = new Rig();
        await r.Ready();
        r.Ctl.Press(6);
        await Rig.Until(() => r.Count("record.toggle") == 1);
        r.Links.Mute = true; // no answer at all: the request times out, which the link state (not a toast) reports
        r.Ctl.Press(6);
        await Rig.Until(() => { lock (r.Links.Wire) return r.Links.Wire.Count(l => l.Contains("record.toggle")) == 2; }); // the muted server never records it
        await Task.Delay(450); // longer than the rig's 300 ms request timeout
        Assert.Null(r.Model.Toast);
    }

    [Fact]
    public void Toast_mapping_is_fixed_text_for_every_code_including_none()
    {
        Assert.Equal(("FAILED", "error"), SurfaceClient.ToastForRefusal(null));
        Assert.Equal(("PROTECTED", "warn"), SurfaceClient.ToastForRefusal("protected_target"));
    }
}

public class SurfaceS1RequestShapeTests
{
    [Fact]
    public async Task Retransform_from_the_Selected_page_sends_the_mode_name_not_the_id()
    {
        await using var r = new Rig();
        await r.Ready();
        r.Ctl.GoTo(Pages.Lens);
        r.Ctl.Press(1);
        await Rig.Until(() => r.Model.Selection.Selected);
        r.Ctl.GoTo(Pages.Selected);

        r.Ctl.Press(2);

        await Rig.Until(() => r.Last("selection.transform") is not null);
        var mode = r.Last("selection.transform")!["mode"]!;
        Assert.Equal(JsonValueKind.String, mode.GetValueKind()); // the host reads a string; a number answered `internal`
        Assert.Equal("Clean", mode.GetValue<string>());          // the simulator's current mode is 1 (Clean)
    }

    [Fact]
    public async Task Mode_select_and_transcript_transform_keep_the_numeric_id_the_host_accepts()
    {
        await using var r = new Rig();
        await r.Ready();
        r.Ctl.Press(2);
        await Rig.Until(() => r.Last("mode.select")?["mode"]?.GetValue<int>() == 8);
    }
}

public class SurfaceS1GlyphAndUsageTests
{
    static async Task<Rig> TakesRig(string insertion)
    {
        var r = new Rig(setup: s => s.Insertion = insertion);
        await r.Ready();
        r.Ctl.GoTo(Pages.Takes);
        return r;
    }

    [Theory]
    [InlineData("Confirmed", "●")]
    [InlineData("Unconfirmed", "○")]
    [InlineData("CopiedOnly", "⧉")]
    [InlineData("Held", "✕")]
    [InlineData("Refused", "✕")]
    [InlineData("Failed", "✕")]
    public async Task A_take_shows_a_glyph_for_each_insertion_outcome_the_host_sends(string outcome, string glyph)
    {
        await using var r = await TakesRig(outcome);
        Assert.EndsWith(glyph, r.Ctl.Face(0).Lines[0]);
    }

    [Fact]
    public async Task A_take_that_was_never_inserted_shows_no_glyph()
    {
        await using var r = await TakesRig("NotAttempted");
        string meta = r.Ctl.Face(0).Lines[0];
        Assert.DoesNotContain("●", meta);
        Assert.DoesNotContain("○", meta);
        Assert.DoesNotContain("✕", meta);
        Assert.DoesNotContain("⧉", meta);
        Assert.False(meta.EndsWith(' '));
    }

    static async Task<TileFace> UsageTile(JsonObject usage)
    {
        await using var r = new Rig(setup: s => s.UsageBody = usage);
        await r.Ready();
        r.Ctl.GoTo(Pages.Session);
        return r.Ctl.Face(5);
    }

    [Fact]
    public async Task Usage_tile_follows_the_hosts_flags_not_its_own_thresholds()
    {
        // 75% is Warn by a fixed 70% rule, but the host (default warn fraction 0.8) says it is not a warning.
        var calm = await UsageTile(new JsonObject { ["audioPercent"] = 75, ["warn"] = false, ["atCap"] = false });
        Assert.Equal("CAP 75%", calm.Lines[0]);
        Assert.Equal(TileStyle.Normal, calm.Style);

        // 95% is Error by a fixed 90% rule, but atCap is false.
        Assert.Equal(TileStyle.Normal, (await UsageTile(new JsonObject { ["audioPercent"] = 95, ["warn"] = false, ["atCap"] = false })).Style);

        // A low reading with the host's warn flag set still warns (the owner may have set a low warn fraction).
        Assert.Equal(TileStyle.Warn, (await UsageTile(new JsonObject { ["audioPercent"] = 50, ["warn"] = true, ["atCap"] = false })).Style);

        // At the cap is the only error.
        Assert.Equal(TileStyle.Error, (await UsageTile(new JsonObject { ["audioPercent"] = 100, ["warn"] = true, ["atCap"] = true })).Style);
    }
}

public class SurfaceS1FixtureParityTests
{
    /// <summary>The repo's copy of the contract fixtures, found by walking up from the test binaries.</summary>
    static string? LocalFixtures()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            string c = Path.Combine(d.FullName, "v2", "tests", "LogiCoolJ.Surface.Tests", "fixtures", "high-templar");
            if (Directory.Exists(c)) return c;
        }
        return null;
    }

    static byte[] Normalised(string file) => File.ReadAllBytes(file).Where(b => b != (byte)'\r').ToArray(); // a checkout may convert line endings

    [Fact]
    public void Fixture_copies_match_the_high_templar_checkout_byte_for_byte_when_it_is_next_to_this_one()
    {
        var local = LocalFixtures();
        if (local is null) return; // run from a copied output folder: nothing to compare
        string repoRoot = Directory.GetParent(local)!.Parent!.Parent!.Parent!.Parent!.FullName; // .../v2/tests/<proj>/fixtures/high-templar -> repo root
        string host = Path.GetFullPath(Path.Combine(repoRoot, "..", "high-templar-wt", "docs", "contracts", "fixtures"));
        if (!Directory.Exists(host)) return; // skipped: the High Templar worktree is not checked out beside this repo

        var ours = Directory.GetFiles(local, "*.json").Select(Path.GetFileName).Order().ToList();
        var theirs = Directory.GetFiles(host, "*.json").Select(Path.GetFileName).Order().ToList();
        Assert.Equal(theirs, ours);
        foreach (var name in ours)
            Assert.True(Normalised(Path.Combine(local, name!)).AsSpan().SequenceEqual(Normalised(Path.Combine(host, name!))),
                $"{name} differs between the two fixture copies; regenerate it in High Templar and copy it here");
    }
}

public class EnvelopeTolerantReadTests
{
    [Theory]
    [InlineData("""{"v":1,"kind":"res","name":"x","id":"1","body":{"ok":"yes","code":5}}""")]
    [InlineData("""{"v":1,"kind":"res","name":"x","id":"1","body":{"ok":null,"code":{"a":1}}}""")]
    public void A_wrong_typed_ok_or_code_is_read_as_not_ok_without_throwing(string line)
    {
        var e = Envelope.TryParse(line);
        Assert.NotNull(e);
        Assert.False(e!.Ok);
        Assert.Null(e.Code);
    }
}
