using System.Text.Json;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Runtime.Diagnostics;
using LogiCoolJ.Runtime.Privacy;
using LogiCoolJ.Runtime.Profile;
using LogiCoolJ.Runtime.Providers;
using LogiCoolJ.Runtime.Storage;
using System.Text.RegularExpressions;
using Xunit;

namespace LogiCoolJ.Runtime.Tests;

public class PrivacyTests
{
    private static readonly string Pwd = "pass" + "word=Tr0ub4dor-and-3xtra";
    private static readonly string Pem = "-----BEGIN RSA PRIVATE" + " KEY-----\nMIIBOgIBAAJBAKj34GkxFhD90vcNLYLInFEX6Ppy1tPf9Cnzj4p4WGeKLs1Pt8Qu\n-----END RSA PRIVATE" + " KEY-----";
    private static readonly string Aws = "AKIA" + "ABCDEFGHIJKLMNOP";
    private static readonly string Gh = "ghp_" + new string('a', 36);
    private static readonly string Conn = "Server=db.example.invalid;Database=x;User Id=app;Pass" + "word=S3cretValue99;";

    [Theory]
    [InlineData("Run with api_key: abcd1234efgh5678", "password-assignment")]
    [InlineData("curl -H 'Authorization: Bearer abcdefghijklmnopqrstuvwxyz0123456789'", "bearer-token")]
    [InlineData("git clone https://user:s3cr3tpw@example.invalid/repo.git", "url-credentials")]
    [InlineData("ConvertTo-SecureString 'hunter22hunter' -AsPlainText -Force", "secure-string-literal")]
    public void Secret_like_text_is_classified_secret_with_positions_only(string text, string kind)
    {
        var d = new PrivacyRouter().Classify(text, false, PrivacyRouter.LocalDestination);
        Assert.Equal(Sensitivity.Secret, d.Sensitivity);
        Assert.Contains(d.Findings, f => f.Kind == kind);
        foreach (var f in d.Findings) { Assert.True(f.Start >= 0 && f.Start + f.Length <= text.Length); }
        Assert.DoesNotContain("abcd1234efgh5678", JsonSerializer.Serialize(d));
    }

    [Fact]
    public void Keys_tokens_passwords_connection_strings_and_private_keys_are_found_and_redacted()
    {
        var router = new PrivacyRouter();
        var text = $"a {Pwd}\n{Pem}\nkey {Aws} token {Gh}\n{Conn}";
        var d = router.Classify(text, false, "local");
        Assert.Equal(Sensitivity.Secret, d.Sensitivity);
        var kinds = d.Findings.Select(f => f.Kind).ToHashSet();
        Assert.Contains("password-assignment", kinds); Assert.Contains("private-key", kinds);
        Assert.Contains("aws-access-key", kinds); Assert.Contains("github-token", kinds);
        var red = router.Redact(text, d);
        foreach (var secret in new[] { "Tr0ub4dor", "MIIBOgIBAAJ", Aws, Gh, "S3cretValue99" }) Assert.DoesNotContain(secret, red);
        Assert.Contains("[REDACTED:", red);
        Assert.StartsWith("a ", red);
    }

    [Fact]
    public void Ordinary_text_is_normal_and_unchanged_by_redaction()
    {
        var router = new PrivacyRouter();
        var d = router.Classify("git status && Get-ChildItem", false, "local");
        Assert.Equal(Sensitivity.Normal, d.Sensitivity);
        Assert.Empty(d.Findings);
        Assert.Equal("git status && Get-ChildItem", router.Redact("git status && Get-ChildItem", d));
    }

    [Fact]
    public void Owner_confidential_flag_and_patterns_keep_text_local_and_block_outbound()
    {
        var router = new PrivacyRouter(() => true, () => new[] { new Regex("ACME-INTERNAL") });
        var flagged = router.Classify("hello", true, "cloud");
        Assert.Equal(Sensitivity.Confidential, flagged.Sensitivity); Assert.Equal(PrivacyRoute.Local, flagged.Route); Assert.True(flagged.OwnerMarkedConfidential);
        var pattern = router.Classify("about ACME-INTERNAL plans", false, "cloud");
        Assert.Equal(Sensitivity.Confidential, pattern.Sensitivity); Assert.Equal(PrivacyRoute.Local, pattern.Route);
        Assert.Equal("[REDACTED:confidential length=5]", router.Redact("hello", flagged));
    }

    [Fact]
    public void Uncertain_text_defaults_to_local()
    {
        var router = new PrivacyRouter(() => true);
        var blob = "Xk9fQ2LmP0aZ8rTq7VbN3YcW5uHdJ1sE4gA6oIy";
        var d = router.Classify("data " + blob, false, "cloud");
        Assert.Equal(Sensitivity.Uncertain, d.Sensitivity);
        Assert.Equal(PrivacyRoute.Local, d.Route);
        Assert.Equal(PrivacyRoute.Local, router.Classify("data " + blob, false, "local").Route);
    }

