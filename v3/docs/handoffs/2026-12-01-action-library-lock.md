# 2026-12-01: Action Library architecture locked

## Decision

Logi Cool J v3 will be designed as a hardware-facing action library for the current portfolio, not as a rigid nine-key layout editor.

The canonical decision is `v3/docs/ACTION_LIBRARY_ARCHITECTURE.md`.

## Reasoning

Starting with keypad pages would prematurely mix capabilities, implementation ownership, task context, risk, and physical placement. The new model separates Actions, Recipes, Providers, Collections, Surfaces, and Context. Menus and hardware arrangements become generated, editable views of that registry.

This preserves useful capabilities now while allowing implementations to move into their proper project repositories later.

## Selected initial projects

Observatory, Storage Index, Templar Nexus/Gateway, Oracle, Patch Probe, Nydus Canal, Arbiter/Spawning Pool, stacks-attacks, Model Shortlist, and High Templar: Psionic Speech.

## Guardrails

Do not reopen the core taxonomy merely to organize hardware slots. Revise it only when implementation evidence or sustained daily use reveals a missing category, unsafe boundary, or non-composable action type.

Do not build the full Console yet. The next phase is the provider/action census and machine-readable seed schema, followed by hardware evidence and runtime evaluation.

## Next checkpoint

Produce a provider-by-provider census that classifies existing and candidate capabilities using the locked metadata, identifies current implementation and intended owner, and separates working, candidate, needs-proof, obsolete, and retired entries.
