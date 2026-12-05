using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace LogiCoolJ.Hardware.Settings;

/// <summary>Real OS backend: powercfg for the scheme, PowerShell Set-CimInstance for MSPower_DeviceEnable. Never used by tests.</summary>
public sealed class PowerCfgWmiBackend : ISystemPowerBackend
{
    private const string UsbGroup = "2a737441-1930-4402-8d77-b2bebba308a3";
    private const string SuspendSetting = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";

    public async Task<string> ReadUsbSelectiveSuspendAsync(bool ac, CancellationToken ct = default)
    {
        var r = await RunAsync("powercfg.exe", $"/q SCHEME_CURRENT {UsbGroup} {SuspendSetting}", ct);
        if (r.Exit != 0) throw new InvalidOperationException("powercfg read failed: " + r.Err.Trim() + r.Out.Trim());
        var m = Regex.Match(r.Out, (ac ? "Current AC Power Setting Index" : "Current DC Power Setting Index") + @":\s*0x([0-9a-fA-F]+)");
        if (!m.Success) throw new InvalidOperationException("powercfg output had no value (setting may be hidden on this scheme).");
        return Convert.ToInt32(m.Groups[1].Value, 16).ToString();
    }

    public async Task WriteUsbSelectiveSuspendAsync(bool ac, string value, CancellationToken ct = default)
    {
        if (!int.TryParse(value, out var n) || n < 0 || n > 2) throw new ArgumentException("Index must be 0, 1 or 2.");
        var verb = ac ? "/setacvalueindex" : "/setdcvalueindex";
        var r = await RunAsync("powercfg.exe", $"{verb} SCHEME_CURRENT {UsbGroup} {SuspendSetting} {n}", ct);
        if (r.Exit != 0) Fail("powercfg write", r);
        r = await RunAsync("powercfg.exe", "/setactive SCHEME_CURRENT", ct);
        if (r.Exit != 0) Fail("powercfg /setactive", r);
    }

    public async Task<IReadOnlyList<LogitechPnpDevice>> ListLogitechDevicesAsync(CancellationToken ct = default)
    {
        const string script = @"
$ErrorActionPreference='SilentlyContinue'
$pw = Get-CimInstance -Namespace root\wmi -ClassName MSPower_DeviceEnable
Get-CimInstance Win32_PnPEntity | Where-Object { $_.PNPDeviceID -match '046D' -or $_.Manufacturer -match 'Logitech' } | ForEach-Object {
  $id=$_.PNPDeviceID
  if ($pw | Where-Object { $_.InstanceName -like ($id + '*') }) { $id + '|' + $_.Name }
}";
        var r = await RunPowerShellAsync(script, ct);
        var list = new List<LogitechPnpDevice>(); var seen = new HashSet<string>();
        foreach (var line in r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = line.IndexOf('|'); if (i <= 0) continue;
            var id = line[..i].Trim();
            if (seen.Add(id)) list.Add(new LogitechPnpDevice(id, line[(i + 1)..].Trim()));
        }
        return list;
    }

    public async Task<string> ReadAllowTurnOffAsync(string pnpDeviceId, CancellationToken ct = default)
    {
        var script = $"$ErrorActionPreference='Stop'\n$m = Get-CimInstance -Namespace root\\wmi -ClassName MSPower_DeviceEnable | Where-Object {{ $_.InstanceName -like ({Q(pnpDeviceId)} + '*') }} | Select-Object -First 1\nif (-not $m) {{ throw 'no power-management entry' }}\nif ($m.Enable) {{ 'true' }} else {{ 'false' }}";
        var r = await RunPowerShellAsync(script, ct);
        if (r.Exit != 0) Fail("WMI read", r);
        return r.Out.Trim().ToLowerInvariant();
    }

    public async Task WriteAllowTurnOffAsync(string pnpDeviceId, bool allow, CancellationToken ct = default)
    {
        if (!IsElevated()) throw new PowerAccessDeniedException("Not elevated: writing MSPower_DeviceEnable needs an administrator shell. Nothing was changed.");
        var script = $"$ErrorActionPreference='Stop'\n$m = Get-CimInstance -Namespace root\\wmi -ClassName MSPower_DeviceEnable | Where-Object {{ $_.InstanceName -like ({Q(pnpDeviceId)} + '*') }}\nif (-not $m) {{ throw 'no power-management entry' }}\n$m | Set-CimInstance -Property @{{ Enable = ${(allow ? "true" : "false")} }}";
        var r = await RunPowerShellAsync(script, ct);
        if (r.Exit != 0) Fail("WMI write", r);
    }

    private static string Q(string s) => "'" + s.Replace("'", "''") + "'";

    private static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static void Fail(string what, (int Exit, string Out, string Err) r)
    {
        var text = (r.Err + " " + r.Out).Trim();
        if (text.Contains("denied", StringComparison.OrdinalIgnoreCase) || text.Contains("administrator", StringComparison.OrdinalIgnoreCase) || text.Contains("elevat", StringComparison.OrdinalIgnoreCase))
            throw new PowerAccessDeniedException($"{what}: access denied (run from an elevated shell).");
        throw new InvalidOperationException($"{what} failed (exit {r.Exit}): {text}");
    }

    private static Task<(int Exit, string Out, string Err)> RunPowerShellAsync(string script, CancellationToken ct)
        => RunAsync("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)), ct);

    private static async Task<(int Exit, string Out, string Err)> RunAsync(string exe, string args, CancellationToken ct)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true })!;
        var o = p.StandardOutput.ReadToEndAsync(ct); var e = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        return (p.ExitCode, await o, await e);
    }
}
