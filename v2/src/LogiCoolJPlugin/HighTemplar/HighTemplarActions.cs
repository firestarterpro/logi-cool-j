namespace Loupedeck.LogiCoolJPlugin
{
    using System;

    using LogiCoolJ.Surface;

    // Profile actions that work without the dynamic folder. They are the fallbacks for the hardware risks:
    // - Dialpad buttons A to D (A is the required fallback for every dial-press action), and direct page keys;
    // - the nine High Templar keys as ordinary commands, for a profile page if the folder closes on app switches;
    // - dial and roller as ordinary adjustments.
    public class HighTemplarButtonCommand : PluginDynamicCommand
    {
        public HighTemplarButtonCommand()
            : base()
        {
            this.AddParameter("A", "High Templar button A (dial press)", "High Templar###Dialpad");
            this.AddParameter("B", "High Templar button B (Home)", "High Templar###Dialpad");
            this.AddParameter("C", "High Templar button C (Extend / open)", "High Templar###Dialpad");
            this.AddParameter("D", "High Templar button D (next page)", "High Templar###Dialpad");
            foreach (var p in Pages.Cycle)
            {
                this.AddParameter("page:" + p.Id, "High Templar page: " + p.Title, "High Templar###Pages");
            }
        }

        private SurfaceController Controller => (this.Plugin as LogiCoolJPlugin)?.HighTemplar?.Controller;

        protected override void RunCommand(String actionParameter)
        {
            var c = this.Controller;
            if (c == null || actionParameter == null)
            {
                return;
            }

            if (actionParameter.StartsWith("page:", StringComparison.Ordinal))
            {
                c.GoTo(actionParameter.Substring(5));
            }
            else if (Enum.TryParse<DialpadButton>(actionParameter, out var button))
            {
                c.Button(button);
            }
        }
    }

    public class HighTemplarKeyCommand : PluginDynamicCommand
    {
        public HighTemplarKeyCommand()
            : base()
        {
            for (var i = 0; i < 9; i++)
            {
                this.AddParameter("t" + i, SurfaceNames.Tile(i), "High Templar###Keys");
            }
        }

        private HighTemplarHost Host => (this.Plugin as LogiCoolJPlugin)?.HighTemplar;

        protected override Boolean OnLoad()
        {
            if (this.Host != null)
            {
                this.Host.Redraw += this.RedrawAll;
            }

            return true;
        }

        protected override Boolean OnUnload()
        {
            if (this.Host != null)
            {
                this.Host.Redraw -= this.RedrawAll;
            }

            return true;
        }

        private void RedrawAll()
        {
            for (var i = 0; i < 9; i++)
            {
                this.ActionImageChanged("t" + i);
            }
        }

        private static Int32 Index(String p) => p != null && p.Length == 2 && p[0] == 't' ? p[1] - '0' : -1;

        protected override void RunCommand(String actionParameter)
        {
            var i = Index(actionParameter);
            if (i >= 0)
            {
                this.Host?.Controller.Press(i);
            }
        }

        protected override String GetCommandDisplayName(String actionParameter, PluginImageSize imageSize) => SurfaceNames.Tile(Math.Max(0, Index(actionParameter)));

        protected override BitmapImage GetCommandImage(String actionParameter, PluginImageSize imageSize)
        {
            var i = Index(actionParameter);
            var c = this.Host?.Controller;
            return c == null || i < 0 ? null : FaceRenderer.Render(c.Face(i), imageSize);
        }
    }

    public class HighTemplarDialAdjustment : PluginDynamicAdjustment
    {
        public HighTemplarDialAdjustment()
            : base(displayName: "High Templar dial", description: "Modes, takes, selection or transform mode, by page", groupName: "High Templar", hasReset: true)
        {
        }

        private SurfaceController Controller => (this.Plugin as LogiCoolJPlugin)?.HighTemplar?.Controller;

        protected override void ApplyAdjustment(String actionParameter, Int32 diff) => this.Controller?.Dial(diff);

        // Reset is how the service reports a press on some encoders; treat it as the dial press (optional, verified on hardware).
        protected override void RunCommand(String actionParameter)
        {
            PluginLog.Info("[HT-probe] dial press via adjustment reset");
            this.Controller?.DialPress();
        }

        protected override String GetAdjustmentValue(String actionParameter) => null;
    }

    public class HighTemplarRollerAdjustment : PluginDynamicAdjustment
    {
        public HighTemplarRollerAdjustment()
            : base(displayName: "High Templar roller", description: "Storm Lens page back and forward", groupName: "High Templar", hasReset: false)
        {
        }

        protected override void ApplyAdjustment(String actionParameter, Int32 diff) =>
            (this.Plugin as LogiCoolJPlugin)?.HighTemplar?.Controller.Roller(diff);

        protected override String GetAdjustmentValue(String actionParameter) => null;
    }
}
