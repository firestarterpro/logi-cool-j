namespace LogiCoolJ.Contracts.Devices;

// Reversible settings (V1_ARCHITECTURE_LOCK D32, REVERSIBILITY_AND_TEST_POLICY.md).
// Values are opaque strings so one engine serves every tier. No serials or personal paths appear here.

/// <summary>1 Runtime, 2 RecoverableConfig, 3 SystemSnapshot, 4 ResearchOnly (never writable).</summary>
public enum SettingTier { Runtime = 1, RecoverableConfig = 2, SystemSnapshot = 3, ResearchOnly = 4 }

public sealed record SettingDescriptor(
    string Id,
    string DeviceOrScope,
    string Label,
    SettingTier Tier,
    string Persistence,
    string Recovery);

public enum SettingOutcome { Applied, RolledBack, RollbackFailed, Restored, RestoreFailed, Refused, Failed, NothingToRestore }

public sealed record SettingResult(string Id, SettingOutcome Outcome, string Message);

/// <summary>Current / Original / Desired as the policy requires. Original is null when no snapshot is held.</summary>
public sealed record SettingState(
    SettingDescriptor Descriptor,
    string? Current,
    string? Original,
    string? Desired,
    bool Writable,
    SettingResult? LastResult);
