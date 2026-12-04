using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LogiCoolJ.Input.Windows;

/// <summary>SendInput injector. One SendInput call per <see cref="Send"/>; every event carries <see cref="InputTag.Value"/>.</summary>
public sealed class SendInputInjector : IInputInjector
{
    private static readonly int InputSize = Marshal.SizeOf<NativeInput.INPUT>();

    public void Send(IReadOnlyList<SyntheticInput> inputs)
    {
        if (inputs.Count == 0) return;
        var arr = new NativeInput.INPUT[inputs.Count];
        var n = 0;
        foreach (var i in inputs)
        {
            if (i.Kind == SyntheticKind.Key) arr[n++] = KeyInput(i.Vk, i.Down);
            else if (i.Kind == SyntheticKind.Unicode) arr[n++] = UnicodeInput(i.Vk, i.Down);
            else if (TryMouse(i.Button, i.Down, out var m)) arr[n++] = m;
        }
        if (n == 0) return;
        if (n != arr.Length) Array.Resize(ref arr, n);
        var sent = NativeInput.SendInput((uint)n, arr, InputSize);
        if (sent != n) throw new Win32Exception(Marshal.GetLastWin32Error(), $"SendInput sent {sent} of {n} events (blocked by UIPI or another hook?).");
    }

    private static NativeInput.INPUT KeyInput(ushort vk, bool down)
    {
        var flags = (down ? 0u : NativeInput.KEYEVENTF_KEYUP) | (NativeInput.IsExtended(vk) ? NativeInput.KEYEVENTF_EXTENDEDKEY : 0u);
        var scan = (ushort)NativeInput.MapVirtualKey(vk, 0);
        var inp = new NativeInput.INPUT { type = NativeInput.INPUT_KEYBOARD };
        inp.u.ki = new NativeInput.KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags, dwExtraInfo = InputTag.Value };
        return inp;
    }

    private static NativeInput.INPUT UnicodeInput(ushort codeUnit, bool down)
    {
        var inp = new NativeInput.INPUT { type = NativeInput.INPUT_KEYBOARD };
        inp.u.ki = new NativeInput.KEYBDINPUT { wVk = 0, wScan = codeUnit, dwFlags = NativeInput.KEYEVENTF_UNICODE | (down ? 0u : NativeInput.KEYEVENTF_KEYUP), dwExtraInfo = InputTag.Value };
        return inp;
    }

    private static bool TryMouse(MouseButton b, bool down, out NativeInput.INPUT inp)
    {
        uint flags, data = 0;
        switch (b)
        {
            case MouseButton.Left: flags = down ? NativeInput.MOUSEEVENTF_LEFTDOWN : NativeInput.MOUSEEVENTF_LEFTUP; break;
            case MouseButton.Right: flags = down ? NativeInput.MOUSEEVENTF_RIGHTDOWN : NativeInput.MOUSEEVENTF_RIGHTUP; break;
            case MouseButton.Middle: flags = down ? NativeInput.MOUSEEVENTF_MIDDLEDOWN : NativeInput.MOUSEEVENTF_MIDDLEUP; break;
            case MouseButton.X1: flags = down ? NativeInput.MOUSEEVENTF_XDOWN : NativeInput.MOUSEEVENTF_XUP; data = NativeInput.XBUTTON1; break;
            case MouseButton.X2: flags = down ? NativeInput.MOUSEEVENTF_XDOWN : NativeInput.MOUSEEVENTF_XUP; data = NativeInput.XBUTTON2; break;
            default: inp = default; return false;
        }
        inp = new NativeInput.INPUT { type = NativeInput.INPUT_MOUSE };
        inp.u.mi = new NativeInput.MOUSEINPUT { dwFlags = flags, mouseData = data, dwExtraInfo = InputTag.Value };
        return true;
    }
}
