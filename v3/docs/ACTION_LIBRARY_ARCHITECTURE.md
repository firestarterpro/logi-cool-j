# Logi Cool J v3: Action Library Architecture

Status: LOCKED design decision
Date: 2026-12-01
Scope: capability model and action organization, not hardware layout

## Decision

Logi Cool J v3 is a hardware-facing action library for the owner's current portfolio. It is not primarily a nine-key layout editor.

Actions exist independently of keys, pages, menus, devices, and visual layouts. Hardware surfaces are generated views of the library, selected by task, context, risk, and current application. Physical organization is deferred until the action system and hardware capabilities are understood.

The library may initially record more capabilities than the hardware exposes. Entries may later be removed, relocated, or implemented by their owning projects without changing their user-facing identity.

## Core entities

### Action

One reusable capability, such as opening the usage dashboard, refreshing repository intelligence, locking the credential vault, or starting dictation.

### Recipe

A deterministic composition of actions, such as selecting a project, consulting the skills library, retrieving repository context, and copying a grounded prompt.

### Provider

The implementation boundary that supplies actions. Providers may be system, project, tool, web, recipe, or Logi-owned adapters.

### Collection

A logical grouping for discovery. Collections are not fixed hardware pages. Examples include Development, Server, AI Operations, Project Maintenance, and Voice.

### Surface

A place where an action can appear: keypad key, dial clockwise, dial counter-clockwise, dial press, roller, dialpad button, dynamic folder, desktop Console, prompt palette, or contextual overlay.

### Context

The state used to rank or reveal actions: current project, current application, selected text, clipboard content, active task, hardware state, risk level, and user-selected mode.

## Action categories

### Open / Navigate

Gets the user somewhere without changing authoritative state.

Examples: open application, project, folder, website, repository, section, terminal, or activate an existing window.

### Copy / Paste Prompt

Produces a curated reusable prompt for an LLM conversation. Prompt entries belong to a shared Prompt Library and may reference project authorities without duplicating their documentation.

Examples: Consult Skills, Update the governance registry, New Install, App Updated, Investigate Bug, Reconcile Project, Refresh the repository index, Create Handoff, Verify Completed Work.

### Direct Action

Performs one deterministic operation.

Examples: refresh, start, stop, sync, validate, approve, reject, apply, lock, clear clipboard, start dictation, stop dictation.

### Macro / Recipe

Chains deterministic capabilities. AI is not required during execution unless an explicit AI action is part of the recipe.

Examples: scan then analyze; capture then transform then paste; open project then terminal then agent; stop then update then restart.

### AI Query / Transform

Uses AI to explain, classify, rewrite, compare, recommend, or draft. AI outputs are proposals unless the action is explicitly read-only.

Examples: explain selection, fix this, summarize, recommend model, transform dictated text, generate a candidate action.

### Select / Query

Retrieves or chooses an entity for another action.

Examples: choose project, search files, search skills, select model, search vault, recent items, select provider.

### Edit / Create

Creates or changes structured information through an editor, form, proposal, or approval flow.

Examples: new project, add credential, add action, create prompt, create handoff, update project record.

### Review / Approval

Presents consequential work for a decision. Review actions must not silently execute the reviewed change.

Examples: preview diff, validate, approve, reject, compare before/after, review deployment, review migration.

### Status / Live State

Displays information and may dynamically change appearance.

Examples: capacity, server health, storage free, index freshness, current model, plugin connection, vault lock, patch pending, dictation active.

### Context / Mode

Changes how other actions are ranked or interpreted.

Examples: current project, coding mode, research mode, server mode, dictation mode, previous context, next context.

## Required metadata

Every library entry must support these fields, even when some are initially null:

- id: stable machine-readable identifier
- name: concise user-facing label
- description: outcome and intended use
- category: one primary category from this document
- secondaryCategories: optional additional categories
- providerId: implementation provider
- ownerProjectId: authoritative project, when applicable
- implementation: current execution adapter or unresolved
- inputs: none, clipboard, selected text, current project, voice, picker, parameters, or structured object
- output: clipboard, window, result, state change, proposal, approval request, or status
- risk: read, local-write, git-write, server-write, deploy, sensitive, or destructive-prohibited
- confirmation: none, review, approve, or typed confirmation
- surfaces: compatible hardware/UI surfaces
- contexts: where the action should be suggested
- composable: whether recipes may call it
- readiness: working, candidate, needs-proof, obsolete, or retired
- evidence: source file, project record, runtime observation, owner decision, or public documentation
- migrationNotes: current v2 mapping or future owner transition
- display: icon, color token, label, badge, and live-state mapping

