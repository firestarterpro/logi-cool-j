using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Time;

namespace LogiCoolJ.Hardware.Render;

/// <summary>Executes one render command on a device. Must not throw for device-level outcomes; return them.</summary>
public interface IRenderSink
{
    bool IsAvailable { get; }
    /// <returns>Acknowledged, SubmittedUnacknowledged, Failed or DeviceUnavailable.</returns>
    Task<(RenderOutcome Outcome, string? Detail)> ExecuteAsync(RenderCommand command, CancellationToken cancellationToken);
}

/// <summary>
/// Per-device render queue. One worker executes batches in order. A batch with a newer generation replaces any queued,
/// unsent older batch (that one completes as Superseded). A non-atomic batch that is in flight stops between commands
/// when a newer batch is waiting; atomic batches always finish. Generations must strictly increase: a batch whose
/// generation is not newer than the newest accepted one is Superseded at once. The last good frame is kept so it can be
/// repainted after a reconnect.
/// </summary>
public sealed class RenderQueue
{
    private sealed class Item
    {
        public required RenderBatch Batch;
        public required TaskCompletionSource<RenderResult> Tcs;
        public bool IsRepaint;
        public CancellationToken Token;
    }

    private readonly object _gate = new();
    private readonly string _deviceId;
    private readonly IRenderSink _sink;
    private readonly IMonotonicClock _clock;
    private readonly List<RenderCommand> _lastFrame = new();
    private Item? _pending;
    private bool _running;
    private bool _stopped;
    private long _newest = long.MinValue;

    public RenderQueue(string deviceId, IRenderSink sink, IMonotonicClock? clock = null)
    {
        _deviceId = deviceId;
        _sink = sink;
        _clock = clock ?? SystemClock.Instance;
    }

    /// <summary>Commands that reproduce the last good frame (acknowledged or submitted), in replay order.</summary>
    public IReadOnlyList<RenderCommand> LastFrame { get { lock (_gate) return _lastFrame.ToList(); } }

    public Task<RenderResult> EnqueueAsync(RenderBatch batch, CancellationToken cancellationToken) =>
        Enqueue(new Item { Batch = batch, Tcs = NewTcs(), Token = cancellationToken });

    /// <summary>Replays the last good frame. Returns null when nothing was ever painted.</summary>
    public Task<RenderResult?> RepaintAsync(CancellationToken cancellationToken)
    {
        List<RenderCommand> frame;
        lock (_gate) frame = _lastFrame.ToList();
        if (frame.Count == 0) return Task.FromResult<RenderResult?>(null);
        var item = new Item
        {
            Batch = new RenderBatch(_deviceId, long.MinValue, frame, Atomic: true),
            Tcs = NewTcs(), IsRepaint = true, Token = cancellationToken,
        };
        return Wrap(Enqueue(item));
    }

    private static async Task<RenderResult?> Wrap(Task<RenderResult> t) => await t.ConfigureAwait(false);

    /// <summary>Fails everything queued. The queue refuses new work until <see cref="Resume"/>.</summary>
    public void Stop(string detail = "Device released.")
    {
        Item? drop;
        lock (_gate) { _stopped = true; drop = _pending; _pending = null; }
        drop?.Tcs.TrySetResult(Result(drop.Batch, RenderOutcome.DeviceUnavailable, 0, detail));
    }

    public void Resume() { lock (_gate) _stopped = false; }

    private static TaskCompletionSource<RenderResult> NewTcs() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private RenderResult Result(RenderBatch b, RenderOutcome outcome, int acked, string? detail, long startTicks = 0) =>
        new(b.DeviceId, b.Generation, outcome, acked,
            startTicks == 0 ? TimeSpan.Zero : _clock.ToTimeSpan(_clock.Ticks - startTicks), detail);

    private Task<RenderResult> Enqueue(Item item)
    {
        Item? replaced = null;
        lock (_gate)
        {
            if (_stopped)
                return Task.FromResult(Result(item.Batch, RenderOutcome.DeviceUnavailable, 0, "Device unavailable."));
            if (!item.IsRepaint)
            {
                if (item.Batch.Generation <= _newest)
                    return Task.FromResult(Result(item.Batch, RenderOutcome.Superseded, 0, "A newer generation was already accepted."));
                _newest = item.Batch.Generation;
                replaced = _pending;
            }
            else if (_pending is { IsRepaint: false })
            {
                return Task.FromResult(Result(item.Batch, RenderOutcome.Superseded, 0, "A newer batch is already queued."));
            }
            else replaced = _pending;
            _pending = item;
            if (!_running) { _running = true; _ = Task.Run(Loop); }
        }
        replaced?.Tcs.TrySetResult(Result(replaced.Batch, RenderOutcome.Superseded, 0, "Replaced by a newer generation."));
        if (item.Token.CanBeCanceled)
        {
            item.Token.Register(() =>
            {
                lock (_gate) { if (_pending == item) _pending = null; }
                item.Tcs.TrySetCanceled(item.Token);
            });
        }
        return item.Tcs.Task;
    }

