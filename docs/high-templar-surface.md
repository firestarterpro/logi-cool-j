# High Templar surface on the MX Creative Console (Phase 6, Logi Cool J side)

Date: 2026-12-05. Implements `docs/briefs/2026-12-05-high-templar-extension-brief.md` against High Templar's contract `docs/contracts/logi-surface-v1.md` (the contract wins on conflicts).

## What is built

| Brief item | Where | State |
|---|---|---|
| 1 Pipe client: hello with metrics, major check, capabilities, subscriptions, reconnect 0.5 to 5 s + jitter, ping every 5 s with 3 misses, offline and needs-update tiles | `v2/src/LogiCoolJ.Surface/SurfaceClient.cs`, `Wire.cs`, `Transport.cs` | built, tested, spiked against the real engine |
| 2 Five page manifests (Modes, Takes, Storm Lens, Selected Text, Session) as data | `v2/src/LogiCoolJ.Surface/Pages.cs` | built, tested on the simulator |
| 3 Tile renderer (text, glyph state, selection, cues, progress), generic display names | `Tiles.cs` (faces), `v2/src/LogiCoolJPlugin/HighTemplar/FaceRenderer.cs` (bitmaps) | built; bitmap look is for the Fable pass |
| 4 Toast overlay on the centre tile for `ttlMs`, errors stay until the next press | `SurfaceClient.OnEvent`, `SurfaceController.Face` | built, tested |
| 5 Dial quantizer, 1 step per 3 ticks, resets on pause or reverse | `Tiles.cs` `DialQuantizer` | built, tested |
| 6 Controls: dynamic folder with no navigation area; dial press optional; Dialpad button A is the fallback for every dial-press action; roller pages Grid Lens; Extend only with `selection.range` | `HighTemplarFolder.cs`, `HighTemplarActions.cs` | builds and packs (`logiplugintool verify` OK); needs the hardware checks below |

The plugin offers two ways in, so neither hardware risk blocks use:
- **High Templar folder** (dynamic folder): 9 keys, dial and roller rotate actions, dial-press action, and `[HT-probe]` log lines with control ids for the hardware checks.
- **Profile actions** that work without the folder: `High Templar key 1..9` (live images), `High Templar button A..D`, direct page keys, `High Templar dial` (its reset also counts as a dial press) and `High Templar roller`. If the folder closes on an app switch (hardware check 2), put the nine keys on a global profile page instead.

Button roles (spec section 2): A = dial-press action of the page (Record, open take in Storm Lens, open selection, ...), B = Home (Modes), C = Extend toggle when `selection.range` is offered, otherwise open the current context in High Templar, D = next page. Exact physical assignments are owner mappings and live in `logi-cool-j-private`.

## Privacy (contract section 9)

- Transcript text is only in memory (`SurfaceModel.Lens`, `Takes`), is cleared on disconnect, is drawn into bitmaps only, and is never written to disk.
- Display names are generic (`SurfaceNames`). All client logging goes through `SafeLog`, which accepts only kind, name, id, correlation, size and latency and strips anything that is not a short token.
- The client never sends transcript text: intents carry ids, deltas and mode ids only (checked by a test that scans the wire).
- Tests and the spike use synthetic text with a marker string and scan every log line for it.

## Verification

- `dotnet test v2/LogiCoolJ.sln`: 14 surface tests pass (pages, intents, quantizer, wrap, toast, stale selection, reconnect after restart, 3 missed pings as after sleep, version mismatch, log privacy scan, real named pipe restart). One older Core test (`RealLayoutPlansEveryKey`) fails on master already: it expects a stacks-attacks path in `keys.yaml`; not touched here.
- Transport spike against the real High Templar engine: 30 of 31 checks pass, see `reports/2026-12-05-high-templar-transport-spike.md`. Run: `dotnet run --project v2/tools/HighTemplarSpike`.
- Demo server for hardware checks (real engine, production pipe name, synthetic demo take): `dotnet run --project v2/tools/HighTemplarSpike -- --serve`.

## Contract gaps found (High Templar side; reported, not edited)

