# High Templar transport spike (2026-12-05)

Run: `dotnet run --project v2/tools/HighTemplarSpike` on the owner's PC (Windows 11, .NET 8.0.428).
Server: the **real** High Templar engine, `HighTemplar.Engine.dll` from the `feature/winui3-2-0` build in `high-templar-wt` (Surface code unchanged on `origin/feature/winui3-2-0` at `b2e5eda`), i.e. `SurfacePipeServer` + `SurfaceEndpoint` on a current-user named pipe. Host: a spike `ISurfaceHost` with synthetic text (every chunk carries a marker string). Client: the Logi Cool J `SurfaceClient` + `SurfaceController` from this branch.

Result: **30 of 31 checks pass.** The one failure is a High Templar gap (G1 below), not a transport problem.

| Result | Check | Note |
|---|---|---|
| pass | pipe name: client derivation equals High Templar's NameFor(current SID) |  |
| pass | connect + hello + subscribe, first lens snapshot | 95 ms |
| pass | capabilities: lens.grid offered |  |
| pass | capabilities: selection.range offered | Range Lens shown |
| pass | lens is 3x3 with page metadata | pages=9 chunks=80 |
| pass | chunks fit maxCharsPerTile 34 | longest=30 |
| **fail** | non-lens views publish data (session/modes/takes/usage) | GAP: server answers view.subscribe ok with no snapshot and never sends view.changed for these views |
| pass | ping round trip | median 0 ms, max 0 ms |
| pass | tile press -> selection.set -> selection.changed |  |
| pass | selected tile drawn selected |  |
| pass | dial 3 ticks -> selection.step +1 |  |
| pass | dial past tile 9 turns the page | sel=10 page=1 |
| pass | roller -> lens.page +1 |  |
| pass | roller -> lens.page -1 |  |
| pass | corner cues on a middle page |  |
| pass | Extend + tile -> Range Lens |  |
| pass | range drawn as one passage |  |
| pass | Extend off -> selection.collapse |  |
| pass | press selected tile again -> Selected Text page |  |
| pass | Copy -> host copy with the selected text (inside High Templar only) |  |
| pass | Retransform without an editor answers a clean error | code=unavailable |
| pass | host intents pass through (record.toggle) |  |
| pass | unknown intent -> unsupported |  |
| pass | new text pushes a fresh lens |  |
| pass | stale selection answered | code=stale_selection |
| pass | server stop -> surface shows offline | 25 ms |
| pass | offline face on centre tile |  |
| pass | restart -> reconnect, re-hello, re-subscribe, fresh snapshot | 918 ms after restart |
| pass | major mismatch answered version_mismatch by the real endpoint |  |
| pass | no synthetic text in client log | 122 lines |
| pass | no synthetic text in server trace | 119 lines |

The transport recommended in contract section 2 holds: per-user pipe name agrees on both sides, newline JSON works, round trips are under 10 ms, a server restart is detected in tens of milliseconds and the client is back (re-hello, re-subscribe, fresh snapshot) within about a second. No synthetic text appeared in either side's log or trace.
