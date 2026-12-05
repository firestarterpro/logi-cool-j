# V1 Owner Checklist

Everything here needs a person and real devices. Software tests (simulator, synthetic data) are already done. Tick a test only after you saw the expected result. If a test fails, note which step, then use its rollback.

General rollback for any hardware problem: quit the host (tray, Quit), reopen Logitech Options+. If a Keypad page key stays silent afterwards, unplug and replug the Keypad once. If the Dialpad stops responding, turn it off and on.

## PR 11 merge gate (current, owner direction 2026-12-04)

Policy: `REVERSIBILITY_AND_TEST_POLICY.md`. Physical testing is the last-mile oracle; proven evidence is reused, not retested.

**Run `v3\tools\desk-session\Start-DeskSession.cmd` from a normal PowerShell window (default `-Mode Gate`).**
1. Unattended: install the latest app, check the profile, start the host, take over, turn the input layer on, check High Templar reports unavailable. You click Yes once on "Close Logitech?".
2. You, about 3 to 5 minutes: copy one real command from a chat, press the MasterShell key, check project/shell/folder on the Dashboard, approve and run, copy or return the result. Use the keys and dial as you normally would. The runner sees the run finish by itself; you answer one yes/no.
3. Unattended: Hand Back to Logitech and a read-only check that the Logitech processes came back. You answer one yes/no that a page key and the dial work in Options+ again.
4. The report is saved and copied to the clipboard. Paste it to Claude. On pass: local checks, PR 11 ready, merge.

**Evidence reused instead of retested**
- Phase 4 hardware proofs: Keypad rollover, chords, swipes, tile/full-canvas rates, brightness, display persistence; Dialpad dial, roller and all four corner buttons; direct Bluetooth Dialpad; plugin-route Dialpad callbacks.
- Cold replug and Options+ recovery after direct use.
- Lift E1 to E9 (Options+ divert behaviour, Stage A listen-only gestures) and E11 (Logitech closed, Back gesture, Hand Back restarts Logitech).
- App and private installers succeeded; Start Menu launch works.
- Completion Catcher ingested a live Claude Code turn through the metadata-only relay.
- 2026-12-04 read-only device read (`InputProbe features`): every Keypad and Dialpad feature the v1 adapters rely on is present; Options+ diverts are temporary.
- Unit and integration suites: Runtime, Input, Hardware.

**Moved to post-merge reliability work (not gate):** sleep/wake re-acquire (22), Lift after reconnect (Stage B under sleep), MX Keys layer smoke, the B1 hardware suite rerun, Ready Workspace, Text Forge and Completion Catcher device checks (covered by tests and earlier evidence), and the optional `-Mode Setup` / `-Mode Watch` / `-Mode Guided` runs. Big-dial press is not required; the Dialpad buttons are the choose/back controls.

## Optional reliability run (post-merge)

One desk session validates every v1 mode so PR 11 can merge. Check numbers refer to the sections below; their steps are not repeated here. This list is no longer the merge gate; GATE/Nice marks below are historical. Minutes are estimates for a clean run, not counting fixes. Run every command from a normal PowerShell window, not a terminal inside the Claude desktop app (see A1).

**1. Start the host, ~3 min, GATE (prerequisite).** Start the host (A5). While Logitech runs it starts in simulator mode and says why; that is expected here.
Rollback: quit the host from the tray.

**2. Logitech closed (Daily Mode), ~3 min, GATE.** Tray "Close Logitech and keep it closed..." or the Dashboard Settings card. Confirm on the desktop dialog. Expected: Logitech software stops and stays stopped; the host stays in simulator mode, so nothing holds the devices yet.
Rollback: Hand Back (block 12).

**3. Hardware suite B1, then Take over, ~17 min, B1 tests 1 to 6 GATE, test 7 Nice.** Run B1 now, while Logitech is closed and the host is still in simulator mode. Do not reopen Options+ here; skip B1's "reopen Options+" rollbacks until block 12. Then click **Take over**. Expected: the Dashboard shows the real devices, not the simulator.
Rollback: each row's own rollback in B1; quit the host from the tray (quitting also relaunches Logitech).

**4. MasterShell 8 to 15, ~25 min.** GATE: 8, 9, 10, 12, 13, 14, 15. Nice: 11. In check 10, use one real, read-only work command from the project (for example `git status`) so the project label and bounded output are proven.
Rollback: Cancel on the Dashboard; clear the clipboard after 11.

**5. Ready Workspace 16 to 17, ~10 min, GATE.**
Rollback: close the extra windows by hand.

