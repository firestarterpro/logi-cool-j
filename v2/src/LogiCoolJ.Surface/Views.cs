using System.Text.Json.Nodes;

namespace LogiCoolJ.Surface;

public enum LinkState { Offline, Connecting, NeedsUpdate, Ready }

/// <summary>Glyph and Color are reserved: contract 6.1 does not publish them yet, so they are empty against the real host.</summary>
public sealed record ModeItem(string Id, string Label, string Glyph, string Color, string Tier);
/// <summary>Armed is reserved: the modes snapshot has no armed field and the session reports armedMode as null in contract v1.</summary>
public sealed record ModesView(IReadOnlyList<ModeItem> Items, string Active, string? Armed)
{
    public static readonly ModesView Empty = new([], "", null);
}

public sealed record TakeItem(string Id, int Slot, DateTimeOffset? Captured, string Mode, string Result, string Insertion, string Target, string Preview)
{
    /// <summary>The take is protected: the host sends a constant mask for its preview and no target label. Never show or act on its text.</summary>
    public bool Protected { get; init; }
}
public sealed record TakesView(IReadOnlyList<TakeItem> Items)
{
    public static readonly TakesView Empty = new([]);
}

/// <summary>Pack and Take are reserved: the session snapshot of contract 6.1 carries neither today, so they stay empty and the Pack tile reads "—".</summary>
public sealed record SessionView(string State, string Mode, string? Armed, string Target, string Provider, string Pack, string Clipboard,
    string Insertion, string? Failure, bool PrivacyBlank, int Take)
{
    /// <summary>The active take is protected (additive field, 2026-12-05).</summary>
    public bool ActiveProtected { get; init; }
    public static readonly SessionView Empty = new("idle", "", null, "", "", "", "", "", null, false, 0);
}

public sealed record UsageView(int CapPercent, string Status)
{
    public static readonly UsageView Empty = new(0, "");
}

public sealed record LensCell(int R, int C, string ChunkId, int Index, string Text, bool Truncated, string Role, bool From, bool To);
public sealed record LensView(string Version, int Rows, int Cols, int PageIndex, int PageCount, int ChunkCount, bool HasPrevious, bool HasNext,
    bool Live, IReadOnlyList<LensCell> Cells)
{
    /// <summary>The lens shows a protected take: one masked chunk, no words. Selection and copy only.</summary>
    public bool Protected { get; init; }
    public static readonly LensView Empty = new("", 3, 3, 0, 0, 0, false, false, false, []);
    public LensCell? CellAt(int r, int c) => Cells.FirstOrDefault(x => x.R == r && x.C == c);
}

public sealed record SelectionView(bool Selected, string Version, string AnchorChunkId, string ActiveChunkId, int StartIndex, int EndIndex, int ChunkCount)
{
    public static readonly SelectionView None = new(false, "", "", "", 0, 0, 0);
    public bool IsRange => Selected && EndIndex > StartIndex;
}

/// <summary>
/// Tolerant readers for the snapshot shapes in contract section 6.1 (the shapes High Templar really publishes; the fixtures under
/// tests/.../fixtures/high-templar are generated from the real host). Unknown fields are ignored and missing ones fall back, as
/// section 4 requires of minor versions. Ids are numbers on the wire for modes; they are carried here as text so an id compares the same
/// whether it arrived as 13 or "13". The older field names this client first used are still read as a fallback.
/// </summary>
public static class ViewParser
{
    static string S(JsonNode? n, string k, string d = "")
    {
        if (n?[k] is not JsonValue v) return d;
        if (v.TryGetValue<string>(out var s)) return s;
        if (v.TryGetValue<long>(out var l)) return l.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return d;
    }
    static string? SN(JsonNode? n, string k) => n?[k] is JsonValue ? S(n, k) : null;
    static int I(JsonNode? n, string k, int d = 0) => n?[k] is JsonValue v && v.TryGetValue<int>(out var i) ? i : d;
    static bool B(JsonNode? n, string k) => n?[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    static IEnumerable<JsonNode> Items(JsonNode? n, params string[] keys)
    {
        if (n is JsonArray a) return a.Where(x => x is not null).Select(x => x!);
        foreach (var k in keys) if (n?[k] is JsonArray arr) return arr.Where(x => x is not null).Select(x => x!);
        return [];
    }

    public static ModesView Modes(JsonNode? n)
    {
        var items = Items(n, "modes", "items").Select(m => new ModeItem(S(m, "id"), S(m, "label", S(m, "id")), S(m, "glyph"), S(m, "color"), S(m, "tier", "core"))).ToList();
        var current = Items(n, "modes", "items").FirstOrDefault(m => B(m, "current"));
        string active = current is not null ? S(current, "id") : S(n, "active");
        return new(items, active, SN(n, "armed"));
    }

    public static TakesView Takes(JsonNode? n) => new(Items(n, "takes", "items").Take(3).Select(t =>
        new TakeItem(S(t, "id"), I(t, "slot"), DateTimeOffset.TryParse(S(t, "captured"), out var d) ? d : null,
            S(t, "mode"), S(t, "transform"), S(t, "insertion"), S(t, "target"), S(t, "preview")) { Protected = B(t, "protected") }).ToList());

    public static SessionView Session(JsonNode? n) => new(S(n, "state", "idle"), S(n, "mode"), SN(n, "armedMode") ?? SN(n, "armed"), S(n, "target"),
        S(n, "provider"), S(n, "pack"), S(n, "clipboardPolicy", S(n, "clipboard")), S(n, "lastInsertion", S(n, "insertion")),
        SN(n, "failureReason") ?? SN(n, "failure"), B(n, "privacyBlank"), I(n, "take")) { ActiveProtected = B(n, "activeProtected") };

    /// <summary>High Templar reports three percentages and two flags; the tile shows the fullest one.</summary>
    public static UsageView Usage(JsonNode? n)
    {
        int pct = new[] { I(n, "audioPercent"), I(n, "textTokenPercent"), I(n, "textRequestPercent"), I(n, "capPercent", I(n, "capPct")) }.Max();
        string status = B(n, "atCap") ? "CAP" : B(n, "warn") ? "WARN" : S(n, "status");
        return new(pct, status);
    }

    public static LensView Lens(JsonNode? n) => new(S(n?["textRef"], "version"), I(n, "rows", 3), I(n, "cols", 3), I(n, "pageIndex"), I(n, "pageCount"),
        I(n, "chunkCount"), B(n, "hasPrevious"), B(n, "hasNext"), B(n, "live"),
        Items(n, "cells").Select(c => new LensCell(I(c, "r"), I(c, "c"), S(c, "chunkId"), I(c, "index"), S(c, "text"), B(c, "truncated"),
            S(c, "role", "chunk"), B(c, "continuesFromPrevious"), B(c, "continuesToNext"))).ToList()) { Protected = B(n, "protected") };

    public static SelectionView Selection(JsonNode? n) => B(n, "selected")
        ? new(true, S(n?["textRef"], "version"), S(n, "anchorChunkId"), S(n, "activeChunkId"), I(n, "startIndex"), I(n, "endIndex"), I(n, "chunkCount"))
        : SelectionView.None;

    /// <summary>The wire form of a mode id: the number the server published when it is one, else the text.</summary>
    public static JsonNode ModeIdNode(string id) => int.TryParse(id, out var n) ? JsonValue.Create(n)! : JsonValue.Create(id)!;
}
