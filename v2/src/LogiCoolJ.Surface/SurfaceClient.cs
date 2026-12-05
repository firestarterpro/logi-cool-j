using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace LogiCoolJ.Surface;

public sealed record SurfaceMetrics(int Rows = 3, int Cols = 3, int TilePx = 116, int MaxCharsPerTile = 34, int MaxLines = 3);

public sealed class SurfaceClientOptions
{
    public string ClientVersion { get; init; } = "0.1.0";
    public SurfaceMetrics Metrics { get; init; } = new();
    public TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(5);
    public int PingMisses { get; init; } = 3;
    public TimeSpan BackoffMin { get; init; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan BackoffMax { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(4);
    public Action<string>? Log { get; init; }
}

/// <summary>
/// Pipe client (brief item 1): hello with surface metrics, major-version check, capability map, view subscriptions, reconnect with
/// backoff and re-subscribe, ping/pong. Never logs bodies (see <see cref="SafeLog"/>) and never persists anything.
/// </summary>
public sealed class SurfaceClient(ISurfaceLinkFactory factory, SurfaceModel model, SurfaceClientOptions? options = null) : IAsyncDisposable
{
    public const int Major = 1, Minor = 0;
    static readonly string[] WantedViews = ["service", "session", "modes", "takes", "usage", "selection", "lens"];

    readonly SurfaceClientOptions opt = options ?? new();
    readonly SafeLog log = new(options?.Log);
    readonly CancellationTokenSource stop = new();
    readonly ConcurrentDictionary<string, (TaskCompletionSource<Envelope> Tcs, long Started)> pending = new();
    readonly Random rng = new();
    ISurfaceLink? link;
    readonly SemaphoreSlim writeGate = new(1, 1);
    Task? loop;
    int nextId;
    volatile bool dropRequested;
    public int ConnectCount { get; private set; }
    public TimeProvider Time { get; init; } = TimeProvider.System;

    public void Start() => loop ??= Task.Run(() => RunAsync(stop.Token));

    async Task RunAsync(CancellationToken ct)
    {
        var delay = opt.BackoffMin;
        while (!ct.IsCancellationRequested)
        {
            model.Update(m => { if (m.Link != LinkState.NeedsUpdate) m.SetLink(LinkState.Connecting); });
            bool wasReady = false;
            try
            {
                await using var l = await factory.ConnectAsync(ct);
                link = l; ConnectCount++;
                log.State("connected");
                using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var reader = Task.Run(() => ReadLoop(l, session.Token));
                try
                {
                    wasReady = await Handshake(session.Token);
                    if (wasReady) delay = opt.BackoffMin;
                    await PingLoop(reader, session.Token);
                }
                finally { session.Cancel(); try { await reader; } catch { } FailPending(); link = null; }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception) { /* not running yet, or dropped: fall through to backoff */ }

            if (model.Link != LinkState.NeedsUpdate) model.Update(m => m.SetLink(LinkState.Offline));
            log.State("disconnected");
            var jitter = TimeSpan.FromMilliseconds(rng.Next(0, 200));
            try { await Task.Delay(delay + jitter, Time, ct); } catch (OperationCanceledException) { break; }
            delay = TimeSpan.FromTicks(Math.Min(opt.BackoffMax.Ticks, delay.Ticks * 2));
        }
    }

    async Task<bool> Handshake(CancellationToken ct)
    {
        var s = opt.Metrics;
        var hello = await RequestAsync("hello", new JsonObject
        {
            ["client"] = "logi-cool-j", ["clientVersion"] = opt.ClientVersion,
            ["contract"] = new JsonObject { ["major"] = Major, ["minor"] = Minor },
            ["surface"] = new JsonObject { ["rows"] = s.Rows, ["cols"] = s.Cols, ["tilePx"] = s.TilePx, ["maxCharsPerTile"] = s.MaxCharsPerTile, ["maxLines"] = s.MaxLines }
        }, ct);
        var body = hello?.BodyObject;
        int serverMajor = body?["contract"]?["major"]?.GetValue<int>() ?? -1;
        if (hello is null) return false;
        if (hello.Code == "version_mismatch" || serverMajor != Major)
        {
            model.Update(m => m.SetLink(LinkState.NeedsUpdate));
            return false; // no other traffic is allowed; the loop will retry later in case High Templar was updated
        }
        var caps = (body?["capabilities"] as JsonObject)?.ToDictionary(k => k.Key, k => k.Value is JsonValue v && v.TryGetValue<bool>(out var b) && b)
                   ?? new Dictionary<string, bool>();
        int previewChars = body?["limits"]?["previewChars"]?.GetValue<int>() ?? 24;
        var offered = (body?["views"] as JsonArray)?.Select(v => v?.GetValue<string>()).Where(v => v is not null).ToHashSet() ?? [];
        model.Update(m => { m.SetServer(caps, previewChars); m.SetLink(LinkState.Ready); });
        foreach (var view in WantedViews.Where(v => offered.Count == 0 || offered.Contains(v)))
        {
            var p = new JsonObject { ["view"] = view };
            if (view == "lens")
                p["params"] = new JsonObject { ["textRef"] = "active", ["layout"] = "grid", ["rows"] = s.Rows, ["cols"] = s.Cols, ["anchor"] = new JsonObject { ["page"] = 0 } };
            var res = await RequestAsync("view.subscribe", p, ct);
            // Contract 6.1: the subscribe response IS the current snapshot of that view, and nothing is pushed until it changes. Applying only
            // lens and selection here left session, modes, takes and usage empty until something changed.
            if (res is { Ok: true } && res.Body is { } snap && snap["available"]?.GetValue<bool>() != false) ApplyView(view, snap);
        }
        return true;
    }

    async Task PingLoop(Task reader, CancellationToken ct)
    {
        int misses = 0;
        while (!ct.IsCancellationRequested && !reader.IsCompleted)
        {
            var wait = Task.Delay(opt.PingInterval, Time, ct);
            if (await Task.WhenAny(wait, reader) == reader) return;
            if (dropRequested) { dropRequested = false; return; }
            var pong = await RequestAsync("ping", new JsonObject(), ct);
            if (pong is null) { if (++misses >= opt.PingMisses) return; } else misses = 0;
        }
    }

    async Task ReadLoop(ISurfaceLink l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            string? line = await l.ReadLineAsync(ct);
            if (line is null) return;
            var m = Envelope.TryParse(line);
            if (m is null) continue;
            if (m.Kind == "res" && pending.TryRemove(m.Id, out var p))
            {
                log.Message("<-", m, line.Length, (long)Time.GetElapsedTime(p.Started).TotalMilliseconds);
                p.Tcs.TrySetResult(m);
            }
            else if (m.Kind == "evt")
            {
                log.Message("<-", m, line.Length);
                OnEvent(m);
            }
        }
    }

    void FailPending() { foreach (var k in pending.Keys.ToArray()) if (pending.TryRemove(k, out var p)) p.Tcs.TrySetCanceled(); }

    public void ForceReconnect() { dropRequested = true; try { link?.DisposeAsync(); } catch { } }

    void OnEvent(Envelope m)
    {
        var b = m.BodyObject;
        switch (m.Name)
        {
            case "view.changed": ApplyView(b["view"]?.GetValue<string>() ?? "", b["body"]); break;
            case "selection.changed": ApplyView("selection", b); break;
            case "toast":
                int ttl = Math.Clamp(b["ttlMs"]?.GetValue<int>() ?? 1500, 200, 30000);
                bool error = b["severity"]?.GetValue<string>() == "error";
                model.Update(x => x.SetToast(new Toast(b["text"]?.GetValue<string>() ?? "", b["severity"]?.GetValue<string>() ?? "info",
                    // failures stay until the next press (spec section 4)
                    error ? DateTimeOffset.MaxValue : Time.GetUtcNow().AddMilliseconds(ttl))));
                break;
            case "failure":
                model.Update(x => x.SetToast(new Toast(b["code"]?.GetValue<string>()?.Replace('_', ' ').ToUpperInvariant() ?? "FAILED", "error", DateTimeOffset.MaxValue)));
                break;
            case "insertion.result":
                break; // the session view carries the insertion state; the toast event announces it
            case "service.stopping":
                model.Update(x => x.SetLink(LinkState.Offline));
                break;
        }
    }

    void ApplyView(string view, JsonNode? body)
    {
        model.Update(m =>
        {
            switch (view)
            {
                case "session": m.SetSession(ViewParser.Session(body)); break;
                case "modes": m.SetModes(ViewParser.Modes(body)); break;
                case "takes": m.SetTakes(ViewParser.Takes(body)); break;
                case "usage": m.SetUsage(ViewParser.Usage(body)); break;
                case "lens": m.SetLens(ViewParser.Lens(body)); break;
                case "selection": m.SetSelection(ViewParser.Selection(body)); break;
            }
        });
    }

    /// <summary>Send a request and wait for its response. Returns null on timeout or when not connected.</summary>
    public async Task<Envelope?> RequestAsync(string name, JsonObject? body = null, CancellationToken ct = default)
    {
        var l = link;
        if (l is null) return null;
        string id = "c-" + Interlocked.Increment(ref nextId);
        var req = new Envelope(1, "req", id, name, false, body ?? new JsonObject());
        var tcs = new TaskCompletionSource<Envelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = (tcs, Time.GetTimestamp());
        string line = req.ToLine();
        try
        {
            await writeGate.WaitAsync(ct);
            try { await l.WriteLineAsync(line, ct); } finally { writeGate.Release(); }
            log.Message("->", req, line.Length);
            using var to = CancellationTokenSource.CreateLinkedTokenSource(ct);
            to.CancelAfter(opt.RequestTimeout);
            var res = await tcs.Task.WaitAsync(to.Token);
            if (res.Code == "stale_selection") ApplyView("selection", res.Body);
            return res;
        }
        catch (Exception) { pending.TryRemove(id, out _); return null; }
    }

    /// <summary>
    /// Fire an intent from a press or dial. Stale-selection recovery is applied by RequestAsync; any other refusal becomes a short
    /// toast (see <see cref="ToastForRefusal"/>) so a dead press is never silent. A timeout or a dropped link stays silent here: the
    /// link state already shows it.
    /// </summary>
    public void Intent(string name, JsonObject? body = null) => _ = IntentAsync(name, body);

    async Task IntentAsync(string name, JsonObject? body)
    {
        try
        {
            var res = await RequestAsync(name, body, stop.Token);
            if (res is null) return;
            if (res.Ok) return;
            string? code = CodeOf(res);
            if (code == "stale_selection") return; // RequestAsync already re-rendered with the host's selection
            var toast = ToastForRefusal(code);
            model.Update(m => m.SetToast(new Toast(toast.Text, toast.Severity,
                // failures stay until the next press (spec section 4); the rest fade like any other toast
                toast.Severity == "error" ? DateTimeOffset.MaxValue : Time.GetUtcNow().AddMilliseconds(1500))));
        }
        catch (Exception) { /* a malformed answer or a closing client never reaches the user as an unhandled task fault */ }
    }

    static string? CodeOf(Envelope res) => res.BodyObject["code"] is JsonValue v && v.TryGetValue<string>(out var c) ? c : null;

    /// <summary>
    /// Maps a host refusal code to the tile text and severity. The text is fixed here and never taken from the host, so a refusal can
    /// not put transcript text or app names on the device.
    /// </summary>
    public static (string Text, string Severity) ToastForRefusal(string? code) => code switch
    {
        "protected_target" => ("PROTECTED", "warn"),
        "unavailable" or "unsupported" => ("NOT AVAILABLE", "info"),
        "not_found" => ("NO TAKE", "info"),
        _ => ("FAILED", "error"),
    };

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { if (link is not null) await link.DisposeAsync(); } catch { }
        if (loop is not null) { try { await loop; } catch { } }
        stop.Dispose();
    }
}
