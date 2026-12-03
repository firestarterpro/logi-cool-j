using System.Text;
using System.Text.RegularExpressions;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Privacy;
using LogiCoolJ.Runtime.Storage;

namespace LogiCoolJ.Runtime.Forge;

/// <summary>Optional AI engines exist only as disabled adapters in v1: they show their route and need an explicit owner action and a privacy decision.</summary>
public interface IAiTransformAdapter
{
    TransformEngineKind Engine { get; }
    bool Enabled { get; }
}

public sealed class DisabledAiAdapter : IAiTransformAdapter
{
    public DisabledAiAdapter(TransformEngineKind engine) => Engine = engine;
    public TransformEngineKind Engine { get; }
    public bool Enabled => false;
}

/// <summary>
/// Text Forge: deterministic, offline templates over clipboard or selected text. The original is always preserved in the result
/// and in the session; every result carries a route label. Persisted history is redacted. Nothing here touches the network.
/// </summary>
public sealed class ForgeEngine : ITransformEngine
{
    public const string RouteLocalLabel = "Local · deterministic template · nothing leaves this machine";

    private sealed record Def(TransformTemplate Template, Func<string, (string Output, IReadOnlyList<string> Notes)> Run);

    private readonly PrivacyRouter _privacy;
    private readonly JsonlLog _history;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly List<TransformResult> _session = new();
    private readonly Dictionary<string, Def> _defs = new();
    private readonly List<TransformTemplate> _templates = new();

    public ForgeEngine(PrivacyRouter privacy, JsonlLog history, TimeProvider time)
    {
        _privacy = privacy; _history = history; _time = time;
        void Add(string id, string name, string desc, Func<string, (string, IReadOnlyList<string>)> run, TransformEngineKind engine = TransformEngineKind.Deterministic)
        {
            var t = new TransformTemplate(id, name, desc, engine, "forge.transform");
            _templates.Add(t); _defs[id] = new Def(t, run);
        }
        Add("ai-prompt", "AI prompt", "Wrap rough text as a structured prompt with task, context, constraints and output.", T.AiPrompt);
        Add("coding-task", "Coding task", "Goal, context, acceptance criteria and verification for a coding agent.", T.CodingTask);
        Add("corrected-text", "Corrected text", "Whitespace, punctuation, capitalisation and common typos. No AI.", T.Corrected);
        Add("shorthand", "Shorthand", "Compress common phrases (e.g., w/, b/c, &).", T.Shorthand);
        Add("checklist", "Checklist", "One unchecked item per line, clause or sentence.", T.Checklist);
        Add("grocery-list", "Grocery list", "Items grouped by aisle from a keyword map.", T.Grocery);
        Add("structured-notes", "Structured notes", "Title, key points, actions and questions.", T.Notes);
        Add("emoji-enhanced", "Emoji enhanced", "Adds an emoji after known keywords.", T.Emoji);
        Add("summary", "Summary", "Extractive summary: the most representative sentences, in original order.", T.Summary);
        Add("sanitized", "Sanitized / redacted", "Redacts secrets, emails, phone numbers, IPs and user folders.", text => (text, Array.Empty<string>())); // handled specially
        Add("ai-local-rewrite", "AI rewrite (local) — disabled", "Disabled adapter. Needs your explicit action and a privacy decision.", text => (text, Array.Empty<string>()), TransformEngineKind.LocalAi);
        Add("ai-cloud-rewrite", "AI rewrite (cloud) — disabled", "Disabled adapter. No outbound route exists in v1.", text => (text, Array.Empty<string>()), TransformEngineKind.CloudAi);
    }

    public IReadOnlyList<TransformTemplate> Templates => _templates;
    public IReadOnlyList<TransformResult> Session { get { lock (_gate) return _session.AsEnumerable().Reverse().ToList(); } }
    public TransformResult? Current { get { lock (_gate) return _session.LastOrDefault(); } }
    public event EventHandler<TransformResult>? Transformed;

