using Xunit;

namespace LogiCoolJ.Hardware.HardwareTests;

/// <summary>Skipped unless the owner sets LOGICOOLJ_HARDWARE_TESTS=1 (close Logitech Options+ first; reopen it afterwards).</summary>
public sealed class HardwareFactAttribute : FactAttribute
{
    public HardwareFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("LOGICOOLJ_HARDWARE_TESTS") != "1")
            Skip = "Set LOGICOOLJ_HARDWARE_TESTS=1 to run against real devices.";
    }
}
