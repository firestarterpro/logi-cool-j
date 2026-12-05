# Reversibility and minimum-test policy

Owner direction, 2026-12-04. Applies to v1 closeout and to all later device and system work. Maximise experimentation where recovery is known; do not default to caution only because hardware is involved.

## Reversibility tiers

| Tier | What | Rule |
|---|---|---|
| 1. Runtime / inherently reversible | State that release, reconnect or a power cycle clears: runtime divert, Keypad rendering and brightness, Dialpad encoder/control state. | May become a normal product control once its release behaviour is known. |
| 2. Configuration recoverable | Ordinary Logitech, Options+ and Logi Cool J configuration. The owner has a Logitech cloud backup, saved configuration, repository evidence and can reinstall or reconfigure. | Experimentable. Capture readable original values where useful; do not treat it like undocumented firmware. |
| 3. Windows / system state | Power, service, registry, driver-backed or other machine settings. | snapshot -> mutate -> read back -> validate -> restore automatically on failure. Before writing: exact target, original value, persistence, rollback, readback check, and a Restore where practical. |
| 4. Undocumented / persistent firmware | Hidden PowerModes, reset / OOB / DFU, hidden-feature gates, other undocumented settings. | Research and read-only inventory are encouraged. No write until current value, write semantics, readback, a known valid default, persistence and a recovery path independent of reinstalling Options+ are all established. |

Every future mutable setting shows, where available: Current, Original, Desired, persistence/recovery class, Restore.

## Minimum-test rule

Before asking the owner to test anything physically, answer in order:

1. Is it already proven by this week's public or private evidence?
2. Can read-only inspection answer it?
3. Can the simulator, unit or integration suite answer it?
4. Can state readback or automatic rollback answer it?
5. If none can, what is the smallest physical observation needed?

Physical testing is the last-mile oracle, not the default validator. Prefer one press, one turn, one reconnect, one app switch, one sleep/wake or one short real workflow. Do not ask for a 30 to 90 minute desk session unless elapsed time itself is the property under test and automation cannot observe it. Reuse earlier owner-tested evidence unless a new change invalidates it.

## Big dial press

Big-dial press is not a required interaction. No owner evidence proves a dial-press callback on the Dialpad; the four corner buttons are proven. Use the Dialpad buttons for choose and back, and stop treating dial press as a blocker.

## PR 11 merge gate (current)

`v3/tools/desk-session/Start-DeskSession.cmd` (default `-Mode Gate`). The install and setup run unattended. The owner then does one real MasterShell workflow with normal Keypad and Dialpad use, the runner hands back to Logitech, and the owner confirms the normal desk state returned. Target: 3 to 5 minutes of owner time.

Evidence reused instead of retested is listed in `V1_OWNER_CHECKLIST.md`. Sleep/wake and other lifecycle behaviour are post-merge reliability work.
