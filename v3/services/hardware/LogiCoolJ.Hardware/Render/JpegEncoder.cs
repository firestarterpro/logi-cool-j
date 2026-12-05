using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using LogiCoolJ.Contracts.Hardware;

namespace LogiCoolJ.Hardware.Render;

public interface IJpegEncoder
{
    byte[] Encode(Bitmap32 image, int quality);
}

/// <summary>JPEG via System.Drawing (GDI+). Alpha is ignored. Quality 1-100.</summary>
public sealed class GdiJpegEncoder : IJpegEncoder
{
    private static readonly ImageCodecInfo Codec =
        ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);

    public byte[] Encode(Bitmap32 image, int quality)
    {
        if (image.Bgra.Length != image.Width * image.Height * 4)
            throw new ArgumentException("Bitmap32 dimensions do not match its pixel buffer.", nameof(image));
        var pin = GCHandle.Alloc(image.Bgra, GCHandleType.Pinned);
        try
        {
            using var bmp = new Bitmap(image.Width, image.Height, image.Width * 4, PixelFormat.Format32bppRgb, pin.AddrOfPinnedObject());
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)Math.Clamp(quality, 1, 100));
            using var ms = new MemoryStream();
            bmp.Save(ms, Codec, parameters);
            return ms.ToArray();
        }
        finally { pin.Free(); }
    }
}
