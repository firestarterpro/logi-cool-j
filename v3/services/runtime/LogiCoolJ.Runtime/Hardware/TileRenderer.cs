using LogiCoolJ.Contracts.Hardware;

namespace LogiCoolJ.Runtime.Hardware;

/// <summary>
/// Renders one tile: short label, icon glyph, state colour, badge. Tiles show labels and state only; the Keypad never
/// becomes a desktop GUI (long text belongs in the Dashboard).
/// </summary>
public static class TileRenderer
{
    public static Rgb StateColor(LiveState s) => s switch
    {
        LiveState.Idle => new Rgb(32, 36, 44),
        LiveState.Current => new Rgb(24, 72, 132),
        LiveState.Stale => new Rgb(76, 70, 52),
        LiveState.Offline => new Rgb(48, 48, 48),
        LiveState.Waiting => new Rgb(112, 82, 12),
        LiveState.Running => new Rgb(18, 112, 94),
        LiveState.Completed => new Rgb(26, 102, 48),
        LiveState.Failed => new Rgb(132, 36, 36),
        LiveState.NeedsReview => new Rgb(122, 60, 132),
        LiveState.NeedsInput => new Rgb(132, 92, 20),
        LiveState.Armed => new Rgb(150, 70, 10),
        _ => new Rgb(32, 36, 44),
    };

    public static Rgb AccentColor(LiveState s) => s switch
    {
        LiveState.Idle => new Rgb(90, 98, 112),
        LiveState.Current => new Rgb(90, 170, 255),
        LiveState.Stale => new Rgb(190, 176, 120),
        LiveState.Offline => new Rgb(130, 130, 130),
        LiveState.Waiting => new Rgb(255, 196, 64),
        LiveState.Running => new Rgb(64, 224, 190),
        LiveState.Completed => new Rgb(96, 230, 128),
        LiveState.Failed => new Rgb(255, 96, 96),
        LiveState.NeedsReview => new Rgb(220, 130, 240),
        LiveState.NeedsInput => new Rgb(255, 170, 50),
        LiveState.Armed => new Rgb(255, 120, 30),
        _ => new Rgb(90, 98, 112),
    };

    public static Bitmap32 Render(SlotAssignment slot, int width, int height, bool selected)
    {
        var white = new Rgb(240, 244, 250);
        var c = new PixelCanvas(width, height, slot.Role == SlotRole.Empty && slot.Label is null ? new Rgb(14, 16, 20) : StateColor(slot.State));
        if (slot.Role == SlotRole.Empty && slot.Label is null && slot.Icon is null) { if (selected) c.Frame(0, 0, width, height, 2, white); return c.ToBitmap(); }

        // state bar (never the only cue: the label and badge say it too)
        c.Rect(0, height - 4, width, 4, AccentColor(slot.State));
        if (slot.Role == SlotRole.Suggestion) c.Frame(2, 2, width - 4, height - 6, 1, AccentColor(slot.State));

        var iconSize = Math.Max(16, width / 4);
        var labelTop = height - 4 - 4;
        if (!string.IsNullOrEmpty(slot.Icon)) DrawIcon(c, slot.Icon!, (width - iconSize) / 2, 8, iconSize, white);

        var label = (slot.Label ?? "").Trim().ToUpperInvariant();
        if (label.Length > 0)
        {
            var words = label.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var longest = words.Length == 0 ? 0 : words.Max(w => w.Length);
            var scale2 = (width - 8) / 12;
            var scale = longest <= scale2 ? 2 : 1;
            var perLine = Math.Max(1, (width - 8) / (6 * scale));
            var maxLines = string.IsNullOrEmpty(slot.Icon) ? (scale == 2 ? 4 : 6) : (scale == 2 ? 2 : 3);
            var lines = Wrap(words, perLine, maxLines);
            var lineH = 8 * scale;
            var y = labelTop - lines.Count * lineH;
            if (string.IsNullOrEmpty(slot.Icon)) y = Math.Max(6, (height - 4 - lines.Count * lineH) / 2);
            foreach (var line in lines)
            {
                c.Text(line, (width - PixelCanvas.TextWidth(line, scale)) / 2, y, scale, white);
                y += lineH;
            }
        }

        if (!string.IsNullOrEmpty(slot.Badge))
        {
            var b = slot.Badge!.ToUpperInvariant(); if (b.Length > 3) b = b[..3];
            var bw = PixelCanvas.TextWidth(b, 1) + 6;
            c.Rect(width - bw - 3, 3, bw, 11, AccentColor(slot.State));
            c.Text(b, width - bw, 5, 1, new Rgb(10, 10, 14));
        }
        if (selected) c.Frame(0, 0, width, height, 3, white);
        return c.ToBitmap();
    }

