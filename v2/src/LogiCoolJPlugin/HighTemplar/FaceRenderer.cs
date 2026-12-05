namespace Loupedeck.LogiCoolJPlugin
{
    using System;

    using LogiCoolJ.Surface;

    // Draws a TileFace into a key bitmap (116x116 on the MX Creative Console keypad). Transcript text only ever goes here.
    internal static class FaceRenderer
    {
        private static readonly BitmapColor Ink = new BitmapColor(235, 235, 240);
        private static readonly BitmapColor DimInk = new BitmapColor(120, 120, 130);
        private static readonly BitmapColor Accent = new BitmapColor(120, 170, 255);

        public static BitmapImage Render(TileFace face, PluginImageSize size)
        {
            using (var b = new BitmapBuilder(size))
            {
                var w = b.Width;
                var h = b.Height;
                var (bg, fg) = Colors(face);
                b.Clear(bg);

                if (face.Style == TileStyle.Dim || face.Style == TileStyle.Context)
                {
                    b.DrawRectangle(1, 1, w - 3, h - 3, DimInk);
                }

                var text = String.Join(Environment.NewLine, face.Lines);
                if (text.Length > 0)
                {
                    var fontSize = face.Large ? Math.Max(10, h / 7) : Math.Max(9, h / 9);
                    var top = face.Badge != null ? h / 6 : 4;
                    var bottom = face.Progress.HasValue ? 8 : 4;
                    b.DrawText(text, 4, top, w - 8, h - top - bottom, fg, fontSize, fontSize + 3, 4);
                }

                if (face.Badge != null)
                {
                    b.DrawText(face.Badge, 2, 1, w - 4, h / 6, Accent, Math.Max(8, h / 12), Math.Max(8, h / 12) + 1, 2);
                }

                if (face.CueLeft)
                {
                    b.DrawText("‹", 0, h / 2 - 12, 12, 24, Accent, 18, 20, 2);
                }

                if (face.CueRight)
                {
                    b.DrawText("›", w - 12, h / 2 - 12, 12, 24, Accent, 18, 20, 2);
                }

                if (face.Progress.HasValue)
                {
                    b.FillRectangle(0, h - 4, w, 4, new BitmapColor(40, 40, 48));
                    b.FillRectangle(0, h - 4, (Int32)(w * face.Progress.Value), 4, Accent);
                }

                return b.ToImage();
            }
        }

        private static (BitmapColor Bg, BitmapColor Fg) Colors(TileFace face)
        {
            switch (face.Style)
            {
                case TileStyle.Active: return (Token(face.Color, new BitmapColor(220, 220, 230)), new BitmapColor(15, 15, 20));
                case TileStyle.Selected: return (new BitmapColor(60, 110, 220), BitmapColor.White);
                case TileStyle.InRange: return (new BitmapColor(40, 80, 160), BitmapColor.White);
                case TileStyle.Warn: return (new BitmapColor(200, 140, 20), new BitmapColor(15, 15, 20));
                case TileStyle.Error: return (new BitmapColor(190, 40, 40), BitmapColor.White);
                case TileStyle.Toast: return (new BitmapColor(30, 120, 90), BitmapColor.White);
                case TileStyle.Dim:
                case TileStyle.Context: return (new BitmapColor(18, 18, 22), DimInk);
                case TileStyle.Offline: return (new BitmapColor(28, 28, 32), DimInk);
                case TileStyle.Empty: return (BitmapColor.Black, DimInk);
                default: return (new BitmapColor(30, 30, 36), Ink);
            }
        }

        // Colour tokens are High Templar's; until the Fable pass defines them, a #rrggbb token is honoured and anything else uses the fallback.
        private static BitmapColor Token(String token, BitmapColor fallback)
        {
            if (token != null && token.Length == 7 && token[0] == '#' && Int32.TryParse(token.Substring(1), System.Globalization.NumberStyles.HexNumber, null, out var rgb))
            {
                return new BitmapColor((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
            }

            return fallback;
        }
    }
}
