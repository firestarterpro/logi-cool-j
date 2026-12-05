# Device settings map (HID++ 2.0)

Goal: know which firmware settings of the MX Keys (B35B), MX Lift (B031), MX Creative Keypad (C354) and MX Creative Dialpad (BC00) can be read or edited from Logi Cool J, and how risky each is. Step 1 is read-only: `LogiCoolJ.InputProbe features` lists every feature the devices report and reads only allowlisted getters (`HidppReadOnlyGate`). Nothing here has been written to a device.

Sources (public): Solaar `lib/logitech_receiver/hidpp20_constants.py`, `hidpp20.py`, `settings_templates.py` (pwr-Solaar/Solaar); OpenLogi feature catalogue (openlogi.org/hidpp/features); Solaar issue #3308 "Reverse Engineering the Logitech MX Keys Backlight Timeout via HID++ 2.0"; libratbag wiki "hidpp20 Features". Function numbers: Solaar writes them as `fnid` 0x10 = function 1, 0x20 = function 2, and so on.
Risk: **L** documented and user-facing in Options+/Solaar; **M** documented in code but owner-visible side effects; **H** undocumented or factory/engineering; **X** never touch.

## Where the sleep, wake and backlight timers live

| Setting | Feature | Evidence | Verdict |
|---|---|---|---|
| Keyboard backlight turn-off delays (hands out / hands in / powered) | 0x1982 Backlight2 v3, getConfig fn0, setConfig fn1 | Solaar `class Backlight` (hidpp20.py) and `Backlight2Duration*` (settings_templates.py): 3 x uint16 little-endian at reply bytes 6, 8, 10, stored in 5 s units, UI range 5-600 s | Best candidate for MX Keys. Documented, writable. Only if the MX Keys reports 0x1982 v3. |
| Timed backlight (older/newer boards) | 0x1983 Backlight3 | Solaar `Backlight3`: read fn1 with param 09, write fn2, 2 bytes 0..1000, units unverified | Candidate if present; needs a read first to learn the unit. |
| Auto power-off after N minutes | 0x1F20 ADCMeasurement v2 | Solaar `ADCPower`: read fn1, write fn2, 0..255 minutes, 0 = never | Documented in Solaar for some devices; check whether any of ours reports v2. |
| Idle dim / brightness | 0x8040 BrightnessControl | Solaar `BrightnessControl`: fn0 info, fn1 get, fn2 set, fn3 on/off get, fn4 on/off set | Keypad brightness already used by the v1 adapter (set fn2). Brightness only, not a timer. |
| MX Keys backlight timeout (~5 s) | none public | Solaar #3308: the author found no host-accessible parameter controlling the timeout; hidden 0x1E00 (EnableHiddenFeatures) gates 0x1EB0 (proximity sensitivity, 0..0x20) and 0x18A1 (LED state; fn0/fn1 returned error 0x05 on MX Keys S) | Only Backlight2 durations are a known, writable timer. Everything else is unexplored. |
| Device sleep/deep-sleep timers (mice, Dialpad, Keypad) | 0x1830 (name "PowerModes" is a community label, hidden/engineering/manufacturing-deactivatable on a G502 dump) | No public getter or setter documentation found | Unknown. Listed only, never called. Probe cannot answer this; Options+ traffic capture or Logitech docs needed. |
| Windows-side power off of the device | not HID++ | `windows-power` command (powercfg and MSPower_DeviceEnable) | Often the real cause of a Dialpad sleeping; editable in Device Manager, outside firmware. |

## Feature table

Getter/setter indices come from the sources above where cited; "-" means not documented publicly. Everything the probe can send is the allowlist in `v3/services/hardware/LogiCoolJ.Hardware/Protocol/HidppReadOnly.cs` (unit-tested in `ReadOnlyGateTests`).

