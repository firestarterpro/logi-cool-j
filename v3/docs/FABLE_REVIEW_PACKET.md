# Fable Review Packet: Logi Cool J v1

Prepared 2026-12-03 by the v1 director. Branch `v1/integration` (PR #11), about 20,950 added lines in `v3/` across 21 commits. Owner decides whether to open a Fable review.

## 1. Architecture (one paragraph)

One .NET 8 desktop host (`apps/host`) runs the Hardware Service, the Runtime and a loopback Dashboard API (127.0.0.1, random port, per-launch bearer token, Origin check). The Dashboard is a Vite + Preact app shown in a WPF window filled entirely by one WebView2 control (no WPF overlays, avoiding airspace issues). The Hardware Service speaks HID directly to the Keypad (three vendor collections, JPEG LCD packets, HID++ page-key divert, brightness) and HID++ over Bluetooth to the Dialpad; a simulator implements the same interface. The Runtime holds the Action Library (census-compatible records, separate execution bindings), context capture, privacy router, fingerprinted staging and approval, bounded PowerShell execution, workspace manager, completion engine (Claude Code hook relay -> inbox files) and deterministic Text Forge. Data lives in `%LOCALAPPDATA%\LogiCoolJ`; the owner profile and hardware evidence live in a separate private repository. Details: `V1_ARCHITECTURE_LOCK.md` (D1-D17).

## 2. Important decisions

- Copied commands are always staged; approval is a SHA-256 fingerprint over text, shell, directory, project, return target and revision, with expiry; only hash-verified allowlisted read-only routines run immediately (executed from a verified private copy).
- Keypad confirmation is two-press arming; rotation never commits; recipes and routines can never run a staged command.
- Exit status is honest: failed native commands and non-terminating errors are not reported as success.
- The hook relay records metadata only (no message, prompt, transcript or command text) and always exits 0.
- Auto hardware mode never claims devices while Logitech software runs; take-over and hand-back are explicit.
- The render path is motion-ready (latest-wins render owner, tile diffing, overlap-aware remembered regions) without building animation.

## 3. Meaningful diffs to read first

| Area | Files | Lines (approx.) |
|---|---|---|
| Approval and execution boundary | `services/runtime/LogiCoolJ.Runtime/Staging/*` | core of safety |
| Hardware protocol | `services/hardware/LogiCoolJ.Hardware/Adapters/*`, `Protocol/*`, `Render/*` | 4,800 total hardware |
| Projection and gestures | `services/runtime/LogiCoolJ.Runtime/Hardware/HardwareProjection.cs` | arming, routing |
| Privacy | `services/runtime/LogiCoolJ.Runtime/Privacy/PrivacyRouter.cs` | detection, redaction |
| Host API | `apps/host/LogiCoolJ.Host/Api/*` | token, nonce, Origin |
| Completion | `apps/hook-relay`, `services/runtime/.../Completion/*` | inbox, dedupe, mirrors |

## 4. Test results (local, 2026-12-03)

- 119 hardware synthetic tests, 178 runtime tests: all pass. 7 hardware tests are opt-in and were not run (owner devices).
- Dashboard Playwright smoke in simulator mode: 9/9.
- Multi-agent review: 5 dimensions, each finding challenged by a skeptic; 53 confirmed (3 high, 17 medium, 33 low), all high and medium fixed with tests; 5 lows left by decision (see the build handoff).

## 5. Real-use findings

- Live Claude Code turn -> relay -> Completion Catcher ingested a "completed" event with metadata only.
- Processes started from the packaged Claude desktop app have `%LOCALAPPDATA%` writes virtualized; setup now runs from a normal PowerShell window and the Catcher also reads the package mirror inbox. Owner installer run: SUCCESS.
- Earlier owner hardware runs (private evidence): cold replug, Options+ recovery after direct use, direct Bluetooth Dialpad input, full-canvas and per-tile frame rates.

## 6. Known limitations

- Not yet run on the physical devices through the new C# adapters (owner checklist pending).
- Options+ and direct mode cannot run at the same time; sleep/wake re-acquire unproven; Dialpad reporting read-back has no known getter.
- Return-to-source uses foreground window evidence; no chat deep links.
- AI transforms are disabled adapters; v1 is deterministic and offline.

## 7. Security and privacy boundaries

Loopback-only API with bearer token, Origin check and review nonces; no outbound network in v1; secrets never stored (credential-authority broker stub); redaction for persisted staging, history and diagnostics; public repo contains only synthetic fixtures; owner data in the private repo; hook relay metadata-only.

## 8. Unresolved risks

1. HID protocol details proven by Python probes are re-implemented in C# and unverified on hardware (restore flags with the valid bit, overlapped I/O via FileStream).
2. PowerShell exit-status epilogue may misclassify unusual scripts (e.g. scripts that set `$LASTEXITCODE` deliberately).
3. Window-reuse and return-target heuristics may pick the wrong window in edge cases.
4. Secret detection is pattern-based; novel formats pass as normal text.
5. The single host process couples hardware faults to the Dashboard lifetime.

## 9. Questions worth Fable's time

1. Is the approval fingerprint plus two-press arming sufficient against replayed or racing hardware events and API calls, or is there a TOCTOU path left between approve and run?
2. Review the Keypad/Dialpad adapters against the HID++ 2.0 semantics for REPROG_CONTROLS_V4 divert/restore and the LCD packet framing: anything likely to wedge the device or leave it diverted after a crash?
3. Is the PowerShell execution wrapper (stdin/temp script, epilogue, kill tree, bounded capture) correct for Windows PowerShell 5.1 and pwsh 7 edge cases?
4. Does the loopback API plus WebView2 token injection hold against a malicious local web page or another local user?
5. Is the single-process host the right call for v1 recovery, or should the hardware service move out of process now?
