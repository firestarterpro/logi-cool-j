using LogiCoolJ.Contracts.Input;

namespace LogiCoolJ.Input;

/// <summary>
/// Pure decision engine for the first-party keyboard/mouse layer. It is fed every low-level event on the hook thread and must
/// answer quickly: no I/O, no allocation-heavy work, no locks held across calls (the owner of the engine serializes calls).
///
/// Rules (INPUT_LAYER.md):
/// - Own injections always pass untouched; input injected by other programs passes unless RemapForeignInjected.
/// - The kill chord is checked first, even while disabled, and toggles the layer.
/// - Unmapped controls pass. Left/right mouse buttons and modifiers are never consumed.
/// - Every consumed key-down also consumes its repeats and its key-up; a lone Win/Alt release after a consumed chord is masked.
/// - Momentary layers are active while their hold control is down; the topmost active layer is searched, then the base layer.
/// - Gesture buttons freeze the pointer while held and resolve to click/up/down/left/right on release.
/// </summary>
public sealed class RemapEngine
{
    /// <summary>A held gesture button with no release for this long is cancelled by <see cref="Tick"/>.</summary>
    public const long GestureTimeoutMs = 10_000;

    private readonly Dictionary<(string? Layer, KeyChord Chord), InputBinding> _bindings = new(new LayerChordComparer());
    private readonly Dictionary<KeyChord, InputLayerDefinition> _layerHolds = new();
    private readonly Dictionary<MouseButton, GestureButtonDefinition> _gestures = new();
    private readonly KeyChord? _kill;
    private readonly bool _remapForeign;
    private readonly List<string> _issues = new();

    private readonly HashSet<ushort> _heldModifierKeys = new();
    private readonly HashSet<ushort> _consumedKeys = new();
    private readonly HashSet<MouseButton> _consumedButtons = new();
    private readonly List<ActiveLayer> _activeLayers = new();
    private bool _maskPending;
    private ActiveGesture? _gesture;

    private sealed class ActiveLayer
    {
        public required InputLayerDefinition Definition { get; init; }
        public required KeyChord Hold { get; init; }
        public bool Used { get; set; }
    }

    private sealed class ActiveGesture
    {
        public required GestureButtonDefinition Definition { get; init; }
        public required MouseButton Button { get; init; }
        public int StartX, StartY, Dx, Dy;
        public long StartedAt;
    }

    public RemapEngine(InputProfile profile)
    {
        Enabled = profile.Enabled;
        _remapForeign = profile.RemapForeignInjected;
        if (KeyChord.TryParse(profile.KillChord, out var kill, out var killErr) && !kill.IsMouse) _kill = kill;
        else _issues.Add($"killChord '{profile.KillChord}' is invalid ({killErr ?? "mouse chords are not allowed"}); the layer still has the tray and quit as off switches.");

        var layerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in profile.Layers)
        {
            if (string.IsNullOrWhiteSpace(l.Id) || !layerIds.Add(l.Id)) { _issues.Add($"layer '{l.Id}' is missing an id or is a duplicate; ignored."); continue; }
            if (!KeyChord.TryParse(l.Hold, out var hold, out var err)) { _issues.Add($"layer '{l.Id}': {err}; ignored."); continue; }
            if (hold.Modifiers != Modifiers.None) { _issues.Add($"layer '{l.Id}': the hold control must be a single key or button; ignored."); continue; }
            if (_kill is { } k && k.Vk == hold.Vk && !hold.IsMouse) { _issues.Add($"layer '{l.Id}': the hold key is part of the kill chord; ignored."); continue; }
            if (!_layerHolds.TryAdd(hold, l)) { _issues.Add($"layer '{l.Id}': hold control {hold} is already used by another layer; ignored."); continue; }
        }

        foreach (var g in profile.Gestures)
        {
            if (!KeyChord.TryParse(g.Button, out var c, out var err) || !c.IsMouse || c.Modifiers != Modifiers.None)
            { _issues.Add($"gesture '{g.Id}': '{g.Button}' must be Mouse:Middle, Mouse:X1 or Mouse:X2 ({err ?? "not a mouse button"}); ignored."); continue; }
            if (_layerHolds.ContainsKey(c)) { _issues.Add($"gesture '{g.Id}': {g.Button} already holds a layer; ignored."); continue; }
            if (!_gestures.TryAdd(c.Button, g with { ThresholdPx = Math.Clamp(g.ThresholdPx, 5, 2000) })) { _issues.Add($"gesture '{g.Id}': {g.Button} already has a gesture; ignored."); continue; }
        }

