namespace LogiCoolJ.Hardware.Hid;

/// <summary>Finds the HID++ collection of a Logitech device (vendor page FF43, with the FF00 page as fallback).</summary>
public static class HidppCollections
{
    public const ushort Vendor = 0x046D;

    public static HidCollectionInfo? Find(IHidProvider provider, ushort productId)
    {
        var all = provider.Enumerate().Where(i => i.VendorId == Vendor && i.ProductId == productId && i.OutputReportLength == 20).ToList();
        return all.FirstOrDefault(i => i.UsagePage == 0xFF43) ?? all.FirstOrDefault(i => i.UsagePage == 0xFF00);
    }
}
