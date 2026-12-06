# 2026-12-06 Media manifest review converter

Decision: Logi Cool J gets a converter, not a runtime change. It reads a Science Facility manifest and writes a review file of library actions and provider bindings.

Why:
- Logi has no media concept. The extension point is `library.actions.json` and `bindings.json` (`ActionInvoker` `provider` kind).
- The Science Facility manifest is path-free by design (draft branch `claude/project-thread-9i4s1z-phase-b-c`, `consumers/spacecraft_consumer.py`). So a binding cannot launch a file. It names a `clip.open` capability that a future provider adapter must implement.
- `dotnet` is not available in the cloud container, so no C# changes were made or built.

Rules kept: no device behaviour changes; no profile writes; confirmed-only by default; candidate states labelled; path fields refused; contract and schema versions checked.

Open: the `science-facility` provider adapter, and the owner's choice of keypad surfaces. Both are later steps.
