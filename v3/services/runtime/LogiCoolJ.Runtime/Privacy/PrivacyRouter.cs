using System.Text;
using System.Text.RegularExpressions;
using LogiCoolJ.Contracts.Runtime;

namespace LogiCoolJ.Runtime.Privacy;

/// <summary>
/// Classifies text before it is persisted, displayed outside the review pane or sent anywhere (lock D15).
/// Findings carry kind and position only. Uncertain text stays local. v1 has no outbound route unless the profile enables one.
/// </summary>
public sealed class PrivacyRouter : IPrivacyRouter
{
    public const string LocalDestination = "local";

    private sealed record Rule(string Kind, Regex Pattern, int Group);

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);

    private static readonly Rule[] Rules =
    {
        new("private-key", new Regex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----(?:[\s\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----)?", RegexOptions.Compiled, Timeout), 0),
        new("aws-access-key", new Regex(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b", RegexOptions.Compiled, Timeout), 0),
        new("github-token", new Regex(@"\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{22,})\b", RegexOptions.Compiled, Timeout), 0),
        new("api-key", new Regex(@"\bsk-[A-Za-z0-9_\-]{20,}", RegexOptions.Compiled, Timeout), 0),
        new("slack-token", new Regex(@"\bxox[baprs]-[A-Za-z0-9\-]{10,}", RegexOptions.Compiled, Timeout), 0),
        new("jwt", new Regex(@"\beyJ[A-Za-z0-9_\-]{10,}\.eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{5,}", RegexOptions.Compiled, Timeout), 0),
        new("bearer-token", new Regex(@"(?i)\bBearer\s+([A-Za-z0-9._~+/=\-]{16,})", RegexOptions.Compiled, Timeout), 1),
        new("url-credentials", new Regex(@"(?i)\b[a-z][a-z0-9+.\-]*://[^\s/:@]+:([^\s/@]{3,})@", RegexOptions.Compiled, Timeout), 1),
        new("connection-string", new Regex(@"(?i)\b(?:server|data source|host)\s*=[^;\r\n]+;[^\r\n]*?\b(?:password|pwd)\s*=\s*([^;\r\n""']{3,})", RegexOptions.Compiled, Timeout), 1),
        new("secure-string-literal", new Regex(@"(?i)ConvertTo-SecureString\s+['""]([^'""]{3,})['""]\s+-AsPlainText", RegexOptions.Compiled, Timeout), 1),
        new("password-assignment", new Regex(@"(?i)\b(?:password|passwd|pwd|secret|api[_\-]?key|apikey|access[_\-]?key|auth[_\-]?token|client[_\-]?secret|token)\b\s*[:=]\s*[""']?([^\s""';,]{4,})", RegexOptions.Compiled, Timeout), 1),
    };

    private static readonly Regex Entropy = new(@"[A-Za-z0-9+/=_\-]{32,}", RegexOptions.Compiled, Timeout);
    private readonly Func<bool> _outboundEnabled;
    private readonly Func<IReadOnlyList<Regex>> _ownerPatterns;

    public PrivacyRouter(Func<bool>? outboundEnabled = null, Func<IReadOnlyList<Regex>>? ownerPatterns = null)
    {
        _outboundEnabled = outboundEnabled ?? (() => false);
        _ownerPatterns = ownerPatterns ?? (() => Array.Empty<Regex>());
    }

    public PrivacyDecision Classify(string text, bool ownerMarkedConfidential, string intendedDestination)
    {
        text ??= "";
        var findings = FindSecrets(text);
        var ownerHit = ownerMarkedConfidential;
        foreach (var p in _ownerPatterns())
        {
            try { if (p.IsMatch(text)) ownerHit = true; } catch (RegexMatchTimeoutException) { ownerHit = true; }
        }
        var uncertain = findings.Count == 0 && LooksUncertain(text);

        var sensitivity = findings.Count > 0 ? Sensitivity.Secret
            : ownerHit ? Sensitivity.Confidential
            : uncertain ? Sensitivity.Uncertain
            : Sensitivity.Normal;

        var local = string.Equals(intendedDestination, LocalDestination, StringComparison.OrdinalIgnoreCase);
        PrivacyRoute route;
        string reason;
        if (local)
        {
            route = PrivacyRoute.Local;
            reason = sensitivity == Sensitivity.Normal ? "Local destination." : $"{sensitivity} text stays local.";
        }
        else if (!_outboundEnabled())
        {
            route = PrivacyRoute.Blocked;
            reason = "No outbound route is enabled in this profile.";
        }
        else
        {
            switch (sensitivity)
            {
                case Sensitivity.Secret: route = PrivacyRoute.Blocked; reason = "Secret-like content must not leave the machine."; break;
                case Sensitivity.Confidential: route = PrivacyRoute.Local; reason = "Owner-confidential text stays local."; break;
                case Sensitivity.Uncertain: route = PrivacyRoute.Local; reason = "Uncertain text defaults to local."; break;
                default: route = PrivacyRoute.OutboundReviewed; reason = "Outbound only after the owner reviews payload and destination."; break;
            }
        }
        return new PrivacyDecision(sensitivity, route, findings, reason, ownerMarkedConfidential);
    }

    public string Redact(string text, PrivacyDecision decision)
    {
        if (string.IsNullOrEmpty(text)) return text;
        if (decision.Findings.Count == 0)
            return decision.Sensitivity == Sensitivity.Confidential
                ? $"[REDACTED:confidential length={text.Length}]"
                : text;
        var sb = new StringBuilder();
        var pos = 0;
        foreach (var f in decision.Findings.OrderBy(f => f.Start))
        {
            if (f.Start < pos || f.Start + f.Length > text.Length) continue;
            sb.Append(text, pos, f.Start - pos).Append("[REDACTED:").Append(f.Kind).Append(']');
            pos = f.Start + f.Length;
        }
        sb.Append(text, pos, text.Length - pos);
        return sb.ToString();
    }

    /// <summary>Convenience: classify as local and redact when sensitive. Used before anything is persisted.</summary>
    public string RedactForStorage(string text) => RedactForStorage(text, false);

    public string RedactForStorage(string text, bool ownerMarkedConfidential)
    {
        var d = Classify(text, ownerMarkedConfidential, LocalDestination);
        return d.Sensitivity is Sensitivity.Secret or Sensitivity.Confidential ? Redact(text, d) : text;
    }

    private static List<PrivacyFinding> FindSecrets(string text)
    {
        var raw = new List<PrivacyFinding>();
        foreach (var rule in Rules)
        {
            try
            {
                foreach (Match m in rule.Pattern.Matches(text))
                {
                    var g = m.Groups[rule.Group];
                    if (g.Success && g.Length > 0) raw.Add(new PrivacyFinding(rule.Kind, g.Index, g.Length));
                }
            }
            catch (RegexMatchTimeoutException) { raw.Add(new PrivacyFinding("scan-timeout", 0, Math.Min(text.Length, 1))); }
        }
        // merge overlaps, keep the earliest kind
        var merged = new List<PrivacyFinding>();
        foreach (var f in raw.OrderBy(f => f.Start).ThenByDescending(f => f.Length))
        {
            if (merged.Count > 0)
            {
                var last = merged[^1];
                if (f.Start < last.Start + last.Length)
                {
                    var end = Math.Max(last.Start + last.Length, f.Start + f.Length);
                    merged[^1] = last with { Length = end - last.Start };
                    continue;
                }
            }
            merged.Add(f);
        }
        return merged;
    }

    private static bool LooksUncertain(string text)
    {
        try
        {
            foreach (Match m in Entropy.Matches(text))
            {
                var s = m.Value;
                var classes = (s.Any(char.IsLower) ? 1 : 0) + (s.Any(char.IsUpper) ? 1 : 0) + (s.Any(char.IsDigit) ? 1 : 0);
                if (classes >= 3 && s.Distinct().Count() >= 16) return true;
            }
        }
        catch (RegexMatchTimeoutException) { return true; }
        return false;
    }
}
