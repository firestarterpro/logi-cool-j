# Logi Cool J project status

Last updated: 2026-12-05

## Feature status pointer (2026-12-05)

v1 and the Devices phase 1 work (PRs 11, 13, 15, 16, 17) are merged into master. The dated implemented / intended / pending breakdown lives in the private repo: `docs/handoffs/2026-12-05-feature-status.md` in `firestarterpro/logi-cool-j-private`. Pending owner checks: Lift off/on, Windows power fix with one sleep/wake, a Keys & Buttons run against a live host. Tier 4 firmware stays read-only.

## v3 v1 status (2026-12-03)

- Implemented on branch `v1/integration`: direct Keypad/Dialpad service, runtime, host, Dashboard, hook relay, and the four experiences (MasterShell, Ready Workspace, Completion Catcher, Text Forge).
- Tested synthetically only (simulator and synthetic data; Dashboard smoke test). Review findings from the build were fixed.
- Awaiting owner physical tests: `v3/docs/V1_OWNER_CHECKLIST.md`. Sleep/wake re-acquire is still unproven.
- Evidenced earlier on real hardware (private evidence): cold USB replug with page-key divert, Options+ recovery after direct use, plugin-route Dialpad callbacks, direct Bluetooth Dialpad input.
- v2 and Logitech Options+ are kept as the fallback until v1 daily use is proven. Ref Drafts is no longer used.

## Current status

**v2 active and operational (v1 pending physical tests).** The owner reports that Logi Cool J is installed and in current use with the Logitech MX Creative Console.

Evidence basis: `owner_statement` recorded 2026-11-29. This supersedes older repository wording that classified all device operation as untested.

## Evidence boundaries

- Repository software tests, builds, converters, browser tools, and plugin packaging remain documented in `README.md` and `FINISH_REPORT.md`.
- Current real-device operation is owner-verified.
- This status does not claim that every optional fallback profile, every device-test key name, every target application, or every edge case has been individually retested.
- Future device-specific failures should be recorded as scoped findings rather than reverting the whole project to "device verification pending."

## Portfolio classification

- Lifecycle: active
- Runtime status: operational in current owner use
- Platform: Windows, Logitech MX Creative Console, Logi Options+
- Primary implementation: v3 v1 (.NET 8 host, runtime, direct hardware, Dashboard) awaiting owner tests; v2 (browser/YAML `.lp5` tooling plus the .NET 8 plugin) is the fallback
- Remaining verification: only specific untested fallbacks or edge cases documented in `FINISH_REPORT.md`
