using System.ComponentModel;
using System.Runtime.InteropServices;

/// <summary>
/// Passive, time-boxed input watch for a deliberate diagnostic session. Low-level hooks only observe (every callback calls
/// CallNextHookEx, nothing is suppressed). Raw Input attributes keyboard events to a device (VID/PID only). Mouse movement is
/// summarized, never printed per event. Nothing is written to disk.
/// </summary>
internal static class Watch
{
    private static IntPtr _kb, _ms;
    private static readonly Native.HookProc KbProc = KeyboardHook, MsProc = MouseHook;
    private static long _moves, _movesShown;
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static string Stamp()
    {
        var m = Interlocked.Read(ref _moves); var since = m - _movesShown; _movesShown = m;
        return $"{Clock.ElapsedMilliseconds,6} ms (+{since} moves)";
    }

    public static int Run(int seconds)
    {
        Console.WriteLine($"Watching for {seconds} s. Press only the controls you want to test. Nothing is suppressed or saved.");
        var t = new Thread(() => Loop(seconds)) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Console.WriteLine($"done. mouse move events observed: {_moves}");
        return 0;
    }

    private static void Loop(int seconds)
    {
        var hMod = Native.GetModuleHandle(null);
        _kb = Native.SetWindowsHookEx(13, KbProc, hMod, 0);
        _ms = Native.SetWindowsHookEx(14, MsProc, hMod, 0);
        if (_kb == IntPtr.Zero || _ms == IntPtr.Zero) { Console.WriteLine("hook failed: " + new Win32Exception().Message); return; }
        var raw = new RawInputSink();
        var timer = Native.SetTimer(IntPtr.Zero, IntPtr.Zero, (uint)seconds * 1000, IntPtr.Zero);
        try
        {
            while (Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == 0x0113 /* WM_TIMER */ && msg.wParam == timer) break;
                Native.TranslateMessage(ref msg);
                Native.DispatchMessage(ref msg);
            }
        }
        finally
        {
            Native.UnhookWindowsHookEx(_kb);
            Native.UnhookWindowsHookEx(_ms);
            raw.Dispose();
        }
    }

    private static IntPtr KeyboardHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            var dir = (int)wParam is 0x0100 or 0x0104 ? "down" : "up  ";
            var inj = (k.flags & 0x10) != 0 ? " injected" : "";
            var ext = (k.flags & 0x01) != 0 ? " ext" : "";
            Console.WriteLine($"{Stamp()} [ll-key] {dir} vk=0x{k.vkCode:X2} ({(System.Windows.Forms.Keys)k.vkCode}) scan=0x{k.scanCode:X2}{ext}{inj} extra=0x{k.dwExtraInfo.ToInt64():X}");
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private static IntPtr MouseHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var m = (int)wParam;
            if (m == 0x0200) Interlocked.Increment(ref _moves);
            else
            {
                var s = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                var name = m switch
                {
                    0x0201 => "left down", 0x0202 => "left up", 0x0204 => "right down", 0x0205 => "right up",
                    0x0207 => "middle down", 0x0208 => "middle up",
                    0x020B => $"x{(s.mouseData >> 16)} down", 0x020C => $"x{(s.mouseData >> 16)} up",
                    0x020A => $"wheel {(short)(s.mouseData >> 16)}", 0x020E => $"hwheel {(short)(s.mouseData >> 16)}",
                    _ => $"msg 0x{m:X4}",
                };
                var inj = (s.flags & 0x01) != 0 ? " injected" : "";
                Console.WriteLine($"{Stamp()} [ll-mouse] {name}{inj}");
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }
}

/// <summary>Message-only window registered for Raw Input from keyboards, consumer-control and system-control collections (INPUTSINK).</summary>
internal sealed class RawInputSink : System.Windows.Forms.NativeWindow, IDisposable
{
    private readonly Dictionary<IntPtr, string> _names = new();

