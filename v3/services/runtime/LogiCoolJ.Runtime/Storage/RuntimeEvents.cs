namespace LogiCoolJ.Runtime.Storage;

public sealed record RuntimeEvent(string Type, DateTimeOffset At, object? Payload);

/// <summary>In-process event fan-out (Dashboard WebSocket, projection). Subscribers must not throw.</summary>
public sealed class RuntimeEventBus
{
    private readonly JsonlLog? _log;
    private readonly TimeProvider _time;
    public event EventHandler<RuntimeEvent>? Published;

    public RuntimeEventBus(JsonlLog? log, TimeProvider time) { _log = log; _time = time; }

    public void Publish(string type, object? payload = null, bool persist = false)
    {
        var e = new RuntimeEvent(type, _time.GetUtcNow(), payload);
        if (persist) { try { _log?.Append(e); } catch (IOException) { } }
        var handlers = Published;
        if (handlers is null) return;
        foreach (var d in handlers.GetInvocationList())
        {
            try { ((EventHandler<RuntimeEvent>)d)(this, e); } catch { /* subscriber faults never break the runtime */ }
        }
    }
}
