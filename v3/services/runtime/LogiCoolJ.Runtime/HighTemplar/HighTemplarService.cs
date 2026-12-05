using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Diagnostics;
using LogiCoolJ.Runtime.Storage;

namespace LogiCoolJ.Runtime.HighTemplar;

/// <summary>Default transport until High Templar's transport spike lands: always unavailable, never connects.</summary>
public sealed class NullHighTemplarTransport : IHighTemplarTransport
{
    public event EventHandler<HighTemplarSnapshot>? SnapshotReceived { add { } remove { } }
    public event EventHandler? Disconnected { add { } remove { } }
    public Task<HighTemplarHandshake> ConnectAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new HighTemplarHandshake(false, null, "No High Templar transport is configured yet."));
    public Task<HighTemplarCommandResult> SendAsync(string command, IReadOnlyDictionary<string, string>? arguments, CancellationToken cancellationToken) =>
        Task.FromResult(HighTemplarCommandResult.Fail(HighTemplarFailureReason.Unavailable, "no-transport"));
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class HighTemplarOptions
{
    /// <summary>Connected but silent for longer than this reads as Stale (last-observed age is shown).</summary>
    public TimeSpan StaleAfter { get; init; } = TimeSpan.FromSeconds(45);
    public TimeSpan InitialBackoff { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// Owns the High Templar connection state (Unavailable / Connecting / Connected / VersionMismatch / Stale), reconnect backoff,
/// version negotiation and the mapping from commands to the transport. Transcript text never reaches logs, diagnostics, events or disk:
/// summaries live only in the in-memory snapshot and are truncated to <see cref="HighTemplarContract.MaxSummaryLength"/>.
/// </summary>
public sealed class HighTemplarService : IHighTemplarClient, IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly IHighTemplarTransport _transport;
    private readonly DiagnosticsService _diag;
    private readonly RuntimeEventBus? _bus;
    private readonly TimeProvider _time;
    private readonly HighTemplarOptions _options;
    private HighTemplarConnection _connection = HighTemplarConnection.Unavailable;
    private string? _peerVersion;
    private DateTimeOffset? _lastObserved;
    private HighTemplarFailure? _failure = new(HighTemplarFailureReason.Unavailable, "not-started");
    private HighTemplarSnapshot _snapshot = HighTemplarSnapshot.Empty;
    private ITimer? _retry;
    private TimeSpan _backoff;
    private bool _connecting, _disposed, _started;

    public event EventHandler? Changed;

    public HighTemplarService(IHighTemplarTransport? transport, DiagnosticsService diag, RuntimeEventBus? bus, TimeProvider time, HighTemplarOptions? options = null)
    {
        _transport = transport ?? new NullHighTemplarTransport();
        _diag = diag; _bus = bus; _time = time; _options = options ?? new HighTemplarOptions();
        _backoff = _options.InitialBackoff;
        _transport.SnapshotReceived += OnSnapshot;
        _transport.Disconnected += OnDisconnected;
    }

    /// <summary>Delay before the next reconnect attempt (grows on each failure, resets on success).</summary>
    public TimeSpan NextRetryDelay { get { lock (_gate) return _backoff; } }
    public int FailedAttempts { get; private set; }

    public HighTemplarSnapshot Snapshot { get { lock (_gate) return _snapshot; } }

    public HighTemplarStatus Status
    {
        get
        {
            lock (_gate)
            {
                var conn = _connection;
                var now = _time.GetUtcNow();
                int? age = _lastObserved is { } o ? (int)Math.Max(0, (now - o).TotalSeconds) : null;
                if (conn == HighTemplarConnection.Connected && _lastObserved is { } obs && now - obs > _options.StaleAfter) conn = HighTemplarConnection.Stale;
                var failure = conn switch
                {
                    HighTemplarConnection.Stale => new HighTemplarFailure(HighTemplarFailureReason.Stale, "stale", $"No update for {age} s."),
                    HighTemplarConnection.Connected => null,
                    _ => _failure,
                };
                return new HighTemplarStatus(conn, HighTemplarContract.Version, _peerVersion, _lastObserved, age, failure);
            }
        }
    }

    // ---------- connection ----------

    public async Task StartAsync(CancellationToken ct = default)
    {
        _started = true;
        await ReconnectNowAsync(ct).ConfigureAwait(false);
    }

    /// <summary>One connect attempt now (also the recovery action). Schedules the next attempt with backoff when it does not connect.</summary>
    public async Task ReconnectNowAsync(CancellationToken ct = default)
    {
        lock (_gate) { if (_disposed || _connecting) return; _connecting = true; _connection = HighTemplarConnection.Connecting; }
        RaiseChanged();
        HighTemplarHandshake hs;
        try { hs = await _transport.ConnectAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            hs = new HighTemplarHandshake(false, null, ex.GetType().Name);
        }
        var connected = false;
        lock (_gate)
        {
            _connecting = false;
            if (_disposed) return;
            if (!hs.Available)
            {
                _connection = HighTemplarConnection.Unavailable;
                _failure = new HighTemplarFailure(HighTemplarFailureReason.Unavailable, "unavailable", Brief(hs.Detail));
                _snapshot = HighTemplarSnapshot.Empty;
                _peerVersion = null;
            }
            else
            {
                _peerVersion = hs.PeerVersion;
                _lastObserved = _time.GetUtcNow();
                if (!HighTemplarVersioning.Negotiate(hs.PeerVersion).Compatible)
                {
                    _connection = HighTemplarConnection.VersionMismatch;
                    _failure = new HighTemplarFailure(HighTemplarFailureReason.VersionMismatch, "version-mismatch", $"Logi Cool J expects contract {HighTemplarContract.Version}; High Templar offers {hs.PeerVersion ?? "unknown"}.");
                }
                else { _connection = HighTemplarConnection.Connected; _failure = null; connected = true; _backoff = _options.InitialBackoff; FailedAttempts = 0; }
            }
            if (!connected) FailedAttempts++;
        }
        _diag.Record(connected ? DiagnosticLevel.Info : DiagnosticLevel.Warning, "high-templar", connected ? "high-templar.connected" : "high-templar.not-connected", $"State: {Status.Connection}.");
        if (!connected) ScheduleRetry();
        RaiseChanged();
    }

    private void ScheduleRetry()
    {
        // The null transport can never connect: no timer until a real transport replaces it.
        if (_transport is NullHighTemplarTransport || !_started) return;
        TimeSpan delay;
        lock (_gate)
        {
            if (_disposed) return;
            delay = _backoff;
            _backoff = TimeSpan.FromTicks(Math.Min(_backoff.Ticks * 2, _options.MaxBackoff.Ticks));
            _retry?.Dispose();
            _retry = _time.CreateTimer(_ => { _ = ReconnectNowAsync(); }, null, delay, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnDisconnected(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _connection = HighTemplarConnection.Unavailable;
            _failure = new HighTemplarFailure(HighTemplarFailureReason.Unavailable, "disconnected", "High Templar disconnected.");
            _backoff = _options.InitialBackoff;
        }
        _diag.Record(DiagnosticLevel.Warning, "high-templar", "high-templar.disconnected", "High Templar disconnected.");
        ScheduleRetry();
        RaiseChanged();
    }

    private void OnSnapshot(object? sender, HighTemplarSnapshot incoming)
    {
        var clean = Sanitize(incoming);
        lock (_gate)
        {
            if (_disposed) return;
            _lastObserved = _time.GetUtcNow();
            _snapshot = clean;
            if (clean.ContractVersion is { } v && !HighTemplarVersioning.Negotiate(v).Compatible)
            {
                _peerVersion = v; _connection = HighTemplarConnection.VersionMismatch;
                _failure = new HighTemplarFailure(HighTemplarFailureReason.VersionMismatch, "version-mismatch", $"Logi Cool J expects contract {HighTemplarContract.Version}; High Templar offers {v}.");
            }
            else if (!clean.ServiceAvailable) { _connection = HighTemplarConnection.Unavailable; _failure = new HighTemplarFailure(HighTemplarFailureReason.Unavailable, "service-unavailable"); }
            else if (_connection is HighTemplarConnection.Unavailable or HighTemplarConnection.Connecting or HighTemplarConnection.VersionMismatch && (clean.ContractVersion is null || HighTemplarVersioning.Negotiate(clean.ContractVersion).Compatible))
            {
                _connection = HighTemplarConnection.Connected; _failure = null; _peerVersion = clean.ContractVersion ?? _peerVersion;
            }
        }
        RaiseChanged();
    }

    /// <summary>Caps list sizes and summary length so the contract limits hold whatever the peer sends.</summary>
    internal static HighTemplarSnapshot Sanitize(HighTemplarSnapshot s)
    {
        var recent = (s.Recent ?? Array.Empty<HighTemplarTranscriptSummary>()).Take(HighTemplarContract.MaxRecentTranscripts)
            .Select(r => r with { Summary = Truncate(r.Summary) }).ToList();
        return s with { Recent = recent, Modes = s.Modes ?? Array.Empty<HighTemplarMode>() };
    }

    private static string Truncate(string? s) => string.IsNullOrEmpty(s) ? "" : s.Length <= HighTemplarContract.MaxSummaryLength ? s : s[..(HighTemplarContract.MaxSummaryLength - 1)] + "~";
    private static string? Brief(string? s) => s is null ? null : s.Length <= 80 ? s : s[..80];

    // ---------- commands ----------

    public Task<HighTemplarCommandResult> RecordToggleAsync(CancellationToken ct) => SendAsync(HighTemplarCommands.RecordToggle, null, ct);
    public Task<HighTemplarCommandResult> RecordHoldStartAsync(CancellationToken ct) => SendAsync(HighTemplarCommands.RecordHoldStart, null, ct);
    public Task<HighTemplarCommandResult> RecordHoldStopAsync(CancellationToken ct) => SendAsync(HighTemplarCommands.RecordHoldStop, null, ct);
    public Task<HighTemplarCommandResult> ListModesAsync(CancellationToken ct) => SendAsync(HighTemplarCommands.ModeList, null, ct);
    public Task<HighTemplarCommandResult> SelectModeAsync(string modeId, CancellationToken ct) => SendAsync(HighTemplarCommands.ModeSelect, new Dictionary<string, string> { ["modeId"] = modeId }, ct);
    public Task<HighTemplarCommandResult> ListRecentTranscriptsAsync(CancellationToken ct) => SendAsync(HighTemplarCommands.TranscriptRecentList, new Dictionary<string, string> { ["max"] = HighTemplarContract.MaxRecentTranscripts.ToString() }, ct);
    public Task<HighTemplarCommandResult> SelectTranscriptAsync(string transcriptId, CancellationToken ct) => SendAsync(HighTemplarCommands.TranscriptSelect, new Dictionary<string, string> { ["transcriptId"] = transcriptId }, ct);
    public Task<HighTemplarCommandResult> TransformTranscriptAsync(string transcriptId, string? transformId, CancellationToken ct)
    {
        var a = new Dictionary<string, string> { ["transcriptId"] = transcriptId };
        if (transformId is not null) a["transformId"] = transformId;
        return SendAsync(HighTemplarCommands.TranscriptTransform, a, ct);
    }
    public Task<HighTemplarCommandResult> CopyTranscriptAsync(string transcriptId, CancellationToken ct) => SendAsync(HighTemplarCommands.TranscriptCopy, new Dictionary<string, string> { ["transcriptId"] = transcriptId }, ct);
    public Task<HighTemplarCommandResult> InsertTranscriptAsync(string transcriptId, CancellationToken ct) => SendAsync(HighTemplarCommands.TranscriptInsert, new Dictionary<string, string> { ["transcriptId"] = transcriptId }, ct);
    public Task<HighTemplarCommandResult> OpenAppAsync(string? transcriptId, CancellationToken ct) =>
        SendAsync(HighTemplarCommands.AppOpen, transcriptId is null ? null : new Dictionary<string, string> { ["transcriptId"] = transcriptId }, ct);
    public Task<HighTemplarCommandResult> OpenLogsAsync(CancellationToken ct) => SendAsync(HighTemplarCommands.LogsOpen, null, ct);

    private async Task<HighTemplarCommandResult> SendAsync(string command, IReadOnlyDictionary<string, string>? args, CancellationToken ct)
    {
        var st = Status;
        switch (st.Connection)
        {
            case HighTemplarConnection.Unavailable or HighTemplarConnection.Connecting:
                return Refuse(command, HighTemplarFailureReason.Unavailable, st.Failure?.Code ?? "unavailable", "High Templar is not available.");
            case HighTemplarConnection.VersionMismatch:
                return Refuse(command, HighTemplarFailureReason.VersionMismatch, "version-mismatch", st.Failure?.Detail);
        }
        // Stale still tries: a reply proves liveness, a failure marks the link down.
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_options.CommandTimeout);
        HighTemplarCommandResult res;
        try { res = await _transport.SendAsync(command, args, cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Refuse(command, HighTemplarFailureReason.Timeout, "timeout", "High Templar did not answer in time."); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException or System.Net.Sockets.SocketException or TimeoutException)
        {
            OnDisconnected(this, EventArgs.Empty);
            return Refuse(command, HighTemplarFailureReason.Unavailable, "send-failed", ex.GetType().Name);
        }
        lock (_gate) _lastObserved = _time.GetUtcNow();
        if (!res.Success)
        {
            _diag.Record(DiagnosticLevel.Info, "high-templar", "high-templar.command-failed", $"{command}: {res.Failure?.Reason.ToString() ?? "Unknown"}");
            lock (_gate) _snapshot = _snapshot with { LastFailure = res.Failure };
        }
        RaiseChanged();
        return res;
    }

    private HighTemplarCommandResult Refuse(string command, HighTemplarFailureReason reason, string code, string? detail)
    {
        _diag.Record(DiagnosticLevel.Info, "high-templar", "high-templar.command-refused", $"{command}: {reason}");
        return HighTemplarCommandResult.Fail(reason, code, detail);
    }

    // ---------- events ----------

    private void RaiseChanged()
    {
        var st = Status; var snap = Snapshot;
        // Payload is state only: connection, dictation, counts. Never transcript text, summaries or ids.
        _bus?.Publish("high-templar.changed", new { connection = st.Connection, dictation = snap.Dictation, modeId = snap.CurrentModeId, recent = snap.Recent.Count, selected = snap.SelectedTranscriptId is not null });
        try { Changed?.Invoke(this, EventArgs.Empty); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate) { if (_disposed) return; _disposed = true; _retry?.Dispose(); _retry = null; }
        _transport.SnapshotReceived -= OnSnapshot;
        _transport.Disconnected -= OnDisconnected;
        await _transport.DisposeAsync().ConfigureAwait(false);
    }
}
