namespace LogiCoolJ.Input;

/// <summary>Sends synthetic input. Every event must be tagged with <see cref="InputTag.Value"/>.</summary>
public interface IInputInjector
{
    void Send(IReadOnlyList<SyntheticInput> inputs);
}

/// <summary>dwExtraInfo marker ("LCJ1") on everything Logi Cool J injects, so its own hooks can recognize it.</summary>
public static class InputTag
{
    public const nuint Value = 0x4C434A31;
}

/// <summary>Installs the low-level keyboard/mouse hooks and probes physical modifier state. The Windows implementation is <c>WindowsInputHooks</c>.</summary>
public interface IInputHookFactory
{
    /// <summary>Handler returns true to suppress the event. Handler exceptions are reported to <paramref name="onError"/> and the event passes.</summary>
    IDisposable Install(Func<InputEvent, bool> handler, Action<Exception> onError);

    /// <summary>Modifier virtual keys the OS reports as physically down right now.</summary>
    IReadOnlyList<ushort> ReadDownModifiers();
}
