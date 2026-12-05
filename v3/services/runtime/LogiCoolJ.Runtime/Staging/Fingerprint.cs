using System.Security.Cryptography;
using System.Text;
using LogiCoolJ.Contracts.Runtime;

namespace LogiCoolJ.Runtime.Staging;

/// <summary>
/// SHA-256 over the command text, shell, working directory, project, return target and revision (lock D12).
/// Fields are length-prefixed so no field can bleed into another.
/// </summary>
public static class Fingerprint
{
    public static string Compute(StagedCommand c, int revision)
    {
        var sb = new StringBuilder();
        void Field(string name, string? v)
        {
            v ??= "\u0000null";
            sb.Append(name).Append('=').Append(v.Length).Append(':').Append(v).Append('\n');
        }
        Field("text", c.Text);
        Field("shell", c.Shell);
        Field("dir", NormalizeDir(c.WorkingDirectory));
        Field("project", c.ProjectId);
        var t = c.ReturnTarget;
        Field("rt.hwnd", t.Window?.Hwnd.ToString());
        Field("rt.pid", t.Window?.ProcessId.ToString());
        Field("rt.kind", t.SourceKind);
        Field("rt.conv", t.ConversationRef);
        Field("rt.conf", t.Confidence.ToString());
        Field("revision", revision.ToString());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    private static string? NormalizeDir(string? d) =>
        string.IsNullOrWhiteSpace(d) ? null : d.Trim().TrimEnd('\\', '/').ToLowerInvariant();
}
