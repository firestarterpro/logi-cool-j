using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Profile;

namespace LogiCoolJ.Runtime.Context;

/// <summary>Explicit project > verified path/title match against registered roots > picker candidates.</summary>
public sealed class ProjectResolver : IProjectResolver
{
    private readonly Func<IReadOnlyList<ProjectRecord>> _projects;

    public ProjectResolver(Func<IReadOnlyList<ProjectRecord>> projects) => _projects = projects;

    public IReadOnlyList<ProjectRef> Projects => _projects().Select(ToRef).ToList();

    public static ProjectRef ToRef(ProjectRecord p) => new(p.Id, p.Name, p.RootPath, p.DefaultShell);

    public ProjectResolution Resolve(WindowRef? foreground, string? path, string? explicitProjectId)
    {
        var projects = _projects();
        if (!string.IsNullOrWhiteSpace(explicitProjectId))
        {
            var p = projects.FirstOrDefault(x => string.Equals(x.Id, explicitProjectId, StringComparison.OrdinalIgnoreCase));
            return p is null
                ? new ProjectResolution(null, Confidence.Unknown, $"Explicit project '{explicitProjectId}' is not registered.", Array.Empty<ProjectRef>())
                : new ProjectResolution(ToRef(p), Confidence.Explicit, "Chosen explicitly.", Array.Empty<ProjectRef>());
        }

        if (!string.IsNullOrWhiteSpace(path))
        {
            var m = projects.Where(p => IsUnder(p.RootPath, path)).OrderByDescending(p => p.RootPath!.Length).ToList();
            if (m.Count > 0) return new ProjectResolution(ToRef(m[0]), Confidence.Verified, "Path is inside the registered project root.", Array.Empty<ProjectRef>());
        }

        if (foreground is not null && !string.IsNullOrWhiteSpace(foreground.Title))
        {
            var byPath = projects.Where(p => !string.IsNullOrWhiteSpace(p.RootPath) && foreground.Title.Contains(p.RootPath!.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)).ToList();
            if (byPath.Count == 1) return new ProjectResolution(ToRef(byPath[0]), Confidence.Verified, "Window title shows the registered project root.", Array.Empty<ProjectRef>());

            var byTitle = projects.Where(p => Tokens(p).Any(t => ContainsToken(foreground.Title, t))).ToList();
            if (byTitle.Count == 1) return new ProjectResolution(ToRef(byTitle[0]), Confidence.Verified, "Window title matches the project.", Array.Empty<ProjectRef>());
            if (byTitle.Count > 1) return new ProjectResolution(null, Confidence.Guessed, "Several projects match the window title; pick one.", byTitle.Select(ToRef).ToList());
        }

        return new ProjectResolution(null, Confidence.Unknown, "No project evidence; pick one.", projects.Select(ToRef).ToList());
    }

    public static bool IsUnder(string? root, string path)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var r = Path.GetFullPath(root).TrimEnd('\\', '/');
            var p = Path.GetFullPath(path).TrimEnd('\\', '/');
            return p.Equals(r, StringComparison.OrdinalIgnoreCase) || p.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    private static IEnumerable<string> Tokens(ProjectRecord p)
    {
        var t = new List<string>();
        if (p.TitleHints is not null) t.AddRange(p.TitleHints);
        if (p.Aliases is not null) t.AddRange(p.Aliases);
        t.Add(p.Name);
        if (!string.IsNullOrWhiteSpace(p.RootPath)) t.Add(Path.GetFileName(p.RootPath.TrimEnd('\\', '/')));
        return t.Where(x => !string.IsNullOrWhiteSpace(x) && x.Trim().Length >= 3).Select(x => x.Trim());
    }

    private static bool ContainsToken(string title, string token)
    {
        var i = 0;
        while ((i = title.IndexOf(token, i, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var before = i == 0 || !char.IsLetterOrDigit(title[i - 1]);
            var end = i + token.Length;
            var after = end >= title.Length || !char.IsLetterOrDigit(title[end]);
            if (before && after) return true;
            i = end;
        }
        return false;
    }
}