**6. Completion Catcher 18, ~10 min, GATE.** Needs one real Claude Code turn; switch windows while it runs.
Rollback: Ack, or delete files in `inbox\completion`.

**7. Text Forge 19, ~5 min, GATE.** Run with the network off.
Rollback: Restore original.

**8. Input layer: Lift Back gestures with Logitech closed, ~15 min, GATE.** Turn the input layer on from the tray. Make one gesture in each direction and one click through Logi Cool J (Stage B routing). Then sleep the PC or power-cycle the Lift, and repeat one gesture after it reconnects. Expected: each gesture fires once, the pointer stays still while held, and nothing touches Options+ settings. Record any failure; do not change Options+.
Rollback: input layer off from the tray or the kill chord (Ctrl+Alt+Shift+Pause); Hand Back restores diverts.

**9. Input layer: MX Keys layer key smoke, ~5 min, GATE.** Hold the owner's configured layer key, press one mapped key, release. Expected: the action runs once and no key stays down.
Rollback: kill chord, or layer off from the tray.

**10. Sleep/wake re-acquire (check 22), ~10 min, GATE.** Host in direct mode, as written in 22.
Rollback: Reconnect in the tray, then block 12.

**11. High Templar page, ~2 min, GATE (honesty check only).** Press the **Dictate** tile (tools page) to open the High Templar page. Expected: it says "unavailable" and shows no fake device data. Real High Templar checks wait for its transport.
Rollback: none; read-only.

**12. Hand Back, ~3 min, GATE.** Use Hand back to Logitech, then reopen Options+. Expected: Options+ controls the Keypad and Dialpad again; page keys and dial work (check 21).
Rollback: quit the host, replug the Keypad, turn the Dialpad off and on.

Total for a clean run: about 108 minutes. Nice-to-have items (B1 test 7, MasterShell check 11) add about 5 minutes if run.

## A. One-time setup

1. Open a normal PowerShell window (Start menu), not a terminal inside a packaged app such as the Claude desktop app. Reason: processes started by a packaged (MSIX) app have their `%LOCALAPPDATA%` writes redirected into the app's private package folder, so the host would read and write a different data root than the one setup created.
2. Run the private installer from the private repository (`Install-LogiCoolJ.ps1`). It creates the data root folders, publishes the hook relay into `bin`, installs the private profile (an existing profile is renamed, not deleted), runs a relay smoke test and copies a summary to the clipboard. Expected: "Result: SUCCESS" and "Relay smoke test: OK". Rollback: rename the new `profile` folder back from the `profile.previous-<timestamp>` copy.
3. Confirm the Claude Code hook entries (Stop, Notification, StopFailure) point at the installed relay. Your Claude Code `settings.json` is edited by hand or by the private setup notes, never by Logi Cool J. Rollback: restore the dated backup of `settings.json`.
4. Build once: `dotnet build v3\LogiCoolJ.V3.sln` after `npm ci && npm run build` in `v3\apps\dashboard`.
5. Start the host: `dotnet run --project v3\apps\host\LogiCoolJ.Host`. Expected: the Dashboard window opens and a tray icon appears. With Options+ running, the host starts in simulator mode and says why; close Options+ and use **Take over** for the real devices.

