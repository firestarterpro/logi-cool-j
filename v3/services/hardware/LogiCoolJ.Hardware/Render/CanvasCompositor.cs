using LogiCoolJ.Contracts.Hardware;

namespace LogiCoolJ.Hardware.Render;

/// <summary>A rectangle of pixels to put on the device.</summary>
public readonly record struct DirtyRegion(int X, int Y, Bitmap32 Image);

/// <summary>
/// Shadow copy of the 480x480 LCD. Applying a render command updates the shadow and returns the rectangles that must
/// be sent to the device. Edge glow needs the shadow because the repainted rectangle also covers the tile itself.
/// </summary>
public sealed class CanvasCompositor
{
    private const int Size = KeypadGeometry.CanvasSize;
    private readonly byte[] _shadow = new byte[Size * Size * 4];
    private readonly int[] _glowThickness = new int[KeypadGeometry.Columns * KeypadGeometry.Rows];

    public CanvasCompositor() => Clear();

    public void Clear()
    {
        Array.Clear(_glowThickness);
        for (var i = 0; i < _shadow.Length; i += 4) { _shadow[i] = 0; _shadow[i + 1] = 0; _shadow[i + 2] = 0; _shadow[i + 3] = 255; }
    }

    /// <summary>Applies an image command (tile, region, canvas, edge glow). Throws ArgumentException when the command is invalid.</summary>
    public IReadOnlyList<DirtyRegion> Apply(RenderCommand command)
    {
        switch (command)
        {
            case TileRender t:
            {
                var (x, y) = KeypadGeometry.TileOrigin(t.TileIndex);
                if (t.Image.Width != KeypadGeometry.TileSize || t.Image.Height != KeypadGeometry.TileSize)
                    throw new ArgumentException($"Tile image must be {KeypadGeometry.TileSize}x{KeypadGeometry.TileSize}.");
                Blit(t.Image, x, y);
                return new[] { new DirtyRegion(x, y, Copy(t.Image)) };
            }
            case RegionRender r:
            {
                Validate(r.Image);
                var (cx, cy, cw, ch) = Clip(r.X, r.Y, r.Image.Width, r.Image.Height);
                if (cw <= 0 || ch <= 0) throw new ArgumentException("Region lies outside the canvas.");
                Blit(r.Image, r.X, r.Y);
                return new[] { new DirtyRegion(cx, cy, Extract(cx, cy, cw, ch)) };
            }
            case CanvasRender c:
                Validate(c.Image);
                if (c.Image.Width != Size || c.Image.Height != Size)
                    throw new ArgumentException($"Canvas image must be {Size}x{Size}.");
                Blit(c.Image, 0, 0);
                Array.Clear(_glowThickness); // the canvas replaced every ring
                return new[] { new DirtyRegion(0, 0, Copy(c.Image)) };
            case EdgeGlow g:
            {
                var (tx, ty) = KeypadGeometry.TileOrigin(g.TileIndex);
                var thick = Math.Clamp(g.ThicknessPx, 0, KeypadGeometry.GutterPx);
                var prev = _glowThickness[g.TileIndex];
                _glowThickness[g.TileIndex] = thick;
                var reach = Math.Max(thick, prev);       // a thinner or switched-off glow must also clear the old, wider ring
                if (reach == 0) return Array.Empty<DirtyRegion>(); // off and nothing lit: no LCD write at all
                var (ox, oy, ow, oh) = Clip(tx - reach, ty - reach, KeypadGeometry.TileSize + 2 * reach, KeypadGeometry.TileSize + 2 * reach);
                for (var yy = oy; yy < oy + oh; yy++)
                    for (var xx = ox; xx < ox + ow; xx++)
                    {
                        var inside = xx >= tx && xx < tx + KeypadGeometry.TileSize && yy >= ty && yy < ty + KeypadGeometry.TileSize;
                        if (inside) continue;
                        var lit = thick > 0 && xx >= tx - thick && xx < tx + KeypadGeometry.TileSize + thick && yy >= ty - thick && yy < ty + KeypadGeometry.TileSize + thick;
                        var o = (yy * Size + xx) * 4;
                        if (lit) { _shadow[o] = g.Color.B; _shadow[o + 1] = g.Color.G; _shadow[o + 2] = g.Color.R; }
                        else { _shadow[o] = 0; _shadow[o + 1] = 0; _shadow[o + 2] = 0; }
                        _shadow[o + 3] = 255;
                    }
                return new[] { new DirtyRegion(ox, oy, Extract(ox, oy, ow, oh)) };
            }
            default:
                throw new ArgumentException($"{command.GetType().Name} is not an image command.");
        }
    }

    public Bitmap32 Snapshot() => Extract(0, 0, Size, Size);

    public Bitmap32 GetTile(int tileIndex)
    {
        var (x, y) = KeypadGeometry.TileOrigin(tileIndex);
        return Extract(x, y, KeypadGeometry.TileSize, KeypadGeometry.TileSize);
    }

    private static void Validate(Bitmap32 b)
    {
        if (b.Width <= 0 || b.Height <= 0 || b.Bgra.Length != b.Width * b.Height * 4)
            throw new ArgumentException("Bitmap32 dimensions do not match its pixel buffer.");
    }

    private static Bitmap32 Copy(Bitmap32 b) => new(b.Width, b.Height, (byte[])b.Bgra.Clone());

    private static (int X, int Y, int W, int H) Clip(int x, int y, int w, int h)
    {
        var x0 = Math.Max(0, x); var y0 = Math.Max(0, y);
        var x1 = Math.Min(Size, x + w); var y1 = Math.Min(Size, y + h);
        return (x0, y0, x1 - x0, y1 - y0);
    }

    private void Blit(Bitmap32 src, int dx, int dy)
    {
        for (var row = 0; row < src.Height; row++)
        {
            var y = dy + row;
            if (y < 0 || y >= Size) continue;
            var xStart = Math.Max(0, dx); var xEnd = Math.Min(Size, dx + src.Width);
            if (xEnd <= xStart) continue;
            Buffer.BlockCopy(src.Bgra, (row * src.Width + (xStart - dx)) * 4, _shadow, (y * Size + xStart) * 4, (xEnd - xStart) * 4);
        }
    }

    private Bitmap32 Extract(int x, int y, int w, int h)
    {
        var data = new byte[w * h * 4];
        for (var row = 0; row < h; row++)
            Buffer.BlockCopy(_shadow, ((y + row) * Size + x) * 4, data, row * w * 4, w * 4);
        return new Bitmap32(w, h, data);
    }
}
