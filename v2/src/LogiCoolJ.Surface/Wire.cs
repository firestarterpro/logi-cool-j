using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LogiCoolJ.Surface;

/// <summary>Envelope from contract section 3. One JSON object per line, 64 KB maximum.</summary>
public sealed record Envelope(int V, string Kind, string Id, string Name, bool Sensitive, JsonNode? Body, string? Corr = null)
{
    public const int MaxBytes = 64 * 1024;
    static readonly JsonSerializerOptions Opts = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public string ToLine() => JsonSerializer.Serialize(this, Opts);

    public static Envelope? TryParse(string line)
    {
        if (Encoding.UTF8.GetByteCount(line) > MaxBytes) return null;
        try
        {
            var m = JsonSerializer.Deserialize<Envelope>(line, Opts);
            return m is { Kind.Length: > 0, Name.Length: > 0 } ? m : null;
        }
        catch (JsonException) { return null; }
    }

    public JsonObject BodyObject => Body as JsonObject ?? new JsonObject();
    public bool Ok => Kind == "res" && BodyObject["ok"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<bool>(out var ok) && ok;
    public string? Code => BodyObject["code"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var code) ? code : null;
}

/// <summary>Pipe name per contract section 2. The hash input and format match High Templar's SurfacePipeServer.NameFor.</summary>
public static class PipeNames
{
    public static string For(string userSid) =>
        "HighTemplar.Surface.v1." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userSid)))[..16].ToLowerInvariant();

    public static string ForCurrentUser()
    {
        var o = Environment.GetEnvironmentVariable("HIGHTEMPLAR_SURFACE_PIPE");
        if (!string.IsNullOrWhiteSpace(o)) return o;
        if (OperatingSystem.IsWindows())
        {
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            if (sid is not null) return For(sid);
        }
        return For(Environment.UserName);
    }
}

/// <summary>
/// The only logging path of the surface client (contract section 9). It accepts kind, name, id, correlation, size and latency
/// and nothing else, so a message body cannot reach a log by construction.
/// </summary>
public sealed class SafeLog(Action<string>? sink)
{
    public void Message(string direction, Envelope m, int bytes, long? latencyMs = null) =>
        sink?.Invoke($"{direction} {m.Kind} {Clean(m.Name)} id={Clean(m.Id)}" + (m.Corr is null ? "" : $" corr={Clean(m.Corr)}") + $" {bytes}B" + (latencyMs is null ? "" : $" {latencyMs}ms"));

    public void State(string text) => sink?.Invoke("state " + Clean(text));

    // Names and ids come from the server; keep only a short token so a hostile value cannot smuggle text into a log.
    static string Clean(string s) => new(s.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or ':').Take(48).ToArray());
}
