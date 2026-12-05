using System.Diagnostics;
using System.Text.Json.Nodes;
using HighTemplar.Engine;
using LogiCoolJ.Surface;

// Transport spike: real High Templar surface server, real current-user named pipe, Logi Cool J client and page controller.
// All text is synthetic and carries MARKER so the log scans at the end are meaningful.
const string Marker = "SYNTHZQX";
var results = new List<(string Check, bool Pass, string Note)>();
void Check(string name, bool pass, string note = "") { results.Add((name, pass, note)); Console.WriteLine($"{(pass ? "PASS" : "FAIL")}  {name}{(note.Length > 0 ? "  (" + note + ")" : "")}"); }

string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
string serverName = SurfacePipeServer.NameFor(sid);
string clientName = PipeNames.ForCurrentUser();
Check("pipe name: client derivation equals High Templar's NameFor(current SID)", serverName == clientName);
if (args.Contains("--serve"))
{
    // Demo server for the hardware checks: the real engine on the production pipe name with a synthetic demo take,
    // so the installed plugin connects as it would to High Templar. Ctrl+C or Enter stops it.
    var demo = new SpikeHost(string.Join(" ", Enumerable.Range(1, 30).Select(i => $"{Marker} demo sentence {i:00} for the keypad check.")));
    await using var live = new SurfacePipeServer(serverName, () => new SurfaceEndpoint(demo, new UnavailableChunkEditor(), "demo"));
    live.Start();
    Console.WriteLine($"Serving synthetic demo take on {serverName}. Press Enter to stop.");
    Console.ReadLine();
    return 0;
}
string pipe = serverName + ".spike"; // never collide with a running High Templar
var host = new SpikeHost(Enumerable.Range(1, 40).Select(i => $"{Marker} sentence {i:00} about the dial and the lens.").Aggregate((a, b) => a + " " + b));
var serverTrace = new List<string>();
var clientLog = new List<string>();

SurfacePipeServer StartServer()
{
    var s = new SurfacePipeServer(pipe, () => new SurfaceEndpoint(host, new UnavailableChunkEditor(), "spike"), t => { lock (serverTrace) serverTrace.Add(t); });
    s.Start();
    return s;
}

async Task Until(Func<bool> c, int ms = 8000) { var sw = Stopwatch.StartNew(); while (!c()) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(); await Task.Delay(10); } }
async Task<bool> Try(Func<bool> c, int ms = 3000) { try { await Until(c, ms); return true; } catch (TimeoutException) { return false; } }

var server = StartServer();
var model = new SurfaceModel();
var client = new SurfaceClient(new PipeLinkFactory(pipe), model, new SurfaceClientOptions
{
    Log = l => { lock (clientLog) clientLog.Add(l); }, BackoffMin = TimeSpan.FromMilliseconds(500), BackoffMax = TimeSpan.FromSeconds(5),
});
var ctl = new SurfaceController(model, (n, b) => client.Intent(n, b));
var sw = Stopwatch.StartNew();
client.Start();
await Until(() => model.Link == LinkState.Ready && model.Lens.Cells.Count > 0);
Check("connect + hello + subscribe, first lens snapshot", true, $"{sw.ElapsedMilliseconds} ms");
Check("capabilities: lens.grid offered", model.Can("lens.grid"));
Check("capabilities: selection.range offered", model.Can("selection.range"), model.Can("selection.range") ? "Range Lens shown" : "hidden");
Check("lens is 3x3 with page metadata", model.Lens.Cells.Count == 9 && model.Lens.PageCount > 1, $"pages={model.Lens.PageCount} chunks={model.Lens.ChunkCount}");
Check("chunks fit maxCharsPerTile 34", model.Lens.Cells.All(c => c.Text.Length <= 34), "longest=" + model.Lens.Cells.Max(c => c.Text.Length));
Check("non-lens views publish data (session/modes/takes/usage)", model.Modes.Items.Count > 0 || model.Session.Mode.Length > 0,
    "GAP: server answers view.subscribe ok with no snapshot and never sends view.changed for these views");

// Latency of a round trip through the real endpoint
var lat = new List<long>();
for (int i = 0; i < 20; i++) { var t = Stopwatch.StartNew(); var r = await client.RequestAsync("ping"); if (r is not null) lat.Add(t.ElapsedMilliseconds); }
lat.Sort();
Check("ping round trip", lat.Count == 20, $"median {lat[10]} ms, max {lat[^1]} ms");

