using System.IO.Compression;
using LogiCoolJ.Contracts.Hardware;

namespace LogiCoolJ.Runtime.Hardware;

/// <summary>Minimal PNG writer for Dashboard previews (RGBA 8-bit, no dependencies).</summary>
public static class PngEncoder
{
    private static readonly uint[] CrcTable = BuildTable();

    public static byte[] Encode(Bitmap32 image)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var ihdr = new byte[13];
        WriteBE(ihdr, 0, (uint)image.Width); WriteBE(ihdr, 4, (uint)image.Height);
        ihdr[8] = 8; ihdr[9] = 6; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
        Chunk(ms, "IHDR", ihdr);
        using var raw = new MemoryStream();
        for (var y = 0; y < image.Height; y++)
        {
            raw.WriteByte(0);
            for (var x = 0; x < image.Width; x++)
            {
                var i = (y * image.Width + x) * 4;
                raw.WriteByte(image.Bgra[i + 2]); raw.WriteByte(image.Bgra[i + 1]); raw.WriteByte(image.Bgra[i]); raw.WriteByte(image.Bgra[i + 3]);
            }
        }
        using var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Fastest, true)) zs.Write(raw.GetBuffer(), 0, (int)raw.Length);
        Chunk(ms, "IDAT", z.ToArray());
        Chunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4]; WriteBE(len, 0, (uint)data.Length); s.Write(len);
        var t = System.Text.Encoding.ASCII.GetBytes(type); s.Write(t); s.Write(data);
        var crc = 0xFFFFFFFFu;
        foreach (var b in t) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        var c = new byte[4]; WriteBE(c, 0, crc ^ 0xFFFFFFFFu); s.Write(c);
    }

    private static void WriteBE(byte[] b, int o, uint v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }

    private static uint[] BuildTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++) { var c = n; for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; t[n] = c; }
        return t;
    }
}
