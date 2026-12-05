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

## Logitech closed mode (built 2026-12-04; owner check passed 08:45 UTC: gesture copied while closed, Hand Back restored Logitech)
- `LogitechQuietMode` (hardware/Adapters): owner-started only, behind a desktop confirmation that lists what stops. Ends and keeps
  ending `logioptionsplus_agent`, `logioptionsplus_appbroker`, `logioptionsplus`, `LogiPluginService`, `LogiPluginServiceExt`,
  `LogiPluginServiceTool` (1 s sweep; the agent restarts the plugin service, the updater service may restart the agent). Never
  touches Windows services, startup entries, files or Options+ settings. Hand Back / quit / next start after a crash
  (`state\logitech-closed.flag`) launches the agent again. Processes Windows refuses to close are reported, not escalated.
- While closed, `ControlReleaseService` ("everything except" form) returns every control Options+ had diverted on connected
  Logitech keyboards/mice to its built-in behaviour, except controls Logi Cool J routes (Lift Back). Hand Back puts the diverts
  back before Options+ restarts.
- Entry points: tray "Close Logitech and keep it closed…", Dashboard Settings card, `POST /api/logitech/closed {closed}` (closing
  always shows the desktop confirmation; the API cannot skip it).
- Overrides the "never stop Logitech services" rule only through that owner confirmation.
- Open hardware question for the single owner check: with Logitech closed, Lift Back gestures through Logi Cool J (Stage B) and
  whether released controls deliver their built-in behaviour (E7 suggests the Lift Back did not while Options+ ran).

## Rules that matter here
- Build with `--disable-build-servers -nodeReuse:false`, then `dotnet build-server shutdown`.
- Owner installs run from a normal PowerShell window: `v3/tools/Install-LogiCoolJ-App.ps1` (the Claude desktop app redirects AppData).
- Never stop/kill Logitech services; never write persistent device settings; Creative Console path is separate.
- Do not log ordinary typing in diagnostics; the watch probe prints keys, so run it only during a deliberate test.
