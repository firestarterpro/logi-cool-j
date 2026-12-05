using System.Buffers.Binary;
using LogiCoolJ.Contracts.Hardware;

namespace LogiCoolJ.Hardware.Protocol;

/// <summary>
/// Col03 (usage 0x1A10) LCD framing, from the Phase 4 probes. Every report is 4095 bytes:
/// 14 FF 02 2B flags; flags = part | 0x20 | (0x80 first) | (0x40 last). The first part carries, big-endian from byte 5:
/// 0x0100 0x0100 x y width height (bytes 5-16), a zero byte, then the JPEG length at bytes 18-19; payload starts at 20.
/// Later parts carry payload from byte 5.
/// </summary>
public static class LcdPacketBuilder
{
    public const int ReportLength = 4095;
    public const int FirstHeader = 20, NextHeader = 5;
    public const int MaxJpegBytes = 65535;

    public static IReadOnlyList<byte[]> Build(int x, int y, int width, int height, ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length is 0 or > MaxJpegBytes) throw new ArgumentException("JPEG length out of range.", nameof(jpeg));
        var packets = new List<byte[]>();
        var offset = 0;
        for (var part = 1; offset < jpeg.Length; part++)
        {
            var start = part == 1 ? FirstHeader : NextHeader;
            var chunk = Math.Min(ReportLength - start, jpeg.Length - offset);
            var report = new byte[ReportLength];
            report[0] = 0x14; report[1] = 0xFF; report[2] = 0x02; report[3] = 0x2B;
            var last = offset + chunk == jpeg.Length;
            report[4] = (byte)(part | 0x20 | (part == 1 ? 0x80 : 0) | (last ? 0x40 : 0));
            if (part == 1)
            {
                BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(5), 0x0100);
                BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(7), 0x0100);
                BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(9), (ushort)x);
                BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(11), (ushort)y);
                BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(13), (ushort)width);
                BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(15), (ushort)height);
                BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(18), (ushort)jpeg.Length);
            }
            jpeg.Slice(offset, chunk).CopyTo(report.AsSpan(start));
            offset += chunk;
            packets.Add(report);
        }
        return packets;
    }

    /// <summary>Reassembles a packet sequence (for round-trip tests). Returns x, y, width, height and the JPEG bytes.</summary>
    public static (int X, int Y, int W, int H, byte[] Jpeg) Parse(IReadOnlyList<byte[]> packets)
    {
        var first = packets[0];
        var x = BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(9));
        var y = BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(11));
        var w = BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(13));
        var h = BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(15));
        var length = BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(18));
        var jpeg = new byte[length];
        var copied = 0;
        for (var i = 0; i < packets.Count; i++)
        {
            var start = i == 0 ? FirstHeader : NextHeader;
            var n = Math.Min(ReportLength - start, length - copied);
            Array.Copy(packets[i], start, jpeg, copied, n);
            copied += n;
        }
        return (x, y, w, h, jpeg);
    }

    /// <summary>True for a commit acknowledgement on Col02: 13 FF 02 2B with byte 6 == 0x01.</summary>
    public static bool IsCommitAck(ReadOnlySpan<byte> report) =>
        report.Length > 6 && report[0] == 0x13 && report[1] == 0xFF && report[2] == 0x02 && report[3] == 0x2B && report[6] == 0x01;
}
