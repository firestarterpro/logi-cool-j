using LogiCoolJ.Contracts.Hardware;
using LogiCoolJ.Contracts.Runtime;
using LogiCoolJ.Hardware.Simulator;
using LogiCoolJ.Runtime.Staging;
using LogiCoolJ.Runtime.Storage;
using Xunit;

namespace LogiCoolJ.Runtime.Tests;

/// <summary>Runs the projection against the Hardware worker's simulator (shared gesture recognizer and render queue).</summary>
public class RealSimulatorTests
{
    [Fact]
    public async Task Projection_renders_to_the_real_simulator_and_routes_its_gestures()
    {
        var dir = Path.Combine(Path.GetTempPath(), "logicoolj-tests", "rs-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(dir, "profile"));
        foreach (var f in Directory.GetFiles(Rig.FindExampleProfile(), "*.json")) File.Copy(f, Path.Combine(dir, "profile", Path.GetFileName(f)));
        var sim = new SimulatedHardwareService();
        var clip = new FakeClipboard { Text = "Write-Output via-sim" };
        await using var rt = new LogiRuntime(new RuntimeOptions { DataRoot = new DataRoot(dir), Hardware = sim, Clipboard = clip, Windows = new FakeWindowApi(), Launcher = new FakeLauncher() });
        await rt.StartAsync();
        await rt.Projection.WhenIdleAsync();
        await sim.SettleAsync();

        var tiles = sim.CurrentTiles(SimulatedHardwareService.KeypadId);
        Assert.Equal(9, tiles.Count);
        Assert.Equal(118, tiles[0].Width); // tile size follows the device capabilities, not a constant

        // tap tile 0 (capture): the clipboard command is staged, not run
        sim.Press(SimulatedHardwareService.KeypadId, new ControlId(ControlKind.LcdKey, 0));
        sim.Release(SimulatedHardwareService.KeypadId, new ControlId(ControlKind.LcdKey, 0));
        await rt.Projection.WhenIdleAsync();
        Assert.Equal("mastershell", rt.Projection.CurrentView.ViewId);
        var tx = Assert.Single(rt.Staging.List());
        Assert.Equal(StagingState.Staged, tx.State);

        // page-key chord goes home
        var kp = SimulatedHardwareService.KeypadId;
        sim.Press(kp, new ControlId(ControlKind.PageKey, 0)); sim.Press(kp, new ControlId(ControlKind.PageKey, 1));
        sim.Release(kp, new ControlId(ControlKind.PageKey, 0)); sim.Release(kp, new ControlId(ControlKind.PageKey, 1));
        await rt.Projection.WhenIdleAsync();
        Assert.Equal("home", rt.Projection.CurrentView.ViewId);
    }
}
