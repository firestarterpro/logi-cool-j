# V1 Architecture

Status: implementation baseline

## Goal

Build one standalone local-first Logi Cool J v1 around four integrated experiences: MasterShell, Ready Workspace, Completion Catcher, and Text Forge.

## Components

### Dashboard

Desktop detail surface for authoring, review, provider configuration, history, diagnostics, recovery, and complex approvals. The hardware remains glanceable and fast; the Dashboard does not turn the Keypad into a miniature desktop UI.

### Hardware Service

Owns direct Keypad and Dialpad adapters, device discovery, event timing, gestures, render submissions, brightness, reconnect, last-known-good state, and clean device release. The existing Logitech SDK plugin remains a compatibility adapter.

### Runtime

Owns Action Library identity, recipes, context snapshots, project/source/window resolution, workspace preparation, execution requests, result capture, completion events, transformations, and provider health.

### Policy Boundary

AI may classify, transform, recommend, or draft. Deterministic systems and the owner control execution. Arbitrary copied commands are staged for review. Approval is scoped to the exact command, target, shell, project, and current content.

### Provider Adapters

Provider adapters expose capabilities without becoming new authorities. A project remains authoritative for its domain behavior and data.

### Private Profile / Public Framework

The public framework contains contracts, synthetic examples, device adapters, generic runtime behavior, and user-extensible cartridge interfaces. The private profile contains owner paths, provider mappings, actions, recipes, assignments, and infrastructure references.

## Shared primitives

- Action and Recipe registry
- Context Snapshot
- Project Resolver
- Window and Source Resolver
- Clipboard Snapshot
- Privacy Route
- Workspace Preparation
- Staging Transaction
- Execution and Approval Request
- Result Capture and Return Target
- Completion Event
- Transform Request
- Hardware Projection
- Provider Health
- Diagnostics Event

## V1 experience flow

### MasterShell

Capture explicit clipboard input, resolve trustworthy context, stage the exact command, display shell/project/directory/source, run only after the required approval, capture bounded results, then copy or return them.

### Ready Workspace

Resolve a registered workspace once, reuse existing windows where verified, prepare independent resources in parallel, and expose partial success and recovery.

### Completion Catcher

Consume documented or locally verified tool events, correlate each event with project/window/source, deduplicate late events, show age and health, and return the owner to the correct work without stealing focus.

### Text Forge

Transform explicitly selected or copied text through deterministic templates first, then optional local or approved remote transformations. Preserve the original and display the chosen privacy route.

## Non-goals for v1

- Firmware modification
- Universal screen scraping
- Arbitrary copied-command auto-run
- A general AI agent
- A second project registry
- Public owner configuration
- Uninstalling Logitech software before standalone daily-use validation
