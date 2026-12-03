using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using LogiCoolJ.Runtime.Storage;

namespace LogiCoolJ.Host.Api;

/// <summary>Pushes runtime events to connected Dashboards. One JSON text frame per event: { type, at, payload }.</summary>
public sealed class WebSocketHub
{
    private sealed class Client { public required WebSocket Socket; public readonly SemaphoreSlim Send = new(1, 1); }
    private readonly List<Client> _clients = new();

    public int Count { get { lock (_clients) return _clients.Count; } }

    public async Task HandleAsync(WebSocket socket, CancellationToken ct)
    {
        var client = new Client { Socket = socket };
        lock (_clients) _clients.Add(client);
        try
        {
            await SendAsync(client, JsonSerializer.Serialize(new { type = "hello", at = DateTimeOffset.UtcNow, payload = (object?)null }, LogiJson.Options), ct);
            var buf = new byte[1024];
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var r = await socket.ReceiveAsync(buf, ct); // inbound frames are ignored (keep-alive only)
                if (r.MessageType == WebSocketMessageType.Close) break;
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
        finally
        {
            lock (_clients) _clients.Remove(client);
            try { if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived) await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch { }
        }
    }

    public void Broadcast(string type, DateTimeOffset at, object? payload)
    {
        var json = JsonSerializer.Serialize(new { type, at, payload }, LogiJson.Options);
        List<Client> snapshot;
        lock (_clients) snapshot = _clients.ToList();
        foreach (var c in snapshot) _ = SendAsync(c, json, CancellationToken.None);
    }

    private static async Task SendAsync(Client c, string json, CancellationToken ct)
    {
        try
        {
            await c.Send.WaitAsync(ct);
            try { if (c.Socket.State == WebSocketState.Open) await c.Socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct); }
            finally { c.Send.Release(); }
        }
        catch (Exception) { /* a dead client is dropped by its receive loop */ }
    }
}
