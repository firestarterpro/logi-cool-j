# V1 Architecture Lock

Status: LOCKED for v1 (director decision, 2026-12-03)
Inputs: `ACTION_LIBRARY_ARCHITECTURE.md` (locked 2026-12-01), `V1_ARCHITECTURE.md`, `PRIVACY_BOUNDARY.md`, the experience direction (2026-12-03), private Phase 2 census and private Phase 4 direct-hardware evidence, and the owner's round-1 decisions (2026-12-03).

This document closes the "explicit non-decisions" left open by the Action Library lock for v1 only. Later versions may revisit them through a new decision record.

## Decisions

| # | Decision | Choice | Why |
|---|---|---|---|
| D1 | Runtime stack | .NET 8 (C#) for hardware, runtime, Windows integration, process and window handling | Owner decision 1a. Reuses v2 Core logic, one Windows toolchain, direct Win32/HID access via P/Invoke. |
| D2 | Process model | One desktop process `LogiCoolJ.Host` hosting the Hardware Service, the Runtime and a loopback Dashboard API | One thing to start, stop and recover in v1. The API boundary keeps the UI decoupled so a separate service process remains possible later. |
| D3 | Dashboard host | WPF window whose entire client area is one `Microsoft.Web.WebView2.Wpf.WebView2` control. No WPF elements overlap the WebView2 area. Tray icon via WinForms `NotifyIcon`. | WebView2 is an HWND-hosted control: WPF content cannot be layered over it (airspace). Keeping all chrome in the web surface avoids the issue entirely. |
| D4 | UI / runtime boundary | Loopback HTTP + one WebSocket on `127.0.0.1`, random port, per-launch bearer token injected into the WebView2 page, Origin check | The Dashboard is testable in a normal browser and Playwright with a synthetic runtime; no `postMessage` coupling between hardware code and presentation. |
| D5 | Dashboard tech | TypeScript + Preact, built by Vite into static files served by WebView2 virtual host mapping (`https://dashboard.logicoolj.local/`) | Small, fast, no server-side rendering. Built output is a host input, not a runtime dependency on Node. |
| D6 | Persistence | Human-editable JSON for the profile; append-only JSONL for history, events and diagnostics; one JSON file per staging transaction. No database in v1. | Inspectable, diffable, easy to back up and to recover by hand. SQLite can come later behind the same stores. |
| D7 | Runtime data root | `%LOCALAPPDATA%\LogiCoolJ\` with `profile`, `runtime`, `history`, `logs`, `cache`, `diagnostics`, `inbox`, `state`, `staging` | Owner brief §12. Nothing runtime-generated lives in a Git checkout. |
| D8 | Private profile source | A separate private repository holds the owner profile; the host reads the profile from `%LOCALAPPDATA%\LogiCoolJ\profile` (a copy or junction chosen by the owner) | Owner decision 2a. The public repo never needs owner data to build or test. |
| D9 | Library model | Census `action` / `recipe` records are catalogue metadata. Execution is a separate `ActionBinding` (handler kind + typed parameters). | Keeps action identity stable while implementations move between providers (Action Library acceptance criterion 3). |
| D10 | Hardware boundary | `IHardwareService` raises raw input and recognized gestures and accepts generation-numbered render batches. A simulator implements the same interface. | Phase 4 adapter guidance: stable input events with monotonic time and signed delta, per-connection gesture state, coalesced newest-generation paint. |
| D11 | Execution | Commands run in a runtime-owned child process (`powershell.exe` 5.1 by default, `pwsh` only when explicitly required) with `-NoProfile -NonInteractive`, a working directory, a timeout, a cancel path and a bounded output capture. "Open in terminal" prepares a terminal in the directory and puts the command on the clipboard; it never types or dispatches it. | Bounded capture and Copy Result need owned output; terminals cannot be safely driven. |
| D12 | Approval | An approval is bound to a SHA-256 fingerprint of command text, shell, working directory, project, return target and staging revision, and expires (default 10 minutes). Any change produces a new fingerprint and voids it. | Owner brief §7: edit, target, shell, project change or stale staging invalidates approval. |
| D13 | Immediate execution | Only `Routine` bindings from the profile allowlist: fixed script path, typed parameters, `risk: read`, verified target. Classification never upgrades a copied command. | Owner brief §7 MasterShell rules. |
| D14 | Completion source | Claude Code hooks (documented) write one JSON event file into `%LOCALAPPDATA%\LogiCoolJ\inbox\completion\` through a tiny relay (`LogiCoolJ.HookRelay.exe`); the runtime watches and ingests the inbox. | Events survive a stopped host, no network listener is exposed to tools, other tools add their own relays later. |
| D15 | Privacy routing | Every text payload leaving the runtime carries a `PrivacyRoute` (`local`, `local-redacted`, `outbound-reviewed`, `blocked`). Text classified sensitive or uncertain defaults to local or redacted. Outbound requires an explicit owner action showing payload and destination. v1 ships with no outbound AI route enabled. | Confidential Text Route rule. |
| D16 | Secrets | Never stored by Logi Cool J. A provider that needs one asks the credential-authority adapter (`ISecretBroker`) at call time; values are never logged, rendered, persisted in staging or put in prompts. | Owner brief §12. |
| D17 | Logitech fallback | v2 plugin and Options+ stay installed. The host releases device handles on exit and on a "Hand back to Logitech" action, so Options+ can reclaim devices. | Phase 4 proved clean release and Options+ recovery. |

## Component map

```
v3/
  LogiCoolJ.V3.sln
  packages/contracts/LogiCoolJ.Contracts     records + interfaces only (this lock)
  services/hardware/LogiCoolJ.Hardware       direct HID adapters, gestures, render queue
  services/hardware/LogiCoolJ.Hardware.Simulator
  services/runtime/LogiCoolJ.Runtime         library, context, staging, execution, events, transforms, providers
  apps/host/LogiCoolJ.Host                   WPF + WebView2 shell, tray, loopback API, composition root
  apps/hook-relay/LogiCoolJ.HookRelay        stdin JSON -> inbox file
  apps/dashboard                             Vite + Preact + TS web UI
  packages/ui                                shared web UI primitives
  cartridges/examples                        synthetic cartridges
  local.example                              synthetic profile
  tests/                                     *.Tests (default) and *.HardwareTests (opt-in)
```

## Shared foundations and owners

| Foundation | Lives in | Contract |
|---|---|---|
| Hardware Service, Simulator | hardware | `Hardware/HardwareContracts.cs` |
| Hardware Projection | runtime | `Hardware/ProjectionContracts.cs` |
| Action and Recipe Engine | runtime | `Library/*.cs`, `Runtime/InvocationContracts.cs` |
| Context Snapshot, Clipboard Snapshot, Project Resolver, Window and Source Resolver, Return Target | runtime | `Runtime/ContextContracts.cs` |
| Privacy Router | runtime | `Runtime/PrivacyContracts.cs` |
| Staging Transaction, Approval and Execution Boundary, Result Capture | runtime | `Runtime/StagingContracts.cs` |
| Workspace Manager | runtime | `Runtime/WorkspaceContracts.cs` |
| Completion/Event Engine | runtime | `Runtime/EventContracts.cs` |
| Transformation Engine | runtime | `Runtime/TransformContracts.cs` |
| Provider Adapters, Provider Health | runtime | `Runtime/ProviderContracts.cs` |
| Diagnostics and Recovery | runtime + host | `Runtime/DiagnosticsContracts.cs` |
| Dashboard API | host | `Api/DashboardApi.cs` |

Contract changes go through the director. Implementations may add internal types freely.

## Hardware interaction conventions (v1 defaults, owner may remap)

- Keypad: 3x3 LCD grid. Pinned controls keep fixed positions. A designated suggestion slot may change with context; pinned slots never reshuffle.
- Page keys: previous/next view. Page-key chord: Home.
- Hold on a tile: show its detail on the Dashboard (no execution). Hold-and-repeat only for reversible navigation.
- Dialpad: large dial moves selection, roller changes scope/detail, buttons = Choose, Back, Dashboard, Hand-off/Alert ack (owner may remap).
- Rotation never commits a consequential action. Run requires an explicit Choose on a staged item whose approval fingerprint is current.
- Keycap-edge color is a secondary cue only: current, stale, offline, waiting, completed, needs review.

## Experience flows (all on the shared foundations)

- **MasterShell**: `ContextSnapshot` -> `StagingTransaction` (inert) -> Dashboard review + hardware state -> `ApprovalGrant` bound to fingerprint -> `ExecutionRequest` -> `ResultCapture` -> Copy Result / Return to Source.
- **Ready Workspace**: `WorkspaceIntent` -> resolve once -> parallel `WorkspaceItem` preparation with reuse checks -> `WorkspaceReport` with partial success.
- **Completion Catcher**: inbox `CompletionEvent` -> dedupe key -> correlate (project, session, window) -> hardware alert without focus change -> deliberate Return.
- **Text Forge**: `ClipboardSnapshot` or selection -> `TransformRequest` with `PrivacyRoute` -> deterministic template -> `TransformResult` keeping the original.

## Testing boundary

- `*.Tests` projects run by default with the simulator and synthetic fixtures only.
- `*.HardwareTests` projects need `LOGICOOLJ_HARDWARE_TESTS=1` and real devices; every test states its rollback (release handles, reopen Options+).
- No GitHub Actions. Tests run locally at stopping points.

## Addendum 2026-12-04: two hardware modes (owner decision)

Owner test: the owner's keyboard and mouse presets depend on Logi Plugin Service, and Options+ restarts that service within about 30 seconds. Stopping Logitech services is therefore not acceptable for ordinary use.

| # | Decision | Choice | Why |
|---|---|---|---|
| D18 | Daily Mode (default) | **Plugin Bridge**: the existing v2 Logitech plugin, running inside Logi Plugin Service, gains bridge actions for the 9 Keypad tiles, the Dialpad dial, roller and buttons. It forwards input to the host and shows the tile images the host renders. `BridgeHardwareService` implements `IHardwareService` on the host side, so MasterShell, Ready Workspace, Completion Catcher and Text Forge run unchanged. Options+ and the plugin service keep running; keyboard and mouse presets keep working. | Reuses the proven, owner-verified SDK route; no second authority over the devices during daily use. |
| D19 | Bridge transport | A per-user named pipe (`LogiCoolJ.Bridge.<user SID>`, current-user-only ACL), host = server, plugin = client, newline-delimited JSON with a protocol version. The plugin reconnects with backoff and shows a clear "Logi Cool J offline" tile when the host is not running; it never blocks the plugin service. | Local only, no listener reachable from other users or the network, survives either side restarting. |
| D20 | Exclusive Mode | The direct HID service stays for intentional sessions (Experience Lab, advanced visuals). Entering it is owner initiated, explains that Logitech-dependent keyboard/mouse presets may stop, verifies Logitech has released the devices, uses the existing take-over/restore path, shows a prominent Hand Back, and returns to Daily Mode after release or failure. | Different purposes, not a failed experiment: Exclusive Mode exposes capabilities the SDK surface does not. |
| D21 | Shared LCD access | Diagnostic only (`LOGICOOLJ_LOGITECH_MODE=keep-options`). Never the production ownership model unless sustained testing proves display ownership, event routing and recovery are deterministic. | Two writers to one display and one input stream is not deterministic. |

The capability difference between the modes is documented in `HARDWARE_MODES.md`. The Dashboard always shows the current mode, who owns the devices, and the capabilities available in that mode.

## Addendum 2026-12-04 (later): first-party keyboard and mouse layer (director decision)

Evidence: a read-only HID++ inventory of the owner's MX Keys and Lift (private repo, `evidence/input-layer-2026-12-04/`) showed
Options+ implements the owner's keyboard/mouse customisations by diverting controls on the device with `REPROG_CONTROLS_V4`
(the Lift's buttons with raw-XY capture for gestures; the MX Keys F-row and special keys). Details: `INPUT_LAYER.md`.

| # | Decision | Choice | Why |
|---|---|---|---|
| D22 | MX Keys path | Windows low-level keyboard hook + `SendInput`, in-process on a dedicated hook thread, controls migrated one by one off Options+. | Once Options+ stops diverting a key it reaches Windows as an ordinary key or consumer usage the hook can see and consume. No device writes, nothing to restore if Logi Cool J dies. Rust/native service rejected: the existing C# host solves it. |
| D23 | Lift path | Same hook: a gesture button freezes the pointer while held and resolves click/up/down/left/right to actions. | Reproduces the owner's gesture-button vocabulary without device writes. HID++ raw-XY diversion is the alternative; it leaves a dead button if the process dies and doubles actions while Options+ also listens, so it is kept as a later, opt-in source. |
| D24 | Action path | Triggers name action ids and go through `ActionInvoker` (`InvocationSource.Keyboard`/`Mouse`); keystroke output is the `input.keys` built-in. Config is `input.json` in the existing profile. | One action system and one profile authority. |
| D25 | Safety | Off by default; kill chord, tray, API, disable file, env var, quit; own-injection tag; held-state release on sleep/lock/disable. | The layer controls the primary keyboard and mouse. |
| D26 | Creative Console | Unchanged (D10, D17-D21). The input layer never opens the Keypad or Dialpad. | Different transport and purpose. |
| D27 | HID++ divert source | Designed, not enabled. Needed only for controls Windows cannot see or consume (for example a Lock key that sends Win+L). | Device writes and Options+ conflict need an explicit owner choice. |

## Addendum 2026-12-04 (evening): Lift gestures unresolved

| # | Decision | Choice | Why |
|---|---|---|---|
| D28 | Lift gesture path | D23 (Windows hook gesture button) does **not** work while Options+ manages the Lift; `releaseFromLogitech` is withdrawn. Next proposal: HID++ listen-only gesture source (Stage A), self-divert only once Options+ is gone (Stage B). Not implemented; awaiting review. | Evidence E1-E8 in `LIFT_GESTURE_ASSESSMENT.md`. Owner decision: keep Options+ behaviour, no further live checks until reviewed. |

## Addendum 2026-12-04 (night): High Templar integration

| # | Decision | Choice | Why |
|---|---|---|---|
| D29 | High Templar consumer | Logi Cool J consumes the High Templar contract (v1.0) through `IHighTemplarClient` over a transport-agnostic `IHighTemplarTransport` seam; `high-templar.*` built-ins map 1:1 to the contract commands. The default transport is always unavailable until High Templar's transport spike decides the mechanism. High Templar owns dictation, transcripts and insertion; Logi Cool J owns inputs, feedback and presentation. Insert needs a deliberate press and never follows rotation; transcript text is never logged or persisted. | Keeps the two apps decoupled and honest about availability. See `HIGH_TEMPLAR_INTEGRATION.md`. |
| D30 | Reversibility and test policy | Four tiers (runtime, recoverable configuration, Windows/system with snapshot-mutate-readback-restore, undocumented firmware read-only). Physical tests are the last-mile oracle; PR 11 merges on one short real MasterShell workflow plus Hand Back. Big-dial press is not required. | Owner direction 2026-12-04. See `REVERSIBILITY_AND_TEST_POLICY.md`. |
| D31 | Take over means claimed | Take over never succeeds on mode alone: "Already in direct mode" requires a Claimed device; a direct service with zero claims runs one claim pass now (`IDiscoverableHardware.DiscoverNowAsync`). The only wait is at most ~6 s for Logitech processes still visible right after the owner's close, then one claim; no blind retries. The result carries ok=false when nothing is claimed, plus a non-sensitive discovery report (also `GET /api/hardware/discovery`; no paths or serials) and a `hardware.takeover` diagnostics entry. | Owner Gate run 2026-12-05: a no-op takeover left the Keypad unclaimed for about a minute and hid why the Dialpad never appeared. Refines D17. |
| D32 | Reversible settings engine | One generic `SettingsEngine` over `IReversibleSetting`: refuse Tier 4 with no write; read, persist the FIRST original to a JSON snapshot (atomic, survives restart, never overwritten until Restore succeeds), write, read back, validate, and on any failure or exception write the original back and read back again (Applied / RolledBack / RollbackFailed). Restore clears the snapshot only on a validated readback; RestoreAll is the crash-recovery and Hand Back path. First Tier 3 family: Windows power (USB selective suspend AC/DC, per-Logitech-device allow-turn-off) behind `ISystemPowerBackend`; tests use fakes only. | D30 requires snapshot, mutate, readback, validate, restore for Tier 3. See `DEVICES_SETTINGS_ENGINE.md`. |
| D33 | Lift Daily Mode divert | `ControlClaimService` routes every `deviceGestures` control: click-only entries are diverted without raw XY, gesture entries with raw XY; re-diverted after wake/reconnect (`Reapplied`). `onlyWhenLogitechClosed` leaves the control (no divert, no action) to Options+ while `logioptionsplus_agent` runs and writes back what it found when the agent returns. Tier 1, non-persistent. `LIFT_GESTURE_ASSESSMENT.md` "Daily Mode divert". |
| D34 | Wheel with Logitech closed | The Logitech-closed release also clears the LOWRES_WHEEL (0x2130) HID++ divert Options+ leaves behind, re-checked every pass, original handed back on Hand Back. `InputProbe wheel <pid> [native|hidpp]`. Tier 1. |
| D35 | Keys & Buttons editor | Every Lift button and every divertable MX Keys key is bound from the dashboard, with no second engine: HID++ controls are `deviceGestures` entries (`route` true, `onlyWhenLogitechClosed` true by default; keyboard CIDs use the same listener, recognizer and claim path), Windows-visible keys and chords are `InputBinding`s. The host reads the control list live with read-only getters (`IControlInventory`) and writes the whole profile through `GET/PUT /api/input/profile`: validated (an edit that adds a problem is refused), atomic, previous file kept as `input.json.bak-<time>` (never deleted), then the input layer, listener and claim service are rebuilt in place (`DeviceGestureRuntime.RebuildAsync`). `POST /api/input/profile/restore` is the undo. Tier 1/2 (runtime divert, recoverable configuration). `INPUT_LAYER.md` "Keys & Buttons editor". |