| # | Gap | Effect on the console | Suggested fix |
|---|---|---|---|
| G1 | `view.subscribe` for `session`, `modes`, `takes`, `usage`, `service` answers `ok` with no snapshot and no later `view.changed`; the contract lists their fields but not their JSON shapes. | Modes shows default mode names with no active highlight, Takes is empty, Session shows dashes. Storm Lens and Selected Text work fully. | Publish snapshots and changes for these views; add body shapes to the contract. The shapes this client reads are below. |
| G2 | The surface server is not started by the app yet (only tests use `SurfacePipeServer`). | The console shows "High Templar offline" against the real app. | Host `SurfacePipeServer(NameFor(user SID))` in the app and call `NotifyChangedAsync` when the active text changes. |
| G3 | `selection.transform` is `{mode}` in the contract; the endpoint reads `instruction`. | Retransform from the keypad sends a mode id the endpoint ignores. | Accept `mode` (and map it to an instruction server-side). |
| G4 | The pipe-name hash (SHA-256 of the SID string, first 16 hex, lower case) is only in code. | None today; the client copies it and the spike confirms both sides agree. | State it in contract section 2. |
| G5 | The spec puts the privacy-blank toggle on Session, but there is no intent for it. | Session's dial press / button A sends `privacy.toggle`, which answers `unsupported` (shown as a toast). | Add an intent (minor version) or drop it from the spec. |
| G6 | Nothing emits `toast`, `failure`, `service.stopping` or `insertion.result` yet except selection copy/insert. | Only local toasts (e.g. "SELECT TEXT", "NO TAKE") and the offline tile appear. | Emit them from the app. |
| G7 | `hello.intents` lists only the endpoint's own intents, not host intents such as `record.toggle`. | The client cannot gate on it, so it sends and shows `unsupported` if refused. | List every offered intent. |

Client-assumed view shapes (tolerant readers, unknown fields ignored): `modes {active, armed?, items:[{id,label,glyph,color,tier}]}`, `takes {items:[{id,slot,captured(ISO),mode,transform,insertion,target,preview}]}`, `session {state,mode,armed?,target,provider,pack,clipboard,insertion,failure?,privacyBlank,take}`, `usage {capPercent,status}`.

## Capability-gated, not release-blocking

- Range Lens and the Extend control: shown only when `selection.range` is offered (the real engine offers it).
- Pack cycling: only with `pack.set` (not offered; the Pack tile is display-only and opens High Templar).
- Focus Lens (`lens.focus`): not built; reserved for the Fable phase.
- Dial press: optional; button A always does the same thing.
- Highlight: sends `selection.highlight`; High Templar answers `unavailable` until Command Center supports it.

## Hardware checks still needed (physical, owner)

Setup once (about 2 min): install with `v2\Install-Plugin.ps1`, start the demo server (`-- --serve`), open Options+ and put the **High Templar** folder on a keypad key, `High Templar dial` on the big dial and `High Templar roller` on the roller, and `High Templar button A..D` on the four Dialpad buttons. The plugin log is `%LOCALAPPDATA%\Logi\LogiPluginService\Logs\plugin_logs\LogiCoolJ.log`.

1. Dial press (30 s): open the folder, press the big dial. Pass if the Record tile toggles or the log shows `[HT-probe] dial press`.
2. Folder persistence (2 min, highest risk): open the folder, click into Notepad, then another app; with and without an app-specific profile. Pass if the 9 keys stay; the log shows `[HT] folder closed` when it closes. Fallback: put `High Templar key 1..9` on a global page.
3. Dialpad buttons and roller in the folder (1 min): press A to D and turn the roller on Storm Lens. Pass if each acts (D cycles pages, roller turns lens pages); `[HT-probe] encoder/button` lines show the control ids.
4. Keypad page buttons in the folder (30 s): press them. Informational: navigation never depends on them.
5. Characters per tile (1 min): on Storm Lens read the synthetic demo text at arm's length. Pass if 3 lines of about 11 characters are comfortable; otherwise tell us the comfortable count (the client sends `maxCharsPerTile`, default 34).
6. Plugin service logging (scripted, 10 s after checks 1 to 5): `& { Get-ChildItem "$env:LOCALAPPDATA\Logi\LogiPluginService\Logs" -Recurse -File | Select-String -Pattern SYNTHZQX -List }` must print nothing.

## Decisions (handoff)

- Pages are C# data (`PageManifest`) resolved by name, not JSON files: one place, typed, testable; a JSON loader can come later with no protocol change.
- One shared controller drives both the folder and the profile actions, so a folder that closes on app switches does not lose state.
- The client clears lens and takes on disconnect, so no transcript text outlives a connection.
- Selection, ranges, paging and chunking stay on the server; the client only keeps page, picked take, Extend and the Retransform mode index.
