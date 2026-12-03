# Simulator ready

Project: `v3/services/hardware/LogiCoolJ.Hardware.Simulator/LogiCoolJ.Hardware.Simulator.csproj` (net8.0-windows; references `LogiCoolJ.Hardware`, which references the contracts).

- Namespace: `LogiCoolJ.Hardware.Simulator`
- Class: `SimulatedHardwareService : IHardwareSimulator` (so also `IHardwareService`)
- Device ids: `SimulatedHardwareService.KeypadId` (`sim-keypad`) and `SimulatedHardwareService.DialpadId` (`sim-dialpad`)

## Construct

```csharp
using LogiCoolJ.Hardware.Simulator;
using LogiCoolJ.Hardware.Time;

var clock = new ManualClock();                        // optional; the simulator creates one when omitted
var sim = new SimulatedHardwareService(
    clock,                                            // ManualClock? (time moves only through AdvanceTime)
    gestureOptions: null,                             // null = GestureOptions.Default
    options: new SimulatorOptions { ConnectOnStart = true });   // optional

await sim.StartAsync(default);                        // connects both devices when ConnectOnStart (default true)
sim.Gesture += (_, g) => { /* GestureEvent */ };
sim.Press(SimulatedHardwareService.KeypadId, new ControlId(ControlKind.LcdKey, 4));
sim.AdvanceTime(TimeSpan.FromMilliseconds(500));      // emits HoldStart; Release then emits HoldEnd
sim.Release(SimulatedHardwareService.KeypadId, new ControlId(ControlKind.LcdKey, 4));
var tiles = sim.CurrentTiles(SimulatedHardwareService.KeypadId);   // always 9 Bitmap32 (118x118)
```

## Behaviour to know

- Events are raised synchronously on the calling thread (including the thread that calls `AdvanceTime`). Timestamps are ticks of the simulator clock (10,000,000 per second).
- `Press`/`Release`/`Rotate` on an unplugged device do nothing; a control that does not exist on the device throws `ArgumentException`.
- Rendering uses the real `RenderQueue` (newest generation wins, atomic batches, missed-ACK reporting, repaint of the last good frame on `Connect`). By default a render completes on a worker task straight away; set `SimulatorOptions.RenderLatency` above zero to make renders wait for `AdvanceTime`, which makes coalescing deterministic. `SimulatorOptions.AckPolicy` can simulate a missed ACK or a rejected command. `await sim.SettleAsync()` waits for the automatic repaint after `Connect`.
- Generations must strictly increase per device; an equal or older generation completes as `Superseded`.
- Extras beyond `IHardwareSimulator`: `CurrentCanvas(deviceId)` (480x480), `CurrentBrightness(deviceId)`, `Clock`.
- Dialpad battery starts at 95 (`SimulatorOptions.InitialDialpadBattery`); `SetBattery` updates the status and raises `DeviceStatusChanged`.
- Gesture rules (tap, hold/repeat, chords, page-key chords, swipes, rotate coalescing) are those of the shared `GestureRecognizer`; see its class comment.
