# Reversible settings engine

Implements the Tier 3 rule of `REVERSIBILITY_AND_TEST_POLICY.md` (lock row D32).

## Tiers

| Tier | Meaning | Engine behaviour |
|---|---|---|
| 1 Runtime | Cleared by release or power cycle | Writable |
| 2 RecoverableConfig | Ordinary Logitech or Options+ configuration | Writable |
| 3 SystemSnapshot | Windows power, services, registry | Writable with snapshot, readback, auto rollback |
| 4 ResearchOnly | Undocumented persistent firmware | Never written; `Apply` returns Refused |

## How Apply works

1. Refuse Tier 4 (no write is attempted).
2. Read the current value. Save it as the Original in a JSON snapshot (atomic write). If a snapshot already exists the first Original is kept; later applies never overwrite it.
3. Write the desired value, read it back, validate.
4. On an exception or a failed validation, write the Original back, read back again and report `RolledBack` or `RollbackFailed`. A failed rollback keeps the snapshot.

`Restore` writes the stored Original, reads back, validates, and clears the snapshot only on success. `RestoreAll` restores every snapshot (crash recovery, Hand Back). Snapshots survive process restarts.

## Windows power family

- USB selective suspend, plugged in and on battery (current scheme).
- "Allow the computer to turn off this device" for each Logitech PnP device (needs an elevated shell to write; without it the write fails clearly and the engine rolls back).

The "fix" sets selective suspend to 0 (disabled) and allow-turn-off to false. The OS sits behind `ISystemPowerBackend`; unit tests use a fake backend only.

## CLI (InputProbe)

```
dotnet run --project v3/tools/LogiCoolJ.InputProbe -- settings list
dotnet run --project v3/tools/LogiCoolJ.InputProbe -- settings apply-power-fix
dotnet run --project v3/tools/LogiCoolJ.InputProbe -- settings restore all
dotnet run --project v3/tools/LogiCoolJ.InputProbe -- settings restore <id>
```

`list` is read-only and shows id, tier, current, original and desired. Snapshots live in `%LOCALAPPDATA%\LogiCoolJ\state\settings-snapshots`. Run from an elevated shell for the per-device settings.
