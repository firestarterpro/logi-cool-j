/// <summary>
/// HID++ 2.0 feature id -> name.
/// Sources: Solaar lib/logitech_receiver/hidpp20_constants.py (SupportedFeature enum, GPL-2.0-or-later; ids and names only),
/// https://github.com/pwr-Solaar/Solaar ; OpenLogi catalogue https://openlogi.org/hidpp/features ; Solaar issue #3308
/// (MX Keys hidden features 0x1E00, 0x1EB0, 0x18A1, 0x1830). Entries marked (community) are not in Solaar's enum; their name is
/// a community/Logitech-spec label and unverified. Unknown ids print blank.
/// </summary>
internal static class FeatureCatalog
{
    public static string Name(ushort id) => Names.TryGetValue(id, out var n) ? n : "";

    private static readonly Dictionary<ushort, string> Names = new()
    {
        [0x0000] = "IRoot", [0x0001] = "FeatureSet", [0x0002] = "FeatureInfo", [0x0003] = "DeviceFwVersion", [0x0004] = "DeviceUnitId",
        [0x0005] = "DeviceName", [0x0006] = "DeviceGroups", [0x0007] = "DeviceFriendlyName", [0x0008] = "KeepAlive",
        [0x0011] = "PropertyAccess", [0x0020] = "ConfigChange", [0x0021] = "CryptoId", [0x0030] = "TargetSoftware",
        [0x0080] = "WirelessSignalStrength", [0x00C0] = "DFUControlLegacy", [0x00C1] = "DFUControlUnsigned", [0x00C2] = "DFUControlSigned",
        [0x00C3] = "DFUControl", [0x00D0] = "DFU", [0x1000] = "BatteryStatus", [0x1001] = "BatteryVoltage", [0x1004] = "UnifiedBattery",
        [0x1010] = "ChargingControl", [0x1300] = "LEDControl", [0x1500] = "ForcePairing", [0x1800] = "GenericTest", [0x1802] = "DeviceReset",
        [0x1803] = "(unnamed, factory?)", [0x1805] = "OOBState", [0x1806] = "ConfigurableDeviceProperties", [0x1813] = "(unnamed)",
        [0x1814] = "ChangeHost", [0x1815] = "HostsInfo", [0x1816] = "BLEProPrePairing", [0x1817] = "(unnamed)", [0x1830] = "PowerModes (community)",
        [0x1890] = "(unnamed)", [0x1891] = "(unnamed)", [0x18A1] = "LEDControl/LEDState (community)", [0x18B1] = "(unnamed)",
        [0x1981] = "Backlight", [0x1982] = "Backlight2", [0x1983] = "Backlight3", [0x1990] = "Illumination", [0x19B0] = "Haptic",
        [0x19C0] = "ForceSensingButton", [0x1A00] = "PresenterControl", [0x1A01] = "Sensor3D", [0x1B00] = "ReprogControls",
        [0x1B01] = "ReprogControlsV2", [0x1B02] = "ReprogControlsV2_2", [0x1B03] = "ReprogControlsV3", [0x1B04] = "ReprogControlsV4",
        [0x1B05] = "FullKeyCustomization", [0x1B0C] = "AnalogButtons", [0x1B10] = "ControlList", [0x1B20] = "SwitchSwapability",
        [0x1B30] = "DeviceMode", [0x1BC0] = "ReportHidUsage", [0x1C00] = "PersistentRemappableAction", [0x1D4B] = "WirelessDeviceStatus",
        [0x1DF0] = "RemainingPairing", [0x1DF3] = "(unnamed)", [0x1E00] = "EnableHiddenFeatures", [0x1E02] = "(unnamed, hidden)",
        [0x1EB0] = "(proximity sensitivity, community)", [0x1F1F] = "FirmwareProperties", [0x1F20] = "ADCMeasurement",
        [0x2001] = "LeftRightSwap", [0x2005] = "SwapButtonCancel", [0x2006] = "PointerAxisOrientation", [0x2100] = "VerticalScrolling",
        [0x2110] = "SmartShift", [0x2111] = "SmartShiftEnhanced", [0x2120] = "HiResScrolling", [0x2121] = "HiResWheel",
        [0x2130] = "LowResWheel", [0x2150] = "ThumbWheel", [0x2200] = "MousePointer", [0x2201] = "AdjustableDPI",
        [0x2202] = "ExtendedAdjustableDPI", [0x2205] = "PointerSpeed", [0x2230] = "AngleSnapping", [0x2240] = "SurfaceTuning",
        [0x2250] = "XYStats", [0x2251] = "WheelStats", [0x2400] = "HybridTracking", [0x40A0] = "FnInversion", [0x40A2] = "NewFnInversion",
        [0x40A3] = "FnInversionForMultiHost", [0x4100] = "Encryption", [0x4220] = "LockKeyState", [0x4301] = "SolarDashboard",
        [0x4520] = "KeyboardLayout", [0x4521] = "KeyboardDisableKeys", [0x4522] = "KeyboardDisableByUsage", [0x4523] = "KeyboardDisableControls",
        [0x4530] = "DualPlatform", [0x4531] = "MultiPlatform", [0x4540] = "KeyboardLayout2", [0x4600] = "Crown",
        [0x4610] = "(dialpad encoder, v1 adapter name)", [0x6010] = "TouchpadFwItems", [0x6011] = "TouchpadSwItems",
        [0x6012] = "TouchpadWin8FwItems", [0x6020] = "TapEnable", [0x6021] = "TapEnableExtended", [0x6030] = "CursorBallistic",
        [0x6040] = "TouchpadResolution", [0x6100] = "TouchpadRawXY", [0x6110] = "TouchmouseRawPoints", [0x6120] = "Touchmouse6120",
        [0x6500] = "Gesture", [0x6501] = "Gesture2", [0x8010] = "GKey", [0x8020] = "MKeys", [0x8030] = "MR", [0x8040] = "BrightnessControl",
        [0x8051] = "LogiModifiers", [0x8060] = "ReportRate", [0x8061] = "ExtendedAdjustableReportRate", [0x8070] = "ColorLEDEffects",
        [0x8071] = "RGBEffects", [0x8080] = "PerKeyLighting", [0x8081] = "PerKeyLightingV2", [0x8090] = "ModeStatus",
        [0x8100] = "OnboardProfiles", [0x8101] = "ProfileManagement", [0x8110] = "MouseButtonSpy", [0x8111] = "LatencyMonitoring",
        [0x8120] = "GamingAttachments", [0x8300] = "Sidetone", [0x8310] = "Equalizer", [0x8320] = "HeadsetOut", [0xFE00] = "MouseGesture",
    };
}