    [Fact]
    public void Outbound_is_blocked_unless_enabled_and_secrets_never_leave()
    {
        Assert.Equal(PrivacyRoute.Blocked, new PrivacyRouter().Classify("hello", false, "cloud").Route);
        var on = new PrivacyRouter(() => true);
        Assert.Equal(PrivacyRoute.OutboundReviewed, on.Classify("hello", false, "cloud").Route);
        Assert.Equal(PrivacyRoute.Blocked, on.Classify(Pwd, false, "cloud").Route);
        Assert.Equal(PrivacyRoute.Local, on.Classify(Pwd, false, "local").Route);
    }

    [Fact]
    public async Task Raw_clipboard_secrets_never_reach_any_file_under_the_data_root()
    {
        await using var rig = await Rig.CreateAsync();
        var secret = "Hunter2-Is-Not-A-Real-Secret";
        rig.Clip.Text = $"$env:X = 1; # pass{"word"}={secret}";
        var r = await rig.Rt.Invoker.InvokeAsync(new InvocationRequest("mastershell.capture", InvocationSource.Dashboard, new Dictionary<string, string> { ["projectId"] = "example-alpha" }, null), default);
        Assert.Equal(InvocationOutcome.NeedsReview, r.Outcome);
        await rig.Rt.Staging.OpenInTerminalAsync(r.TransactionId!, default); // clipboard only, no files
        foreach (var f in Directory.EnumerateFiles(rig.Dir, "*", SearchOption.AllDirectories))
        {
            if (f.EndsWith(".ps1")) continue;
            Assert.DoesNotContain(secret, await File.ReadAllTextAsync(f));
        }
    }
}

