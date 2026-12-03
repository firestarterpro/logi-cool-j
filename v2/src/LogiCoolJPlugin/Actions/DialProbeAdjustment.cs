namespace Loupedeck.LogiCoolJPlugin
{
    using System;

    // Minimal Phase 3 probe for Dialpad / roller SDK callback delivery.
    public class DialProbeAdjustment : PluginDynamicAdjustment
    {
        private Int32 _value;

        public DialProbeAdjustment()
            : base(displayName: "Dial Probe", description: "Logs rotary ApplyAdjustment and RunCommand callbacks", groupName: "Probes", hasReset: true)
        {
        }

        protected override void ApplyAdjustment(String actionParameter, Int32 diff)
        {
            this._value += diff;
            PluginLog.Info($"[DialProbe] ApplyAdjustment param='{actionParameter ?? ""}' diff={diff} value={this._value}");
            this.AdjustmentValueChanged();
        }

        protected override void RunCommand(String actionParameter)
        {
            this._value = 0;
            PluginLog.Info($"[DialProbe] RunCommand (reset) param='{actionParameter ?? ""}' value={this._value}");
            this.AdjustmentValueChanged();
        }

        protected override String GetAdjustmentValue(String actionParameter) => this._value.ToString();
    }
}
