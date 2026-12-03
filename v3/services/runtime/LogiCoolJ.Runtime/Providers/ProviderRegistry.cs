using LogiCoolJ.Contracts.Library;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Diagnostics;

namespace LogiCoolJ.Runtime.Providers;

public sealed class SecretUnavailableException : Exception
{
    public SecretUnavailableException() : base("No credential authority is configured. Secrets are never stored by Logi Cool J.") { }
}

/// <summary>Stub broker: always reports unavailable unless the host configures a real credential-authority adapter. Stores nothing.</summary>
public sealed class DelegatingSecretBroker : ISecretBroker
{
    private volatile ISecretBroker? _inner;
    public void Configure(ISecretBroker? inner) => _inner = inner;

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) =>
        _inner is { } i ? i.IsAvailableAsync(cancellationToken) : Task.FromResult(false);

    public Task<T> UseSecretAsync<T>(string secretRef, Func<ReadOnlyMemory<char>, Task<T>> use, CancellationToken cancellationToken) =>
        _inner is { } i ? i.UseSecretAsync(secretRef, use, cancellationToken) : throw new SecretUnavailableException();
}

/// <summary>Offline, synthetic adapter for the example profile and tests. Capabilities: ping, echo. Health comes from settings["health"].</summary>
public sealed class SyntheticProviderAdapter : IProviderAdapter
{
    private readonly ProviderRecord _record;
    public SyntheticProviderAdapter(ProviderRecord record) => _record = record;
    public string ProviderId => _record.Id;
    public IReadOnlyList<string> Capabilities { get; } = new[] { "ping", "echo" };

    public Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken)
    {
        var s = _record.Settings is not null && _record.Settings.TryGetValue("health", out var h) ? h : "available";
        var a = s switch { "degraded" => ProviderAvailability.Degraded, "unavailable" => ProviderAvailability.Unavailable, "unknown" => ProviderAvailability.Unknown, _ => ProviderAvailability.Available };
        return Task.FromResult(new ProviderHealth(_record.Id, a, DateTimeOffset.UtcNow, "Synthetic provider (offline).", "runtime-check"));
    }

    public Task<ProviderResult> InvokeAsync(ProviderInvocation invocation, CancellationToken cancellationToken) =>
        Task.FromResult(invocation.Capability switch
        {
            "ping" => new ProviderResult(true, "pong", null, PrivacyRoute.Local),
            "echo" => new ProviderResult(true, invocation.Parameters.TryGetValue("text", out var t) ? t : "", null, PrivacyRoute.Local),
            _ => new ProviderResult(false, null, $"Unknown capability '{invocation.Capability}'.", PrivacyRoute.Local),
        });
}

/// <summary>Maps providers.json records to adapters and keeps last-known health with its source and age.</summary>
public sealed class ProviderRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Func<ProviderRecord, IProviderAdapter>> _factories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IProviderAdapter> _adapters = new();
    private readonly Dictionary<string, ProviderHealth> _health = new();
    private IReadOnlyList<ProviderRecord> _records = Array.Empty<ProviderRecord>();
    private readonly DiagnosticsService _diag;
    private readonly TimeProvider _time;

    public ProviderRegistry(DiagnosticsService diag, TimeProvider time)
    {
        _diag = diag; _time = time;
        RegisterAdapterType("synthetic", r => new SyntheticProviderAdapter(r));
    }

    public void RegisterAdapterType(string name, Func<ProviderRecord, IProviderAdapter> factory) { lock (_gate) _factories[name] = factory; }

    public void Load(IReadOnlyList<ProviderRecord> records)
    {
        lock (_gate)
        {
            _records = records;
            _adapters.Clear();
            foreach (var r in records)
            {
                if (_factories.TryGetValue(r.Adapter, out var f))
                {
                    try { _adapters[r.Id] = f(r); } catch (Exception ex) { _diag.Record(DiagnosticLevel.Warning, "providers", "provider.adapter-failed", $"Provider '{r.Id}': {ex.Message}", "reload-profile"); }
                }
                else _diag.Record(DiagnosticLevel.Warning, "providers", "provider.adapter-missing", $"Provider '{r.Id}' needs adapter '{r.Adapter}', which is not registered.", "reload-profile");
            }
        }
    }

    public IReadOnlyList<ProviderRecord> Records { get { lock (_gate) return _records; } }

    public async Task<IReadOnlyList<ProviderHealth>> CheckAllAsync(CancellationToken ct)
    {
        List<(ProviderRecord Rec, IProviderAdapter? Adapter)> items;
        lock (_gate) items = _records.Select(r => (r, _adapters.GetValueOrDefault(r.Id))).ToList();
        var list = new List<ProviderHealth>();
        foreach (var (rec, adapter) in items)
        {
            ProviderHealth h;
            if (adapter is null) h = new(rec.Id, ProviderAvailability.Unavailable, _time.GetUtcNow(), $"Adapter '{rec.Adapter}' is not registered.", "runtime-check");
            else
            {
                try { h = await adapter.CheckHealthAsync(ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { h = new(rec.Id, ProviderAvailability.Unavailable, _time.GetUtcNow(), "Health check failed: " + ex.GetType().Name, "runtime-check"); }
            }
            lock (_gate) _health[rec.Id] = h;
            list.Add(h);
        }
        return list;
    }

    /// <summary>Last observation without a new check; Unknown until the first check.</summary>
    public IReadOnlyList<ProviderHealth> LastHealth()
    {
        lock (_gate) return _records.Select(r => _health.TryGetValue(r.Id, out var h) ? h : new ProviderHealth(r.Id, ProviderAvailability.Unknown, null, "Not checked yet.", null)).ToList();
    }

    public async Task<ProviderResult> InvokeAsync(ProviderInvocation inv, CancellationToken ct)
    {
        IProviderAdapter? a;
        lock (_gate) a = _adapters.GetValueOrDefault(inv.ProviderId);
        if (a is null) return new ProviderResult(false, null, $"Provider '{inv.ProviderId}' is not available.", PrivacyRoute.Local);
        if (!a.Capabilities.Contains(inv.Capability)) return new ProviderResult(false, null, $"Provider '{inv.ProviderId}' has no capability '{inv.Capability}'.", PrivacyRoute.Local);
        return await a.InvokeAsync(inv, ct).ConfigureAwait(false);
    }
}
