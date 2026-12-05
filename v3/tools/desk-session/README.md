# Desk session runner

Sets Logi Cool J up for daily use, then watches it while you work. Real use is the test.

Run `Start-DeskSession.cmd` (double-click, or from a normal PowerShell window). Not from a terminal inside the Claude desktop app: the script refuses to run there (redirected `%LOCALAPPDATA%` or Claude as parent process).

## Modes

`Start-DeskSession.cmd` (default `-Mode Gate`), or pass `-Mode X`:

| Mode | What it does |
|---|---|
| `Gate` | PR 11 merge gate (default). Setup steps 1 to 7 unattended (you click Yes on Close Logitech), then one real MasterShell workflow (the runner detects the finished run; one yes/no), then Hand Back with a read-only check that Logitech returned, then one yes/no that Options+ controls the devices again. Writes the report and copies it to the clipboard. About 3 to 5 minutes of owner time after the install. |
| `Setup` | 1 build and install the latest app (calls `v3\tools\Install-LogiCoolJ-App.ps1 -NoLaunch`, which already uses `--disable-build-servers -nodeReuse:false`); 2 check the private profile exists (if missing it says so and stops, it never invents owner data); 3 start the host and wait for the API; 4 **Close Logitech**: a dialog appears on your desktop, click Yes (the only confirmation, via `POST /api/logitech/closed`); 5 Take over; 6 input layer on; 7 High Templar must read "unavailable"; 8 starts Watch. |
| `Watch` | Passive window for a second monitor. Live event feed plus a 3 s poll. One compact line per event in `session.log`: actions and results, errors and recovery offers, hardware mode changes and disconnects, input-layer gestures, Completion Catcher events, MasterShell runs (exit code only). Keys: `R` write report and copy to clipboard, `T` tally, `Q` report then quit. |
| `HandBack` | Releases the devices, hands Logitech back through the API, then checks (read-only `Get-Process`) that Logitech processes reappeared. |
| `Guided` | Optional walkthrough: MasterShell (stages `git status`, you approve on the Dashboard; also checks edit voids approval and Copy Result), Ready Workspace (second open must reuse), Text Forge, High Templar, one Lift gesture (auto-detected), Completion Catcher (passive). Keys: Enter pass, F fail (one-line note), S skip. |

`-DryRun` walks any mode against a fake host (no install, no host, no hardware, no clipboard write). Other switches: `-SkipInstall`, `-NoColor`, `-ProjectId`, `-WorkspaceId`, `-OutputRoot`.

## Output

`%LOCALAPPDATA%\LogiCoolJ\diagnostics\desk-session\<timestamp>\`: `desk-session-results.json`, `desk-session-summary.md` (copied to the clipboard, paste it to Claude for fixes) and `session.log`. Never written: clipboard contents, command text or output, transcripts, tokens.

## How it reaches the API

A normal host launch uses a random port and token. The runner starts the installed host with `--api-info-file`, a small flag added to the host for this; the host writes `{baseUrl, token, pid}` to `desk-session\api-info.json` (your profile folder only). The file is ignored once its host process is gone. Consequence: the runner cannot attach to a host that you started yourself; quit it from the tray first. An app installed before this flag exists will not publish the file, so run Setup without `-SkipInstall` once.

## Safety

The script never calls Stop-Process on anything. Closing Logitech only happens through the host's own confirmation dialog. Rollback for every failed step is printed. HandBack is the general rollback.

## Not automated

B1 hardware tests, MX Keys layer key, PC sleep/wake, MasterShell checks 11 and 13 to 15, Keypad alert visuals and "network off" stay manual (see `V1_OWNER_CHECKLIST.md`); real use is expected to cover them. Completion Catcher is passive only: it is "not observed" until a real Claude Code turn finishes.
