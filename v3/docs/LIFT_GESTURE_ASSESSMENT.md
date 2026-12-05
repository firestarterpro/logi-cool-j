# Lift gesture replacement: evidence and next architecture (2026-12-04)

Status: **Stage A verified in owner use 2026-12-04 08:17 UTC ("those tests worked"). Stage B (routing) implemented, not yet exercised without Options+.** Earlier status: UNRESOLVED. Owner decision 2026-12-04 06:36 UTC: keep the working Options+ behaviour, change no Options+ settings,
release no controls, run no further live-input checks, install no experimental mouse build until this approach is reviewed.

Labels: **verified** = observed on the owner's desk with the probe; **inferred** = reasoned from evidence or public HID++
knowledge, not observed; **hypothesis** = candidate explanation, untested.

## Evidence

| # | Finding | Label |
|---|---|---|
| E1 | Options+ diverts the Lift's Middle, Back, Forward and top button (HID++ 0x1B04); gesture assignments also divert raw XY. | verified (read-only inventory) |
| E2 | With Back assigned to plain "Back" in Options+, Back stays diverted; Windows receives an *injected* XButton1 down and up 1 ms apart at release. A hold is never visible to Windows. | verified (timed watch) |
| E3 | Options+ also re-injects wheel scrolling (injected WHEEL events). | verified |
| E4 | Keystrokes produced by Options+ actions (e.g. Ctrl+V, Enter) arrive without the injected flag. | inferred (watch showed them with flags 0; source not proven) |
| E5 | `remapForeignInjected: true` made the layer treat Options+'s instant XButton1 as a gesture *click*, firing the Enter slot: the accidental Enter the owner saw. | inferred from E2 + engine rules |
| E6 | Un-diverting Back (non-persistent setCidReporting) stuck for 5+ minutes with Options+ running. | verified |
| E7 | With Back un-diverted, the owner held Back during a 30 s watch: **no XButton1 at all** reached Windows, pointer kept moving. | verified (owner confirmed the hold) |
| E8 | Re-diverting Back restored normal Options+ behaviour. | verified |
| E9 | **Stage A feasibility.** With Logi Cool J closed and Options+ owning Back (Gestures Custom, raw XY diverted), `InputProbe listen B031 0053` opened the FF43 collection shared and, with GET requests only, received every diverted-button DOWN/UP (exact timing, 187-509 ms holds) and 20-49 raw-XY reports per gesture: 7 gestures in 30 s classified left, right, up, up, left, right, down. Options+ kept working. | verified 2026-12-04 06:42 UTC |
| E11 | Owner check 2026-12-04 08:45 UTC with the Logitech closed mode: Logitech closed, a Back gesture (left) copied through Logi Cool J, Hand Back restarted the Options+ agent and Logi Plugin Service (verified by process start times; flag file `inactive`). Caveat: Options+'s divert stays in the Lift's memory after its processes close, so Logi Cool J's own routing (Stage B) is only exercised after the Lift reconnects or wakes while Logitech is closed. | verified (owner + process state) |
| E10 | The first gesture's raw-XY sum was implausibly large (dx -11623); the others were 100-850 counts. Raw-XY parsing or an outlier report needs checking before thresholds are chosen. | verified (observed), cause unknown |

Why E7 happened is unknown. Hypotheses: (H1) Options+'s driver stack filters native button reports for devices it manages;
(H2) the Lift's Bluetooth firmware only reports Back through HID++ once software has claimed it in this session;
(H3) the un-divert request changed more than intended. Read-back showed `remap->0053` (native), which argues against H3.

## Conclusions

1. **Windows-native hooks cannot replace Lift gestures while Options+ manages the Lift.** A diverted button is invisible as a
   hold (E2); an un-diverted one produced nothing (E7). The keyboard path (D22) is unaffected by this.
2. **`releaseFromLogitech` (ControlReleaseService) is withdrawn from use** for the Lift: it made Back non-functional (E7).
   The code stays, documented as experimental; no profile enables it.
3. **Direct HID++ listening is realistically the right next architecture for Lift gestures.** It is the mechanism Options+
   itself uses: the device reports a diverted button's press/release (0x1B04 diverted-buttons event) and, with raw XY diverted,
   the movement deltas instead of moving the pointer. It does not depend on Windows delivering native buttons, is attributed to
   the device, and has exact hold timing.

## Stage A implementation (2026-12-04)
- `HidppDivertedListener` (`services/hardware/.../Adapters`): shared FF43 handle, GET-only feature lookup, raises held-controls and
  raw-XY notifications, reconnects by polling. Never sends setCidReporting (test asserts it).
- `DeviceGestureRecognizer` (`services/input`): pure; click/up/down/left/right from summed raw XY; ignores reports above 2000
  counts per axis (E10); 10 s hold timeout; `thresholdCounts` default 150 (starting value from E9, not tuned).
- Configured by `input.json` `deviceGestures`; runs only while the layer is on. The layer's on/off state is remembered in
  `statepp-settings.json` and starts off; `"enabled": true` in input.json only means "available".
- Owner prerequisite: Options+ Back stays *Gestures > Custom* with every slot *Do nothing*; otherwise both act.

