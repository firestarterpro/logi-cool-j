using System.Diagnostics;
using System.Text;

/// <summary>`windows-power`: read-only. Prints powercfg values and per-Logitech-device "allow the computer to turn off this device" (MSPower_DeviceEnable). Sets nothing.</summary>
internal static class WindowsPower
{
    private const string Script = @"
$ErrorActionPreference='SilentlyContinue'
$pnp = Get-CimInstance Win32_PnPEntity | Where-Object { $_.PNPDeviceID -match '046D' -or $_.Manufacturer -match 'Logitech' }
$pw = Get-CimInstance -Namespace root\wmi -ClassName MSPower_DeviceEnable
$seen=@{}
foreach ($p in $pnp) {
  $m = $pw | Where-Object { $_.InstanceName -like ($p.PNPDeviceID + '*') } | Select-Object -First 1
  $state = if ($m) { if ($m.Enable) { 'ON  (Windows may power it off)' } else { 'off (not powered down by Windows)' } } else { 'n/a (no power-management entry)' }
  $line = ('{0,-14} {1,-40} allow-turn-off: {2}' -f $p.PNPClass, $p.Name, $state)
  if (-not $seen[$line]) { $seen[$line]=1; $line }
}";

    public static int Run()
    {
        Console.WriteLine("# Windows power settings (READ-ONLY; nothing is changed)");
        foreach (var (title, group) in new[] { ("USB settings (selective suspend)", "2a737441-1930-4402-8d77-b2bebba308a3"), ("Wireless adapter settings (power saving)", "19cbb8fa-5279-450e-9fac-8a3d5fedd0c1") })
        {
            Console.WriteLine($"\n## {title}  [powercfg /q SCHEME_CURRENT {group}]");
            Console.WriteLine(Capture("powercfg.exe", $"/q SCHEME_CURRENT {group}"));
        }
        Console.WriteLine("\n## Bluetooth / sleep related, whole-scheme lines");
        var all = Capture("powercfg.exe", "/q SCHEME_CURRENT");
        foreach (var l in all.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) || l.Contains("Power Scheme GUID") || l.Contains("Sleep after", StringComparison.OrdinalIgnoreCase)))
            Console.WriteLine(l);
        Console.WriteLine("\n## Logitech PnP devices: 'Allow the computer to turn off this device to save power' (MSPower_DeviceEnable)");
        var enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(Script));
        Console.WriteLine(Capture("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + enc));
        return 0;
    }

    private static string Capture(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true })!;
            var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(20000);
            return o.Trim();
        }
        catch (Exception ex) { return "failed: " + ex.Message; }
    }
}
