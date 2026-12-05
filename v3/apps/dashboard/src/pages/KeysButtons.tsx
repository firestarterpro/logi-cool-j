import { useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import { Card, Chip, Toast, type PageProps } from '../components';
import { useToast } from '../hooks';

// ---- shapes of the host API (InputContracts.cs) ----
type Slot = { actionId: string; arguments?: Record<string, string> | null };
type Gesture = {
  id: string; productId: string; control: string; thresholdCounts: number; route: boolean; onlyWhenLogitechClosed: boolean;
  click?: Slot | null; up?: Slot | null; down?: Slot | null; left?: Slot | null; right?: Slot | null;
};
type Binding = { id?: string | null; trigger: string; layer?: string | null; actionId: string; arguments?: Record<string, string> | null; device?: string | null };
type Profile = { enabled: boolean; killChord: string; remapForeignInjected: boolean; layers: unknown[]; bindings: Binding[]; gestures: unknown[]; deviceGestures: Gesture[]; releaseFromLogitech: unknown[] };
type Control = { cid: string; name: string; divertable: boolean; rawXy: boolean; live: boolean; assignment: Gesture | null };
type Device = { productId: string; name: string; kind: 'mouse' | 'keyboard'; connected: boolean; controls: Control[] };
type ProfileReply = { exists: boolean; profile: Profile; issues: string[]; backups: number };
type SaveReply = { saved: boolean; issues: string[]; profile: Profile; backups: number };
type RestoreReply = { restored: boolean; message: string; profile: Profile; backups: number };
type LibraryReply = { actions: { id: string; name: string }[]; recipes: { id: string; name: string }[] };

// ---- editor model: one "what happens" per slot ----
type Kind = 'default' | 'shortcut' | 'text' | 'action' | 'nothing';
type Choice = { kind: Kind; keys: string; text: string; actionId: string };
const empty: Choice = { kind: 'default', keys: '', text: '', actionId: '' };
const DIRS = ['click', 'up', 'down', 'left', 'right'] as const;
type Dir = (typeof DIRS)[number];
const DIR_LABEL: Record<Dir, string> = { click: 'Press', up: 'Hold and move up', down: 'Hold and move down', left: 'Hold and move left', right: 'Hold and move right' };

function toChoice(s?: Slot | null): Choice {
  if (!s) return empty;
  if (s.actionId === '') return { ...empty, kind: 'nothing' };
  if (s.actionId === 'input.keys') return { ...empty, kind: 'shortcut', keys: s.arguments?.keys ?? '' };
  if (s.actionId === 'input.text') return { ...empty, kind: 'text', text: s.arguments?.text ?? '' };
  return { ...empty, kind: 'action', actionId: s.actionId };
}
function toSlot(c: Choice): Slot | null {
  switch (c.kind) {
    case 'default': return null;
    case 'nothing': return { actionId: '' };
    case 'shortcut': return { actionId: 'input.keys', arguments: { keys: c.keys } };
    case 'text': return { actionId: 'input.text', arguments: { text: c.text } };
    case 'action': return c.actionId ? { actionId: c.actionId } : null;
  }
}
function describe(s?: Slot | null, names: Record<string, string> = {}): string {
  const c = toChoice(s);
  switch (c.kind) {
    case 'default': return 'Default';
    case 'nothing': return 'Does nothing';
    case 'shortcut': return `Shortcut ${c.keys}`;
    case 'text': return `Types "${c.text.length > 20 ? c.text.slice(0, 20) + '…' : c.text}"`;
    case 'action': return names[c.actionId] ?? c.actionId;
  }
}
function summary(g: Gesture | null | undefined, names: Record<string, string>): string {
  if (!g) return 'Default';
  const parts = DIRS.filter((d) => g[d]).map((d) => (d === 'click' ? describe(g.click, names) : `${d}: ${describe(g[d], names)}`));
  return parts.length ? parts.join(' · ') : 'Default';
}

// ---- keyboard capture (the WebView only sees keys Windows hands to the page) ----
const CODE_NAMES: Record<string, string> = {
  Escape: 'Escape', Enter: 'Enter', NumpadEnter: 'Enter', Tab: 'Tab', Space: 'Space', Backspace: 'Backspace', Delete: 'Delete', Insert: 'Insert',
  Home: 'Home', End: 'End', PageUp: 'PageUp', PageDown: 'PageDown', ArrowLeft: 'Left', ArrowRight: 'Right', ArrowUp: 'Up', ArrowDown: 'Down',
  Pause: 'Pause', PrintScreen: 'PrintScreen', ScrollLock: 'ScrollLock', NumLock: 'NumLock', CapsLock: 'CapsLock', ContextMenu: 'Apps',
  Semicolon: 'Semicolon', Equal: 'Equals', Comma: 'Comma', Minus: 'Minus', Period: 'Period', Slash: 'Slash', Backquote: 'Backquote',
  BracketLeft: 'LeftBracket', Backslash: 'Backslash', BracketRight: 'RightBracket', Quote: 'Quote',
  MediaPlayPause: 'MediaPlayPause', MediaTrackNext: 'MediaNext', MediaTrackPrevious: 'MediaPrevious', MediaStop: 'MediaStop',
  AudioVolumeUp: 'VolumeUp', AudioVolumeDown: 'VolumeDown', AudioVolumeMute: 'VolumeMute', LaunchApp2: 'LaunchApp2', LaunchApp1: 'LaunchApp1', LaunchMail: 'LaunchMail',
  BrowserBack: 'BrowserBack', BrowserForward: 'BrowserForward', BrowserRefresh: 'BrowserRefresh', BrowserSearch: 'BrowserSearch', BrowserHome: 'BrowserHome',
};
function keyName(code: string): string | null {
  if (/^F\d{1,2}$/.test(code)) return code;
  if (/^Key[A-Z]$/.test(code)) return code.slice(3);
  if (/^Digit\d$/.test(code)) return code.slice(5);
  if (/^Numpad\d$/.test(code)) return 'NumPad' + code.slice(6);
  return CODE_NAMES[code] ?? null;
}
const MODIFIER_CODES = /^(Control|Shift|Alt|Meta|OS)(Left|Right)?$/;
/** Chord text for a keydown, or null when it is only a modifier or a key the parser has no name for. */
function chordOf(e: KeyboardEvent): string | null {
  if (MODIFIER_CODES.test(e.code)) return null;
  const k = keyName(e.code);
  if (!k) return null;
  return [e.ctrlKey ? 'Ctrl' : '', e.altKey ? 'Alt' : '', e.shiftKey ? 'Shift' : '', e.metaKey ? 'Win' : '', k].filter(Boolean).join('+');
}

function CaptureBox(props: { value: string; onChange: (v: string) => void; sequence?: boolean; placeholder?: string; testid?: string }) {
  const [rec, setRec] = useState(false);
  const [note, setNote] = useState('');
  function down(e: KeyboardEvent) {
    if (!rec) return;
    e.preventDefault();
    if (e.key === 'Escape' && !e.ctrlKey && !e.altKey && !e.shiftKey && !e.metaKey) { setRec(false); setNote(''); return; }
    const c = chordOf(e);
    if (!c) { if (!MODIFIER_CODES.test(e.code)) setNote('That key cannot be read here. Type its name instead.'); return; }
    setNote('');
    props.onChange(props.sequence && props.value.trim() ? `${props.value.trim()}, ${c}` : c);
    if (!props.sequence) setRec(false);
  }
  return (
    <div class="field">
      <div class="row">
        <input class={`capture ${rec ? 'rec' : ''}`} value={rec ? 'Press the keys… (Esc to stop)' : props.value} placeholder={props.placeholder}
          data-testid={props.testid} onKeyDown={down as never} onBlur={() => setRec(false)}
          onInput={(e) => { if (!rec) props.onChange((e.target as HTMLInputElement).value); }} />
        <button class="small-btn" onClick={(e) => { setRec(true); ((e.currentTarget as HTMLElement).previousElementSibling as HTMLInputElement).focus(); }}>{props.sequence && props.value ? 'Add a step' : 'Capture'}</button>
      </div>
      {note ? <span class="small">{note}</span> : null}
      {props.sequence ? <span class="small muted">Steps run in order, separated by commas, for example Ctrl+C, Win+V.</span> : null}
    </div>
  );
}

function ChoiceEditor(props: { label: string; value: Choice; onChange: (c: Choice) => void; actions: { id: string; name: string }[]; allowNothing: boolean }) {
  const c = props.value;
  const set = (p: Partial<Choice>) => props.onChange({ ...c, ...p });
  return (
    <div class="slot-box">
      <strong>{props.label}</strong>
      <select value={c.kind} onChange={(e) => set({ kind: (e.target as HTMLSelectElement).value as Kind })} aria-label={props.label}>
        <option value="default">Default (the device's own behaviour)</option>
        <option value="shortcut">Shortcut</option>
        <option value="text">Type text</option>
        <option value="action">Run an action</option>
        {props.allowNothing ? <option value="nothing">Do nothing</option> : null}
      </select>
      {c.kind === 'shortcut' ? <CaptureBox value={c.keys} sequence onChange={(keys) => set({ keys })} placeholder="Ctrl+Shift+S" /> : null}
      {c.kind === 'text' ? <input value={c.text} placeholder="Text to type" onInput={(e) => set({ text: (e.target as HTMLInputElement).value })} /> : null}
      {c.kind === 'action' ? (
        <select value={c.actionId} onChange={(e) => set({ actionId: (e.target as HTMLSelectElement).value })}>
          <option value="">Choose an action…</option>
          {props.actions.map((a) => <option value={a.id} key={a.id}>{a.name}</option>)}
        </select>
      ) : null}
    </div>
  );
}

const MOD_ORDER = ['Ctrl', 'Alt', 'Shift', 'Win'] as const;
const MOUSE = ['Mouse:Middle', 'Mouse:X1', 'Mouse:X2'];
function splitTrigger(t: string): { mods: string[]; key: string } {
  const parts = t.split('+').map((p) => p.trim()).filter(Boolean);
  const key = parts.pop() ?? '';
  return { mods: parts, key };
}

export function KeysButtonsPage(_: PageProps) {
  const [devices, setDevices] = useState<Device[]>([]);
  const [profile, setProfile] = useState<Profile | null>(null);
  const [actions, setActions] = useState<{ id: string; name: string }[]>([]);
  const [triggers, setTriggers] = useState<string[]>([]);
  const [backups, setBackups] = useState(0);
  const [issues, setIssues] = useState<string[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [sel, setSel] = useState<{ device: string; cid: string } | { binding: number } | null>(null);
  const toast = useToast();

  async function load() {
    try {
      const [d, p, l, t] = await Promise.all([
        api.get<Device[]>('/input/controls'), api.get<ProfileReply>('/input/profile'), api.get<LibraryReply>('/library'), api.get<string[]>('/input/trigger-names'),
      ]);
      setDevices(d); setProfile(p.profile); setBackups(p.backups); setIssues(p.issues); setTriggers(t);
      setActions([...l.actions, ...l.recipes].map((a) => ({ id: a.id, name: a.name })).sort((a, b) => a.name.localeCompare(b.name)));
      setError(null);
    } catch (e) { setError((e as Error).message); }
  }
  useEffect(() => { void load(); }, []);

  const names: Record<string, string> = {};
  actions.forEach((a) => { names[a.id] = a.name; });

  /** Sends the whole profile. Issues come back inline; nothing is written when the edit adds a problem. */
  async function save(next: Profile, okText: string): Promise<boolean> {
    try {
      const r = await api.put<SaveReply>('/input/profile', next);
      setIssues(r.issues);
      if (!r.saved) { toast.show('Not saved. See the problems listed on this page.', 'bad'); return false; }
      setProfile(r.profile); setBackups(r.backups);
      toast.show(okText, 'ok');
      await load();
      return true;
    } catch (e) { toast.show((e as Error).message, 'bad'); return false; }
  }
  async function undo() {
    try {
      const r = await api.post<RestoreReply>('/input/profile/restore');
      toast.show(r.message, r.restored ? 'ok' : 'info');
      if (r.restored) { setSel(null); await load(); }
    } catch (e) { toast.show((e as Error).message, 'bad'); }
  }

  if (error) return <p class="error">{error}</p>;
  if (!profile) return <p class="muted">Loading…</p>;

  const current = sel && 'device' in sel ? devices.find((d) => d.productId === sel.device)?.controls.find((c) => c.cid === sel.cid) : undefined;
  const currentDevice = sel && 'device' in sel ? devices.find((d) => d.productId === sel.device) : undefined;

  function deviceCard(d: Device) {
    return (
      <Card key={d.productId} title={`${d.kind === 'mouse' ? 'Mouse' : 'Keyboard'}: ${d.name}`} actions={<Chip kind={d.connected ? 'ok' : 'warn'}>{d.connected ? 'connected' : 'not connected'}</Chip>}>
        {!d.connected ? <p class="muted small">Not connected. Only the buttons already set up are shown; connect the device to see all of them.</p> : null}
        {d.controls.length === 0 ? <p class="muted small">No buttons to show.</p> : null}
        <ul class="list">
          {d.controls.map((c) => (
            <li key={c.cid}>
              <button class={`ctl ${sel && 'device' in sel && sel.device === d.productId && sel.cid === c.cid ? 'sel' : ''}`} disabled={!c.divertable && !c.assignment}
                onClick={() => setSel({ device: d.productId, cid: c.cid })} data-testid={`ctl-${d.productId}-${c.cid}`}
                title={c.divertable ? '' : 'This control cannot be taken over from the device'}>
                <span class="name">{c.name}</span>
                <span class="what">{c.divertable ? summary(c.assignment, names) : 'Fixed by the device'}</span>
              </button>
            </li>
          ))}
        </ul>
      </Card>
    );
  }

  function bindingCard() {
    return (
      <Card title="Other keys and shortcuts" actions={<button class="small-btn" onClick={() => {
        const next = { ...profile!, bindings: [...profile!.bindings, { id: null, trigger: '', actionId: '' } as Binding] };
        setProfile(next); setSel({ binding: next.bindings.length - 1 });
      }}>Add a key</button>}>
        <p class="muted small">Keys Windows can see (function keys, media keys, Calculator, mouse side buttons) and shortcuts. Works for any keyboard or mouse.</p>
        {profile!.bindings.length === 0 ? <p class="muted small">Nothing set up yet.</p> : null}
        <ul class="list">
          {profile!.bindings.map((b, i) => (
            <li key={i}>
              <button class={`ctl ${sel && 'binding' in sel && sel.binding === i ? 'sel' : ''}`} onClick={() => setSel({ binding: i })}>
                <span class="name">{b.trigger || 'New key'}{b.layer ? ` (layer ${b.layer})` : ''}</span>
                <span class="what">{describe(b.actionId ? { actionId: b.actionId, arguments: b.arguments } : null, names)}</span>
              </button>
            </li>
          ))}
        </ul>
      </Card>
    );
  }

  return (
    <div>
      <h1 class="page-title">Keys &amp; Buttons</h1>
      <Toast msg={toast.msg} />
      <div class="row" style="margin-bottom:8px">
        <button onClick={() => void undo()} disabled={backups === 0} data-testid="kb-undo" title="Go back to the version saved before your last change">Undo last save</button>
        <span class="muted small">{backups === 0 ? 'No earlier version yet.' : `${backups} earlier version${backups === 1 ? '' : 's'} kept.`}</span>
        <span class="muted small">Changes only act while the keyboard/mouse layer is on (Settings).</span>
      </div>
      {issues.length ? <div class="stack" style="margin-bottom:8px">{issues.map((i, n) => <div class="small" key={n}><Chip kind="warn">problem</Chip> {i}</div>)}</div> : null}
      <div class="kb-grid">
        <div class="stack">
          {devices.filter((d) => d.kind === 'mouse').map(deviceCard)}
          {devices.filter((d) => d.kind === 'keyboard').map(deviceCard)}
          {bindingCard()}
        </div>
        <div>
          {current && currentDevice ? <ControlEditor key={`${currentDevice.productId}-${current.cid}`} device={currentDevice} control={current} actions={actions}
            onSave={(g, text) => {
              const rest = profile.deviceGestures.filter((x) => !(x.productId.toUpperCase() === currentDevice.productId && x.control.toUpperCase() === current.cid));
              return save({ ...profile, deviceGestures: g ? [...rest, g] : rest }, text);
            }} /> : null}
          {sel && 'binding' in sel && profile.bindings[sel.binding] ? <BindingEditor key={sel.binding} binding={profile.bindings[sel.binding]} actions={actions} triggers={triggers}
            onSave={(b) => save({ ...profile, bindings: b ? profile.bindings.map((x, i) => (i === sel.binding ? b : x)) : profile.bindings.filter((_, i) => i !== sel.binding) }, b ? 'Saved.' : 'Removed.').then((ok) => { if (ok) setSel(null); return ok; })}
            onCancel={() => { setSel(null); void load(); }} /> : null}
          {!sel ? <p class="muted">Choose a button or key on the left to set what it does.</p> : null}
        </div>
      </div>
    </div>
  );
}

function ControlEditor(props: { device: Device; control: Control; actions: { id: string; name: string }[]; onSave: (g: Gesture | null, okText: string) => Promise<boolean> }) {
  const { device, control: c } = props;
  const a = c.assignment;
  const [slots, setSlots] = useState<Record<Dir, Choice>>({ click: toChoice(a?.click), up: toChoice(a?.up), down: toChoice(a?.down), left: toChoice(a?.left), right: toChoice(a?.right) });
  const [closedOnly, setClosedOnly] = useState(a?.onlyWhenLogitechClosed ?? true);
  const dirs = DIRS.filter((d) => d === 'click' || c.rawXy || toChoice(a?.[d]).kind !== 'default');
  function build(): Gesture | null {
    const s = Object.fromEntries(DIRS.map((d) => [d, toSlot(slots[d])])) as Record<Dir, Slot | null>;
    if (DIRS.every((d) => !s[d])) return null;
    return {
      id: a?.id ?? `${device.kind}-${c.cid.toLowerCase()}`, productId: device.productId, control: c.cid, thresholdCounts: a?.thresholdCounts ?? 150,
      route: true, onlyWhenLogitechClosed: closedOnly,
      ...(Object.fromEntries(DIRS.filter((d) => s[d]).map((d) => [d, s[d]])) as Partial<Gesture>),
    };
  }
  return (
    <Card title={c.name}>
      <div class="muted small">Control {c.cid} on {device.name}{c.live ? '' : ' (not reported by the device right now)'}</div>
      {dirs.map((d) => (
        <ChoiceEditor key={d} label={d === 'click' ? 'When pressed' : DIR_LABEL[d]} value={slots[d]} actions={props.actions} allowNothing
          onChange={(v) => setSlots({ ...slots, [d]: v })} />
      ))}
      {!c.rawXy ? <div class="muted small">This button reports only press and release, so it has no movement directions.</div> : null}
      <label class="row">
        <input type="checkbox" checked={closedOnly} onChange={(e) => setClosedOnly((e.target as HTMLInputElement).checked)} />
        <span>Only while Logitech is closed <span class="muted small">(avoids the Logitech app doing the same thing twice)</span></span>
      </label>
      <div class="actions">
        <button class="primary" data-testid="kb-save" onClick={() => void props.onSave(build(), 'Saved.')}>Save</button>
        <button onClick={() => void props.onSave(null, 'Back to the default.')} disabled={!a}>Revert to default</button>
      </div>
    </Card>
  );
}

function BindingEditor(props: { binding: Binding; actions: { id: string; name: string }[]; triggers: string[]; onSave: (b: Binding | null) => Promise<boolean>; onCancel: () => void }) {
  const b = props.binding;
  const [trigger, setTrigger] = useState(b.trigger);
  const [choice, setChoice] = useState<Choice>(toChoice(b.actionId ? { actionId: b.actionId, arguments: b.arguments } : null));
  const { mods, key } = splitTrigger(trigger);
  function setMods(m: string[], k: string) { setTrigger([...MOD_ORDER.filter((x) => m.includes(x)), k].filter(Boolean).join('+')); }
  const slot = toSlot(choice);
  return (
    <Card title={b.trigger ? `Key ${b.trigger}` : 'New key'}>
      <div class="field"><span>Key to press</span>
        <CaptureBox value={trigger} onChange={setTrigger} placeholder="F5, Ctrl+Shift+F5, Calculator…" testid="kb-trigger" />
      </div>
      <div class="row">
        {MOD_ORDER.map((m) => (
          <label class="inline" key={m}><input type="checkbox" checked={mods.includes(m)} onChange={(e) => setMods((e.target as HTMLInputElement).checked ? [...mods, m] : mods.filter((x) => x !== m), key)} />{m}</label>
        ))}
      </div>
      <label class="field"><span>Or pick a key by name (for keys that cannot be captured)</span>
        <select value={key} onChange={(e) => setMods(mods, (e.target as HTMLSelectElement).value)}>
          <option value="">Choose…</option>
          {MOUSE.map((m) => <option value={m} key={m}>{m.replace('Mouse:', 'Mouse button ')}</option>)}
          {props.triggers.map((t) => <option value={t} key={t}>{t}</option>)}
        </select>
      </label>
      <ChoiceEditor label="What it does" value={choice} actions={props.actions} allowNothing={false} onChange={setChoice} />
      <div class="muted small">Left and right mouse buttons can never be changed. A shortcut can use the same keys it replaces.</div>
      <div class="actions">
        <button class="primary" data-testid="kb-save" disabled={!trigger || !slot} onClick={() => void props.onSave({ ...b, trigger, actionId: slot!.actionId, arguments: slot!.arguments ?? null })}>Save</button>
        <button class="danger" onClick={() => void props.onSave(null)}>Remove</button>
        <button onClick={props.onCancel}>Cancel</button>
      </div>
    </Card>
  );
}