## Ownership rules

- The governance registry owns project inventory, durable cross-project rules, and governance.
- The repository index owns repository intelligence and retrieval state.
- The skills library owns reusable skills and capability guidance, not the underlying engines or credentials.
- The credential authority owns credentials and secret authority.
- The server-operations project owns server configuration and operations records.
- The usage observer owns usage and capacity observations.
- The approval-gated executor owns deterministic approval-gated execution transactions.
- The project launcher remains a focused portfolio launcher, not a second authority.
- Each project owns the implementation of its domain-specific actions.
- Logi Cool J owns discovery, assignment, presentation, composition, hardware adaptation, invocation routing, and local action-library state.

Logi Cool J may temporarily wrap a script or shortcut while an owning project lacks a stable interface. The entry must record the intended owner so the implementation can move later without changing the action identity.

## Risk and safety rules

- Secrets never appear in hardware labels, tiles, logs, prompts, telemetry, or previews.
- Permanent deletion is prohibited. Cleanup routes to the Recycle Bin where supported.
- Deploy, spend, server mutation, secret access, and consequential writes require their authority's approval flow.
- AI may propose actions and recipes but does not grant itself execution authority.
- Review and approval actions remain distinct from execution actions.
- Offline or unavailable providers must fail visibly and preserve the last valid hardware state.
- Status must reflect observed state, not inferred success.

## Selected initial providers

The first provider census is limited to current selected projects. They are named here by role; the owner's concrete project names for each role live in the private profile.

Roles:

- The usage observer
- The repository index
- The project launcher
- The skills library
- The approval-gated executor
- The server-operations project
- The credential authority
- The governance registry
- The model guide
- The dictation provider

The provider list is intentionally extensible. Adding a provider must not require redesigning hardware layouts.

## Shared cross-project recipes to preserve

- New Install
- App Updated
- Fix This
- Consult Skills
- Update Stack
- Refresh Index
- Reconcile Project
- Finish Project Work
- Talk to Project
- Ask About This
- Fix What I Am Looking At
- Full Checkpoint

These are library candidates, not automatically approved implementations.

## Action Workshop

The Action Workshop accepts natural language, voice, selected text, or structured inputs and produces a candidate Action or Recipe.

Flow: describe intent, identify providers, generate candidate schema, validate capabilities and risk, preview steps, request approval when required, save to the library, then assign to surfaces separately.

AI proposes. Deterministic validation and provider authority control saving and execution.

## Smart presentation

Menus are generated views, not architecture.

Ranking may consider current application, current project, recent use, selected text, provider availability, risk, hardware surface, and explicit mode. The same action may appear in multiple task-oriented views without being duplicated.

The system must allow manual pinning and editing because context ranking will never replace the owner's judgment.

## Explicit non-decisions

This decision does not choose:

- a fixed nine-key layout
- pages or workspace organization
- GPUI, WebView2, Tauri, or another Console runtime
- JSON versus SQLite persistence
- Named Pipes, HTTP, WebSocket, or another transport
- final Logitech plugin bindings
- which candidate actions survive daily-use testing

Those decisions follow evidence from the provider census, hardware spike, and runtime bake-off.

## Acceptance criteria

The architecture is implemented correctly when:

1. An action can exist without being assigned to hardware.
2. One action can appear in several generated task views without duplication.
3. An implementation can move from a Logi wrapper to its owning project without changing the action ID.
4. Review, approval, and execution remain separately represented.
5. Prompts, direct actions, AI transforms, status, queries, and macros share one registry without becoming indistinguishable.
6. Provider unavailability does not corrupt library or hardware state.
7. New projects and action types can be added without redesigning the core model.
8. The owner can override ranking, pin actions, edit entries, and retire obsolete actions.

## Next phases

1. Provider and action census for the ten selected projects.
2. Machine-readable schema and seed-library proposal.
3. Hardware/API evidence spike, including dynamic workspace behavior.
4. Console runtime bake-off.
5. Storage and IPC architecture lock.
6. Hallmark app-screen design system.
7. v3 implementation and migration.
8. Daily-use validation, ownership migration, and legacy retirement.
