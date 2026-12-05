# Brief: High Templar extension for the MX Creative Console

Date: 2026-12-05
Status: **Approved design, docs only. Do not start production code from this brief alone.** Implementation begins in High Templar's Phase 6, after its transport spike and the hardware checks below.

Authoritative sources (firestarterpro/high-templar, branch `feature/winui3-2-0` once merged):
- Contract: `docs/contracts/logi-surface-v1.md` (wins on any conflict)
- Spec: `docs/handoffs/2026-12-05-logi-console-integration-spec.md`

## What Logi Cool J builds

A High Templar surface hosted in the **v2 Logi Actions SDK plugin** (dial callbacks, `BitmapBuilder` rendering and `PluginDynamicFolder` are already proven there; see `reports/phase3-capability-discovery-report.md`).

1. **Pipe client.** Connects to High Templar's per-user named pipe, sends `hello` with surface metrics, checks the major version and the `capabilities` map, subscribes to views, reconnects with backoff and re-subscribes. Shows a "High Templar offline" or "needs update" tile when not connected.
2. **Page manifests.** Five pages as data (tile bindings to view fields and intents, plus dial and roller bindings): Modes, Takes, Storm Lens, Selected Text, Session. Layouts are in the spec, section 3. New pages are new manifests, not protocol changes.
3. **Tile renderer.** Draws text, glyphs, state and selection into 116x116 bitmaps. Never puts transcript text in command display names.
4. **Toast overlay.** Draws High Templar `toast` events on the centre tile for `ttlMs`, then restores the tile.
5. **Dial quantizer.** Accumulates tick bursts into steps (tunable, start at 1 step per 3 ticks) and sends `mode.step`, `selection.step` or the page's dial intent. The server applies the soft stop.
6. **Controls.** Dynamic folder with `Navigation = None`. Dial press is an **optional** binding; an assigned Dialpad button is the **required** fallback for every dial-press action. Roller pages Grid Lens. Range Lens Extend appears only if `selection.range` is offered.

## What Logi Cool J must not do

- Parse, chunk, rewrite, cache to disk or permanently store transcript text. High Templar owns text, chunks and selection.
- Log any message body marked `sensitive`. Log only kind, name, id, correlation, size and latency.
- Create its own clipboard policy, prefix lock or pack logic. Show what High Templar publishes.
- Capture photos, screenshots or recordings of the keypad showing real transcript text without the owner's approval for that test. Use a synthetic demo take.
- Put owner mappings, button assignments or hardware evidence in this public repo. Those belong in `logi-cool-j-private`.
- Stop the Logitech processes. Use the existing owner-confirmed stop mode if needed.

## Hardware checks to run first (each needs one bounded test notice and the owner's yes)

1. Big-dial press: does it exist and which callback reports it?
2. Dynamic-folder persistence when another app takes focus (the dictation target), with the pages in the global profile and with app-specific profiles present. **Highest risk.** Fallbacks: an opener key on every app profile, or the v3 direct adapter.
3. Dialpad buttons and roller delivery inside a dynamic folder.
4. Keypad physical page buttons inside a dynamic folder.
5. Whether the Logi plugin service logs display names or images.
6. Readable characters per tile at a comfortable minimum font (confirms `maxCharsPerTile`, default 34).

## Done means

All five pages work against a High Templar simulator, reconnect survives a High Templar restart and Windows sleep, no sensitive body appears in any log (checked by a test that greps the logs for synthetic text), and the owner accepts the live test.