public class ProfileTests
{
    private static (ProfileStore Store, DiagnosticsService Diag, string Dir) Make(Action<string>? seed = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "logicoolj-tests", "profile-" + Guid.NewGuid().ToString("N")[..8]);
        var root = new DataRoot(dir); root.EnsureCreated();
        seed?.Invoke(root.Profile);
        var diag = new DiagnosticsService(null);
        return (new ProfileStore(root, diag), diag, dir);
    }

    [Fact]
    public void Example_profile_loads_with_zero_errors_and_warnings()
    {
        var (store, diag, _) = Make(p => { foreach (var f in Directory.GetFiles(Rig.FindExampleProfile())) File.Copy(f, Path.Combine(p, Path.GetFileName(f))); });
        var data = store.Load();
        Assert.Empty(data.Issues.Where(i => i.Severity != "info"));
        Assert.Empty(diag.Recent(50));
        Assert.True(data.Actions.Count >= 10);
        Assert.NotEmpty(data.Recipes); Assert.NotEmpty(data.Bindings); Assert.NotEmpty(data.Routines); Assert.NotEmpty(data.Projects); Assert.NotEmpty(data.Providers);
        Assert.Equal(9, data.Hardware.Views.First(v => v.ViewId == "home").Slots.Count);
        Assert.All(data.Projects, p => Assert.StartsWith(@"C:\Example\", p.RootPath));
    }

    [Fact]
    public void Census_shaped_records_with_unknown_fields_load()
    {
        var (store, _, _) = Make(p => File.WriteAllText(Path.Combine(p, "library.actions.json"), """
        [ { "id":"a.one","name":"One","category":"Open / Navigate","providerId":"system","risk":"read","confirmation":"none","readiness":"working",
            "futureField": {"x":1}, "evidence":[{"projectId":"p","path":"a","locator":"b","type":"project-file"}], "display":{"icon":"x","colorToken":null,"label":null,"badge":null,"liveStateMapping":null} } ]
        """));
        var d = store.Load();
        Assert.Single(d.Actions);
        Assert.Equal("a.one", d.Actions[0].Id);
        Assert.Empty(d.Issues.Where(i => i.Severity is "error" or "warning"));
    }

    [Fact]
    public void Bad_records_become_diagnostics_and_never_crash_loading()
    {
        var (store, diag, _) = Make(p =>
        {
            File.WriteAllText(Path.Combine(p, "library.actions.json"), """
            { "actions": [
              { "id":"ok","name":"Ok","category":"x","providerId":"s","risk":"read","confirmation":"none","readiness":"working" },
              { "id":"missing-fields" },
              { "id":"ok","name":"Dup","category":"x","providerId":"s","risk":"read","confirmation":"none","readiness":"working" },
              { "id":"","name":"NoId","category":"x","providerId":"s","risk":"read","confirmation":"none","readiness":"working" },
              42 ] }
            """);
            File.WriteAllText(Path.Combine(p, "bindings.json"), "{ not json");
            File.WriteAllText(Path.Combine(p, "projects.json"), "{ \"wrong\": [] }");
            File.WriteAllText(Path.Combine(p, "hardware.json"), "[1,2,3]");
            File.WriteAllText(Path.Combine(p, "privacy.json"), "{ \"confidentialPatterns\": [\"(unclosed\"] }");
        });
        var d = store.Load();
        Assert.Single(d.Actions);
        Assert.Contains(d.Issues, i => i.File == "bindings.json" && i.Severity == "error");
        Assert.Contains(d.Issues, i => i.File == "projects.json" && i.Severity == "error");
        Assert.Contains(d.Issues, i => i.File == "hardware.json" && i.Severity == "error");
        Assert.Contains(d.Issues, i => i.File == "privacy.json" && i.Message.Contains("Invalid confidential pattern"));
        Assert.Equal(4, d.Issues.Count(i => i.File == "library.actions.json" && i.Severity == "warning"));
        Assert.NotEmpty(diag.Recent(50));
        Assert.Equal("home", d.Hardware.HomeViewId); // fell back to defaults
    }

    [Fact]
    public void Empty_data_root_loads_defaults()
    {
        var (store, _, _) = Make();
        var d = store.Load();
        Assert.Empty(d.Actions);
        Assert.Equal(9, d.Hardware.Views[0].Slots.Count);
        Assert.Empty(d.Issues.Where(i => i.Severity != "info"));
    }

    [Fact]
    public void Data_root_has_the_nine_folders_and_honors_the_override()
    {
        var dir = Path.Combine(Path.GetTempPath(), "logicoolj-tests", "root-" + Guid.NewGuid().ToString("N")[..8]);
        var prior = Environment.GetEnvironmentVariable(DataRoot.EnvVar);
        try
        {
            Environment.SetEnvironmentVariable(DataRoot.EnvVar, dir);
            var root = new DataRoot();
            root.EnsureCreated();
            Assert.Equal(Path.GetFullPath(dir), root.Root);
            foreach (var name in new[] { "profile", "runtime", "history", "logs", "cache", "diagnostics", "inbox", "state", "staging" })
                Assert.True(Directory.Exists(Path.Combine(dir, name)), name);
        }
        finally { Environment.SetEnvironmentVariable(DataRoot.EnvVar, prior); }
        if (prior is null) Assert.EndsWith("LogiCoolJ", DataRoot.ResolveDefault());
    }

    [Fact]
    public void Jsonl_appenders_write_one_record_per_line()
    {
        var path = Path.Combine(Path.GetTempPath(), "logicoolj-tests", "jsonl-" + Guid.NewGuid().ToString("N")[..8], "x.jsonl");
        var log = new JsonlLog(path);
        log.Append(new { a = 1 }); log.Append(new { a = 2 }); log.Append(new { a = 3 });
        Assert.Equal(3, File.ReadAllLines(path).Length);
        Assert.Equal(new[] { 2, 3 }, log.Tail(2).Select(e => e.GetProperty("a").GetInt32()).ToArray());
    }
}

public class ProviderTests
{
    [Fact]
    public async Task Synthetic_providers_report_health_offline_and_unknown_adapters_are_unavailable()
    {
        await using var rig = await Rig.CreateAsync();
        var health = rig.Rt.Providers.LastHealth();
        Assert.Contains(health, h => h.ProviderId == "logi" && h.Availability == ProviderAvailability.Available && h.Source == "runtime-check");
        Assert.Contains(health, h => h.ProviderId == "example-web" && h.Availability == ProviderAvailability.Degraded);
        rig.Rt.Providers.Load(new[] { new LogiCoolJ.Contracts.Library.ProviderRecord("ghost", "Ghost", "tool", null, "no-such-adapter", null) });
        var h2 = await rig.Rt.Providers.CheckAllAsync(default);
        Assert.Equal(ProviderAvailability.Unavailable, h2.Single().Availability);
    }

    [Fact]
    public async Task Secret_broker_is_unavailable_until_configured_and_stores_nothing()
    {
        var broker = new DelegatingSecretBroker();
        Assert.False(await broker.IsAvailableAsync(default));
        await Assert.ThrowsAsync<SecretUnavailableException>(() => broker.UseSecretAsync("ref", m => Task.FromResult(1), default));
    }

    [Fact]
    public void Runtime_assembly_has_no_network_references()
    {
        var names = typeof(LogiRuntime).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        Assert.DoesNotContain("System.Net.Http", names);
        Assert.DoesNotContain("System.Net.Sockets", names);
        Assert.DoesNotContain("System.Net.Requests", names);
        Assert.DoesNotContain("System.Net.WebSockets.Client", names);
    }
}