        foreach (var b in profile.Bindings)
        {
            var name = b.Id ?? b.Trigger;
            if (string.IsNullOrWhiteSpace(b.ActionId)) { _issues.Add($"binding '{name}': actionId is required; ignored."); continue; }
            if (!KeyChord.TryParse(b.Trigger, out var chord, out var err)) { _issues.Add($"binding '{name}': {err}; ignored."); continue; }
            if (b.Layer != null && !layerIds.Contains(b.Layer)) { _issues.Add($"binding '{name}': unknown layer '{b.Layer}'; ignored."); continue; }
            if (_kill == chord) { _issues.Add($"binding '{name}': {chord} is the kill chord and cannot be bound; ignored."); continue; }
            if (_layerHolds.ContainsKey(chord)) { _issues.Add($"binding '{name}': {chord} holds a layer; ignored."); continue; }
            if (chord.IsMouse && _gestures.ContainsKey(chord.Button) && chord.Modifiers == Modifiers.None) { _issues.Add($"binding '{name}': {chord} is a gesture button; ignored."); continue; }
            if (!_bindings.TryAdd((b.Layer, chord), b))
                _issues.Add($"binding '{name}': conflicts with '{_bindings[(b.Layer, chord)].Id ?? chord.ToString()}' on {chord} in layer '{b.Layer ?? "base"}'; the first one wins.");
        }
    }

    public bool Enabled { get; private set; }
    public IReadOnlyList<string> Issues => _issues;
    public int BindingCount => _bindings.Count;
    public int GestureCount => _gestures.Count;
    public bool GestureActive => _gesture != null;

    /// <summary>Sets the enabled state (tray, API). Disabling releases held state.</summary>
    public EngineDecision SetEnabled(bool enabled)
    {
        var d = new EngineDecision(false);
        if (Enabled == enabled) return d;
        if (!enabled) ReleaseInto(d);
        Enabled = enabled;
        d.EnabledChanged = enabled;
        return d;
    }

    /// <summary>
    /// Forgets all held state (sleep, session lock, disable, shutdown). Modifier tracking is cleared too because key-ups can be lost
    /// across a lock; the caller may resynchronize it with <see cref="SyncModifiers"/>. Nothing is injected: keys the layer consumed
    /// were never seen by applications, and the layer never leaves an injected key held.
    /// </summary>
    public void ReleaseAll()
    {
        _heldModifierKeys.Clear();
        _consumedKeys.Clear();
        _consumedButtons.Clear();
        _activeLayers.Clear();
        _maskPending = false;
        _gesture = null;
    }

    /// <summary>Replaces modifier tracking with the keys the OS reports as physically down.</summary>
    public void SyncModifiers(IEnumerable<ushort> downModifierKeys)
    {
        _heldModifierKeys.Clear();
        foreach (var vk in downModifierKeys) if (VirtualKeys.IsModifier(vk)) _heldModifierKeys.Add(vk);
    }

    /// <summary>Cancels a gesture whose release was never seen. The button's down was consumed, so nothing needs undoing.</summary>
    public bool Tick(long nowMs)
    {
        if (_gesture is { } g && nowMs - g.StartedAt > GestureTimeoutMs)
        {
            _consumedButtons.Add(g.Button); // swallow the late release, if it ever comes
            _gesture = null;
            return true;
        }
        return false;
    }

    public EngineDecision Process(in InputEvent e)
    {
        if (e.OwnInjection) return EngineDecision.Pass;
        var foreign = e.Injected && !_remapForeign;
        return e.Kind switch
        {
            InputEventKind.KeyDown => OnKeyDown(e, foreign),
            InputEventKind.KeyUp => OnKeyUp(e, foreign),
            InputEventKind.MouseDown => foreign || !Enabled ? EngineDecision.Pass : OnMouseDown(e),
            InputEventKind.MouseUp => OnMouseUp(e, foreign),
            InputEventKind.MouseMove => OnMove(e, foreign),
            _ => EngineDecision.Pass,
        };
    }

    private Modifiers CurrentModifiers()
    {
        var m = Modifiers.None;
        foreach (var vk in _heldModifierKeys) m |= VirtualKeys.ModifierOf(vk);
        return m;
    }

    private EngineDecision OnKeyDown(in InputEvent e, bool foreign)
    {
        if (VirtualKeys.IsModifier(e.Vk)) { _heldModifierKeys.Add(e.Vk); return EngineDecision.Pass; }
        if (_consumedKeys.Contains(e.Vk)) return new EngineDecision(true); // auto-repeat of a consumed key

        var chord = new KeyChord(CurrentModifiers(), e.Vk, MouseButton.None);
        if (!foreign && _kill == chord)
        {
            var d = new EngineDecision(true);
            _consumedKeys.Add(e.Vk);
            if (Enabled) ReleaseInto(d);
            Enabled = !Enabled;
            d.EnabledChanged = Enabled;
            MaskIfNeeded(chord.Modifiers);
            return d;
        }
        if (foreign || !Enabled) return EngineDecision.Pass;

        if (chord.Modifiers == Modifiers.None && _layerHolds.TryGetValue(chord, out var layerDef))
        {
            _consumedKeys.Add(e.Vk);
            _activeLayers.RemoveAll(l => l.Hold == chord);
            _activeLayers.Add(new ActiveLayer { Definition = layerDef, Hold = chord });
            return new EngineDecision(true);
        }

        foreach (var l in _activeLayers) l.Used = true;
        if (Find(chord) is not { } binding) return EngineDecision.Pass;
        _consumedKeys.Add(e.Vk);
        MaskIfNeeded(chord.Modifiers);
        var result = new EngineDecision(true);
        result.Actions.Add(new TriggeredAction(binding.ActionId, binding.Arguments, chord.ToString(), FromMouse: false));
        return result;
    }

    private EngineDecision OnKeyUp(in InputEvent e, bool foreign)
    {
        if (VirtualKeys.IsModifier(e.Vk))
        {
            _heldModifierKeys.Remove(e.Vk);
            var m = VirtualKeys.ModifierOf(e.Vk);
            if (_maskPending && m is Modifiers.Win or Modifiers.Alt)
            {
                _maskPending = (CurrentModifiers() & (Modifiers.Win | Modifiers.Alt)) != 0;
                var d = new EngineDecision(false);
                // Tap an unassigned key before the release passes, so Windows does not treat it as a lone Win/Alt press.
                d.Inject.Add(SyntheticInput.Key(VirtualKeys.Mask, true));
                d.Inject.Add(SyntheticInput.Key(VirtualKeys.Mask, false));
                return d;
            }
            return EngineDecision.Pass;
        }
        if (_consumedKeys.Remove(e.Vk))
        {
            var d = new EngineDecision(true);
            var vk = e.Vk;
            EndLayer(new KeyChord(Modifiers.None, vk, MouseButton.None), d, () => { d.Inject.Add(SyntheticInput.Key(vk, true)); d.Inject.Add(SyntheticInput.Key(vk, false)); });
            return d;
        }
        return EngineDecision.Pass;
    }

    private EngineDecision OnMouseDown(in InputEvent e)
    {
        if (e.Button is MouseButton.Left or MouseButton.Right or MouseButton.None)
        {
            foreach (var l in _activeLayers) l.Used = true;
            return EngineDecision.Pass;
        }
        var bare = new KeyChord(Modifiers.None, 0, e.Button);
        if (_layerHolds.TryGetValue(bare, out var layerDef))
        {
            _consumedButtons.Add(e.Button);
            _activeLayers.RemoveAll(l => l.Hold == bare);
            _activeLayers.Add(new ActiveLayer { Definition = layerDef, Hold = bare });
            return new EngineDecision(true);
        }
        foreach (var l in _activeLayers) l.Used = true;
        var mods = CurrentModifiers();
        if (mods == Modifiers.None && _gesture == null && _gestures.TryGetValue(e.Button, out var g))
        {
            _gesture = new ActiveGesture { Definition = g, Button = e.Button, StartX = e.X, StartY = e.Y, StartedAt = e.TimestampMs };
            return new EngineDecision(true);
        }
        var chord = new KeyChord(mods, 0, e.Button);
        if (Find(chord) is not { } binding) return EngineDecision.Pass;
        _consumedButtons.Add(e.Button);
        MaskIfNeeded(mods);
        var d = new EngineDecision(true);
        d.Actions.Add(new TriggeredAction(binding.ActionId, binding.Arguments, chord.ToString(), FromMouse: true));
        return d;
    }

    private EngineDecision OnMouseUp(in InputEvent e, bool foreign)
    {
        if (_gesture is { } g && g.Button == e.Button && !foreign)
        {
            _gesture = null;
            var d = new EngineDecision(true);
            ResolveGesture(g, d);
            return d;
        }
        if (_consumedButtons.Remove(e.Button))
        {
            var d = new EngineDecision(true);
            var button = e.Button;
            EndLayer(new KeyChord(Modifiers.None, 0, button), d, () => { d.Inject.Add(SyntheticInput.Mouse(button, true)); d.Inject.Add(SyntheticInput.Mouse(button, false)); });
            return d;
        }
        return EngineDecision.Pass;
    }

    private EngineDecision OnMove(in InputEvent e, bool foreign)
    {
        if (_gesture is not { } g || foreign) return EngineDecision.Pass;
        // The pointer is held still, so each hook position is "start + this event's motion".
        g.Dx += e.X - g.StartX;
        g.Dy += e.Y - g.StartY;
        return new EngineDecision(true);
    }

    private void ResolveGesture(ActiveGesture g, EngineDecision d)
    {
        var def = g.Definition;
        var ax = Math.Abs(g.Dx); var ay = Math.Abs(g.Dy);
        string dir; GestureSlot? slot;
        if (Math.Max(ax, ay) < def.ThresholdPx) { dir = "click"; slot = def.Click; }
        else if (ax >= ay) { dir = g.Dx > 0 ? "right" : "left"; slot = g.Dx > 0 ? def.Right : def.Left; }
        else { dir = g.Dy > 0 ? "down" : "up"; slot = g.Dy > 0 ? def.Down : def.Up; }

        if (slot is { ActionId.Length: > 0 })
            d.Actions.Add(new TriggeredAction(slot.ActionId, slot.Arguments, $"Gesture:{def.Id}:{dir}", FromMouse: true));
        else if (dir == "click")
        {
            // Unmapped click keeps the button's normal behaviour.
            d.Inject.Add(SyntheticInput.Mouse(g.Button, true));
            d.Inject.Add(SyntheticInput.Mouse(g.Button, false));
        }
    }

    private InputBinding? Find(KeyChord chord)
    {
        for (var i = _activeLayers.Count - 1; i >= 0; i--)
            if (_bindings.TryGetValue((_activeLayers[i].Definition.Id, chord), out var lb)) return lb;
        return _bindings.TryGetValue((null, chord), out var b) ? b : null;
    }

    private void EndLayer(KeyChord hold, EngineDecision d, Action replayTap)
    {
        var idx = _activeLayers.FindIndex(l => l.Hold == hold);
        if (idx < 0) return;
        var layer = _activeLayers[idx];
        _activeLayers.RemoveAt(idx);
        if (!layer.Used && layer.Definition.TapPassthrough) replayTap();
    }

    private void MaskIfNeeded(Modifiers mods)
    {
        if ((mods & (Modifiers.Win | Modifiers.Alt)) != 0) _maskPending = true;
    }

    private void ReleaseInto(EngineDecision d)
    {
        _activeLayers.Clear();
        if (_gesture is { } g) _consumedButtons.Add(g.Button); // its down was consumed: swallow the release too
        _gesture = null;
        // Consumed keys/buttons stay tracked so their releases are still swallowed after disabling.
        _ = d;
    }

    private sealed class LayerChordComparer : IEqualityComparer<(string? Layer, KeyChord Chord)>
    {
        public bool Equals((string? Layer, KeyChord Chord) a, (string? Layer, KeyChord Chord) b) =>
            a.Chord == b.Chord && string.Equals(a.Layer, b.Layer, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string? Layer, KeyChord Chord) k) =>
            HashCode.Combine(k.Layer is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(k.Layer), k.Chord);
    }
}
