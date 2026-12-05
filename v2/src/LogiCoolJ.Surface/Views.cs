using System.Text.Json.Nodes;

namespace LogiCoolJ.Surface;

public enum LinkState { Offline, Connecting, NeedsUpdate, Ready }

public sealed record ModeItem(string Id, string Label, string Glyph, string Color, string Tier);
public sealed record ModesView(IReadOnlyList<ModeItem> Items, string Active, string? Armed)
{
    public static readonly ModesView Empty = new([], "", null);
}

public sealed record TakeItem(string Id, int Slot, DateTimeOffset? Captured, string Mode, string Result, string Insertion, string Target, string Preview);
public sealed record TakesView(IReadOnlyList<TakeItem> Items)
{
    public static readonly TakesView Empty = new([]);
}

public sealed record SessionView(string State, string Mode, string? Armed, string Target, string Provider, string Pack, string Clipboard,
    string Insertion, string? Failure, bool PrivacyBlank, int Take)
{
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
    public static readonly LensView Empty = new("", 3, 3, 0, 0, 0, false, false, false, []);
    public LensCell? CellAt(int r, int c) => Cells.FirstOrDefault(x => x.R == r && x.C == c);
}

public sealed record SelectionView(bool Selected, string Version, string AnchorChunkId, string ActiveChunkId, int StartIndex, int EndIndex, int ChunkCount)
{
    public static readonly SelectionView None = new(false, "", "", "", 0, 0, 0);
    public bool IsRange => Selected && EndIndex > StartIndex;
}

/// <summary>Tolerant readers: unknown fields are ignored and missing ones fall back, as contract section 4 requires of minor versions.</summary>
public static class ViewParser
{
    static string S(JsonNode? n, string k, string d = "") => n?[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : d;
    static int I(JsonNode? n, string k, int d = 0) => n?[k] is JsonValue v && v.TryGetValue<int>(out var i) ? i : d;
    static bool B(JsonNode? n, string k) => n?[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    static IEnumerable<JsonNode> Items(JsonNode? n, string key) =>
        (n is JsonArray a ? a : n?[key] as JsonArray)?.Where(x => x is not null).Select(x => x!) ?? [];

    public static ModesView Modes(JsonNode? n) => new(
        Items(n, "items").Select(m => new ModeItem(S(m, "id"), S(m, "label", S(m, "id")), S(m, "glyph"), S(m, "color"), S(m, "tier", "core"))).ToList(),
        S(n, "active"), n?["armed"] is JsonValue ? S(n, "armed") : null);

    public static TakesView Takes(JsonNode? n) => new(Items(n, "items").Take(3).Select(t =>
        new TakeItem(S(t, "id"), I(t, "slot"), DateTimeOffset.TryParse(S(t, "captured"), out var d) ? d : null,
            S(t, "mode"), S(t, "transform"), S(t, "insertion"), S(t, "target"), S(t, "preview"))).ToList());

    public static SessionView Session(JsonNode? n) => new(S(n, "state", "idle"), S(n, "mode"), n?["armed"] is JsonValue ? S(n, "armed") : null, S(n, "target"),
        S(n, "provider"), S(n, "pack"), S(n, "clipboard"), S(n, "insertion"), n?["failure"] is JsonValue ? S(n, "failure") : null, B(n, "privacyBlank"), I(n, "take"));

    public static UsageView Usage(JsonNode? n) => new(I(n, "capPercent", I(n, "capPct")), S(n, "status"));

    public static LensView Lens(JsonNode? n) => new(S(n?["textRef"], "version"), I(n, "rows", 3), I(n, "cols", 3), I(n, "pageIndex"), I(n, "pageCount"),
        I(n, "chunkCount"), B(n, "hasPrevious"), B(n, "hasNext"), B(n, "live"),
        Items(n, "cells").Select(c => new LensCell(I(c, "r"), I(c, "c"), S(c, "chunkId"), I(c, "index"), S(c, "text"), B(c, "truncated"),
            S(c, "role", "chunk"), B(c, "continuesFromPrevious"), B(c, "continuesToNext"))).ToList());

    public static SelectionView Selection(JsonNode? n) => B(n, "selected")
        ? new(true, S(n?["textRef"], "version"), S(n, "anchorChunkId"), S(n, "activeChunkId"), I(n, "startIndex"), I(n, "endIndex"), I(n, "chunkCount"))
        : SelectionView.None;
}
