using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LogiCoolJ.Input.Windows;

/// <summary>
/// Dedicated STA thread with its own message loop that owns the WH_KEYBOARD_LL and WH_MOUSE_LL hooks. The handler runs
/// synchronously inside the hook callback and must be fast; its exceptions never propagate (the event passes).
/// </summary>
public sealed class LowLevelHookHost : IDisposable
{
    private readonly Func<InputEvent, bool> _handler;
    private readonly Action<Exception> _onError;
    private readonly NativeInput.HookProc _kbProc, _msProc; // rooted for the lifetime of the hooks
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new(false);
    private Exception? _startError;
    private uint _threadId;
    private IntPtr _kb, _ms;
    private int _disposed;

    public LowLevelHookHost(Func<InputEvent, bool> handler, Action<Exception> onError)
    {
        _handler = handler; _onError = onError;
        _kbProc = KeyboardHook; _msProc = MouseHook;
        _thread = new Thread(Loop) { IsBackground = true, Name = "LogiCoolJ.InputHooks" };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    /// <summary>Starts the thread and returns once both hooks are installed. Throws <see cref="Win32Exception"/> when a hook cannot be installed.</summary>
    public void Start()
    {
        _thread.Start();
        _ready.Wait();
        if (_startError is { } e) { _thread.Join(2000); throw e; }
    }

    private void Loop()
    {
        try
        {
            _threadId = NativeInput.GetCurrentThreadId();
            NativeInput.PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // create the thread's message queue before anyone posts to it
            var hMod = NativeInput.GetModuleHandle(null);
            _kb = NativeInput.SetWindowsHookEx(NativeInput.WH_KEYBOARD_LL, _kbProc, hMod, 0);
            if (_kb == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Keyboard hook could not be installed.");
            _ms = NativeInput.SetWindowsHookEx(NativeInput.WH_MOUSE_LL, _msProc, hMod, 0);
            if (_ms == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Mouse hook could not be installed.");
        }
        catch (Exception ex)
        {
            _startError = ex;
            Unhook();
            _ready.Set();
            return;
        }
        _ready.Set();
        try { while (NativeInput.GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { } }
        finally { Unhook(); }
    }

    private void Unhook()
    {
        if (_kb != IntPtr.Zero) { NativeInput.UnhookWindowsHookEx(_kb); _kb = IntPtr.Zero; }
        if (_ms != IntPtr.Zero) { NativeInput.UnhookWindowsHookEx(_ms); _ms = IntPtr.Zero; }
    }

    private IntPtr KeyboardHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            try
            {
                var k = Marshal.PtrToStructure<NativeInput.KBDLLHOOKSTRUCT>(lParam);
                var msg = (int)wParam;
                var down = msg is NativeInput.WM_KEYDOWN or NativeInput.WM_SYSKEYDOWN;
                var up = msg is NativeInput.WM_KEYUP or NativeInput.WM_SYSKEYUP;
                if ((down || up) && k.vkCode <= 0xFF)
                {
                    var e = new InputEvent(down ? InputEventKind.KeyDown : InputEventKind.KeyUp, (ushort)k.vkCode,
                        Injected: (k.flags & NativeInput.LLKHF_INJECTED) != 0, OwnInjection: k.dwExtraInfo == InputTag.Value,
                        TimestampMs: Environment.TickCount64);
                    if (Run(e)) return (IntPtr)1;
                }
            }
            catch (Exception ex) { Report(ex); }
        }
        return NativeInput.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private IntPtr MouseHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            try
            {
                var m = Marshal.PtrToStructure<NativeInput.MSLLHOOKSTRUCT>(lParam);
                var msg = (int)wParam;
                var x = (m.mouseData >> 16) & 0xFFFF;
                InputEventKind? kind = null; var button = MouseButton.None;
                switch (msg)
                {
                    case NativeInput.WM_MOUSEMOVE: kind = InputEventKind.MouseMove; break;
                    case NativeInput.WM_LBUTTONDOWN: kind = InputEventKind.MouseDown; button = MouseButton.Left; break;
                    case NativeInput.WM_LBUTTONUP: kind = InputEventKind.MouseUp; button = MouseButton.Left; break;
                    case NativeInput.WM_RBUTTONDOWN: kind = InputEventKind.MouseDown; button = MouseButton.Right; break;
                    case NativeInput.WM_RBUTTONUP: kind = InputEventKind.MouseUp; button = MouseButton.Right; break;
                    case NativeInput.WM_MBUTTONDOWN: kind = InputEventKind.MouseDown; button = MouseButton.Middle; break;
                    case NativeInput.WM_MBUTTONUP: kind = InputEventKind.MouseUp; button = MouseButton.Middle; break;
                    case NativeInput.WM_XBUTTONDOWN or NativeInput.WM_XBUTTONUP:
                        button = x == NativeInput.XBUTTON1 ? MouseButton.X1 : x == NativeInput.XBUTTON2 ? MouseButton.X2 : MouseButton.None;
                        if (button != MouseButton.None) kind = msg == NativeInput.WM_XBUTTONDOWN ? InputEventKind.MouseDown : InputEventKind.MouseUp;
                        break;
                }
                if (kind is { } kd)
                {
                    var e = new InputEvent(kd, 0, button, m.pt.x, m.pt.y, (m.flags & NativeInput.LLMHF_INJECTED) != 0,
                        m.dwExtraInfo == InputTag.Value, Environment.TickCount64);
                    if (Run(e)) return (IntPtr)1;
                }
            }
            catch (Exception ex) { Report(ex); }
        }
        return NativeInput.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private bool Run(InputEvent e)
    {
        try { return _handler(e); }
        catch (Exception ex) { Report(ex); return false; }
    }

    private void Report(Exception ex) { try { _onError(ex); } catch { } }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_threadId != 0) NativeInput.PostThreadMessage(_threadId, NativeInput.WM_QUIT, 0, 0);
        if (_thread.IsAlive && Environment.CurrentManagedThreadId != _thread.ManagedThreadId) _thread.Join(3000);
        _ready.Dispose();
    }
}

/// <summary>Windows implementation of <see cref="IInputHookFactory"/>.</summary>
public sealed class WindowsInputHooks : IInputHookFactory
{
    private static readonly ushort[] Modifiers =
    {
        VirtualKeys.LShift, VirtualKeys.RShift, VirtualKeys.LCtrl, VirtualKeys.RCtrl, VirtualKeys.LAlt, VirtualKeys.RAlt, VirtualKeys.LWin, VirtualKeys.RWin,
    };

    public IDisposable Install(Func<InputEvent, bool> handler, Action<Exception> onError)
    {
        var host = new LowLevelHookHost(handler, onError);
        host.Start();
        return host;
    }

    public IReadOnlyList<ushort> ReadDownModifiers() =>
        Modifiers.Where(vk => (NativeInput.GetAsyncKeyState(vk) & 0x8000) != 0).ToList();
}