    public Task<TransformResult> TransformAsync(TransformRequest request, CancellationToken cancellationToken)
    {
        if (!_defs.TryGetValue(request.TemplateId, out var def)) throw new KeyNotFoundException($"Unknown template '{request.TemplateId}'.");
        var text = request.InputText ?? "";
        var local = _privacy.Classify(text, request.OwnerMarkedConfidential, PrivacyRouter.LocalDestination);
        var notes = new List<string>();
        string output; PrivacyRoute route; string label;

        switch (def.Template.Engine)
        {
            case TransformEngineKind.Deterministic when request.TemplateId == "sanitized":
                output = T.Sanitize(_privacy, text, local, request.OwnerMarkedConfidential);
                route = PrivacyRoute.LocalRedacted; label = "Local · redacted copy · original kept here, nothing leaves this machine";
                if (local.Findings.Count > 0) notes.Add($"{local.Findings.Count} secret-like value(s) redacted.");
                break;
            case TransformEngineKind.Deterministic:
                (output, var n) = def.Run(text); notes.AddRange(n);
                route = PrivacyRoute.Local; label = RouteLocalLabel;
                if (local.Sensitivity is Sensitivity.Secret or Sensitivity.Confidential or Sensitivity.Uncertain)
                    notes.Add($"Input looks {local.Sensitivity.ToString().ToLowerInvariant()}: kept local; the saved history is redacted.");
                break;
            default:
            {
                var cloud = def.Template.Engine == TransformEngineKind.CloudAi;
                var d = _privacy.Classify(text, request.OwnerMarkedConfidential, cloud ? "cloud" : PrivacyRouter.LocalDestination);
                output = text; route = d.Route;
                label = cloud ? $"Blocked · {d.Reason}" : "Local AI · adapter disabled in v1";
                notes.Add("Disabled adapter: nothing was sent or generated. Enabling needs your explicit action and a privacy decision showing payload and destination.");
                break;
            }
        }
        var result = new TransformResult(request.RequestId, request.TemplateId, text, output, def.Template.Engine, route, label, notes, _time.GetUtcNow());
        lock (_gate) { _session.Add(result); if (_session.Count > 30) _session.RemoveAt(0); }
        try
        {
            _history.Append(new
            {
                kind = "forge", at = result.CreatedAt, template = result.TemplateId, engine = result.Engine.ToString(), route = result.Route.ToString(), label,
                input = Cap(_privacy.RedactForStorage(text, request.OwnerMarkedConfidential)), output = Cap(_privacy.RedactForStorage(output, request.OwnerMarkedConfidential)),
                inputLength = text.Length, outputLength = output.Length,
            });
        }
        catch (IOException) { }
        try { Transformed?.Invoke(this, result); } catch { }
        return Task.FromResult(result);
    }

    private static string Cap(string s) => s.Length > 400 ? s[..400] + "…" : s;
}

internal static class T
{
    private static readonly Regex SentenceSplit = new(@"(?<=[.!?])\s+|\r?\n+", RegexOptions.Compiled);

    public static IReadOnlyList<string> Sentences(string text) =>
        SentenceSplit.Split(text.Trim()).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();

    private static string Collapse(string s) => Regex.Replace(s.Trim(), @"\s+", " ");

    public static (string, IReadOnlyList<string>) AiPrompt(string text) =>
        ($"You are helping with the task below.\n\n## Task\n{text.Replace("\r\n", "\n").Trim()}\n\n## Context\n(add the relevant files, constraints and background here)\n\n## Constraints\n- Be concise and specific.\n- Ask before assuming missing details.\n\n## Output\n(describe the format you want)\n", new[] { "Fill in the bracketed sections before sending." });

    public static (string, IReadOnlyList<string>) CodingTask(string text)
    {
        var s = Sentences(text);
        if (s.Count == 0) return ("", Array.Empty<string>());
        var accept = s.Skip(1).Where(x => Regex.IsMatch(x, @"\b(should|must|needs? to|when|ensure|make sure)\b", RegexOptions.IgnoreCase)).ToList();
        var context = s.Skip(1).Except(accept).ToList();
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(Trim(s[0], 80)).AppendLine();
        sb.AppendLine("## Goal").AppendLine(s[0]).AppendLine();
        sb.AppendLine("## Context");
        if (context.Count == 0) sb.AppendLine("(add relevant files and behavior)"); else foreach (var c in context) sb.Append("- ").AppendLine(c);
        sb.AppendLine().AppendLine("## Acceptance criteria");
        if (accept.Count == 0) sb.AppendLine("- [ ] (state how we know it works)"); else foreach (var a in accept) sb.Append("- [ ] ").AppendLine(a);
        sb.AppendLine().AppendLine("## Out of scope").AppendLine("- (list what should not change)").AppendLine().AppendLine("## Verify").AppendLine("- Run the existing tests once the change is complete.");
        return (sb.ToString(), Array.Empty<string>());
    }

