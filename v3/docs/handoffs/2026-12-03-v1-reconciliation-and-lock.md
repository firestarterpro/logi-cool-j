# 2026-12-03: v1 branch reconciliation and architecture lock

## Reconciliation

- A private repository now holds the owner half: Phase 4 direct-hardware evidence (`37862dc`), the Phase 2 provider/action census (`04f98cc`), the preserved local master (`5f4ea81`) and the owner-named originals of the Action Library lock. Nothing was deleted; the local preservation branch and the Codex clones are untouched.
- A read-only audit labelled every file in PRs #8, #9, #10, the census and Phase 4 (public / private / redact / private-deferred). Results stay in the owner's local diagnostics folder.
- PR #8: owner project names and infrastructure roles were replaced with role names (governance registry, repository index, credential authority and so on). Same decisions, no owner identity.
- PR #9: user-profile paths, an absolute `file://` link and the new Ref Drafts install path were replaced with neutral references. Lines that were already on `master` before this work were left for the deferred public/private split.
- Merged in dependency order: #8 -> #9 -> #10 (`5be204d`). The tracked personal layout (`lp5-build/keypad-layout.yaml`, `v2/keys.yaml`) stays deferred to the public/private split, as decided earlier.

## Architecture lock

`v3/docs/V1_ARCHITECTURE_LOCK.md` records D1-D17. Reasoning highlights:

- One host process (WPF + full-window WebView2) avoids WebView2 airspace problems and keeps v1 easy to start, stop and recover. The loopback API keeps the Dashboard decoupled and browser-testable.
- JSON profile + JSONL history keep everything inspectable without a database.
- Approval is a fingerprint over command, shell, directory, project, return target and revision, so any change voids it by construction.
- Completion events arrive as inbox files written by a tiny hook relay, so events survive a stopped host and no listener is exposed to tools.

## Conflicting evidence

- The owner brief lists cold-replug as proven; the Phase 4 commit `37862dc` adds the cold-replug probe but no recorded result. Treated as owner-observed; a recorded rerun is on the physical checklist.
- "82 fps underglow" appears only in the commit message. v1 does not depend on that figure.
- Phase 4 ran with Logitech software closed. Direct mode and Options+ are not proven to coexist, so v1 offers an explicit take-over / hand-back flow instead of assuming coexistence.

## Parked

- Moving any Phase 4 probe code to public: needs a line-level provenance check (one reference has no licence; never copy it).
