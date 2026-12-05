# High Templar integration (consumer side)

Status: consumer built, transport pending. Decision: D29 in `V1_ARCHITECTURE_LOCK.md`.

High Templar is a separate dictation app with its own build thread. It defines the contract (its directive, section 11). This document is Logi Cool J's side: what it consumes, what it owns, and what waits on High Templar.

## Ownership split

| High Templar owns | Logi Cool J owns |
|---|---|
| Dictation state, transcripts, transformations | Device inputs (Keypad, Dialpad) and their feedback |
| Insertion into the target app, history | Keypad and Dialpad mappings, profile presentation |
| Diagnostics and logs for dictation | Reconnection, honest unavailable / mismatch / stale display |

Logi Cool J never stores, logs or forwards transcript text, audio or keys. Transcript summaries shown on tiles are short (at most 40 characters), held in memory only, and never persisted or logged. Recorded diagnostics, events, history and Dashboard API output carry state and reason codes only.

## Contract consumed (version "1.0")

Code: `LogiCoolJ.Contracts/Runtime/HighTemplarContracts.cs`. Major versions must match; a different major reads as `VersionMismatch` with both versions shown.

Commands (exact names): `record.toggle`, `record.hold.start`, `record.hold.stop`, `mode.list`, `mode.select`, `transcript.recent.list` (max 3), `transcript.select`, `transcript.transform`, `transcript.copy`, `transcript.insert`, `app.open`, `logs.open`.

State and events consumed: service availability, contract version, current dictation state, current mode, active transcript identifier, last three transcript summaries, active transcript selection, last insertion result, structured failure reason, connection/version mismatch. They arrive as one immutable `HighTemplarSnapshot` per update; every update also counts as the liveness signal.

Failures are structured (`HighTemplarFailure`: reason enum, short code, short detail). Messages shown to the owner come from the reason enum only, never from peer-supplied text.

## Runtime pieces

- `IHighTemplarClient`: command methods (one per contract command), `Snapshot`, `Status`, `Changed`.
- `IHighTemplarTransport`: the seam. `ConnectAsync` (handshake with peer version), `SendAsync`, `SnapshotReceived`, `Disconnected`.
- `HighTemplarService`: owns connection state (Unavailable, Connecting, Connected, VersionMismatch, Stale with last-observed age), version negotiation, reconnect backoff (1 s doubling to 30 s, reset on success) and the command mapping. Stale (no update for 45 s) still lets a command try; a failed send marks the link down.
- `NullHighTemplarTransport`: the default. Always unavailable, never retries. Replaced when `RuntimeOptions.HighTemplarTransport` is set.
- `FakeHighTemplar`: test project only.
- Recovery action `reconnect-high-templar`; Dashboard API `GET /api/high-templar/status` (state only) and `POST /api/high-templar/reconnect`.

## Built-ins

One per contract command, prefixed `high-templar.`: `record.toggle`, `record.hold.start`, `record.hold.stop`, `mode.list`, `mode.select` (`modeId`), `transcript.recent.list`, `transcript.select` (`transcriptId`), `transcript.transform` (`transformId` optional), `transcript.copy`, `transcript.insert`, `app.open`, `logs.open`. Helpers: `mode.next`, `mode.previous`, `transcript.slot1`, `slot2`, `slot3` (select), `transcript.next`, `transcript.previous`, and `show` (opens the keypad page).

Safety: `transcript.insert` is consequential. It needs a deliberate press (a recipe or routine is blocked), an explicitly selected transcript, and a connected, compatible High Templar. Dial and roller rotation can only reach `mode.next/previous` and `transcript.next/previous` (reversible). Copy, transform and open default to the selected transcript, then the active one.

## Hardware presentation

`high-templar.show` (a tile on the example "tools" view) opens the page:

```
Record   Mode      Transform
Slot 1   Slot 2    Slot 3
Copy     Insert    Open
```

Record is state-colored (recording, processing, ready, failed). Tiles go dark with `OFF` when High Templar is unavailable, `VER` on a version mismatch and `OLD` when stale. The selected slot is highlighted; Insert shows the last insertion result. Dialpad: large dial = mode, roller = transcript slot, buttons Choose and Back as in the profile. Hold-to-talk is supported by the `record.hold.start` and `record.hold.stop` built-ins; binding them to key press and release is left to a later mapping because the Keypad projection does not yet route a hold release to an action.

## What waits on High Templar

1. The transport choice (named pipe or another local mechanism) from High Templar's transport spike. Until then `NullHighTemplarTransport` is used and everything shows unavailable.
2. The exact wire encoding of the snapshot and commands; the transport adapter maps it onto `HighTemplarSnapshot` and `HighTemplarCommandResult`.
3. Confirmation of the stale threshold (45 s assumed) and whether High Templar sends heartbeats while idle.
4. A Dashboard panel (the status endpoint exists; the TypeScript mirror and panel are not built).
