using LogiCoolJ.Hardware.Hid;
using LogiCoolJ.Hardware.Protocol;

// LogiCoolJ.InputProbe
//   inventory          read-only HID++ inventory of Logitech keyboards/mice (features, REPROG_CONTROLS_V4 controls, current divert state)
//   features           READ-ONLY full HID++ feature map + allowlisted getter reads (all four devices)
//   windows-power      READ-ONLY powercfg + per-device 'allow turn off to save power'
//   settings           list (read-only) | apply-power-fix | restore [id|all]: reversible Windows power settings (snapshot, readback, auto rollback)
//   watch [seconds]    passive low-level keyboard/mouse watch for a deliberate test window (default 20 s, max 120 s); prints to the console only
// Neither command diverts a control, suppresses or injects input, or writes a file. Device paths and serials are never printed.

var cmd = args.Length > 0 ? args[0] : "inventory";
return cmd switch
{
    "inventory" => await Inventory.RunAsync(args.Skip(1).ToArray()),
    "undivert" when args.Length >= 3 => await Inventory.UndivertAsync(Convert.ToUInt16(args[1], 16), Convert.ToUInt16(args[2], 16)),
    "redivert" when args.Length >= 3 => await Inventory.UndivertAsync(Convert.ToUInt16(args[1], 16), Convert.ToUInt16(args[2], 16), divert: true),
    "listen" when args.Length >= 3 => await Listen.RunAsync(Convert.ToUInt16(args[1], 16), Convert.ToUInt16(args[2], 16), args.Length > 3 && int.TryParse(args[3], out var ls) ? Math.Clamp(ls, 5, 120) : 30, 40),
    "features" => await Features.RunAsync(args.Skip(1).ToArray()),
    "windows-power" => WindowsPower.Run(),
    "wheel" when args.Length >= 2 => await Wheel.RunAsync(Convert.ToUInt16(args[1], 16), args.Length > 2 ? args[2] : null),
    "settings" => await SettingsCli.RunAsync(args.Skip(1).ToArray()),
    "watch" => Watch.Run(args.Length > 1 && int.TryParse(args[1], out var s) ? Math.Clamp(s, 3, 120) : 20),
    _ => Usage(),
};

static int Usage()
{
    Console.WriteLine("usage: LogiCoolJ.InputProbe features [--pid B35B,B031,C354,BC00|all] [--json <path>] | windows-power | settings list|apply-power-fix|restore [id|all] | inventory [--pid B35B,B031] | watch [seconds] | wheel <pid> [native|hidpp] | undivert <pid> <cid> | redivert <pid> <cid>");
    return 2;
}
