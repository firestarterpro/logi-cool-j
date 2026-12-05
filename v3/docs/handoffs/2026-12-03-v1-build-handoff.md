# 2026-12-03 V1 Build Handoff

Branch: `v1/integration` (9 commits over `master`). Stopping point: v1 implemented and synthetically tested; owner physical tests pending (`v3/docs/V1_OWNER_CHECKLIST.md`).

## Decisions and reasoning

- **Architecture** was locked first (`V1_ARCHITECTURE_LOCK.md`, D1 to D17) so workers could build against fixed contracts. Contract changes go through the director.
- **Worker routing.** Separate chat threads were not available, so work was split across subagents by cost: Haiku for inventories and repetitive evidence work, Sonnet for scoped implementation, Opus for architecture, integration and the final review. One director owned decisions and reconciliation.
- **Phases.** (1) lock and contracts; (2) direct hardware service, simulator and test suites; (3) shared runtime foundations and MasterShell, host and Dashboard; (4) Ready Workspace, Completion Catcher, Text Forge, profile importer; (5) hook relay change to metadata only; (6) hardware review fixes; (7) runtime, host and dashboard review fixes; (8) private profile and installer; (9) docs and owner checklist.
- **Review.** 53 confirmed findings: 3 high, 17 medium, 33 low. All high and medium findings were fixed. Examples: honest exit codes, central arming bound to transaction ids, routines run verified bytes with binding-fixed parameters, stronger privacy detection, persisted completions, evidence-based workspace reuse, release on a failed or partial claim, REPROG flag restore with the valid bit, latest-wins render ownership.
- **Findings not done (all low, by decision).** (1) Untracking the owner's tracked personal layouts stays deferred to the public/private split, as decided before v1. (2) Relay inbox-file retention: processed files are moved, never deleted (no-deletion rule). (3) A stale-gesture age check was skipped because the non-blocking render owner removed the cause. (4) Hardware-side cancel of a running command was skipped; Dashboard Cancel exists. (5) HID++ set acknowledgements are not echo-checked because the evidence does not prove the device echoes parameters (get requests are). The full verified findings list is in the director's session scratch, summarized here. Known limits that remain by design or by hardware: a swipe tap emitted before the second key is pressed cannot be retracted and diagonals are not recognized; about 1 in 10 to 20 LCD frames misses its acknowledgement; no encoder read-back getter exists for the Dialpad; coexistence with a running Options+ is unsupported.
- **MSIX virtualization discovery.** A process started from a packaged app (the Claude desktop app) has its `%LOCALAPPDATA%` writes redirected to the app's private package folder. A host or installer run there would use a different data root than a normal window. Decision: the installer refuses to run when `%LOCALAPPDATA%` is virtualized, the owner runs setup and the host from a normal PowerShell window, and the runtime also mirrors inbox reading for the virtualized case so completion events from a packaged terminal are not lost.
- **Hook relay: metadata only.** The relay first copied the final message text. It now records only event name, session and prompt ids, working directory, notification type, a per-turn key, ancestor process ids with start ticks, and a timestamp. Reason: the inbox is a plain file on disk and message text can contain confidential content (privacy route D15). Correlation does not need it. It never blocks the tool and always exits 0.
- **Auto mode never claims devices while Logitech software runs.** Take over and hand back are explicit. Reason: coexistence is unproven and a surprise claim could break the owner's working setup.
- **Motion-readiness seams (animation itself is post-v1).** The render path keeps per-device remembered regions that are overlap-aware, per-size JPEG quality memory, tile diffing, a latest-wins render owner and generation-numbered batches. `hardware.json` has `motionPreference` ("full", "reduced", "static"; default static), read and validated but unused in v1.
- **Two-press confirm.** Choose arms a run tile for 4 seconds with edge glow; a second press commits; anything else disarms. Rotation never commits.

## Open risks

- Sleep/wake re-acquire (USB Keypad and Bluetooth Dialpad) is unproven on real hardware.
- Dialpad restore read-back after exit and behaviour after Bluetooth reconnect are unproven.
- Options+ coexistence is unproven (v1 does not assume it).
- Focus behavior of Return to Source and workspace window reuse is verified only against fakes; real windows are in the owner checklist.
- Visible refresh timing is host-side measured only.
- The hook settings change in the owner's Claude Code configuration is manual and outside this repo.

## Obsolete candidates (nothing deleted; owner decides)

| Item | Why |
|---|---|
| `CLAUDE_CODE_FINISH.md` | Brief for the finished 2026-11-11 v2 build; superseded by v1 docs. |
| `FINISH_REPORT.md` | Report for that same v2 finish; still describes v2 only. |
| `REVIEW_FINDINGS.md` | Review of the v2 range; open findings are stale against current code. |
| Untracked `REDO_SUMMARY.md`, `REDO_SUGGESTIONS.md` | Redo proposals written before the v1 lock; superseded by it. |
| v2 "Run Script" key | Legacy until MasterShell is proven; runs the focused script without review. Keep as an unbound labelled legacy tile, retire after checks 8 to 15. |
| Ref Drafts entries in v2 layouts | No longer used. |

## Update 2026-12-04: owner install

- The owner ran the private installer (data root, hook relay, profile): SUCCESS.
- The first app-installer runs found an empty publish folder. Cause: MSBuild worker nodes left running by builds inside the packaged Claude desktop app were reused by the owner's `dotnet publish`, so the copy ran under MSIX AppData virtualization and landed in the app's private package folder. Fix: both installers publish with `--disable-build-servers -nodeReuse:false`; agent sessions shut build servers down after building.
- App install: SUCCESS. Start Menu shortcut "Logi Cool J"; the app launched.
- Next: the opt-in hardware tests (`V1_OWNER_CHECKLIST.md`), then the owner's Fable decision.
