namespace LogiCoolJ.Runtime.Actions;

/// <summary>Runtime built-in action ids. Later experiences register more through <see cref="BuiltinRegistry"/>.</summary>
public static class BuiltinIds
{
    public const string MasterShellCapture = "mastershell.capture";
    public const string MasterShellRun = "mastershell.run";
    public const string MasterShellCopyResult = "mastershell.copy-result";
    public const string MasterShellReturnToSource = "mastershell.return-to-source";
    public const string MasterShellOpenTerminal = "mastershell.open-terminal";
    public const string MasterShellCancel = "mastershell.cancel";

    /// <summary>Projection-local navigation actions (never invoked through the invoker).</summary>
    public static readonly string[] Navigation = { "nav.choose", "nav.back", "nav.home", "nav.dashboard", "nav.ack", "nav.selection", "nav.scope" };

    public static readonly string[] All =
    {
        MasterShellCapture, MasterShellRun, MasterShellCopyResult, MasterShellReturnToSource, MasterShellOpenTerminal, MasterShellCancel,
    };
}
