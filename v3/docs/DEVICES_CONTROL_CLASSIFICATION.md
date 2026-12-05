# Devices: control classification (post-v1)

Source: read-only HID++ inventory (`InputProbe features`, allowlisted getters only) taken 2026-12-04 and re-taken 2026-12-05
with the host and Options+ both running. Both reads list the same four devices and the same feature tables. Windows values
come from `InputProbe settings list` (read-only). Tiers follow `REVERSIBILITY_AND_TEST_POLICY.md` (D30).

Every mutable setting exposes Current, Original, Desired, a recovery class and Restore through the settings engine
(`DEVICES_SETTINGS_ENGINE.md`, D32). Tier 4 is never written.

| Class | Device | Control / HID++ feature | Tier | Status |
|---|---|---|---|---|
| Reversible control | Lift, MX Keys, Dialpad | 1B04 temporary divert (no persist flag) | 1 | **In use.** Lift Back/Forward/top routed by `ControlClaimService`; re-diverted after wake/reconnect. |
| Reversible control | Keypad | 8040 brightness (0-100, step 5) | 1 | In use (Phase 4 proofs). Next: expose in Devices UI. |
| Reversible control | Keypad | LCD rendering | 1 | In use. |
| Reversible control | Dialpad | 4610 encoder, 1B04 buttons | 1 | In use. |
| Reversible control | MX Keys | 1B04 persistent divert (pdivert) | 2 | Not used. Options+ does not set it; Logi Cool J has no need. |
| Reversible control | MX Keys | 1982 Backlight2 v1 enable, level | 2 | Candidate. Durations read 0 (likely unsupported on v1); confirm by readback after a documented write. |
| Reversible control | MX Keys | 40A3 Fn inversion, 4521 disable keys, 4531 platform | 2 | Candidate (documented setters). |
| Reversible control | Lift | 2201 DPI | 2 | Candidate. |
| Advanced snapshot-backed system control | Windows | USB selective suspend, AC and DC | 3 | **Implemented** (`settings apply-power-fix` / `restore`). |
| Advanced snapshot-backed system control | Windows | "Allow the computer to turn off this device" per Logitech USB/BLE HID device (MSPower_DeviceEnable) | 3 | **Implemented**; needs an elevated shell, rolls back otherwise. |
| Advanced snapshot-backed system control | Windows | Wireless adapter power saving on battery | 3 | Candidate (desktop on AC: low value). |
| Read-only | all wireless | 1814 change host | - | A write moves the device to another computer: read-only. |
| Read-only | all | 0003 firmware, 0005 name, 0007 friendly name, 1000/1004 battery, 1D4B, 0020 | - | Read-only by nature. |
| Research only / blocked write | Lift, MX Keys, Dialpad | 1830 PowerModes, 18A1 LED control | 4 | Hidden/engineering; no public getter. Reading needs the 1E00 gate (a write): blocked. |
| Research only / blocked write | various | 1803, 1806, 1813, 1816, 1891, 1E02, 1E22, 1EB0, 1861, 18B0/18B1, 1A20, 1807, 920A/9205 | 4 | Research notes only. |
| Blocked write | all | 00C2/00C3 DFU, 1802 reset, 1805 OOB | 4 | Never called (the probe lists them only). |

## Order of work

1. Done: Lift Daily Mode divert (D33), settings engine + Windows power (D32).
2. Next: Tier 1/2 settings into the engine (Keypad brightness, MX Keys backlight level, Fn inversion, Lift DPI), each with
   readback validation, then a Devices page in the dashboard listing Current / Original / Desired / class / Restore.
3. Tier 4: research notes only, until value, write semantics, readback, default, persistence and independent recovery are known.
