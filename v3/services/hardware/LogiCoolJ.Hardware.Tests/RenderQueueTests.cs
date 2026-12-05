using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Hardware.Render;
using LogiCoolJ.Hardware.Time;
using Xunit;

namespace LogiCoolJ.Hardware.Tests;

public class RenderQueueTests
{
    private sealed class ScriptedSink : IRenderSink
    {
        public bool IsAvailable { get; set; } = true;
        public readonly List<RenderCommand> Executed = new();
        public Func<RenderCommand, Task<(RenderOutcome, string?)>> Handler =
            _ => Task.FromResult<(RenderOutcome, string?)>((RenderOutcome.Acknowledged, null));
        public async Task<(RenderOutcome Outcome, string? Detail)> ExecuteAsync(RenderCommand command, CancellationToken ct)
        {
            lock (Executed) Executed.Add(command);
            return await Handler(command);
        }
        public int Count { get { lock (Executed) return Executed.Count; } }
    }

    private static TileRender Tile(int i, byte shade = 1) => new(i, Pixels.Tile(shade, shade, shade));
    private static RenderBatch Batch(long gen, bool atomic, params RenderCommand[] cmds) => new("dev", gen, cmds, atomic);

    [Fact]
    public async Task Newer_generation_supersedes_a_queued_batch_but_not_the_one_in_flight()
    {
        var gate = new TaskCompletionSource();
        var sink = new ScriptedSink { Handler = async c => { if (c is TileRender { TileIndex: 0 }) await gate.Task; return (RenderOutcome.Acknowledged, null); } };
        var q = new RenderQueue("dev", sink);
        var g1 = q.EnqueueAsync(Batch(1, false, Tile(0)), default);
        await Wait.Until(() => sink.Count == 1);
        var g2 = q.EnqueueAsync(Batch(2, false, Tile(1)), default);
        var g3 = q.EnqueueAsync(Batch(3, false, Tile(2)), default);

        Assert.Equal(RenderOutcome.Superseded, (await g2).Outcome);
        gate.SetResult();
        Assert.Equal(RenderOutcome.Acknowledged, (await g1).Outcome);
        var r3 = await g3;
        Assert.Equal(RenderOutcome.Acknowledged, r3.Outcome);
        Assert.Equal(3, r3.Generation);
        Assert.Equal(new[] { 0, 2 }, sink.Executed.Cast<TileRender>().Select(t => t.TileIndex));
    }

    [Fact]
    public async Task Non_atomic_batch_in_flight_stops_between_commands_when_a_newer_one_waits()
    {
        var gate = new TaskCompletionSource();
        var sink = new ScriptedSink { Handler = async c => { if (c is TileRender { TileIndex: 0 }) await gate.Task; return (RenderOutcome.Acknowledged, null); } };
        var q = new RenderQueue("dev", sink);
        var g1 = q.EnqueueAsync(Batch(1, false, Tile(0), Tile(1), Tile(2)), default);
        await Wait.Until(() => sink.Count == 1);
        var g2 = q.EnqueueAsync(Batch(2, false, Tile(3)), default);
        gate.SetResult();
        var r1 = await g1;
        Assert.Equal(RenderOutcome.Superseded, r1.Outcome);
        Assert.Equal(1, r1.CommandsAcknowledged);
        Assert.Equal(RenderOutcome.Acknowledged, (await g2).Outcome);
        Assert.Equal(new[] { 0, 3 }, sink.Executed.Cast<TileRender>().Select(t => t.TileIndex));
    }

