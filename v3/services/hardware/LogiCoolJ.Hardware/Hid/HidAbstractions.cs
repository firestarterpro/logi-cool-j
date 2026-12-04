namespace LogiCoolJ.Hardware.Hid;

/// <summary>One HID top-level collection as enumerated. <see cref="Path"/> is machine-specific: keep it in memory, never log or persist it.</summary>
public sealed record HidCollectionInfo(
    string Path, ushort VendorId, ushort ProductId, int CollectionNumber,
    ushort UsagePage, ushort Usage, int InputReportLength, int OutputReportLength);

public enum HidAccess
{
    /// <summary>Shared read-only (Keypad Col02).</summary>
    ReadShared,
    /// <summary>Shared read/write (HID++ collections).</summary>
    ReadWriteShared,
    /// <summary>Exclusive write (Keypad Col03 LCD).</summary>
    WriteExclusive,
    /// <summary>Shared write (Keypad Col03 LCD while another process keeps a handle open; keep-options mode only).</summary>
    WriteShared,
}

/// <summary>An open collection. Reports include the report-id byte as the first byte (Windows convention, as the probes).</summary>
public interface IHidCollection : IAsyncDisposable
{
    HidCollectionInfo Info { get; }
    /// <summary>Reads one input report. Throws IOException when the device went away.</summary>
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken);
    ValueTask WriteAsync(ReadOnlyMemory<byte> report, CancellationToken cancellationToken);
}

public interface IHidProvider
{
    IReadOnlyList<HidCollectionInfo> Enumerate();
    IHidCollection Open(HidCollectionInfo info, HidAccess access);
}