    private static readonly Dictionary<string, string> Typos = new(StringComparer.OrdinalIgnoreCase)
    {
        ["teh"] = "the", ["recieve"] = "receive", ["adn"] = "and", ["dont"] = "don't", ["cant"] = "can't", ["thier"] = "their",
        ["definately"] = "definitely", ["seperate"] = "separate", ["occured"] = "occurred", ["becuase"] = "because", ["alot"] = "a lot", ["im"] = "I'm",
        ["ive"] = "I've", ["youre"] = "you're", ["wouldnt"] = "wouldn't", ["couldnt"] = "couldn't", ["shouldnt"] = "shouldn't", ["didnt"] = "didn't",
        ["doesnt"] = "doesn't", ["isnt"] = "isn't", ["wasnt"] = "wasn't", ["untill"] = "until", ["wich"] = "which", ["taht"] = "that", ["thats"] = "that's",
        ["whats"] = "what's", ["tomorow"] = "tomorrow", ["acheive"] = "achieve", ["beleive"] = "believe", ["freind"] = "friend",
    };

    public static (string, IReadOnlyList<string>) Corrected(string text)
    {
        var fixes = 0;
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(line =>
        {
            // Tokens that look like URLs, paths, emails or identifiers are set aside untouched.
            var held = new List<string>();
            var l = Regex.Replace(line.Trim(), @"\S*(?:://|[\\/@]|\w\.\w|_|[a-z][A-Z])\S*", m => { held.Add(m.Value); return "\u0001" + (held.Count - 1) + "\u0002"; });
            l = Regex.Replace(l, @"[ \t]+", " ");
            l = Regex.Replace(l, @"\s+([,.;:!?])", "$1");
            l = Regex.Replace(l, @"([,;:!?])(?=[A-Za-z])", "$1 ");
            l = Regex.Replace(l, @"(?<=[a-z0-9""'])\.(?=[A-Z][a-z])", ". ");
            l = Regex.Replace(l, @"\b[A-Za-z']+\b", m => { if (Typos.TryGetValue(m.Value, out var r)) { fixes++; return r; } return m.Value; });
            l = Regex.Replace(l, @"\bi\b", "I");
            l = Regex.Replace(l, @"(^|[.!?]\s+)([a-z])", m => m.Groups[1].Value + char.ToUpperInvariant(m.Groups[2].Value[0]));
            l = Regex.Replace(l, @"\u0001(\d+)\u0002", m => held[int.Parse(m.Groups[1].Value)]);
            if (l.Length > 0 && char.IsLetterOrDigit(l[^1]) && l.Split(' ').Length > 3) l += ".";
            return l;
        });
        var output = Regex.Replace(string.Join("\n", lines), @"\n{3,}", "\n\n");
        return (output, new[] { $"{fixes} common typo(s) fixed; no AI used." });
    }

    private static readonly (string From, string To)[] Short =
    {
        ("for example", "e.g."), ("that is", "i.e."), ("because", "b/c"), ("without", "w/o"), ("with", "w/"), ("and", "&"), ("approximately", "~"),
        ("greater than", ">"), ("less than", "<"), ("number", "#"), ("minutes", "min"), ("minute", "min"), ("seconds", "sec"), ("hours", "hrs"),
        ("information", "info"), ("configuration", "config"), ("documentation", "docs"), ("repository", "repo"), ("application", "app"),
        ("environment", "env"), ("between", "btw"), ("before", "b4"), ("please", "pls"), ("thanks", "thx"), ("tomorrow", "tmrw"), ("regarding", "re"),
    };

    public static (string, IReadOnlyList<string>) Shorthand(string text)
    {
        var o = text;
        foreach (var (from, to) in Short) o = Regex.Replace(o, $@"\b{Regex.Escape(from)}\b", to, RegexOptions.IgnoreCase);
        return (o, Array.Empty<string>());
    }

