namespace LogiCoolJ.Surface;

public enum TileStyle { Normal, Active, Dim, Selected, InRange, Context, Warn, Error, Empty, Offline, Toast }

/// <summary>
/// What one key shows, independent of the Logi SDK. The plugin draws it into a 116x116 bitmap; tests read it directly.
/// <see cref="Lines"/> may hold transcript text: it is drawn into the bitmap only and never becomes a display name or a log line.
/// </summary>
public sealed record TileFace(IReadOnlyList<string> Lines, TileStyle Style = TileStyle.Normal, string Color = "",
    string? Badge = null, bool CueLeft = false, bool CueRight = false, double? Progress = null, bool Large = false)
{
    public static TileFace Text(params string[] lines) => new(lines);
    public static readonly TileFace Blank = new([], TileStyle.Empty);
}

public static class TileText
{
    /// <summary>Word-wraps into at most <paramref name="maxLines"/> lines of <paramref name="perLine"/> characters, ending with … when cut.</summary>
    public static IReadOnlyList<string> Wrap(string text, int perLine, int maxLines)
    {
        var lines = new List<string>();
        var words = (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var cur = "";
        int i = 0;
        for (; i < words.Length; i++)
        {
            var w = words[i];
            while (w.Length > perLine) // a literal longer than a line: hard-break it
            {
                if (cur.Length > 0) { lines.Add(cur); cur = ""; if (lines.Count == maxLines) goto cut; }
                lines.Add(w[..perLine]); w = w[perLine..];
                if (lines.Count == maxLines) goto cut;
            }
            var next = cur.Length == 0 ? w : cur + " " + w;
            if (next.Length <= perLine) { cur = next; continue; }
            lines.Add(cur); cur = w;
            if (lines.Count == maxLines) goto cut;
        }
        if (cur.Length > 0) lines.Add(cur);
        return lines;
    cut:
        var last = lines[^1];
        lines[^1] = (last.Length >= perLine ? last[..(perLine - 1)] : last) + "…";
        return lines;
    }

    public static string Age(DateTimeOffset? captured, DateTimeOffset now)
    {
        if (captured is null) return "";
        var d = now - captured.Value;
        return d.TotalSeconds < 60 ? $"{Math.Max(0, (int)d.TotalSeconds)}s" : d.TotalMinutes < 60 ? $"{(int)d.TotalMinutes}m" : d.TotalHours < 24 ? $"{(int)d.TotalHours}h" : $"{(int)d.TotalDays}d";
    }
}

/// <summary>Brief item 5: accumulates dial tick bursts into steps. Remainders reset after a pause or a direction change.</summary>
public sealed class DialQuantizer(int ticksPerStep = 3, int idleResetMs = 450)
{
    int acc;
    long lastMs = long.MinValue;
    public int TicksPerStep { get; set; } = Math.Max(1, ticksPerStep);

    public int Add(int ticks, long nowMs)
    {
        if (ticks == 0) return 0;
        if (nowMs - lastMs > idleResetMs || Math.Sign(ticks) != Math.Sign(acc)) acc = 0;
        lastMs = nowMs;
        acc += ticks;
        int steps = acc / TicksPerStep; // truncates toward zero
        acc -= steps * TicksPerStep;
        return steps;
    }
}

/// <summary>Names the Logi plugin service sees. Always generic: transcript text is drawn into bitmaps only (spec L6).</summary>
public static class SurfaceNames
{
    public static string Tile(int index) => $"High Templar key {index + 1}";
    public const string Folder = "High Templar";
}
