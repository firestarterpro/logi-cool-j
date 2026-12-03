using System.Text.Json;

namespace LogiCoolJ.Runtime.Storage;

/// <summary>Append-only JSONL file (history, events, diagnostics). Callers must pass already privacy-safe records.</summary>
public sealed class JsonlLog
{
    private readonly object _gate = new();
    public string Path { get; }

    public JsonlLog(string path) => Path = path;

    public void Append(object record)
    {
        var line = JsonSerializer.Serialize(record, LogiJson.Options);
        lock (_gate)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.AppendAllText(Path, line + "\n", new System.Text.UTF8Encoding(false));
        }
    }

    /// <summary>Last <paramref name="max"/> lines as raw JSON elements, newest last.</summary>
    public IReadOnlyList<JsonElement> Tail(int max)
    {
        lock (_gate)
        {
            if (!File.Exists(Path)) return Array.Empty<JsonElement>();
            var lines = File.ReadLines(Path).Reverse().Take(max).Reverse().ToList();
            var list = new List<JsonElement>(lines.Count);
            foreach (var l in lines)
            {
                if (string.IsNullOrWhiteSpace(l)) continue;
                try { list.Add(JsonDocument.Parse(l).RootElement.Clone()); } catch (JsonException) { /* skip torn line */ }
            }
            return list;
        }
    }
}