ctl.GoTo(Pages.Lens);
ctl.Press(4);
Check("tile press -> selection.set -> selection.changed", await Try(() => model.Selection.Selected && model.Selection.StartIndex == 4));
Check("selected tile drawn selected", await Try(() => ctl.Face(4).Style == TileStyle.Selected));
ctl.Dial(3);
Check("dial 3 ticks -> selection.step +1", await Try(() => model.Selection.StartIndex == 5));
ctl.Dial(15);
Check("dial past tile 9 turns the page", await Try(() => model.Lens.PageIndex == 1), $"sel={model.Selection.StartIndex} page={model.Lens.PageIndex}");
ctl.Roller(2);
Check("roller -> lens.page +1", await Try(() => model.Lens.PageIndex == 2));
ctl.Roller(-2);
Check("roller -> lens.page -1", await Try(() => model.Lens.PageIndex == 1));
Check("corner cues on a middle page", ctl.Face(0).CueLeft && ctl.Face(8).CueRight);
if (model.Can("selection.range"))
{
    ctl.Button(DialpadButton.C);
    ctl.Press(8);
    Check("Extend + tile -> Range Lens", await Try(() => model.Selection.IsRange));
    Check("range drawn as one passage", await Try(() => Enumerable.Range(0, 9).Count(i => ctl.Face(i).Style == TileStyle.InRange) >= 2));
    ctl.Button(DialpadButton.C);
    Check("Extend off -> selection.collapse", await Try(() => !model.Selection.IsRange));
}
int selTile = model.Lens.Cells.ToList().FindIndex(c => c.ChunkId == model.Selection.ActiveChunkId);
if (selTile >= 0) { ctl.Press(selTile); Check("press selected tile again -> Selected Text page", ctl.Page.Id == Pages.Selected); }
ctl.Press(0);
Check("Copy -> host copy with the selected text (inside High Templar only)", await Try(() => host.Copied.Count == 1));
ctl.Press(2);
var tr = await client.RequestAsync("selection.transform", new JsonObject { ["mode"] = "clean" });
Check("Retransform without an editor answers a clean error", tr is { Ok: false }, "code=" + tr?.Code);
var rec = await client.RequestAsync("record.toggle");
Check("host intents pass through (record.toggle)", rec?.Ok == true);
var unk = await client.RequestAsync("privacy.toggle");
Check("unknown intent -> unsupported", unk?.Code == "unsupported");

// text changes while connected
host.Set(Enumerable.Range(1, 12).Select(i => $"{Marker} new take {i:00} lands now.").Aggregate((a, b) => a + " " + b));
await server.NotifyChangedAsync();
Check("new text pushes a fresh lens", await Try(() => model.Lens.Cells.Any(c => c.Text.Contains("new take"))));
var stale = await client.RequestAsync("selection.set", new JsonObject { ["chunkId"] = "nope", ["textRef"] = new JsonObject { ["transcriptId"] = host.Id.ToString(), ["field"] = "raw", ["version"] = "old" } });
Check("stale selection answered", stale is { Ok: false }, "code=" + stale?.Code);

// High Templar restart
sw.Restart();
await server.DisposeAsync();
Check("server stop -> surface shows offline", await Try(() => model.Link != LinkState.Ready, 15000), $"{sw.ElapsedMilliseconds} ms");
Check("offline face on centre tile", ctl.Face(4).Lines.Contains("offline"));
await Task.Delay(1500);
server = StartServer();
sw.Restart();
Check("restart -> reconnect, re-hello, re-subscribe, fresh snapshot", await Try(() => model.Link == LinkState.Ready && model.Lens.Cells.Count > 0, 15000), $"{sw.ElapsedMilliseconds} ms after restart");

// version mismatch path against the real endpoint
var ep = new SurfaceEndpoint(host, new UnavailableChunkEditor());
var mm = await ep.HandleAsync(new SurfaceMessage(1, "req", "x", "hello", false, new JsonObject { ["contract"] = new JsonObject { ["major"] = 2 } }), default);
Check("major mismatch answered version_mismatch by the real endpoint", mm.Body?["code"]?.GetValue<string>() == "version_mismatch");

await client.DisposeAsync();
await server.DisposeAsync();
lock (clientLog) lock (serverTrace)
{
    Check("no synthetic text in client log", !clientLog.Any(l => l.Contains(Marker) || l.Contains("sentence") || l.Contains("new take")), $"{clientLog.Count} lines");
    Check("no synthetic text in server trace", !serverTrace.Any(l => l.Contains(Marker) || l.Contains("sentence")), $"{serverTrace.Count} lines");
}
Console.WriteLine($"\n{results.Count(r => r.Pass)}/{results.Count} passed");
var outPath = args.FirstOrDefault();
if (outPath is not null)
    File.WriteAllLines(outPath, results.Select(r => $"| {(r.Pass ? "pass" : "**fail**")} | {r.Check} | {r.Note} |"));
return 0;

sealed class SpikeHost(string text) : ISurfaceHost
{
    public Guid Id { get; } = Guid.NewGuid();
    SurfaceText current = new(TextRef.For(Guid.Empty, "raw", text), text, false, false);
    public List<string> Copied { get; } = [];
    public bool PrivacyBlank => false;
    public DerivedStore Derived { get; } = new();
    public void Set(string t) { lock (this) current = new(TextRef.For(Id, "raw", t), t, false, false); }
    public SurfaceText? Active() { lock (this) return current; }
    public SurfaceText? Find(Guid id, string field) => Active();
    public Task<InsertionResult> CopyAsync(string t, CancellationToken ct) { Copied.Add(t); return Task.FromResult(new InsertionResult(InsertionOutcome.CopiedOnly, ReasonCode.CopiedOnly, InsertionStrategy.CopyOnly)); }
    public Task<InsertionResult> InsertAsync(string t, Guid id, CancellationToken ct) => Task.FromResult(new InsertionResult(InsertionOutcome.Confirmed, ReasonCode.None, InsertionStrategy.ClipboardPaste));
    public Task<JsonObject?> HandleIntentAsync(string name, JsonObject body, CancellationToken ct) =>
        Task.FromResult<JsonObject?>(name is "record.toggle" or "app.open" or "logs.open" or "mode.select" or "mode.step" ? new JsonObject() : null);
}
