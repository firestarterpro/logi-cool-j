import { useState } from 'preact/hooks';
import type { HardwareState } from '@ui';
import { api } from '../api';
import { Card, Chip, Empty, StateChip, Toast, type PageProps } from '../components';
import { useResource, useToast } from '../hooks';

export function HardwarePage(_: PageProps) {
  const { data: hw, error, setData, reload } = useResource<HardwareState>('/hardware', ['hardware.', 'device.', 'profile.']);
  const [hold, setHold] = useState(false);
  const toast = useToast();

  async function input(device: 'keypad' | 'dialpad', controlKind: string, index: number, gesture: 'tap' | 'hold' | 'rotate', delta?: number) {
    try { setData(await api.post<HardwareState>('/hardware/input', { device, controlKind, index, gesture, delta })); }
    catch (e) { toast.show((e as Error).message, 'bad'); }
  }
  async function post(path: string, body?: unknown, msg?: string) {
    try { await api.post(path, body ?? {}); if (msg) toast.show(msg, 'ok'); await reload(); }
    catch (e) { toast.show((e as Error).message, 'bad'); }
  }

  if (error) return <p class="error">{error}</p>;
  if (!hw) return <p class="muted">Loading…</p>;
  const keypad = hw.devices.find((d) => d.kind === 'keypad');
  return (
    <div>
      <h1 class="page-title">Hardware preview</h1>
      <Toast msg={toast.msg} />
      <div class="hw-grid">
        <Card title={`Keypad · ${hw.title}`} actions={<Chip kind="info">{hw.hardwareMode}</Chip>}>
          <div class="muted small">View stack: {hw.stack.join(' > ')} · scope: {hw.scope}{hw.selectedTile != null ? ` · selected tile ${hw.selectedTile + 1}` : ''}</div>
          {!keypad || keypad.state !== 'claimed' ? <Empty>The Keypad is not connected.</Empty> : null}
          <div class="keypad" role="group" aria-label="Keypad tiles">
            {hw.tiles.map((t) => (
              <button key={t.index} class={`tile ${hw.selectedTile === t.index ? 'sel' : ''} s-${t.state}`} data-testid={`tile-${t.index}`}
                title={`${t.label ?? '(empty)'}${t.actionId ? ` · ${t.actionId}` : ''} · ${t.state}`}
                onClick={() => void input('keypad', 'LcdKey', t.index, hold ? 'hold' : 'tap')}>
                <img alt={t.label ?? 'empty tile'} src={`data:image/png;base64,${t.png}`} width={hw.tileWidth} height={hw.tileHeight} />
              </button>
            ))}
          </div>
          <div class="row wrap">
            <button onClick={() => void input('keypad', 'PageKey', 0, 'tap')}>◀ Page</button>
            <button onClick={() => void input('keypad', 'PageKey', 1, 'tap')}>Page ▶</button>
            <label class="inline"><input type="checkbox" checked={hold} onChange={(e) => setHold((e.target as HTMLInputElement).checked)} /> Hold on next press (shows detail, never runs)</label>
          </div>
        </Card>
        <Card title="Dialpad">
          <div class="row wrap">
            <button onClick={() => void input('dialpad', 'Dial', 0, 'rotate', -1)} aria-label="Dial left">Dial −</button>
            <button onClick={() => void input('dialpad', 'Dial', 0, 'rotate', 1)} aria-label="Dial right">Dial +</button>
            <button onClick={() => void input('dialpad', 'Roller', 0, 'rotate', 1)}>Roller (scope)</button>
          </div>
          <div class="row wrap">
            {['Choose', 'Back', 'Dashboard', 'Ack'].map((l, i) => <button key={l} onClick={() => void input('dialpad', 'Button', i, 'tap')} data-testid={`btn-${i}`}>{l}</button>)}
          </div>
          <p class="muted small">Rotation only moves selection. Choose runs a staged item only when its approval is current; otherwise it asks for review here.</p>
        </Card>
        <Card title="Devices">
          {hw.devices.map((d) => (
            <div class="row" key={d.deviceId}><strong>{d.name}</strong> <StateChip state={d.state} />
              {d.batteryPercent != null ? <span class="muted small">{d.batteryPercent}%</span> : null}
              {hw.simulatorControls ? (d.state === 'claimed'
                ? <button class="small-btn" onClick={() => void post('/hardware/disconnect', { kind: d.kind })}>Unplug</button>
                : <button class="small-btn" onClick={() => void post('/hardware/connect', { kind: d.kind })}>Plug in</button>) : null}
            </div>
          ))}
          <div class="actions">
            <button onClick={() => void post('/hardware/release', undefined, 'Devices released. Logitech software can take over.')}>Hand back to Logitech</button>
            <button onClick={() => void post('/hardware/reconnect', undefined, 'Devices reconnected.')}>Reconnect</button>
          </div>
        </Card>
      </div>
    </div>
  );
}
