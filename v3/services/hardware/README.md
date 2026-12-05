# Hardware service

Direct Keypad and Dialpad ownership: input events, gesture recognition, LCD rendering, brightness, reconnect, state restoration and clean release. The contract is `LogiCoolJ.Contracts.Hardware` (`IHardwareService`, `IHardwareSimulator`). Architecture decisions: `v3/docs/V1_ARCHITECTURE_LOCK.md` (D10, D17).

## Projects

| Project | Purpose |
|---|---|
| `LogiCoolJ.Hardware` | Shared `GestureRecognizer`, `RenderQueue`, `CanvasCompositor`, JPEG encoding, protocol codecs, Win32 HID provider, `KeypadAdapter`, `DialpadAdapter`, `DirectHardwareService`. |
| `LogiCoolJ.Hardware.Simulator` | `SimulatedHardwareService : IHardwareSimulator`. See `SIMULATOR_READY.md`. |
| `LogiCoolJ.Hardware.Tests` | Default xunit suite: simulator, fake HID collections, synthetic byte fixtures. |
| `LogiCoolJ.Hardware.HardwareTests` | Owner-run suite against real devices. Skipped unless `LOGICOOLJ_HARDWARE_TESTS=1`. |

## Architecture

- **Layers.** `IHidProvider` / `IHidCollection` hide Win32. `WindowsHidProvider` (SetupDi enumeration, CreateFile with FILE_FLAG_OVERLAPPED, HidD/HidP caps, async `FileStream` I/O) is the only real implementation; tests use fake collections that play firmware. Adapters know the wire protocol; `DirectHardwareService` owns discovery, reconnect and events.
- **Keypad (USB, 046D:C354).** Col01 (FF43:1A02) carries HID++ and diverted page keys, Col02 (FF43:1A08) carries LCD key state and commit ACKs, Col03 (FF43:1A10) takes 4095-byte LCD reports. Claim opens Col03 exclusively, resolves HID++ features by id (FeatureSet enumeration), snapshots then diverts page-key CIDs 0x01A1/0x01A2 through 0x1B04 on **every** claim (after a cold replug they are silent until diverted), and reads brightness (0x8040) when possible. Release restores the snapshot, reads it back, restores brightness, stops readers, then closes handles.
- **Dialpad (Bluetooth, 046D:BC00).** HID++ on the FF43 vendor collection (prefers usage 0202). Claim finds 0x1004, 0x1B04 and 0x4610 by id, reads battery, diverts the four corner CIDs and enables both encoders. Release switches encoders off, restores CIDs and reads them back (encoder reporting has no known getter).
- **Rendering.** `RenderQueue` per device: newest generation wins, atomic batches finish, in-flight non-atomic batches stop between commands when a newer one waits, last good frame replayed by `RepaintAsync` and automatically after reconnect. Images go through `CanvasCompositor` (a shadow of the 480x480 LCD, needed for edge glow) and are encoded as JPEG at quality 70 (steps down to 30 if a frame exceeds the 30,938-byte size the probes proved), framed by `LcdPacketBuilder`, then the adapter waits up to 300 ms for the Col02 commit ACK; a miss returns `SubmittedUnacknowledged` and the queue moves on.
- **Gestures.** One recognizer for simulator and real adapters; time is fed by `Tick` (the service ticks every 10 ms). Rules are documented on the class. Per-connection state is cleared on disconnect (started holds end).
- **Logitech software.** Only detected (process names in `DeviceStatus.Detail`). Nothing is stopped, killed, uninstalled or reconfigured.
- **JPEG.** System.Drawing (GDI+) through the Windows Forms framework reference; no NuGet package.

## Public / private

Protocol evidence (journals, owner paths, serials) lives in the private repo and is not reproduced here. Fixtures in this folder are synthetic. No device ids other than the opaque `keypad-1` / `dialpad-1` (and `sim-*`) appear.

## Running

```powershell
# default suite (simulator + synthetic fixtures; never opens a device)
dotnet test v3\services\hardware\LogiCoolJ.Hardware.Tests\LogiCoolJ.Hardware.Tests.csproj

# owner-only suite: close Options+ / LogiPluginService first, reopen afterwards
$env:LOGICOOLJ_HARDWARE_TESTS = '1'
dotnet test v3\services\hardware\LogiCoolJ.Hardware.HardwareTests\LogiCoolJ.Hardware.HardwareTests.csproj
Remove-Item Env:LOGICOOLJ_HARDWARE_TESTS
```

Each hardware test documents its rollback in a comment at the top. The cold-replug test is interactive and optional (filter with `--filter Cold_replug`).

## Open hardware questions

- Sleep/wake reconnect: not verified (Bluetooth Dialpad and USB Keypad).
- Dialpad reporting read-back: no encoder getter known; CID reporting is read back.
- Coexistence with a running Options+ is unproven; the service claims Col03 exclusively and fails with a clear detail if another process holds it.
- Not proven by probes: brightness getter (0x8040 function 1), Unified Battery charging-status values, Dialpad usage 0202 (a 20-byte FF43 fallback exists), direct IRoot feature lookup (FeatureSet enumeration is used instead), `FileStream`-based overlapped I/O on HID handles (fallback: explicit OVERLAPPED).
- Swipe taps: a tap emitted before the second neighbouring key is pressed cannot be retracted; diagonals are not recognized.
