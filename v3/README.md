# Logi Cool J v3

Logi Cool J v3 is a local-first control surface for the Logitech MX Creative Keypad and Dialpad.

## Product boundary

- `apps/dashboard`: desktop configuration, review, recovery, diagnostics, and authoring experience.
- `services/hardware`: direct device adapters, input events, rendering, reconnect, and device state.
- `services/runtime`: action execution, recipes, context, provider routing, completion events, and transformations.
- `packages/contracts`: stable public contracts shared by apps, services, tests, and cartridges.
- `packages/ui`: reusable UI primitives that do not contain owner-specific data.
- `cartridges/examples`: synthetic public examples only.
- `tests`: contract, simulation, integration, and hardware-test boundaries.
- `docs`: product architecture, privacy boundaries, decisions, and handoffs.

Owner-specific paths, provider records, recipes, assignments, secrets, and infrastructure stay outside this public tree in a local private profile.

## Current status

The architecture, Action Library taxonomy, direct-hardware evidence, and experience direction are inputs to the v1 build. The existing v2 implementation remains a compatibility and rollback route until standalone daily use is proven.

## v1 experiences

The first integrated release includes four experiences on shared foundations:

1. MasterShell / PowerShell Relay
2. Ready Workspace
3. Completion Catcher
4. Text Forge

These are modes over one runtime, not four separate applications.