| Id | Name | What it controls | Getters | Setters | Risk | Logi Cool J could expose |
|---|---|---|---|---|---|---|
| 0x0000 | IRoot | feature lookup, ping | fn0 getFeature, fn1 ping | - | L | internal |
| 0x0001 | FeatureSet | feature list | fn0 count, fn1 getFeatureID (id, type flags, version) | - | L | map view |
| 0x0003 | DeviceFwVersion | firmware entities and versions | fn0 count (unit id bytes are discarded), fn1 info | - | L | firmware version pinning |
| 0x0005 | DeviceName | model name | fn0, fn1 | - | L | label |
| 0x0020 | ConfigChange | config cookie / "settings changed" | fn0 (raw, no public decode) | fn1 (do not use) | M | wake/reconnect hint (read only) |
| 0x1000 / 0x1004 | Battery / UnifiedBattery | charge, charging state | 0x1000 fn0, fn1; 0x1004 fn0 caps, fn1 status (Solaar) | - | L | battery tiles, low-battery warning |
| 0x1814 | ChangeHost | Easy-Switch host | fn0 hosts and current host | fn1 switch host (OpenLogi, Solaar) | M | show current host; switching is disruptive |
| 0x1982 | Backlight2 | backlight enable, mode, level, 3 durations | fn0 config, fn2 level range | fn1 config (Solaar `Backlight.write`), fn3 level | L-M | **backlight duration editor** |
| 0x1983 | Backlight3 | timed backlight | fn1 (param 09) | fn2 (suffix 09) | M | duration editor after unit check |
| 0x1B04 | ReprogControlsV4 | button divert, remap | fn0 count, fn1 info, fn2 CID reporting | fn3 set CID reporting (already used by control layer) | M | divert state view; Stage B owns writes |
| 0x1D4B | WirelessDeviceStatus | link/reconnect events | none (event only) | - | L | wake/reconnect detection |
| 0x1E00 | EnableHiddenFeatures | gate for hidden features | fn0 getEnabled | fn1 enable (Solaar #3308) | H | never write |
| 0x1F20 | ADCMeasurement | power-off minutes (v2) | fn1 | fn2 | M | auto power-off, if reported |
| 0x2110 / 0x2111 | SmartShift / Enhanced | wheel ratchet mode, torque | fn0 (v1) / fn0 caps, fn1 mode | fn1 / fn2 | L | Lift wheel behaviour |
| 0x2121 | HiResWheel | wheel resolution, invert, divert | fn0 caps, fn1 mode | fn2 | L | scroll direction/resolution |
| 0x2201 | AdjustableDPI | pointer DPI | fn0 count, fn1 list, fn2 get | fn3 | L | DPI presets |
| 0x40A0 / 0x40A2 / 0x40A3 | Fn inversion | F-row vs media keys | fn0 | fn1 (Solaar default write 0x10) | L | F-row mode (build plan step 1) |
| 0x4521 | KeyboardDisableKeys | which keys are disabled | fn0 mask, fn1 state | fn2 | M | rarely useful |
| 0x4531 | MultiPlatform | OS layout (Win/Mac), key mapping | fn0 info (raw; platform decode is unverified) | fn3 set OS | M | OS mode, after a read |
| 0x8040 | BrightnessControl | display/backlight brightness | fn0 info, fn1 get, fn3 on/off | fn2 set (used by v1 Keypad adapter), fn4 on/off | L | Keypad brightness |
| 0x1806 | ConfigurableDeviceProperties | per-device property blob | undocumented | - | H | listed only |
| 0x1805 | OOBState | out-of-box state | - | factory reset-like | X | never |
| 0x1802 | DeviceReset | software reset | - | fn0 | X | never |
| 0x00C0-0x00C3, 0x00D0 | DFU control / DFU | firmware update | - | all | X | never |
| 0x1803, 0x1813, 0x1816, 0x1891, 0x1E02, 0x1EB0, 0x18A1, 0x1830 | unnamed / hidden / engineering | factory, proximity, LED state, power modes | not public | not public | H/X | list only; 0x1EB0 and 0x18A1 are explored in Solaar #3308 only through writes with auto-revert |

## What the probe will not do

- Send any setter, any function not on the allowlist, or any request to a feature in `NeverCall` (DFU, reset, OOB, factory/hidden ones, 0x1830, 0x18A1).
- Enable hidden features (0x1E00 getEnabled only).
- Read serials, unit ids (0x0003 fn0 bytes after the count are dropped) or the user-editable friendly name (0x0007).

## Next step for editing

1. Run `features --json` and check which of 0x1982 (version 3?), 0x1983, 0x1F20 each device reports and their current values.
2. For any value worth editing, add its setter to the allowlist in a separate, owner-approved step with baseline read-back and auto-revert, as Solaar #3308 recommends.
3. Sleep behaviour of the Dialpad: compare `windows-power` output first; if Windows power management is on for the device, that is cheaper to fix than firmware.
