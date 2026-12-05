using LogiCoolJ.Surface;
using Xunit;

namespace LogiCoolJ.Surface.Tests;

public class SpawningPoolSafeControlsTests
{
    [Theory]
    [InlineData("reveal_secret", false)]
    [InlineData("copy_secret", false)]
    [InlineData("confirm_link", false)]
    [InlineData("deploy", false)]
    [InlineData("rotate_authority", false)]
    [InlineData("open_authority_and_review", true)]
    [InlineData("clear_clipboard", true)]
    public void ForbiddenActions_AreBlockedByDefault(string actionName, bool expected)
    {
        Assert.Equal(expected, SpawningPoolSafeControls.IsActionAllowedByDefault(actionName));
    }

    [Fact]
    public void ShowPendingReviewCount_ReadsContractV1Counts()
    {
        const string fixture = """
        {
          "contract": "spawning-pool/authority-map",
          "contractVersion": "1.0.0",
          "status": "ok",
          "counts": { "proposed": 3, "confirmed": 2, "retired": 0 }
        }
        """;
        var controls = new SpawningPoolSafeControls(_ => (0, fixture, string.Empty));
        var res = controls.Execute(SafeControlAction.ShowPendingReviewCount, "proj-logi-cool-j");

        Assert.True(res.Allowed);
        Assert.Equal("ok", res.State);
        Assert.Equal(3, res.PendingReviewCount);
    }

    [Fact]
    public void UnavailableCli_FailsSafely()
    {
        var controls = new SpawningPoolSafeControls(_ => (3, string.Empty, "vault-not-found"));
        var res = controls.Execute(SafeControlAction.ShowPendingReviewCount);

        Assert.False(res.Allowed);
        Assert.Equal("unavailable", res.State);
        Assert.Equal(0, res.PendingReviewCount);
    }
}
