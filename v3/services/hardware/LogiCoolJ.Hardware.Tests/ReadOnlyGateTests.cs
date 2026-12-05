using LogiCoolJ.Hardware.Protocol;
using Xunit;

namespace LogiCoolJ.Hardware.Tests;

public class ReadOnlyGateTests
{
    [Theory]
    [InlineData(0x1982, 1)] // Backlight2 set config
    [InlineData(0x1982, 3)]
    [InlineData(0x1E00, 1)] // EnableHiddenFeatures enable
    [InlineData(0x1F20, 2)] // ADC power setter
    [InlineData(0x8040, 2)] // brightness set
    [InlineData(0x8040, 4)] // brightness on/off set
    [InlineData(0x1B04, 3)] // setCidReporting
    [InlineData(0x2201, 3)] // set DPI
    [InlineData(0x0020, 1)] // config change set
    [InlineData(0x1814, 1)] // change host (switches host)
    [InlineData(0x2121, 2)] // wheel mode set
    [InlineData(0x40A0, 1)]
    public void Setter_functions_are_refused(int feature, int fn) =>
        Assert.False(HidppReadOnlyGate.IsAllowed((ushort)feature, fn, ReadOnlySpan<byte>.Empty));

    [Theory]
    [InlineData(0x00C2)] [InlineData(0x00D0)] [InlineData(0x1802)] [InlineData(0x1803)] [InlineData(0x1816)]
    [InlineData(0x1813)] [InlineData(0x1891)] [InlineData(0x1E02)] [InlineData(0x1830)] [InlineData(0x18A1)] [InlineData(0x1805)] [InlineData(0x1806)]
    public void Dangerous_or_unknown_features_have_no_allowlisted_function_at_all(int feature)
    {
        Assert.Contains((ushort)feature, HidppReadOnlyGate.NeverCall);
        Assert.DoesNotContain(HidppReadOnlyGate.Getters, g => g.FeatureId == feature);
        for (var fn = 0; fn < 16; fn++)
            foreach (var p in new[] { Array.Empty<byte>(), new byte[] { 0 }, new byte[] { 0, 0 }, new byte[] { 9 } })
                Assert.False(HidppReadOnlyGate.IsAllowed((ushort)feature, fn, p));
    }