> Status 2026-12-04: one-time setup done by the owner. The private installer succeeded (data root, hook relay, profile) and the app installer succeeded (app in the data root's `app` folder, Start Menu shortcut "Logi Cool J", app launched). Next: the opt-in hardware tests, then the real-use checks.

## B. Physical tests still required

### B1. Hardware suite (close Options+ first, reopen after)

Set once per window: `$env:LOGICOOLJ_HARDWARE_TESTS = '1'`, then run each with `dotnet test v3\services\hardware\LogiCoolJ.Hardware.HardwareTests\LogiCoolJ.Hardware.HardwareTests.csproj --filter <name>`. Remove the variable afterwards (`Remove-Item Env:LOGICOOLJ_HARDWARE_TESTS`).

| # | Filter | Steps | Expected | Rollback |
|---|---|---|---|---|
| 1 | `Enumerate_lists` | Run it. Nothing to press. | Output lists Keypad collections (3 or more) and Dialpad collections, plus any running Logitech processes. Passes. | None (metadata handles only). |
| 2 | `Keypad_claim_and_release` | Run it. | Claim notes print; release report has no "DIFFERS" and no "failed". | Reopen Options+. |
| 3 | `Keypad_paints_one_tile` | Run it and watch the Keypad. | Center tile (index 4) turns orange; outcome Acknowledged or SubmittedUnacknowledged. | Tile stays until Options+ repaints on reopen. |
| 4 | `Keypad_brightness` | Run it and watch brightness. | Dims to 40 for half a second, then returns to the original level. Passes. | Release restores the original (or 100). |
| 5 | `Page_keys_report` | Run it; when the output says PRESS, press both page keys within 20 s. | Both keys detected; release report contains "read-back matches". | Release rewrites the original reporting flags. If a page key is silent later, replug the Keypad. |
| 6 | `Dialpad_dial_roller` | Run it; within 25 s turn the dial, roll the roller, press a corner button. | Output lists Dial (required), Roller and Button kinds with deltas; release report prints. | Turn the Dialpad off and on if the dial stops working in Options+. |
| 7 | `Cold_replug` (optional, interactive) | Run it. When asked, unplug the Keypad USB cable, wait 2 s, replug (60 s budget). Press a page key within 15 s afterwards. | Absent then Claimed; tile 0 repainted; page key reported. | Reopen Options+. |

Already evidenced, no rerun needed: cold replug (USB re-enumeration, page-key divert, repaint; test 7 repeats it through the new service and is optional), Options+ recovery after direct use, plugin-route Dialpad dial callbacks, direct Bluetooth Dialpad input.

### B2. Real-use checks (host running with real devices)

**MasterShell**

8. Staged, not run. Copy a harmless command (for example `Get-Date`) and use Capture. Expected: it appears on the Dashboard as staged with shell, directory and project labels; nothing ran. Rollback: Cancel on the Dashboard.
9. Edit voids approval. Approve a staged command, then edit its text. Expected: approval is void and a new approval is required. Rollback: Cancel.
10. Real project directory. Capture while a project folder is the working context. Expected: the shell label and directory shown match the project. Run a harmless command; output is captured and bounded.
11. Open in terminal. Use it on a staged command. Expected: a terminal opens in the directory and the command text is on the clipboard; it is not typed or run. Rollback: close the terminal, clear the clipboard.
12. Copy Result. After a run, use Copy Result and paste. Expected: the captured result text.
13. Return to Source. (a) With the source window still open: it comes forward. (b) With it closed: a clear message, no crash.
14. Keypad Choose arms, second press runs. On the Keypad, Choose the staged run tile. Expected: the tile shows "Run?" with ARM and edge glow; a second press within 4 seconds runs it. Rollback: let it time out.
15. Disarm. Arm, then turn the dial (or wait past 4 s). Expected: the tile disarms and nothing runs.

**Ready Workspace**

16. Open a registered workspace. Expected: terminal, editor and listed files open, with a per-item report.
17. Open it a second time. Expected: existing windows are reused, no duplicates; the report says reused. Rollback: close the extra windows by hand.

**Completion Catcher**

18. Run a real Claude Code turn in a terminal and switch to another window while it works. Expected: when it finishes, the Keypad/Dialpad alert appears without changing the focused window. Use Return to work: the terminal comes forward. Ack clears the alert. Rollback: Ack, or delete files in `inbox\completion`.

**Text Forge**

19. Copy plain text, open Forge, try a few templates (for example Corrected text, Checklist, Sanitized) with the network off. Expected: results appear, the original is kept and Restore original works, route label shows local. The two AI rewrite templates show as disabled.

**Offline and fallback**

20. Offline mode. Turn the network off and use checks 8, 16 and 19. Expected: all work.
21. Hand back to Logitech. Use Hand back, then reopen Options+. Expected: Options+ controls the Keypad and Dialpad again, page keys and dial work. Rollback: if not, quit the host, replug the Keypad, turn the Dialpad off and on.
22. Sleep/wake re-acquire (still unproven). With the host in direct mode, sleep the PC for a minute and wake it. Expected: both devices reconnect, the last frame repaints, page keys and dial respond, no key appears stuck. If not, use Reconnect in the tray, then Hand back. Record what failed.

## C. Daily use

- Start the host from a normal window; close Options+ first if you want direct control, then Take over.
- Check the Dashboard Home for device state and profile load issues (should be none).
- Capture, review, approve, run; never approve something you did not read.
- After a Claude Code turn, expect the alert; Ack when done.
- When finished or before opening Options+: Hand back to Logitech, or quit the host.
- If anything looks wrong: Diagnostics page, then the tray Reconnect action.
- Weekly: glance at the `logs` and `inbox\completion` folders for build-up.
