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
- Un-diverted Back produced **no** native XButton1 while the owner held it (owner confirmed). Back was re-diverted.
- `remapForeignInjected: true` turned Options+'s instant Back click into the gesture click slot (stray Enter).

## Status and next step (owner decision 2026-12-04 06:36 UTC)
- Lift gestures are **unresolved**. Keep Options+ behaviour; no Options+ setting changes, no control release, no further live
  checks, no experimental mouse build installed until the design is reviewed.
- Accepted: app install, icon, Settings page, close behaviour.
- Owner profile: keyboard/mouse layer disabled, `releaseFromLogitech` removed (private repo `private/input-layer`).
- **Stage A feasibility verified (E9):** `InputProbe listen B031 0053` reads Back's diverted DOWN/UP and raw-XY reports
  read-only alongside Options+. Check the raw-XY outlier (E10) first.
- **Stage A built (owner said go):** `HidppDivertedListener` + `DeviceGestureRecognizer`, input.json `deviceGestures`, layer
  on/off remembered in app settings (starts off). Owner must set Options+ Back slots to "Do nothing" before turning it on.
- Earlier next step (done): review `v3/docs/LIFT_GESTURE_ASSESSMENT.md` (HID++ listen-only Stage A). Only after approval: implement
  `LiftGestureSource` reading 0x1B04 diverted-button and raw-XY events from the shared FF43 collection, feeding `RemapEngine`.

- **Stage A verified by the owner** (gestures worked, 2026-12-04 08:17 UTC). **Stage B routing built** (`ControlClaimService`,
  `deviceGestures[].route`, default true); exercising it needs Options+ not running, which is the queued stop mode below.

## Queued next item (owner request 2026-12-04, not started)
After the Lift gesture reader is confirmed working in real use: add an owner-confirmed action in Logi Cool J to stop the Logitech
processes (Options+ agent, LogiPluginService) and keep them from restarting. Reason: the Dialpad sleeps, then reconnects to
LogiPluginService on wake. This overrides the "never stop Logitech services" rule **only** through an explicit owner
confirmation prompt (stating that Logitech-dependent keyboard/mouse presets stop), with a clear, one-click restore path
(restart services/processes, restore their startup state) and a status line showing which mode is active. Never automatic.
- Processes: `logioptionsplus`, `logioptionsplus_agent`, `logioptionsplus_appbroker`, `LogiPluginService`, `LogiPluginServiceExt`,
  `LogiPluginServiceTool`. The agent restarts the plugin service within about 30 s, so it must be stopped too.
- Shape: Exclusive Mode style (D20). Owner confirms; Logi Cool J keeps them closed while the mode is active; Hand Back restores them
  (and their startup state). Experience Lab is separately adding Dialpad auto-reconnect after Bluetooth sleep.
- Note: with Options+ stopped, nothing diverts the Lift Back button, so the Stage A listener sees nothing; this mode needs
  Stage B (Logi Cool J diverts Back + raw XY itself, restores on exit) for Lift gestures to keep working.

## Rules that matter here
- Build with `--disable-build-servers -nodeReuse:false`, then `dotnet build-server shutdown`.
- Owner installs run from a normal PowerShell window: `v3/tools/Install-LogiCoolJ-App.ps1` (the Claude desktop app redirects AppData).
- Never stop/kill Logitech services; never write persistent device settings; Creative Console path is separate.
- Do not log ordinary typing in diagnostics; the watch probe prints keys, so run it only during a deliberate test.
