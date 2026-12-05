using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace LogiCoolJ.Surface.Tests;

/// <summary>
/// High Templar stand-in that publishes every view in the snapshot shapes of contract section 6.1 (the same shapes the real host's
/// fixtures contain: numeric mode ids, <c>modes</c>/<c>takes</c> arrays, <c>modeLabel</c>, <c>lastInsertion</c>, ...) with synthetic text.
/// Every synthetic chunk contains <see cref="Marker"/> so log scans can prove no body leaked.
/// </summary>
public sealed class SimServer
{
    public const string Marker = "SYNTHZQX";
    public int Major { get; set; } = 1;
    public bool Range { get; set; } = true;
    public List<(string Name, JsonObject Body)> Intents { get; } = [];
    public List<string> Chunks { get; } = Enumerable.Range(1, 20).Select(i => $"{Marker} chunk {i:00} says hello").ToList();
    /// <summary>Intent name to refusal code: the simulator answers that intent <c>ok:false</c> with the code and a host text the client must never show.</summary>
    public Dictionary<string, string> Refuse { get; } = [];
    /// <summary>When set, the usage view publishes this body instead of the default.</summary>
    public JsonObject? UsageBody;
    /// <summary>The <c>insertion</c> outcome name every take publishes.</summary>
    public string Insertion = "Confirmed";
    public int Page;
    public int Anchor = -1, Active = -1;
    public string Mode = "1";
    public static readonly (int Id, string Label, string Tier)[] ModeTable = [(0, "Raw", "core"), (1, "Clean", "core"), (8, "Codex / Agent", "core"), (9, "Copilot / Chat", "core"), (13, "Tight", "core"), (10, "Handoff", "core"), (20, "Grocery", "oneshot")];
    public string Version = "v1";
    readonly HashSet<string> subscribed = [];
    public ConcurrentQueue<Envelope> Outbox { get; } = new();
    public Action? Flush;

    public Envelope Handle(Envelope req)
    {
        var b = req.BodyObject;
        Intents.Add((req.Name, b));
        if (req.Name == "ping") return Ok(req);
        if (req.Name == "hello")
        {
            if ((b["contract"]?["major"]?.GetValue<int>() ?? 0) != Major)
                return Res(req, false, new JsonObject { ["contract"] = new JsonObject { ["major"] = Major, ["minor"] = 0 } }, "version_mismatch");
            subscribed.Clear();
            return Ok(req, new JsonObject
            {
                ["contract"] = new JsonObject { ["major"] = Major, ["minor"] = 0 }, ["server"] = "sim",
                ["views"] = new JsonArray("service", "session", "modes", "takes", "lens", "selection", "usage"),
                ["capabilities"] = new JsonObject { ["lens.grid"] = true, ["selection.range"] = Range, ["pack.set"] = false },
                ["limits"] = new JsonObject { ["maxRecent"] = 3, ["previewChars"] = 24 },
            });
        }
        if (Refuse.TryGetValue(req.Name, out var refusal))
            return Res(req, false, new JsonObject { ["message"] = $"{Marker} host text that must not reach the device" }, refusal);
        switch (req.Name)
        {
            case "view.subscribe":
                string v = b["view"]!.GetValue<string>();
                subscribed.Add(v);
                return v switch
                {
                    "lens" => new Envelope(1, "res", req.Id, req.Name, true, WithOk(LensBody())),
                    "selection" => Ok(req, SelBody()),
                    _ => Ok(req, Body(v)), // contract 6.1: the response is the snapshot; nothing is pushed until it changes
                };
            case "mode.select": Mode = b["mode"] is JsonValue mv && mv.TryGetValue<int>(out var mi) ? mi.ToString() : b["mode"]!.GetValue<string>(); Emit("session"); Emit("modes"); return Ok(req);
            case "lens.page": Page = Math.Clamp(Page + b["delta"]!.GetValue<int>(), 0, PageCount - 1); Emit("lens"); return Ok(req);
            case "selection.set":
                int i = IndexOf(b["chunkId"]!.GetValue<string>());
                if (i < 0) return Res(req, false, SelBody(), "stale_selection");
                Anchor = Active = i; EmitSel(); return Ok(req, SelBody());
            case "selection.step":
                if (Active < 0) return Res(req, false, null, "not_found");
                bool single = Anchor == Active;
                Active = Math.Clamp(Active + b["delta"]!.GetValue<int>(), 0, Chunks.Count - 1);
                if (single) Anchor = Active;
                if (Active / 9 != Page) Page = Active / 9;
                EmitSel(); return Ok(req, SelBody());
            case "selection.extend":
                if (!Range) return Res(req, false, null, "unsupported");
                Active = IndexOf(b["chunkId"]!.GetValue<string>()); EmitSel(); return Ok(req, SelBody());
            case "selection.collapse": Anchor = Active; EmitSel(); return Ok(req, SelBody());
            case "toast.test":
                Outbox.Enqueue(new Envelope(1, "evt", "s-t", "toast", false, new JsonObject { ["text"] = "INSERTED", ["severity"] = "info", ["ttlMs"] = 1500 }));
                return Ok(req);
            default: return Ok(req);
        }
    }

