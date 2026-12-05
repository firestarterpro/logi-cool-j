using LogiCoolJ.Contracts.Input;
using LogiCoolJ.Input;

public class InputProfileEditorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lcj-editor-" + Guid.NewGuid().ToString("N"));
    private int _reloads;
    private readonly InputProfileEditor _ed;

    public InputProfileEditorTests()
    {
        Directory.CreateDirectory(_dir);
        _ed = new InputProfileEditor(_dir, id => id == "lib.action", () => _reloads++);
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static InputBinding B(string trigger, string action = "lib.action", string? keys = null) =>
        new() { Id = trigger, Trigger = trigger, ActionId = action, Arguments = keys == null ? null : new Dictionary<string, string> { ["keys"] = keys } };

    [Fact]
    public void Valid_profile_is_written_reloaded_and_read_back()
    {
        var r = _ed.Save(new InputProfile { Enabled = true, Bindings = new[] { B("F5"), B("F6", "input.keys", "Ctrl+C") } });
        Assert.True(r.Saved);
        Assert.Equal(1, _reloads);
        Assert.Null(r.BackupFile); // nothing existed before
        var back = _ed.Load();
        Assert.Equal(2, back.Bindings.Count);
        Assert.Equal("Ctrl+C", back.Bindings[1].Arguments!["keys"]);
        Assert.False(File.Exists(_ed.Path + ".tmp"));
    }

    [Theory]
    [InlineData("unknown action")]
    [InlineData("duplicate scope")]
    [InlineData("kill chord")]
    [InlineData("bad hex")]
    [InlineData("bad keys")]
    [InlineData("bad trigger")]
    public void Invalid_edits_are_refused_and_leave_the_file_alone(string kind)
    {
        Assert.True(_ed.Save(new InputProfile { Enabled = true, Bindings = new[] { B("F5") } }).Saved);
        var before = File.ReadAllText(_ed.Path);
        var reloads = _reloads;
        var p = kind switch
        {
            "unknown action" => new InputProfile { Bindings = new[] { B("F5", "nope") } },
            "duplicate scope" => new InputProfile { Bindings = new[] { B("F5"), B("F5") } },
            "kill chord" => new InputProfile { Bindings = new[] { B("Ctrl+Alt+Shift+Pause") } },
            "bad hex" => new InputProfile { DeviceGestures = new[] { new DeviceGestureDefinition { Id = "x", ProductId = "ZZ", Control = "0053", Click = new GestureSlot("lib.action") } } },
            "bad keys" => new InputProfile { Bindings = new[] { B("F5", "input.keys", "Ctrl+NotAKey") } },
            _ => new InputProfile { Bindings = new[] { B("Banana") } },
        };
        var r = _ed.Save(p);
        Assert.False(r.Saved);
        Assert.NotEmpty(r.Issues);
        Assert.Equal(before, File.ReadAllText(_ed.Path));
        Assert.Equal(reloads, _reloads);
    }

    [Fact]
    public void Duplicate_device_control_is_refused_and_do_nothing_slot_is_allowed()
    {
        DeviceGestureDefinition D(string id, GestureSlot? s) => new() { Id = id, ProductId = "B031", Control = "0056", Click = s };
        Assert.False(_ed.Save(new InputProfile { DeviceGestures = new[] { D("a", new GestureSlot("lib.action")), D("b", new GestureSlot("lib.action")) } }).Saved);
        Assert.True(_ed.Save(new InputProfile { DeviceGestures = new[] { D("a", new GestureSlot("")) } }).Saved);
    }

    [Fact]
    public void Each_save_keeps_the_previous_file_as_a_backup_and_never_deletes_old_ones()
    {
        _ed.Save(new InputProfile { Bindings = new[] { B("F5") } });
        _ed.Save(new InputProfile { Bindings = new[] { B("F6") } });
        _ed.Save(new InputProfile { Bindings = new[] { B("F7") } });
        Assert.Equal(2, _ed.Backups().Count);
        Assert.All(_ed.Backups(), b => Assert.StartsWith("input.json.bak-", b));
        Assert.Matches(@"^input\.json\.bak-\d{8}-\d{6}(-\d+)?$", _ed.Backups()[0]);
    }

    [Fact]
    public void Restore_puts_back_the_newest_backup_and_keeps_the_current_file_as_another_backup()
    {
        _ed.Save(new InputProfile { Bindings = new[] { B("F5") } });
        _ed.Save(new InputProfile { Bindings = new[] { B("F6") } });
        var reloads = _reloads;
        var r = _ed.Restore();
        Assert.True(r.Restored);
        Assert.Equal("F5", _ed.Load().Bindings.Single().Trigger);
        Assert.Equal(reloads + 1, _reloads);
        Assert.Equal(2, _ed.Backups().Count);
        // the file we undid is still there, so the undo can itself be undone
        Assert.True(_ed.Restore().Restored);
        Assert.Equal("F6", _ed.Load().Bindings.Single().Trigger);
    }

    [Fact]
    public void Restore_without_a_backup_changes_nothing()
    {
        var r = _ed.Restore();
        Assert.False(r.Restored);
        Assert.Equal(0, _reloads);
    }

    [Fact]
    public void A_problem_already_in_the_file_does_not_block_unrelated_edits()
    {
        File.WriteAllText(_ed.Path, """{"enabled":true,"bindings":[{"trigger":"F5","actionId":"nope"}]}""");
        var r = _ed.Save(new InputProfile { Enabled = true, Bindings = new[] { B("F5", "nope"), B("F6") } });
        Assert.True(r.Saved);
        Assert.Contains(r.Issues, i => i.Contains("nope"));
    }

    [Fact]
    public void Trigger_names_list_offers_keys_the_browser_cannot_see()
    {
        Assert.Contains("LaunchApp2", VirtualKeys.Names);
        Assert.Contains("F13", VirtualKeys.Names);
        Assert.DoesNotContain("LShift", VirtualKeys.Names);
        Assert.All(VirtualKeys.Names, n => Assert.True(KeyChord.TryParse(n, out _, out _), n));
    }
}
