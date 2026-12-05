# First-party keyboard and mouse layer

> **Lift gestures: unresolved (2026-12-04).** The hook-based gesture button cannot see a held button while Options+ manages
> the Lift. Evidence and the proposed HID++ listen-only design: `LIFT_GESTURE_ASSESSMENT.md` (D28).

Status: implemented on `v1/integration` (2026-12-04). Owner configuration lives in the private profile; this file and
`local.example/profile/input.json` are synthetic.

## What it does

Logi Cool J watches keyboard and mouse input with Windows low-level hooks and turns chosen controls into Logi Cool J actions.
A physical control never carries behaviour itself: it names an action id, and the normal `ActionInvoker` runs it (library
actions, recipes, built-ins). The `input.keys` built-in sends a keystroke or a short sequence (`"Ctrl+C"`, `"Ctrl+C, Win+V"`).

| Concept | input.json | Behaviour |
|---|---|---|
| Standalone control | `{"trigger": "Calculator", "actionId": ...}` | Fires on key-down; the key, its repeats and its release are consumed. |
| Modifier combination | `"trigger": "Ctrl+Shift+F5"` | Exact modifier match (left/right both count). |
| Momentary layer | `layers: [{"id": "nav", "hold": "F13"}]` + `"layer": "nav"` | Active while the hold control is down; the topmost layer is searched, then the base layer. A lone tap of the hold control is replayed. |
| Mouse button | `"trigger": "Mouse:X2"` or `"Ctrl+Mouse:X1"` | Middle, X1, X2 only. Left and right are never consumed. |
| Gesture button | `gestures: [{"button": "Mouse:Middle", "click"/"up"/"down"/"left"/"right"}]` | While held the pointer stays still and movement is accumulated; release picks click (under `thresholdPx`) or the dominant direction. An unmapped click replays the normal click. |

Unmapped controls behave normally. Conflicting bindings (same layer and chord) are reported as profile issues and the first
one wins.

## Safety

- **Off by default.** No `input.json`, or `"enabled": false`, installs no hooks.
- **Kill paths, independent of each other:** the kill chord (default `Ctrl+Alt+Shift+Pause`, checked before any binding and
  even while disabled), the tray item, `POST /api/input/enabled`, the file `%LOCALAPPDATA%\LogiCoolJ\state\input-layer.disabled`
  or `LOGICOOLJ_INPUT_LAYER=off` (layer not started), and quitting the app. If the process dies Windows removes its hooks.
- **Hook discipline.** The callback only runs the pure `RemapEngine`; actions are dispatched on the thread pool and injected
  input is sent from a separate queue, never inside the callback. Windows drops a hook that stalls past its timeout, so a hung
  app cannot freeze input.
- **No recursion.** Everything Logi Cool J injects carries a private `dwExtraInfo` tag and is always passed through. Input
  injected by other programs (including Logitech software) passes untouched unless `remapForeignInjected` is set.
- **Held state.** Sleep, session lock, disable and shutdown clear layer, gesture and modifier tracking; modifiers are
  re-read from the OS on resume/unlock. The layer never leaves an injected key down (every injected chord is balanced). A gesture
  whose release is lost is cancelled after 10 s.
- **Start menu / menu bar.** After a consumed chord that used Win or Alt, an unassigned key (VK 0xE8) is tapped before the
  modifier release so Windows does not treat it as a lone Win/Alt press.
- **Nothing is logged** except the trigger name and action id of a fired binding. Ordinary typing is never recorded.

## Coexistence with Logitech Options+ (migration)

Options+ remaps a control by diverting it on the device (HID++ `REPROG_CONTROLS_V4`). A diverted control sends nothing to
Windows by itself; Options+ receives it and injects whatever the assignment says.

**Verified 2026-12-04:** setting a Lift button back to its default ("Back") in Options+ does **not** release it. The button stays
diverted and Options+ injects the Back click itself. Windows therefore sees *injected* input, which the layer ignores by default.

Options while Options+ is running:

1. `"remapForeignInjected": true` lets the layer act on what Options+ injects. Works only when Options+ injects the press and
   the release at the real times (unverified for gesture holds).
2. Stop Options+ managing the device (quit Options+ or remove the device from it); the firmware then reports controls natively.
3. **`releaseFromLogitech` (experimental, withdrawn for the Lift, see `LIFT_GESTURE_ASSESSMENT.md`):** while the layer is on, Logi Cool J clears the divert bit on the listed controls
   (non-persistent HID++ setCidReporting) and re-checks every 3 s, so reconnects, sleep and Options+ re-applying its settings
   are undone. When the layer turns off (tray, kill chord, quit) the divert is put back and Options+ handles the control again.
   Example: `"releaseFromLogitech": [{ "productId": "B031", "controls": ["0053"] }]`. Find control ids with
   `LogiCoolJ.InputProbe inventory`.