    private static List<string> Wrap(string[] words, int perLine, int maxLines)
    {
        var lines = new List<string>();
        var cur = "";
        foreach (var w0 in words)
        {
            var w = w0.Length > perLine ? w0[..Math.Max(1, perLine - 1)] + "." : w0;
            if (cur.Length == 0) cur = w;
            else if (cur.Length + 1 + w.Length <= perLine) cur += " " + w;
            else { lines.Add(cur); cur = w; }
        }
        if (cur.Length > 0) lines.Add(cur);
        if (lines.Count > maxLines) { lines = lines.Take(maxLines).ToList(); lines[^1] = lines[^1].TrimEnd('.') + "."; }
        return lines;
    }

    /// <summary>Named vector icons; any other value (1-2 chars) is drawn as text.</summary>
    private static void DrawIcon(PixelCanvas c, string icon, int x, int y, int s, Rgb col)
    {
        var m = s / 2;
        switch (icon.ToLowerInvariant())
        {
            case "play": c.Triangle(x + s / 5, y, x + s / 5, y + s, x + s, y + m, col); break;
            case "stop": c.Rect(x + s / 5, y + s / 5, s * 3 / 5, s * 3 / 5, col); break;
            case "terminal": c.Frame(x, y + s / 8, s, s * 3 / 4, 2, col); c.Line(x + s / 5, y + s * 3 / 8, x + s * 2 / 5, y + m, 2, col); c.Line(x + s * 2 / 5, y + m, x + s / 5, y + s * 5 / 8, 2, col); c.Line(x + s / 2, y + s * 5 / 8, x + s * 4 / 5, y + s * 5 / 8, 2, col); break;
            case "copy": c.Frame(x, y + s / 5, s * 3 / 4, s * 4 / 5, 2, col); c.Frame(x + s / 4, y, s * 3 / 4, s * 4 / 5, 2, col); break;
            case "return": c.Line(x + s, y + s / 5, x + s, y + m, 3, col); c.Line(x + s, y + m, x + s / 4, y + m, 3, col); c.Triangle(x, y + m, x + s / 3, y + m - s / 4, x + s / 3, y + m + s / 4, col); break;
            case "back": c.Triangle(x, y + m, x + s * 2 / 3, y, x + s * 2 / 3, y + s, col); break;
            case "home": c.Triangle(x, y + m, x + m, y, x + s, y + m, col); c.Rect(x + s / 5, y + m, s * 3 / 5, m, col); break;
            case "check": c.Line(x, y + m, x + s / 3, y + s * 4 / 5, 3, col); c.Line(x + s / 3, y + s * 4 / 5, x + s, y + s / 6, 3, col); break;
            case "warn": c.Triangle(x + m, y, x, y + s, x + s, y + s, col); break;
            case "capture": c.Frame(x, y, s, s, 2, col); c.Rect(x + s / 3, y + s / 3, s / 3, s / 3, col); break;
            case "dot": c.Rect(x + s / 4, y + s / 4, s / 2, s / 2, col); break;
            default:
                var t = icon.Length > 2 ? icon[..2] : icon;
                var sc = Math.Max(1, s / 8);
                c.Text(t, x + (s - PixelCanvas.TextWidth(t, sc)) / 2, y + (s - 7 * sc) / 2, sc, col);
                break;
        }
    }
}
