namespace LogiCoolJ.Hardware.Render;

/// <summary>Keypad LCD layout (Phase 4 probes: canvas 480x480, 3x3 tiles of 118x118, 40 px gutters).</summary>
public static class KeypadGeometry
{
    public const int Columns = 3, Rows = 3, TileSize = 118, CanvasSize = 480, PitchPx = 158, OriginX = 23, OriginY = 6, GutterPx = 40;

    public static (int X, int Y) TileOrigin(int tileIndex)
    {
        if (tileIndex is < 0 or >= Columns * Rows) throw new ArgumentOutOfRangeException(nameof(tileIndex));
        return (OriginX + PitchPx * (tileIndex % Columns), OriginY + PitchPx * (tileIndex / Columns));
    }
}