    static Envelope Then(Envelope e, Action a) { a(); return e; }
    int PageCount => (Chunks.Count + 8) / 9;
    string Id(int k) => $"{Version}-c{k}";
    int IndexOf(string id) => Enumerable.Range(0, Chunks.Count).FirstOrDefault(k => Id(k) == id, -1);
    static Envelope Ok(Envelope r, JsonObject? b = null) => Res(r, true, b);
    static JsonObject WithOk(JsonObject b) { b["ok"] = true; return b; }
    static Envelope Res(Envelope r, bool ok, JsonObject? b, string? code = null)
    {
        b ??= new JsonObject(); b["ok"] = ok; if (code is not null) b["code"] = code;
        return new(1, "res", r.Id, r.Name, false, b);
    }

    public void EmitSel()
    {
        Outbox.Enqueue(new Envelope(1, "evt", "s-sel", "selection.changed", false, SelBody()));
        Emit("lens");
    }

    public void Emit(string view)
    {
        if (!subscribed.Contains(view)) return;
        Outbox.Enqueue(new Envelope(1, "evt", "s-" + view, "view.changed", view is "lens" or "takes", new JsonObject { ["view"] = view, ["body"] = Body(view) }));
    }

    JsonObject Body(string view) => view switch
    {
        "lens" => LensBody(),
        "service" => new JsonObject { ["available"] = true, ["contract"] = new JsonObject { ["major"] = Major, ["minor"] = 0 }, ["serverVersion"] = "sim" },
        "session" => new JsonObject
        {
            ["state"] = "idle", ["mode"] = int.Parse(Mode), ["modeLabel"] = ModeTable.First(m => m.Id.ToString() == Mode).Label, ["armedMode"] = null,
            ["activeTranscriptId"] = "11111111-1111-1111-1111-111111111111", ["target"] = "Notepad", ["provider"] = "Groq",
            ["clipboardPolicy"] = "KeepDictatedText", ["lastInsertion"] = "Unconfirmed", ["failureReason"] = null, ["privacyBlank"] = false
        },
        "modes" => new JsonObject
        {
            ["modes"] = new JsonArray(ModeTable.Select((m, i) => (JsonNode)new JsonObject
                { ["id"] = m.Id, ["label"] = m.Label, ["tier"] = m.Tier, ["slot"] = i + 1, ["current"] = m.Id.ToString() == Mode }).ToArray()),
        },
        "takes" => new JsonObject { ["takes"] = new JsonArray(Enumerable.Range(0, 2).Select(i => (JsonNode)new JsonObject
            { ["id"] = $"22222222-2222-2222-2222-22222222222{i}", ["slot"] = i + 1, ["captured"] = DateTimeOffset.UtcNow.AddMinutes(-i - 1).ToString("O"), ["mode"] = int.Parse(Mode),
              ["transform"] = "Succeeded", ["preview"] = $"{Marker} take {i}", ["insertion"] = Insertion, ["target"] = "notepad" }).ToArray()) },
        "usage" => UsageBody?.DeepClone() as JsonObject ?? new JsonObject { ["audioPercent"] = 78, ["textTokenPercent"] = 12, ["textRequestPercent"] = 3, ["warn"] = true, ["atCap"] = false },
        "selection" => SelBody(),
        _ => new JsonObject(),
    };

