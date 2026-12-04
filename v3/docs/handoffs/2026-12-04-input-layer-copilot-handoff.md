# Handoff 2026-12-04: keyboard/mouse input layer (for Copilot or the next agent)

Branch: `v1/integration` (draft PR #11). Owner-specific config and device evidence live in the private repo
(`private/input-layer` branch), never here. Read first: `v3/docs/INPUT_LAYER.md`, decisions D22-D27 in `V1_ARCHITECTURE_LOCK.md`.

## What exists (verified by build + tests)
- `services/input/LogiCoolJ.Input`: pure `RemapEngine` (bindings, chords, momentary layers, gesture buttons, kill chord
  Ctrl+Alt+Shift+Pause, conflict issues, own-injection tag), Windows low-level hooks on a dedicated thread, tagged `SendInput`
  injector (keys, mouse buttons, Unicode text), `InputLayerService` (sleep/lock release, reload). 137 tests.
- Host: `input.keys` / `input.text` built-ins, tray toggle, `GET /api/input/status`, `POST /api/input/enabled`,
  Dashboard **Settings** page (layer status + Close to tray), close button quits unless Close to tray is on (then asks),
  app icon `apps/host/LogiCoolJ.Host/Assets/logicoolj.ico` (exe, Start menu shortcut, tray).
- `services/hardware/.../ControlReleaseService.cs`: un-diverts listed HID++ controls while the layer is on (`releaseFromLogitech`
  in input.json), hands them back when it turns off. 4 tests with a fake mouse.
- `tools/LogiCoolJ.InputProbe`: `inventory` (read-only HID++), `watch N` (passive, timestamped), `undivert`/`redivert` (explicit tests).

## What was learned on the owner's desk (verified 2026-12-04)
- Options+ implements keyboard/mouse customisation by diverting controls (HID++ 0x1B04). Setting a button to its default in
  Options+ does **not** release it; Options+ re-injects it as an instant down+up (1 ms apart) on release, so a hold never
  reaches Windows. Options+ also re-injects wheel scrolling, and its keystroke actions arrive without the injected flag.
- Un-diverting the Lift's Back button (CID 0x0053) stuck for 5+ minutes with Options+ running.
- **Open:** after un-diverting, a check saw no native XButton1 from Back. Either the owner did not press it during the check,
  or the Lift sends nothing natively for an un-diverted Back over Bluetooth. Back was re-diverted (Options+ works again).

## Next step (decide from the open question)
- If native XButton1 arrives once un-diverted: enable `releaseFromLogitech` for B031/0053 in the private input.json; gestures work.
- If not: implement an HID++ gesture source. Keep Back diverted, set Options+ Back to "Do nothing", read the diverted-button
  notification (feature 0x1B04 event, held CIDs) from the shared FF43 collection for press/release timing, use the existing
  low-level mouse hook for movement and to freeze the pointer while held. Feed `RemapEngine` the same Down/Up/Move events
  (a new `InputEvent` source flag, not a second engine).

## Rules that matter here
- Build with `--disable-build-servers -nodeReuse:false`, then `dotnet build-server shutdown`.
- Owner installs run from a normal PowerShell window: `v3/tools/Install-LogiCoolJ-App.ps1` (the Claude desktop app redirects AppData).
- Never stop/kill Logitech services; never write persistent device settings; Creative Console path is separate.
- Do not log ordinary typing in diagnostics; the watch probe prints keys, so run it only during a deliberate test.
