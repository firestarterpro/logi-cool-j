using System.Text.RegularExpressions;

namespace LogiCoolJ.Runtime.Staging;

/// <summary>
/// Advisory notes only. Classification never grants execution and never upgrades a copied command (lock D13).
/// </summary>
public static class CommandClassifier
{
    private static readonly Regex Mutating = new(@"\b(Remove-|Set-|New-|Move-|Copy-|Rename-|Out-File|Add-Content|Clear-|Stop-|Start-|Restart-|Install-|Invoke-WebRequest|Invoke-RestMethod|iwr|irm|curl|wget|del|rm|rmdir|git\s+(push|commit|reset|clean|checkout|merge|rebase)|npm\s+(install|publish)|winget|choco|msiexec|reg\s+(add|delete)|format|diskpart|shutdown)\b|[>]{1,2}\s*\S", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Network = new(@"\b(Invoke-WebRequest|Invoke-RestMethod|iwr|irm|curl|wget|Test-NetConnection|git\s+(push|pull|fetch|clone)|npm\s+(install|publish)|ssh|scp)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ReadOnlyHead = new(@"^\s*(Get-[A-Za-z]+|Write-Output|Write-Host|Select-String|Test-Path|Resolve-Path|git\s+(status|log|diff|show|branch|rev-parse)|dir|ls|cat|type|echo)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IReadOnlyList<string> Notes(string text)
    {
        var notes = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) { notes.Add("Empty command."); return notes; }
        if (Mutating.IsMatch(text)) notes.Add("Contains operations that may change files, packages, repositories or system state.");
        if (Network.IsMatch(text)) notes.Add("Contains operations that may use the network.");
        if (text.Contains('\n')) notes.Add($"Multi-line script ({text.Split('\n').Length} lines).");
        if (!Mutating.IsMatch(text) && ReadOnlyHead.IsMatch(text))
            notes.Add("Looks read-only (advisory only). Copied commands are always reviewed and need an explicit Run.");
        return notes;
    }
}
