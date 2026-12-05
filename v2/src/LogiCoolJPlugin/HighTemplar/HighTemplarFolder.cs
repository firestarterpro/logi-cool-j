namespace Loupedeck.LogiCoolJPlugin
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    using LogiCoolJ.Surface;

    // Brief item 6: the High Templar pages as one dynamic folder with Navigation = None, so all nine keys are ours.
    // Dial and roller arrive as rotate actions; the dial press is an optional encoder-press action. Every dial-press
    // action is also on the Dialpad button A command (HighTemplarButtonCommand), which works with or without this folder.
    public class HighTemplarFolder : PluginDynamicFolder
    {
        private const String Dial = "dial", Roller = "roller", DialPress = "dialpress";

        public HighTemplarFolder()
        {
            this.DisplayName = SurfaceNames.Folder;
            this.GroupName = SurfaceNames.Folder;
        }

        private HighTemplarHost Host => (this.Plugin as LogiCoolJPlugin)?.HighTemplar;

        public override PluginDynamicFolderNavigation GetNavigationArea(DeviceType _) => PluginDynamicFolderNavigation.None;

        public override Boolean Load()
        {
            if (this.Host != null)
            {
                this.Host.Redraw += this.RedrawAll;
            }

            return true;
        }

        public override Boolean Unload()
        {
            if (this.Host != null)
            {
                this.Host.Redraw -= this.RedrawAll;
            }

            return true;
        }

        public override Boolean Activate()
        {
            PluginLog.Info("[HT] folder opened");
            this.RedrawAll();
            return true;
        }

        public override Boolean Deactivate()
        {
            // Hardware check 2 reads this line: it shows when and how often the folder is closed by a foreground-app change.
            PluginLog.Info("[HT] folder closed");
            return true;
        }

        private void RedrawAll()
        {
            for (var i = 0; i < 9; i++)
            {
                this.CommandImageChanged(this.CreateCommandName(Key(i)));
            }
        }

        private static String Key(Int32 i) => "t" + i;

        public override IEnumerable<String> GetButtonPressActionNames(DeviceType deviceType) =>
            Enumerable.Range(0, 9).Select(i => this.CreateCommandName(Key(i)));

        public override IEnumerable<String> GetEncoderRotateActionNames(DeviceType deviceType) =>
            new[] { this.CreateAdjustmentName(Dial), this.CreateAdjustmentName(Roller) };

        public override IEnumerable<String> GetEncoderPressActionNames(DeviceType deviceType) =>
            new[] { this.CreateCommandName(DialPress) };

        public override void RunCommand(String actionParameter)
        {
            var c = this.Host?.Controller;
            if (c == null)
            {
                return;
            }

            if (actionParameter == DialPress)
            {
                PluginLog.Info("[HT-probe] dial press via encoder-press action");
                c.DialPress();
            }
            else if (actionParameter != null && actionParameter.Length == 2 && actionParameter[0] == 't')
            {
                c.Press(actionParameter[1] - '0');
            }
        }

        public override void ApplyAdjustment(String actionParameter, Int32 diff)
        {
            var c = this.Host?.Controller;
            if (actionParameter == Dial)
            {
                c?.Dial(diff);
            }
            else if (actionParameter == Roller)
            {
                c?.Roller(diff);
            }
        }

        // Diagnostics for hardware checks 1, 3 and 4: control ids only, never content. Returning false keeps default handling.
        public override Boolean ProcessEncoderEvent(String actionParameter, DeviceEncoderEvent encoderEvent)
        {
            PluginLog.Info($"[HT-probe] encoder param={actionParameter} control={encoderEvent.ControlId} clicks={encoderEvent.Clicks}");
            return false;
        }

        public override Boolean ProcessButtonEvent2(String actionParameter, DeviceButtonEvent2 buttonEvent)
        {
            PluginLog.Info($"[HT-probe] button param={actionParameter} control={buttonEvent.ControlId} type={buttonEvent.EventType}");
            return false;
        }

        public override String GetCommandDisplayName(String actionParameter, PluginImageSize imageSize) =>
            actionParameter == DialPress ? "High Templar dial press" : SurfaceNames.Tile(Index(actionParameter));

        public override String GetAdjustmentDisplayName(String actionParameter, PluginImageSize imageSize) =>
            actionParameter == Roller ? "High Templar roller" : "High Templar dial";

        public override String GetAdjustmentValue(String actionParameter) => null;

        public override BitmapImage GetCommandImage(String actionParameter, PluginImageSize imageSize)
        {
            var c = this.Host?.Controller;
            var i = Index(actionParameter);
            return c == null || i < 0 ? null : FaceRenderer.Render(c.Face(i), imageSize);
        }

        public override BitmapImage GetButtonImage(PluginImageSize imageSize) =>
            FaceRenderer.Render(new TileFace(new[] { "High", "Templar" }), imageSize);

        private static Int32 Index(String p) => p != null && p.Length == 2 && p[0] == 't' ? p[1] - '0' : -1;
    }
}