    [Fact]
    public async Task Atomic_batch_always_completes_before_the_next_one_starts()
    {
        var gate = new TaskCompletionSource();
        var sink = new ScriptedSink { Handler = async c => { if (c is TileRender { TileIndex: 0 }) await gate.Task; return (RenderOutcome.Acknowledged, null); } };
        var q = new RenderQueue("dev", sink);
        var g1 = q.EnqueueAsync(Batch(1, true, Tile(0), Tile(1), Tile(2)), default);
        await Wait.Until(() => sink.Count == 1);
        var g2 = q.EnqueueAsync(Batch(2, true, Tile(3), Tile(4)), default);
        gate.SetResult();
        var r1 = await g1;
        Assert.Equal(RenderOutcome.Acknowledged, r1.Outcome);
        Assert.Equal(3, r1.CommandsAcknowledged);
        await g2;
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, sink.Executed.Cast<TileRender>().Select(t => t.TileIndex));
    }

    [Fact]
    public async Task Old_or_duplicate_generations_are_superseded_immediately()
    {
        var sink = new ScriptedSink();
        var q = new RenderQueue("dev", sink);
        Assert.Equal(RenderOutcome.Acknowledged, (await q.EnqueueAsync(Batch(5, false, Tile(0)), default)).Outcome);
        Assert.Equal(RenderOutcome.Superseded, (await q.EnqueueAsync(Batch(4, false, Tile(1)), default)).Outcome);
        Assert.Equal(RenderOutcome.Superseded, (await q.EnqueueAsync(Batch(5, false, Tile(2)), default)).Outcome);
        Assert.Equal(1, sink.Count);
    }

    [Fact]
    public async Task Missed_ack_reports_submitted_unacknowledged_and_the_frame_is_still_remembered()
    {
        var sink = new ScriptedSink { Handler = c => Task.FromResult<(RenderOutcome, string?)>(
            c is TileRender { TileIndex: 1 } ? (RenderOutcome.SubmittedUnacknowledged, "no ack") : (RenderOutcome.Acknowledged, null)) };
        var q = new RenderQueue("dev", sink);
        var r = await q.EnqueueAsync(Batch(1, true, Tile(0), Tile(1), Tile(2)), default);
        Assert.Equal(RenderOutcome.SubmittedUnacknowledged, r.Outcome);
        Assert.Equal(2, r.CommandsAcknowledged);
        Assert.Equal(3, q.LastFrame.Count);
    }

    [Fact]
    public async Task Failure_stops_the_batch_and_is_not_remembered()
    {
        var sink = new ScriptedSink { Handler = c => Task.FromResult<(RenderOutcome, string?)>(
            c is TileRender { TileIndex: 1 } ? (RenderOutcome.Failed, "boom") : (RenderOutcome.Acknowledged, null)) };
        var q = new RenderQueue("dev", sink);
        var r = await q.EnqueueAsync(Batch(1, true, Tile(0), Tile(1), Tile(2)), default);
        Assert.Equal(RenderOutcome.Failed, r.Outcome);
        Assert.Equal("boom", r.Detail);
        Assert.Equal(2, sink.Count);
        Assert.Single(q.LastFrame);
    }

    [Fact]
    public async Task Sink_exception_becomes_a_failed_result()
    {
        var sink = new ScriptedSink { Handler = _ => throw new IOException("pipe") };
        var q = new RenderQueue("dev", sink);
        var r = await q.EnqueueAsync(Batch(1, false, Tile(0)), default);
        Assert.Equal(RenderOutcome.Failed, r.Outcome);
        Assert.Contains("pipe", r.Detail);
    }

    [Fact]
    public async Task Unavailable_device_reports_device_unavailable_and_repaint_replays_the_last_good_frame()
    {
        var sink = new ScriptedSink();
        var q = new RenderQueue("dev", sink);
        await q.EnqueueAsync(Batch(1, false, Tile(0, 10), Tile(1, 20), new BrightnessSet(40)), default);
        await q.EnqueueAsync(Batch(2, false, Tile(0, 30)), default);          // replaces tile 0
        sink.IsAvailable = false;
        Assert.Equal(RenderOutcome.DeviceUnavailable, (await q.EnqueueAsync(Batch(3, false, Tile(2)), default)).Outcome);

        sink.IsAvailable = true;
        sink.Executed.Clear();
        var repaint = await q.RepaintAsync(default);
        Assert.Equal(RenderOutcome.Acknowledged, repaint!.Outcome);
        Assert.Equal(3, sink.Count);
        var tile0 = sink.Executed.OfType<TileRender>().Single(t => t.TileIndex == 0);
        Assert.Equal(30, tile0.Image.Bgra[0]);
        Assert.Contains(sink.Executed, c => c is BrightnessSet { Level: 40 });
        Assert.DoesNotContain(sink.Executed, c => c is TileRender { TileIndex: 2 });
    }

    [Fact]
    public async Task Repaint_before_anything_was_painted_returns_null_and_canvas_clears_older_images()
    {
        var q = new RenderQueue("dev", new ScriptedSink());
        Assert.Null(await q.RepaintAsync(default));
        await q.EnqueueAsync(Batch(1, false, Tile(0), Tile(1), new EdgeGlow(0, new Rgb(1, 2, 3), 4)), default);
        await q.EnqueueAsync(Batch(2, false, new CanvasRender(Pixels.Solid(480, 480, 1, 1, 1))), default);
        Assert.IsType<CanvasRender>(Assert.Single(q.LastFrame));
    }

    [Fact]
    public async Task Stop_fails_the_queued_batch_and_refuses_new_work_until_resume()
    {
        var gate = new TaskCompletionSource();
        var sink = new ScriptedSink { Handler = async _ => { await gate.Task; return (RenderOutcome.Acknowledged, null); } };
        var q = new RenderQueue("dev", sink);
        var g1 = q.EnqueueAsync(Batch(1, false, Tile(0)), default);
        await Wait.Until(() => sink.Count == 1);
        var g2 = q.EnqueueAsync(Batch(2, false, Tile(1)), default);
        q.Stop();
        Assert.Equal(RenderOutcome.DeviceUnavailable, (await g2).Outcome);
        Assert.Equal(RenderOutcome.DeviceUnavailable, (await q.EnqueueAsync(Batch(3, false, Tile(1)), default)).Outcome);
        gate.SetResult(); await g1;
        q.Resume();
        Assert.Equal(RenderOutcome.Acknowledged, (await q.EnqueueAsync(Batch(4, false, Tile(1)), default)).Outcome);
    }

    [Fact]
    public async Task Elapsed_comes_from_the_injected_clock()
    {
        var clock = new ManualClock(1000);
        var sink = new ScriptedSink { Handler = async _ => { await clock.DelayAsync(TimeSpan.FromMilliseconds(30), default); return (RenderOutcome.Acknowledged, null); } };
        var q = new RenderQueue("dev", sink, clock);
        var t = q.EnqueueAsync(Batch(1, false, Tile(0)), default);
        await Wait.Until(() => sink.Count == 1);
        await Task.Delay(20);
        clock.Advance(TimeSpan.FromMilliseconds(30));
        Assert.Equal(TimeSpan.FromMilliseconds(30), (await t).Elapsed);
    }
}