    private async Task Loop()
    {
        while (true)
        {
            Item item;
            lock (_gate)
            {
                if (_pending == null) { _running = false; return; }
                item = _pending;
                _pending = null;
            }
            if (item.Tcs.Task.IsCompleted) continue;
            RenderResult result;
            try { result = await Execute(item).ConfigureAwait(false); }
            catch (OperationCanceledException) { item.Tcs.TrySetCanceled(item.Token); continue; }
            catch (Exception ex) { result = Result(item.Batch, RenderOutcome.Failed, 0, ex.GetType().Name + ": " + ex.Message); }
            item.Tcs.TrySetResult(result);
        }
    }

    private async Task<RenderResult> Execute(Item item)
    {
        var start = _clock.Ticks;
        var batch = item.Batch;
        if (!_sink.IsAvailable) return Result(batch, RenderOutcome.DeviceUnavailable, 0, "Device unavailable.", start);

        var acked = 0;
        var unacked = false;
        string? softDetail = null;
        for (var i = 0; i < batch.Commands.Count; i++)
        {
            if (!batch.Atomic)
            {
                bool newer;
                lock (_gate) newer = _pending != null;
                if (newer)
                    return Result(batch, RenderOutcome.Superseded, acked, $"Superseded after {i} of {batch.Commands.Count} commands.", start);
            }
            var cmd = batch.Commands[i];
            var (outcome, detail) = await _sink.ExecuteAsync(cmd, item.Token).ConfigureAwait(false);
            switch (outcome)
            {
                case RenderOutcome.Acknowledged: acked++; Remember(cmd); break;
                case RenderOutcome.SubmittedUnacknowledged: unacked = true; Remember(cmd); break;
                case RenderOutcome.Failed when cmd is BrightnessSet:
                    // A backlight the device refuses must not block every LCD update in the batch.
                    softDetail = "Brightness not applied: " + detail;
                    break;
                default:
                    return Result(batch, outcome, acked, detail, start);
            }
        }
        return unacked
            ? Result(batch, RenderOutcome.SubmittedUnacknowledged, acked, "Device did not acknowledge the commit in time.", start)
            : Result(batch, RenderOutcome.Acknowledged, acked, softDetail, start);
    }

    private void Remember(RenderCommand cmd)
    {
        lock (_gate)
        {
            switch (cmd)
            {
                case CanvasRender:
                    _lastFrame.RemoveAll(c => c is CanvasRender or TileRender or RegionRender or EdgeGlow);
                    break;
                case TileRender t:
                {
                    var (tx, ty) = KeypadGeometry.TileOrigin(t.TileIndex);
                    var rect = new Rect(tx, ty, KeypadGeometry.TileSize, KeypadGeometry.TileSize);
                    _lastFrame.RemoveAll(c => c is TileRender o && o.TileIndex == t.TileIndex
                        || c is RegionRender or0 && Covers(rect, RectOf(or0)));
                    break;
                }
                case RegionRender r:
                {
                    var rect = RectOf(r);
                    _lastFrame.RemoveAll(c => c is RegionRender o && Covers(rect, RectOf(o))
                        || c is TileRender ot && Covers(rect, TileRect(ot)));
                    // Varying partially-overlapping regions cannot be merged without a shadow canvas; bound the memory instead.
                    const int MaxRegions = 32;
                    var count = _lastFrame.Count(c => c is RegionRender);
                    while (count-- >= MaxRegions)
                        _lastFrame.RemoveAt(_lastFrame.FindIndex(c => c is RegionRender));
                    break;
                }
                case EdgeGlow g:
                    _lastFrame.RemoveAll(c => c is EdgeGlow o && o.TileIndex == g.TileIndex);
                    if (g.ThicknessPx <= 0) return; // off: nothing to replay on a freshly cleared canvas
                    break;
                case BrightnessSet:
                    _lastFrame.RemoveAll(c => c is BrightnessSet);
                    break;
            }
            _lastFrame.Add(cmd);
        }
    }

    private readonly record struct Rect(int X, int Y, int W, int H);
    private static Rect RectOf(RegionRender r) => new(r.X, r.Y, r.Image.Width, r.Image.Height);
    private static Rect TileRect(TileRender t) { var (x, y) = KeypadGeometry.TileOrigin(t.TileIndex); return new(x, y, KeypadGeometry.TileSize, KeypadGeometry.TileSize); }
    private static bool Covers(Rect outer, Rect inner) =>
        inner.X >= outer.X && inner.Y >= outer.Y && inner.X + inner.W <= outer.X + outer.W && inner.Y + inner.H <= outer.Y + outer.H;
}
