# Logi Cool J v3 (v1 release)

Logi Cool J v1 is a local-first control surface for the Logitech MX Creative Keypad and Dialpad. It talks to the devices directly, shows detail on a desktop Dashboard, and keeps the hardware for fast, glanceable actions.

Status: implemented and tested with the simulator and synthetic data. Physical (real device) tests are still owed by the owner; see `docs/V1_OWNER_CHECKLIST.md`. The v2 Logitech plugin and Options+ stay installed as the fallback.

## What v1 is

One desktop process (`LogiCoolJ.Host`) with a Hardware Service, a Runtime and a loopback Dashboard API. Four experiences run on the same foundations:

1. **MasterShell**: a copied command is staged (never run on capture), reviewed on the Dashboard, approved against an exact fingerprint (command, shell, directory, project, target), run in a runtime-owned child process with bounded output, then copied or returned to its source.
2. **Ready Workspace**: open a registered project's windows and files once, reuse verified existing windows, report partial success.
3. **Completion Catcher**: Claude Code hooks write metadata-only event files to an inbox; the runtime raises a hardware alert without taking focus, and a deliberate Return takes you back to the work.
4. **Text Forge**: deterministic, offline text templates that keep the original. AI rewrite adapters exist but are disabled; v1 has no outbound route.

Decisions: `docs/V1_ARCHITECTURE_LOCK.md` (D1 to D17). Overview: `docs/V1_ARCHITECTURE.md`.

## Layout

- `apps/host`: WPF window holding one WebView2, tray icon, loopback API, composition root.
- `apps/hook-relay`: tiny exe that turns a Claude Code hook event into one inbox file.
- `apps/dashboard`: Vite + Preact + TypeScript UI.
- `services/hardware`: direct HID adapters, gestures, render queue, simulator, test suites.
- `services/runtime`: library, context, staging, execution, workspace, completion, Text Forge, privacy, diagnostics.
- `packages/contracts`, `packages/ui`: shared contracts and web UI types.
- `cartridges/examples`, `local.example`: synthetic examples only.
- `docs`: architecture, privacy boundary, decisions, handoffs.

## Build, test, run

Requires the .NET 8 SDK (Windows) and Node.js for the Dashboard.

```powershell
# build everything
dotnet build v3\LogiCoolJ.V3.sln

# build the Dashboard (the host copies dist next to the exe at build time, so build this first)
Set-Location v3\apps\dashboard; npm ci; npm run build; Set-Location ..\..\..

# default tests: simulator and synthetic fixtures only, never opens a device
dotnet test v3\LogiCoolJ.V3.sln

# optional Dashboard smoke test (Playwright, installed Edge)
Set-Location v3\apps\dashboard; npm run test:smoke
```

Hardware suite (opt-in, real devices). Close Options+ first and reopen it afterwards:

```powershell
$env:LOGICOOLJ_HARDWARE_TESTS = '1'
dotnet test v3\services\hardware\LogiCoolJ.Hardware.HardwareTests\LogiCoolJ.Hardware.HardwareTests.csproj
Remove-Item Env:LOGICOOLJ_HARDWARE_TESTS
```

Run the host:

```powershell
dotnet run --project v3\apps\host\LogiCoolJ.Host -- [options]
```

| Mode | Behaviour |
|---|---|
| (default) Auto | Uses the real devices only when a device is present and no Logitech software is running; otherwise the simulator. Logi Cool J never stops Logitech processes. |
| `--simulator` | Simulator only. Safe on any machine. |
| `--direct` | Claim the devices directly even while Logitech software runs. Use only when you mean it. |

Other options (mostly for tests): `--headless --port N --token T` (API only), `--dashboard-dir PATH`, `--serve-dashboard`, `--import-profile` (writes library candidates and a proposed bindings file into the profile; no tiles are created).

In the Dashboard or tray menu: **Take over** claims the devices (refused while Logitech software runs; close Options+ yourself first). **Hand back to Logitech** releases the devices so Options+ can reclaim them. The host also releases devices on exit. Only one host runs per data root; a second launch just shows the first.

## Data root

Everything the host creates lives outside the Git checkout, in `%LOCALAPPDATA%\LogiCoolJ\` (override with `LOGICOOLJ_HOME`):

`profile`, `runtime`, `history`, `logs`, `cache`, `diagnostics`, `inbox` (including `completion`), `state`, `staging`, `bin` (hook relay).

Profile files are human-editable JSON (see `local.example/README.md`). History and events are append-only JSONL. There is no database. If a packaged app (for example a desktop app installed as MSIX) starts the host or a script, Windows may redirect `%LOCALAPPDATA%` writes into that app's private folder; run setup and the host from a normal PowerShell window or the Start menu.

## Privacy boundary

The public tree holds code, contracts and synthetic examples. The owner profile (paths, projects, actions, bindings, hardware assignments, routing policy) lives in a separate private repository and is installed into the data root. Secrets are never stored by Logi Cool J. The hook relay records correlation metadata only, never message, prompt, transcript or command text. Text classified sensitive or uncertain stays local or is redacted; outbound routes are disabled in v1. See `docs/PRIVACY_BOUNDARY.md`.

## High Templar integration

Logi Cool J can drive the High Templar dictation app (record, mode, recent transcripts, transform, copy, insert, open) from the Keypad and Dialpad through a versioned contract. The transport is not chosen yet, so the default shows High Templar as unavailable; a `high-templar.*` page is in the example profile. Transcript text is never logged or persisted. See `docs/HIGH_TEMPLAR_INTEGRATION.md`.

## Logitech fallback

The v2 plugin and Options+ remain installed. Use **Hand back to Logitech**, or quit the host, then reopen Options+. Direct use with Options+ running at the same time is not supported or proven.

## Known limits

Sleep/wake re-acquire is not yet proven on real hardware. Full-canvas LCD updates are limited by the device (about 1 frame in 10 to 20 misses its acknowledgement and costs a timeout). Details: `services/hardware/README.md`.

## Install the desktop app (daily use)

From a normal PowerShell window (not from inside a packaged app such as the Claude desktop app):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\v3\tools\Install-LogiCoolJ-App.ps1
```

It builds the Dashboard, publishes the host to `%LOCALAPPDATA%\LogiCoolJ\app` (an older install is renamed, never deleted), adds a Start Menu shortcut "Logi Cool J" and starts the app. It does not touch the profile, the hook relay or any data folder. Re-run it after pulling updates (quit the app from its tray icon first).
