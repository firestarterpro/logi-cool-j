# Logi Cool J: Spawning Pool contract state mapping (2026-12-06)

## Change
Contract v1 (`1.0.0`, frozen at `62b6be6`) consumer rule: a payload that fails to parse, or that contains a forbidden secret-style field, maps to `unavailable`. `unsupported-version` is reserved for a requested contract version or contract identity this build does not speak.

## Verification
- Acer: `v2/LogiCoolJ.sln` build 0 warnings, 0 errors. Surface tests 57 of 57 pass. Core tests 43 pass, 1 fails.

## Boundaries
- Reads only the `spawning-pool` CLI `contract-v1` document. No direct SQLite access. No secret values.
- Pull request is still a draft and is not merged. Merge is an owner decision.

## Known pre-existing issues
- `PlanningTests.RealLayoutPlansEveryKey` hard-codes a path under `stacks-attacks`; it fails the same way on base `master`. Environment-dependent, not caused by this change. Optional follow-up: make the path configurable.
