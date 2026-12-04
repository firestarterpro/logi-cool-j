# First-party keyboard and mouse layer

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
Windows, so the hooks cannot see it. Migration is therefore per control:

1. In Options+, set the control back to its default (Options+ stops diverting it).
2. Add the binding or gesture to the private `input.json`.
3. Rollback: delete the binding and re-assign the control in Options+.

Logi Cool J never stops, kills or reconfigures Logitech software and never writes device settings in this path.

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