    public RawInputSink()
    {
        CreateHandle(new System.Windows.Forms.CreateParams { Parent = new IntPtr(-3) });
        var devs = new[]
        {
            new Native.RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x06, dwFlags = 0x100, hwndTarget = Handle },
            new Native.RAWINPUTDEVICE { usUsagePage = 0x0C, usUsage = 0x01, dwFlags = 0x100, hwndTarget = Handle },
            new Native.RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x80, dwFlags = 0x100, hwndTarget = Handle },
        };
        if (!Native.RegisterRawInputDevices(devs, (uint)devs.Length, (uint)Marshal.SizeOf<Native.RAWINPUTDEVICE>()))
            Console.WriteLine("raw input registration failed: " + new Win32Exception().Message);
    }

    protected override void WndProc(ref System.Windows.Forms.Message m)
    {
        if (m.Msg == 0x00FF) OnRawInput(m.LParam);
        base.WndProc(ref m);
    }

    private void OnRawInput(IntPtr hRaw)
    {
        uint size = 0;
        var hdr = (uint)Marshal.SizeOf<Native.RAWINPUTHEADER>();
        Native.GetRawInputData(hRaw, 0x10000003, IntPtr.Zero, ref size, hdr);
        if (size == 0) return;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (Native.GetRawInputData(hRaw, 0x10000003, buf, ref size, hdr) != size) return;
            var h = Marshal.PtrToStructure<Native.RAWINPUTHEADER>(buf);
            var dev = DeviceName(h.hDevice);
            var body = buf + (int)hdr;
            if (h.dwType == 1)
            {
                var k = Marshal.PtrToStructure<Native.RAWKEYBOARD>(body);
                Console.WriteLine($"[raw-key] {((k.Flags & 1) != 0 ? "up  " : "down")} vk=0x{k.VKey:X2} make=0x{k.MakeCode:X2} flags=0x{k.Flags:X} dev={dev}");
            }
            else if (h.dwType == 2)
            {
                var sizeHid = Marshal.ReadInt32(body);
                var count = Marshal.ReadInt32(body, 4);
                var data = new byte[Math.Min(sizeHid * count, 32)];
                Marshal.Copy(body + 8, data, 0, data.Length);
                Console.WriteLine($"[raw-hid] dev={dev} report={Convert.ToHexString(data)}");
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private string DeviceName(IntPtr hDevice)
    {
        if (hDevice == IntPtr.Zero) return "none (synthesized)";
        if (_names.TryGetValue(hDevice, out var n)) return n;
        uint len = 0;
        Native.GetRawInputDeviceInfo(hDevice, 0x20000007, IntPtr.Zero, ref len);
        var b = Marshal.AllocHGlobal((int)len * 2 + 2);
        try
        {
            Native.GetRawInputDeviceInfo(hDevice, 0x20000007, b, ref len);
            var path = Marshal.PtrToStringUni(b) ?? "";
            // Only VID/PID are kept; the instance part of the path (which can carry a serial/MAC) is dropped.
            var m = System.Text.RegularExpressions.Regex.Match(path, @"VID[&_]?(?:0002)?([0-9A-F]{4}).*?PID[&_]?([0-9A-F]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            n = m.Success ? $"{m.Groups[1].Value.ToUpperInvariant()}:{m.Groups[2].Value.ToUpperInvariant()}" : "unknown";
        }
        finally { Marshal.FreeHGlobal(b); }
        _names[hDevice] = n;
        return n;
    }

    public void Dispose() => DestroyHandle();
}

internal static class Native
{
    public delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)] public struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] public struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }
    [StructLayout(LayoutKind.Sequential)] public struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public IntPtr hwndTarget; }
    [StructLayout(LayoutKind.Sequential)] public struct RAWINPUTHEADER { public uint dwType, dwSize; public IntPtr hDevice, wParam; }
    [StructLayout(LayoutKind.Sequential)] public struct RAWKEYBOARD { public ushort MakeCode, Flags, Reserved, VKey; public uint Message, ExtraInformation; }

    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int idHook, HookProc fn, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hhk, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] public static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] public static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] public static extern IntPtr SetTimer(IntPtr hwnd, IntPtr id, uint ms, IntPtr fn);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
    [DllImport("user32.dll")] public static extern uint GetRawInputData(IntPtr hRaw, uint command, IntPtr data, ref uint size, uint headerSize);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint command, IntPtr data, ref uint size);
}