Verified 2026-12-04 on the owner's Lift: Options+ injects a diverted Back as down+up 1 ms apart at release (no hold), and also
re-injects wheel scrolling. After un-diverting Back, it stayed un-diverted for at least 5 minutes with Options+ running.

Rollback in every case: re-assign the control in Options+ and remove the binding.

Logi Cool J never stops Logitech software on its own. The owner-started **Logitech closed** mode (tray or Settings, confirmation first) keeps Options+ and Logi Plugin Service closed until Hand Back; see the Copilot handoff.

## Keys & Buttons editor (dashboard page, D35)

The owner sets up keys and buttons on the **Keys & Buttons** page instead of editing `input.json`.

| Control | Stored as | Offered actions |
|---|---|---|
| Lift buttons and any divertable MX Keys key (read live over HID++, read-only getters) | `deviceGestures` entry: product id, control CID, `click` slot; `up`/`down`/`left`/`right` only when the control reports raw XY | Default (no entry), Shortcut (`input.keys`), Type text (`input.text`), Run an action (library action or recipe), Do nothing (empty slot: the control stays diverted and swallowed) |
| Keys Windows sees (F-keys, media keys, Calculator, mouse side buttons) | `bindings` entry with a `trigger` chord | Shortcut, Type text, Run an action. No "Do nothing" (a binding needs an action) |

- Defaults per entry: `route: true`, `onlyWhenLogitechClosed: true` (checkbox on the page). Click-only entries are diverted without raw XY.
- **Capture:** keys the WebView receives are captured by pressing them; keys Windows keeps (for example Win-key combinations,
  some media keys) are picked by name from the list the trigger parser understands (`GET /api/input/trigger-names`).
- **API:** `GET /api/input/controls` (per device: connected flag, controls with CID, name, divertable, raw XY, current entry; an
  absent device shows only what is already in `input.json`), `GET/PUT /api/input/profile`, `POST /api/input/profile/restore`.
- **Saving:** validated (engine issues, unknown action, bad hex, duplicate control, invalid shortcut or text). An edit that adds a
  problem is refused and nothing is written; problems already in the file never block an unrelated edit. The write is atomic and
  the previous file is kept as `input.json.bak-yyyyMMdd-HHmmss` (old backups are never deleted). Then the profile reloads and the
  input layer, gesture listener and claim service rebuild in place. **Undo last save** restores the newest backup and keeps the
  current file as another backup.
- Controls the device does not list as divertable are shown as "Fixed by the device". Layers, hook gestures, thresholds and the kill
  chord are not editable on the page (edit `input.json`). The layer still starts off until turned on in Settings.
- Control names come from the public Solaar CID table (`ControlNames`); unknown ids show as "Control 0x00XX".

## Limits (known, deliberate)

- **Win+L cannot be consumed.** Windows handles the secure lock sequence before hooks; a Lock key that sends Win+L can only be
  re-purposed through HID++ diversion (deferred, see below).
- **No device attribution yet.** Low-level hooks do not say which keyboard or mouse produced an event. Bindings therefore
  apply to every keyboard/mouse. `device` is reserved in the schema. Raw Input can attribute a key after the fact; combining
  it with suppression is a later step if a second keyboard ever matters.
- **Gesture threshold** (`thresholdPx`, default 40) is a starting value, not measured. Tune it from use.
- **HID++ divert source** (device-attributed, works for controls Windows never sees, needed for Win+L-type keys) is designed
  but not enabled: it writes divert state to the device and conflicts with Options+ while Options+ owns the same control.

## Diagnostics

`v3/tools/LogiCoolJ.InputProbe`:

```powershell
# Read-only HID++ inventory: features, reprogrammable controls and whether each is currently diverted (by Options+ or anyone)
dotnet run --project v3\tools\LogiCoolJ.InputProbe -- inventory
# Passive 20 s watch (nothing suppressed, nothing saved): which Windows events a control produces, with VID:PID attribution
dotnet run --project v3\tools\LogiCoolJ.InputProbe -- watch 20
```

Neither command diverts, suppresses, injects or writes files; device paths and serials are never printed. Output from the owner's
devices belongs in the private repository, not here.

## Code

| Piece | Path |
|---|---|
| Profile contract | `packages/contracts/LogiCoolJ.Contracts/Input/InputContracts.cs` |
| Engine (pure) | `services/input/LogiCoolJ.Input/RemapEngine.cs`, `KeyChord.cs`, `ChordInjection.cs` |
| Windows hooks and injector | `services/input/LogiCoolJ.Input/Windows/` |
| Service glue | `services/input/LogiCoolJ.Input/InputLayerService.cs` |
| Tests | `services/input/LogiCoolJ.Input.Tests` |
