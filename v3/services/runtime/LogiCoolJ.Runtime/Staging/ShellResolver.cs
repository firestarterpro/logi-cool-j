using System.Text.RegularExpressions;
using LogiCoolJ.Contracts.Runtime;

namespace LogiCoolJ.Runtime.Staging;

public sealed record ShellResolution(string Shell, string Reason, bool Known);

/// <summary>
/// Shell resolution order (lock D11): explicit markers in the command (#Requires -Version 7+, pwsh) -> action/setting
/// -> project default -> Windows PowerShell 5.1.
/// </summary>
public static class ShellResolver
{
    private static readonly Regex Requires7 = new(@"^\s*#\s*requires\s+-version\s+([6-9]|\d{2,})(\.\d+)*\b", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex Requires5 = new(@"^\s*#\s*requires\s+-version\s+5(\.\d+)*\b", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex PwshShebang = new(@"^\s*#!.*\bpwsh(\.exe)?\b", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex PwshFirstToken = new(@"^\s*(?:&\s*)?['""]?pwsh(\.exe)?['""]?(\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static ShellResolution Resolve(string commandText, string? actionOrSettingShell, string? projectDefaultShell)
    {
        commandText ??= "";
        if (Requires7.IsMatch(commandText)) return new(Shells.PowerShell7, "explicit #Requires -Version 7 marker", true);
        if (PwshShebang.IsMatch(commandText)) return new(Shells.PowerShell7, "explicit pwsh shebang marker", true);
        var first = commandText.TrimStart().Split('\n', 2)[0];
        if (PwshFirstToken.IsMatch(first)) return new(Shells.PowerShell7, "command starts with pwsh", true);
        if (Requires5.IsMatch(commandText)) return new(Shells.WindowsPowerShell, "explicit #Requires -Version 5 marker", true);

        if (!string.IsNullOrWhiteSpace(actionOrSettingShell))
        {
            var n = Normalize(actionOrSettingShell);
            return n is null ? new(actionOrSettingShell, "action/setting shell is not recognized", false) : new(n, "action or setting", true);
        }
        if (!string.IsNullOrWhiteSpace(projectDefaultShell))
        {
            var n = Normalize(projectDefaultShell);
            return n is null ? new(projectDefaultShell, "project default shell is not recognized", false) : new(n, "project default", true);
        }
        return new(Shells.WindowsPowerShell, "default: Windows PowerShell 5.1", true);
    }

    public static string? Normalize(string shell) => shell.Trim().ToLowerInvariant() switch
    {
        "powershell-5.1" or "powershell" or "powershell.exe" or "ps5" or "windows-powershell" => Shells.WindowsPowerShell,
        "pwsh-7" or "pwsh" or "pwsh.exe" or "ps7" or "powershell-7" => Shells.PowerShell7,
        "cmd" or "cmd.exe" => Shells.Cmd,
        _ => null,
    };
}
