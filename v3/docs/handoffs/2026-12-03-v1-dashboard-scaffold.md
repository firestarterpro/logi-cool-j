# 2026-12-03 V1 Dashboard Scaffold

## Decision

Prepare the public, generic project structure for one integrated Logi Cool J v1 while keeping the complete owner build packet and owner profile private.

## Scope

The v1 product contains MasterShell, Ready Workspace, Completion Catcher, and Text Forge on shared foundations. Direct hardware is the intended runtime direction; the v2 Logitech plugin remains compatibility and rollback support during migration.

## Orchestration

The lead architecture/integration thread owns decisions and reconciliation. Scoped implementation threads build defined components. Fast support threads gather inventories, logs, classifications, and repetitive evidence. An expensive final-review model is owner-gated and must not be opened automatically.

## Branch relationship

This scaffold branch is based on the Phase 3 reconciliation branch and should not merge independently ahead of its base without rebasing or retargeting. The existing cleanup PR remains separate from the v1 implementation work.

## Next checkpoint

Load the private owner packet locally, reconcile the latest private Phase 4 evidence, finalize the implementation plan, then build all four experiences without restarting the product interview.