    public static (string, IReadOnlyList<string>) Checklist(string text)
    {
        var parts = new List<string>();
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            var l = Regex.Replace(line.Trim(), @"^([-*•]|\d+[.)]|\[[ xX]\])\s*", "");
            if (l.Length == 0) continue;
            foreach (var s in SentenceSplit.Split(l))
                foreach (var c in Regex.Split(s, @";|(?:(?<!\d),|,(?!\d))\s*(?:and\s+)?|\s+and then\s+|\s+then\s+"))
                {
                    var item = c.Trim().TrimEnd('.', ';');
                    if (item.Length > 1) parts.Add(char.ToUpperInvariant(item[0]) + item[1..]);
                }
        }
        var items = parts.Distinct(StringComparer.OrdinalIgnoreCase).Select(i => "- [ ] " + i);
        return (string.Join("\n", items), Array.Empty<string>());
    }

    private static readonly (string Aisle, string[] Words)[] Aisles =
    {
        ("Produce", new[] { "apple", "banana", "orange", "lemon", "lime", "tomato", "onion", "garlic", "potato", "carrot", "lettuce", "spinach", "pepper", "cucumber", "avocado", "berries", "grapes", "broccoli", "mushroom", "herb", "celery" }),
        ("Dairy & eggs", new[] { "milk", "cheese", "butter", "yogurt", "yoghurt", "cream", "egg" }),
        ("Meat & fish", new[] { "chicken", "beef", "pork", "bacon", "sausage", "salmon", "tuna", "fish", "shrimp", "turkey", "ham" }),
        ("Bakery", new[] { "bread", "bagel", "tortilla", "bun", "roll", "croissant" }),
        ("Pantry", new[] { "rice", "pasta", "flour", "sugar", "salt", "oil", "beans", "cereal", "oats", "sauce", "soup", "coffee", "tea", "honey", "noodle", "spice", "vinegar", "nuts" }),
        ("Frozen", new[] { "frozen", "ice cream", "pizza", "fries" }),
        ("Household", new[] { "soap", "detergent", "paper towel", "toilet paper", "tissue", "sponge", "trash bag", "shampoo", "toothpaste", "foil" }),
    };

    public static (string, IReadOnlyList<string>) Grocery(string text)
    {
        var raw = Regex.Split(text.Replace("\r\n", "\n"), @"\n|(?<!\d),|,(?!\d)|;|\band\b|\bplus\b", RegexOptions.IgnoreCase)
            .Select(x => Regex.Replace(x.Trim(), @"^([-*•]|\[[ xX]\])\s*|^(?:buy|get|need|pick up|grab|some)\s+", "", RegexOptions.IgnoreCase).Trim().TrimEnd('.'))
            .Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var groups = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var item in raw)
        {
            var aisle = Aisles.SelectMany(a => a.Words.Where(w => Regex.IsMatch(item, $@"\b{Regex.Escape(w)}(?:s|es)?\b", RegexOptions.IgnoreCase)).Select(w => (a.Aisle, w.Length)))
                .OrderByDescending(t => t.Length).Select(t => t.Aisle).FirstOrDefault() ?? "Other";
            if (!groups.TryGetValue(aisle, out var l)) groups[aisle] = l = new List<string>();
            l.Add(item);
        }
        var sb = new StringBuilder();
        foreach (var (aisle, items) in groups.OrderBy(g => g.Key == "Other" ? 1 : 0).ThenBy(g => g.Key))
        {
            sb.Append("## ").AppendLine(aisle);
            foreach (var i in items.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) sb.Append("- [ ] ").AppendLine(i);
            sb.AppendLine();
        }
        return (sb.ToString().TrimEnd(), Array.Empty<string>());
    }

    public static (string, IReadOnlyList<string>) Notes(string text)
    {
        var s = Sentences(text);
        if (s.Count == 0) return ("", Array.Empty<string>());
        var actions = s.Where(x => Regex.IsMatch(x, @"\b(todo|need to|needs to|should|must|will|follow up|remember to|don't forget)\b", RegexOptions.IgnoreCase)).ToList();
        var questions = s.Where(x => x.EndsWith('?')).ToList();
        var points = s.Skip(1).Except(actions).Except(questions).ToList();
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(Trim(s[0].TrimEnd('.', '?'), 70)).AppendLine().AppendLine("## Key points");
        foreach (var p in (points.Count == 0 ? new List<string> { s[0] } : points)) sb.Append("- ").AppendLine(p);
        if (actions.Count > 0) { sb.AppendLine().AppendLine("## Actions"); foreach (var a in actions) sb.Append("- [ ] ").AppendLine(a); }
        if (questions.Count > 0) { sb.AppendLine().AppendLine("## Questions"); foreach (var q in questions) sb.Append("- ").AppendLine(q); }
        return (sb.ToString().TrimEnd(), Array.Empty<string>());
    }

    private static readonly (string Word, string Emoji)[] Emojis =
    {
        ("meeting", "📅"), ("deadline", "⏰"), ("bug", "🐛"), ("fix", "🔧"), ("done", "✅"), ("idea", "💡"), ("call", "📞"), ("email", "✉️"),
        ("money", "💰"), ("urgent", "🚨"), ("test", "🧪"), ("deploy", "🚀"), ("review", "👀"), ("write", "✍️"), ("read", "📖"), ("food", "🍽️"),
        ("travel", "✈️"), ("home", "🏠"), ("birthday", "🎂"), ("security", "🔒"), ("performance", "⚡"), ("docs", "📚"), ("release", "📦"), ("question", "❓"),
        ("warning", "⚠️"), ("success", "🎉"), ("data", "📊"), ("code", "💻"), ("error", "❌"), ("plan", "🗺️"),
    };

    public static (string, IReadOnlyList<string>) Emoji(string text)
    {
        var o = text; var n = 0;
        foreach (var (word, emoji) in Emojis)
        {
            var re = new Regex($@"\b{word}(?:s|es|ed|ing)?\b", RegexOptions.IgnoreCase);
            var done = false;
            o = re.Replace(o, m => { if (done) return m.Value; done = true; n++; return m.Value + " " + emoji; });
        }
        return (o, new[] { $"{n} keyword(s) decorated." });
    }

    private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    { "the", "a", "an", "and", "or", "but", "of", "to", "in", "on", "for", "with", "is", "are", "was", "were", "be", "it", "this", "that", "as", "at", "by", "from", "we", "i", "you", "they", "so", "if", "then", "not", "have", "has", "had", "will", "can", "do", "does" };

    public static (string, IReadOnlyList<string>) Summary(string text)
    {
        var s = Sentences(text);
        if (s.Count <= 3) return (string.Join(" ", s), new[] { "Short input: returned as is." });
        var freq = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in Regex.Matches(text, @"[A-Za-z']{3,}").Select(m => m.Value).Where(w => !Stop.Contains(w))) freq[w] = freq.GetValueOrDefault(w) + 1;
        var k = Math.Min(4, Math.Max(2, (int)Math.Ceiling(s.Count / 3.0)));
        var scored = s.Select((x, i) => (x, i, score: Regex.Matches(x, @"[A-Za-z']{3,}").Select(m => m.Value).Where(w => !Stop.Contains(w)).Sum(w => freq.GetValueOrDefault(w)) / Math.Sqrt(Math.Max(5, x.Length / 5.0)) + (i == 0 ? 1 : 0)));
        var keep = scored.OrderByDescending(t => t.score).Take(k).OrderBy(t => t.i).Select(t => t.x);
        return (string.Join(" ", keep), new[] { $"Kept {k} of {s.Count} sentences (extractive, no AI)." });
    }

    public static string Sanitize(PrivacyRouter router, string text, PrivacyDecision d, bool ownerConfidential)
    {
        var o = router.IsOwnerConfidential(text, ownerConfidential) || d.Findings.Count > 0 || d.Sensitivity == Sensitivity.Confidential ? router.Redact(text, d with { OwnerMarkedConfidential = ownerConfidential }) : text;
        o = Regex.Replace(o, @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", "[EMAIL]");
        o = Regex.Replace(o, @"(?<!\d)(?:\+?\d{1,3}[ .\-]?)?(?:\(\d{3}\)|\d{3})[ .\-]?\d{3}[ .\-]?\d{4}(?!\d)", "[PHONE]");
        o = Regex.Replace(o, @"\b(?:\d{1,3}\.){3}\d{1,3}\b", "[IP]");
        o = Regex.Replace(o, @"(?i)([A-Z]:\\Users\\)[^\\\s]+", "$1[USER]");
        return o;
    }

    private static string Trim(string s, int n) => s.Length <= n ? s : s[..n].TrimEnd() + "…";
}
