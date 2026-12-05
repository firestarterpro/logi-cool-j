using System.IO.Pipes;
using System.Text;

namespace LogiCoolJ.Surface;

/// <summary>A connected line stream. Tests supply an in-memory one; production uses a named pipe.</summary>
public interface ISurfaceLink : IAsyncDisposable
{
    Task<string?> ReadLineAsync(CancellationToken ct);
    Task WriteLineAsync(string line, CancellationToken ct);
}

public interface ISurfaceLinkFactory
{
    Task<ISurfaceLink> ConnectAsync(CancellationToken ct);
}

public sealed class PipeLinkFactory(string pipeName, int connectTimeoutMs = 700) : ISurfaceLinkFactory
{
    public async Task<ISurfaceLink> ConnectAsync(CancellationToken ct)
    {
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(connectTimeoutMs, ct); }
        catch { await pipe.DisposeAsync(); throw; }
        return new PipeLink(pipe);
    }

    sealed class PipeLink(NamedPipeClientStream pipe) : ISurfaceLink
    {
        readonly StreamReader reader = new(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        readonly StreamWriter writer = new(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        public Task<string?> ReadLineAsync(CancellationToken ct) => reader.ReadLineAsync(ct).AsTask();
        public Task WriteLineAsync(string line, CancellationToken ct) => writer.WriteLineAsync(line.AsMemory(), ct);
        public ValueTask DisposeAsync() => pipe.DisposeAsync();
    }
}