    JsonObject SelBody() => Active < 0 ? new JsonObject { ["selected"] = false } : new JsonObject
    {
        ["selected"] = true, ["textRef"] = new JsonObject { ["transcriptId"] = "x", ["field"] = "raw", ["version"] = Version },
        ["anchorChunkId"] = Id(Anchor), ["activeChunkId"] = Id(Active),
        ["startIndex"] = Math.Min(Anchor, Active), ["endIndex"] = Math.Max(Anchor, Active), ["chunkCount"] = Chunks.Count,
    };

    JsonObject LensBody()
    {
        int lo = Math.Min(Anchor, Active), hi = Math.Max(Anchor, Active);
        var cells = new JsonArray();
        for (int k = 0; k < 9; k++)
        {
            int i = Page * 9 + k;
            bool has = i < Chunks.Count;
            string role = !has ? "empty" : Active >= 0 && lo != hi && i >= lo && i <= hi ? "inRange" : i == Active ? "selected" : "chunk";
            cells.Add(new JsonObject { ["r"] = k / 3, ["c"] = k % 3, ["chunkId"] = has ? Id(i) : "", ["index"] = i, ["text"] = has ? Chunks[i] : "", ["role"] = role });
        }
        return new JsonObject
        {
            ["textRef"] = new JsonObject { ["transcriptId"] = "x", ["field"] = "raw", ["version"] = Version }, ["layout"] = "grid", ["rows"] = 3, ["cols"] = 3,
            ["pageIndex"] = Page, ["pageCount"] = PageCount, ["chunkCount"] = Chunks.Count, ["hasPrevious"] = Page > 0, ["hasNext"] = Page < PageCount - 1, ["cells"] = cells,
        };
    }
}

/// <summary>In-memory link pair. <see cref="Down"/> refuses connections (High Templar not running); <see cref="Drop"/> kills the live one.</summary>
public sealed class SimLinkFactory(SimServer server) : ISurfaceLinkFactory
{
    public volatile bool Down;
    public bool Mute;
    SimLink? live;
    public List<string> Wire { get; } = [];

    public Task<ISurfaceLink> ConnectAsync(CancellationToken ct)
    {
        if (Down) throw new IOException("not running");
        live = new SimLink(this, server);
        return Task.FromResult<ISurfaceLink>(live);
    }

    public void Drop() => live?.Close();

    sealed class SimLink : ISurfaceLink
    {
        readonly Channel<string?> toClient = Channel.CreateUnbounded<string?>();
        readonly SimLinkFactory f;
        readonly SimServer s;
        public SimLink(SimLinkFactory f, SimServer s) { this.f = f; this.s = s; }
        public void Close() => toClient.Writer.TryWrite(null);
        public async Task<string?> ReadLineAsync(CancellationToken ct) => await toClient.Reader.ReadAsync(ct);
        public Task WriteLineAsync(string line, CancellationToken ct)
        {
            lock (f.Wire) f.Wire.Add(line);
            if (f.Mute) return Task.CompletedTask;
            Envelope res;
            lock (s) res = s.Handle(Envelope.TryParse(line)!);
            toClient.Writer.TryWrite(res.ToLine());
            while (s.Outbox.TryDequeue(out var e)) toClient.Writer.TryWrite(e.ToLine());
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() { Close(); return ValueTask.CompletedTask; }
    }
}

/// <summary>The same simulator behind a real current-user named pipe, for transport tests.</summary>
public sealed class SimPipeHost(SimServer server, string name) : IAsyncDisposable
{
    readonly CancellationTokenSource stop = new();
    Task? loop;
    NamedPipeServerStream? current;

    public void Start() => loop = Task.Run(async () =>
    {
        while (!stop.IsCancellationRequested)
        {
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 65536, 65536);
            current = pipe;
            try
            {
                await pipe.WaitForConnectionAsync(stop.Token);
                var r = new StreamReader(pipe, new UTF8Encoding(false));
                var w = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                while (await r.ReadLineAsync(stop.Token) is { } line)
                {
                    Envelope res;
                    lock (server) res = server.Handle(Envelope.TryParse(line)!);
                    await w.WriteLineAsync(res.ToLine());
                    while (server.Outbox.TryDequeue(out var e)) await w.WriteLineAsync(e.ToLine());
                }
            }
            catch (OperationCanceledException) { break; }
            catch (IOException) { }
        }
    });

    public void Kill() { try { current?.Dispose(); } catch { } }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel(); Kill();
        if (loop is not null) { try { await loop; } catch { } }
    }
}