## Stage B implementation (2026-12-04)
- `ControlClaimService`: for each `deviceGestures` entry with `"route": true` (default), while the layer is on it makes sure the
  control is diverted with raw XY. If Options+ already routes it (Gestures assignment), it writes nothing. Otherwise it writes a
  non-persistent divert + raw XY, re-checks every 3 s (reconnect/wake reset it), and on layer off / kill chord / quit writes back
  exactly what it found first. Killed process: the device returns to default on its next reconnect or power cycle.
- Coexistence matrix:

  | Options+ state for the control | Result |
  |---|---|
  | Running, Gestures > Custom with all slots "Do nothing" | Options+ routes, Logi Cool J writes nothing and acts. Verified (Stage A). |
  | Stopped / not managing the Lift | Logi Cool J routes and acts. Not yet exercised on hardware. |
  | Running, any other assignment (e.g. "Back") | Both act (Options+ injects its click). Not supported: set the slots to "Do nothing". |

- The one remaining hardware question (narrow): with Options+ not running, does the Lift accept Logi Cool J's divert + raw XY and
  report the gesture? Answer it with the queued owner-confirmed "stop Logitech" mode, not by killing processes ad hoc.

## Proposed design (as reviewed)

**Stage A: listen-only alongside Options+ (no device writes).**
- Owner sets the Lift Back button in Options+ to *Gestures > Custom* with every slot set to *Do nothing* (Options+ keeps
  Back + raw XY diverted and performs no action). This is an Options+ settings change: owner decision.
- A `LiftGestureSource` in `LogiCoolJ.Hardware` opens the Lift's FF43:0202 collection **shared, read-only use** (no requests
  needed beyond feature lookup), parses diverted-buttons events (held CID list) and raw-XY events (dx, dy), and feeds
  `RemapEngine` the existing Down/Move/Up events through a new source flag (no second engine).
- Pointer freeze is free: with raw XY diverted the device does not move the pointer.
- Shared delivery to both Options+ and Logi Cool J is **verified** (E9). Remaining review points: event index numbering for
  0x1B04 notifications (public spec: event 0 = diverted buttons, event 1 = raw XY).

**Stage B: Options+-free (later).** Logi Cool J diverts Back + raw XY itself on connect, re-asserts after reconnect/sleep,
and restores on exit; needed only once Options+ no longer manages the Lift. A crash would leave Back diverted until
reconnect, so a watchdog and restore-on-exit are mandatory.

**Validation, once approved:** one owner check of Stage A (hold Back and move: actions fire once, pointer frozen, Options+
does nothing). No threshold tuning from synthetic data.

## What is accepted and unchanged
App install, icon, Settings page and close behaviour (owner accepted 2026-12-04). MX Keys path (D22) and Creative Console (D26)
are unaffected. The keyboard/mouse layer should stay disabled in the owner profile until Stage A is approved.

## Daily Mode divert (2026-12-05, post-v1 Devices phase 1)

Owner Daily Mode is Logitech closed (roadmap 1a). Before this change the Forward (F9) and top-button (Win+Shift+S) bindings
only worked while Options+'s divert lingered in the Lift; after a Lift wake or reconnect with Logitech closed they went silent.

- `ControlClaimService` now routes every `deviceGestures` control, not only gesture controls. Click-only entries (no
  up/down/left/right slot) are diverted **without** raw XY, so the pointer keeps moving while the button is held. Gesture
  entries keep divert + raw XY.
- New per-entry flag `onlyWhenLogitechClosed` (default false). When true, Logi Cool J neither diverts nor acts on the control
  while the Options+ agent (`logioptionsplus_agent`) runs, so an Options+ assignment on the same button never fires twice.
  The moment the agent is gone it diverts the control (re-checked every 3 s) and keeps re-diverting after each wake or
  reconnect. When the agent starts again (Hand Back) it writes back exactly what it found.
- `Reapplied` counts re-diverts after a device dropped the setting; the diagnostic line says "again after a reconnect or wake".
- Tier 1 (runtime, non-persistent divert). Recovery: Hand Back, layer off, quit, or one Lift power cycle.
- Tests: `ControlClaimTests` click-only divert, Options+-running hand-off, wake/reconnect re-route.
- Smallest physical observation left: with Logitech closed and the layer on, switch the Lift off and on once, then press
  Forward once (dictation toggles) and the top button once (snipping overlay). Everything before that is covered by the suite.

## Wheel with Logitech closed (2026-12-05)

Owner report: after closing Logitech the Lift wheel stopped scrolling. Read-only check: LOWRES_WHEEL (0x2130) fn0 returned 0x01,
i.e. Options+ had diverted the wheel to HID++ (E3: it re-injects scrolling), and the divert outlives its process. Fixed live with
`InputProbe wheel B031 native` (fn1 0x00, readback confirmed). Permanent fix (D34): the Logitech-closed `ControlReleaseService`
also sends a diverted wheel back to Windows on every pass and hands the original byte back on Hand Back. Documented setter
(Solaar LowresMode), not persistent: Tier 1. The layer-only release form never touches the wheel.
