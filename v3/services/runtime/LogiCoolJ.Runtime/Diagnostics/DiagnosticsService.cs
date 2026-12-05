using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Storage;

namespace LogiCoolJ.Runtime.Diagnostics;

public sealed class DiagnosticsService : IDiagnostics
{
    private readonly object _gate = new();
    private readonly List<DiagnosticEvent> _ring = new();
    private readonly JsonlLog? _log;
    private readonly TimeProvider _time;
    private const int RingSize = 500;
    public event EventHandler<DiagnosticEvent>? Recorded;

    public DiagnosticsService(JsonlLog? log, TimeProvider? time = null) { _log = log; _time = time ?? TimeProvider.System; }

    public void Record(DiagnosticEvent e)
    {
        lock (_gate)
        {
            _ring.Add(e);
            if (_ring.Count > RingSize) _ring.RemoveRange(0, _ring.Count - RingSize);
        }
        try { _log?.Append(e); } catch (IOException) { }
        try { Recorded?.Invoke(this, e); } catch { }
    }

    public void Record(DiagnosticLevel level, string component, string code, string message, string? recoveryActionId = null) =>
        Record(new DiagnosticEvent(Guid.NewGuid().ToString("N")[..12], _time.GetUtcNow(), level, component, code, message, recoveryActionId));

    public IReadOnlyList<DiagnosticEvent> Recent(int max)
    {
        lock (_gate) return _ring.AsEnumerable().Reverse().Take(max).ToList();
    }
}

public sealed record RecoveryAction(string Id, string Title, string Description);

/// <summary>Named, safe recovery actions the Dashboard and diagnostics can offer. Handlers are registered by the composition root.</summary>
public sealed class RecoveryCatalog
{
    private readonly Dictionary<string, (RecoveryAction Info, Func<CancellationToken, Task<string>> Run)> _actions = new();

    public void Register(RecoveryAction info, Func<CancellationToken, Task<string>> run) => _actions[info.Id] = (info, run);
    public IReadOnlyList<RecoveryAction> List() => _actions.Values.Select(v => v.Info).ToList();

    public async Task<string> RunAsync(string id, CancellationToken ct)
    {
        if (!_actions.TryGetValue(id, out var a)) throw new KeyNotFoundException($"Unknown recovery action '{id}'.");
        return await a.Run(ct).ConfigureAwait(false);
    }
}
