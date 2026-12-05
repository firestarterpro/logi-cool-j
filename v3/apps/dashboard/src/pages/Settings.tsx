import { useEffect, useState } from 'preact/hooks';
import { api } from '../api';
import { Card, Chip, Toast, type PageProps } from '../components';
import { useToast } from '../hooks';

type AppSettings = { closeToTray: boolean };
type LogitechClosed = { available: boolean; closed: boolean; problem: string | null };
type InputStatus = { configured: boolean; running: boolean; enabled: boolean; disabledReason: string | null; bindings: number; gestures: number; issues: string[]; lastTrigger: string | null };

export function SettingsPage(_: PageProps) {
  const [app, setApp] = useState<AppSettings | null>(null);
  const [input, setInput] = useState<InputStatus | null>(null);
  const [logi, setLogi] = useState<LogitechClosed | null>(null);
  const [error, setError] = useState<string | null>(null);
  const toast = useToast();

  async function load() {
    try {
      setApp(await api.get<AppSettings>('/app-settings'));
      setInput(await api.get<InputStatus>('/input/status'));
      setLogi(await api.get<LogitechClosed>('/logitech/closed'));
    } catch (e) { setError((e as Error).message); }
  }
  useEffect(() => { void load(); }, []);

  async function setCloseToTray(on: boolean) {
    try { setApp(await api.post<AppSettings>('/app-settings', { closeToTray: on })); toast.show(on ? 'Closing the window will ask before keeping it in the tray.' : 'Closing the window quits Logi Cool J.', 'ok'); }
    catch (e) { toast.show((e as Error).message, 'bad'); }
  }
  async function setLayer(on: boolean) {
    try { setInput(await api.post<InputStatus>('/input/enabled', { enabled: on })); }
    catch (e) { toast.show((e as Error).message, 'bad'); }
  }

  async function setClosed(closed: boolean) {
    try {
      const r = await api.post<{ confirmed: boolean; status: LogitechClosed }>('/logitech/closed', { closed });
      setLogi(r.status);
      toast.show(closed ? (r.confirmed ? 'Logitech is closed and kept closed until Hand Back.' : 'Cancelled: Logitech keeps running.') : 'Logitech handed back.', r.confirmed ? 'ok' : 'info');
    } catch (e) { toast.show((e as Error).message, 'bad'); }
  }

  if (error) return <p class="error">{error}</p>;
  if (!app) return <p class="muted">Loading…</p>;
  return (
    <div>
      <h1 class="page-title">Settings</h1>
      <Toast msg={toast.msg} />
      <div class="grid">
        <Card title="Window">
          <label class="row" data-testid="close-to-tray">
            <input type="checkbox" checked={app.closeToTray} onChange={(e) => void setCloseToTray((e.target as HTMLInputElement).checked)} />
            <span><strong>Close to tray</strong>
              <div class="muted small">Off: the close button quits Logi Cool J. On: the close button asks whether to keep it running in the tray.</div></span>
          </label>
        </Card>
        <Card title="Logitech software">
          {logi?.available ? (
            <div>
              <div class="row"><Chip kind={logi.closed ? 'warn' : 'ok'}>{logi.closed ? 'closed by Logi Cool J' : 'running'}</Chip></div>
              {logi.problem ? <div class="small"><Chip kind="warn">note</Chip> {logi.problem}</div> : null}
              <div class="muted small">Closing Logitech keeps Options+ and Logi Plugin Service closed until Hand Back. A confirmation on the desktop lists exactly what stops. Quitting Logi Cool J always starts Logitech again.</div>
              {logi.closed
                ? <button onClick={() => void setClosed(false)} data-testid="logitech-handback">Hand back to Logitech</button>
                : <button onClick={() => void setClosed(true)} data-testid="logitech-close">Close Logitech…</button>}
            </div>
          ) : <p class="muted">Not available in this host.</p>}
        </Card>
        <Card title="Keyboard / mouse layer">
          {input ? (
            <div>
              <div class="row">
                <Chip kind={input.running && input.enabled ? 'ok' : 'warn'}>{input.running ? (input.enabled ? 'on' : 'paused') : 'not running'}</Chip>
                <span class="muted small">{input.bindings} bindings, {input.gestures} hook gestures{input.lastTrigger ? `, last: ${input.lastTrigger}` : ''}</span>
              </div>
              {input.disabledReason ? <div class="muted small">{input.disabledReason}</div> : null}
              {input.running ? (
                <label class="row">
                  <input type="checkbox" checked={input.enabled} onChange={(e) => void setLayer((e.target as HTMLInputElement).checked)} />
                  <span>Layer on <span class="muted small">(remembered; starts off until you turn it on. Kill chord Ctrl+Alt+Shift+Pause)</span></span>
                </label>
              ) : <div class="muted small">Not available: input.json is missing or has "enabled": false.</div>}
              <div class="muted small">Lift gestures read from the mouse (deviceGestures) run only while the layer is on. Before turning it on, set the Back button's gesture slots in Options+ to "Do nothing", or both will act.</div>
              {input.issues.map((i, n) => <div class="small" key={n}><Chip kind="warn">issue</Chip> {i}</div>)}
            </div>
          ) : <p class="muted">Loading…</p>}
        </Card>
      </div>
    </div>
  );
}