    [Fact]
    public void EnableHiddenFeatures_allows_only_the_getter()
    {
        Assert.True(HidppReadOnlyGate.IsAllowed(0x1E00, 0, ReadOnlySpan<byte>.Empty));
        Assert.False(HidppReadOnlyGate.IsAllowed(0x1E00, 0, new byte[] { 1 }));
        for (var fn = 1; fn < 16; fn++) Assert.False(HidppReadOnlyGate.IsAllowed(0x1E00, fn, ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void Parameter_rules_are_enforced()
    {
        Assert.False(HidppReadOnlyGate.IsAllowed(0x1982, 0, new byte[] { 1 }));          // getter takes no params
        Assert.True(HidppReadOnlyGate.IsAllowed(0x1983, 1, new byte[] { 0x09 }));
        Assert.False(HidppReadOnlyGate.IsAllowed(0x1983, 1, new byte[] { 0x0A }));
        Assert.False(HidppReadOnlyGate.IsAllowed(0x1983, 1, ReadOnlySpan<byte>.Empty));
        Assert.True(HidppReadOnlyGate.IsAllowed(0x1B04, 2, new byte[] { 0x00, 0x53 }));
        Assert.False(HidppReadOnlyGate.IsAllowed(0x1B04, 2, new byte[] { 0x00, 0x53, 0x01, 0x00, 0x00, 0x00 })); // that would be a set-shaped payload
        Assert.False(HidppReadOnlyGate.IsAllowed(0x1B04, 1, new byte[] { 0x90 }));
    }

    [Fact]
    public void Version_gated_getters_need_the_version()
    {
        Assert.False(HidppReadOnlyGate.IsAllowed(0x1F20, 1, ReadOnlySpan<byte>.Empty, 1));
        Assert.True(HidppReadOnlyGate.IsAllowed(0x1F20, 1, ReadOnlySpan<byte>.Empty, 2));
    }

    [Fact]
    public void Every_getter_entry_is_a_unique_pair_and_names_a_getter()
    {
        Assert.Equal(HidppReadOnlyGate.Getters.Count, HidppReadOnlyGate.Getters.Select(g => (g.FeatureId, g.Function, g.Rule, g.Fixed == null ? "" : Convert.ToHexString(g.Fixed))).Distinct().Count());
        Assert.All(HidppReadOnlyGate.Getters, g =>
        {
            var member = g.Name.Split('.')[1];
            Assert.StartsWith("Get", member);
            Assert.False(HidppReadOnlyGate.NeverCall.Contains(g.FeatureId));
        });
    }

    /// <summary>Fake device with 4 features; records every request the session sends.</summary>
    private sealed class Fake
    {
        public readonly List<(byte Index, int Fn, byte[] P)> Sent = new();
        public HidppClient Client = null!;
        public int ReportedCount = 3;
        private static readonly (ushort Id, byte Flags, byte Ver)[] Table = { (0x0001, 0, 0), (0x1982, 0, 3), (0x1802, 0xE0, 0), (0x1E00, 0x60, 0) };
        public Fake() => Client = new HidppClient((req, _) =>
        {
            var idx = req[2]; var fn = req[3] >> 4;
            Sent.Add((idx, fn, req[4..8]));
            var rep = new byte[20]; rep[0] = 0x11; rep[1] = 0xFF; rep[2] = idx; rep[3] = req[3];
            if (idx == 0 && fn == 0) { rep[4] = 1; }                       // FeatureSet at index 1
            else if (idx == 0 && fn == 1) { rep[4] = 4; rep[5] = 2; }      // protocol 4.2
            else if (idx == 1 && fn == 0) { rep[4] = (byte)ReportedCount; }
            else if (idx == 1 && fn == 1 && req[4] >= Table.Length) { rep[2] = 0xFF; rep[3] = 1; rep[4] = req[3]; rep[5] = 0x02; }
            else if (idx == 1 && fn == 1) { var t = Table[req[4]]; rep[4] = (byte)(t.Id >> 8); rep[5] = (byte)t.Id; rep[6] = t.Flags; rep[7] = t.Ver; }
            Client.TryHandleReport(rep);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Enumeration_reads_every_entry_with_flags_and_version_and_sends_only_allowlisted_requests()
    {
        var f = new Fake();
        var s = await HidppReadOnlySession.OpenAsync(f.Client, TimeSpan.FromSeconds(1), default);
        Assert.Equal(4, s.Entries.Count);               // IRoot + 3
        Assert.Equal(3, s.ReportedCount);
        Assert.Empty(s.Warnings);
        Assert.True(s.TryGet(0x1982, out var bl)); Assert.Equal(3, bl.Version);
        Assert.True(s.TryGet(0x1802, out var reset)); Assert.True(reset.Obsolete && reset.Hidden && reset.Engineering);
        var ids = new Dictionary<byte, ushort> { [0] = 0x0000, [1] = 0x0001 };
        Assert.All(f.Sent, r => Assert.True(HidppReadOnlyGate.IsAllowed(ids[r.Index], r.Fn, r.Fn == 1 && r.Index == 1 ? new[] { r.P[0] } : r.Index == 0 && r.Fn == 0 ? r.P[..2] : ReadOnlySpan<byte>.Empty)));
    }

    [Fact]
    public async Task Incomplete_feature_list_is_reported_not_hidden()
    {
        var f = new Fake { ReportedCount = 4 }; // claims one more feature than the fake can describe
        var s = await HidppReadOnlySession.OpenAsync(f.Client, TimeSpan.FromSeconds(1), default);
        Assert.Equal(4, s.Entries.Count);
        Assert.Contains(s.Warnings, w => w.Contains("getFeatureID failed"));
        Assert.Contains(s.Warnings, w => w.Contains("reported 4"));
    }

    [Fact]
    public async Task Session_refuses_a_setter_without_writing_anything()
    {
        var f = new Fake();
        var s = await HidppReadOnlySession.OpenAsync(f.Client, TimeSpan.FromSeconds(1), default);
        var before = f.Sent.Count;
        await Assert.ThrowsAsync<HidppGateException>(() => s.GetAsync(0x1982, 1, new byte[] { 1, 2, 3 }, default));
        await Assert.ThrowsAsync<HidppGateException>(() => s.GetAsync(0x1802, 0, null, default));
        await Assert.ThrowsAsync<HidppGateException>(() => s.GetAsync(0x1E00, 1, new byte[] { 1 }, default));
        Assert.Equal(before, f.Sent.Count);
    }
}
