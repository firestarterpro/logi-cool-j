import { useState } from 'preact/hooks';
import type { AppState, CompletionState } from '@ui';
import { api } from '../api';
import { ago } from '@ui';
import { Card, Chip, Empty, KV, StateChip, type PageProps } from '../components';
import { useNow, useResource } from '../hooks';

export function Home(_: PageProps) {
  const { data: s, error } = useResource<AppState>('/state', ['device.', 'profile.', 'staging.', 'runtime.']);
  const done = useResource<CompletionState>('/completion', ['completion.']);
  const [note, setNote] = useState<string | null>(null);
  useNow(5000);
  async function hw(path: string) {
    try { const r = await api.post<{ ok?: boolean; message?: string }>(path); setNote(r.message ?? 'Done.'); } catch (e) { setNote((e as Error).message); }
  }
  if (error) return <p class="error">Cannot reach the host: {error}</p>;
  if (!s) return <p class="muted">Loading…</p>;
  return (
    <div class="grid">
      <h1 class="page-title">Home</h1>
      <div class={`mode-banner ${s.hardwareMode === 'direct' ? 'direct' : 'sim'}`} data-testid="mode-banner">
        <strong class="big">Hardware mode: {s.hardwareMode === 'direct' ? 'Direct (Logi Cool J owns the devices)' : 'Simulator'}</strong>
        {s.hardwareMode === 'direct'
          ? <button onClick={() => void hw('/hardware/release')} data-testid="handback">Hand back to Logitech</button>
          : <button disabled={!s.canTakeOver && s.logitechProcesses.length > 0} onClick={() => void hw('/hardware/takeover')} data-testid="takeover">Take over from Logitech</button>}
        {s.hardwareMode !== 'direct' ? <span class="muted small">{s.logitechProcesses.length > 0 ? `Logitech software is running (${s.logitechProcesses.join(', ')}). Use Close Logitech (tray or Settings) and confirm, or close Options+ yourself.` : 'No Logitech software is running; take over claims the real devices.'}</span> : null}
        {note ? <span class="small" role="status">{note}</span> : null}
      </div>
      <Card title="Devices" actions={<Chip kind="info">{s.hardwareMode}</Chip>}>
        {s.devices.length === 0 ? <Empty>No devices connected.</Empty> : s.devices.map((d) => (
          <div class="row" key={d.deviceId}>
            <strong>{d.name}</strong> <StateChip state={d.state} />
            {d.batteryPercent != null ? <span class="muted"> {d.batteryPercent}%{d.charging ? ' charging' : ''}</span> : null}
            {d.detail ? <div class="muted small">{d.detail}</div> : null}
          </div>
        ))}
        <KV k="View">{s.hardwareView} <span class="muted">({s.viewStack.join(' > ')})</span></KV>
      </Card>
      <Card title="Provider health">
        {s.providers.length === 0 ? <Empty>No providers in the profile.</Empty> : s.providers.map((p) => (
          <div class="row" key={p.providerId}>
            <strong>{p.name}</strong> <StateChip state={p.availability} />
            <div class="muted small">{p.source ? `source: ${p.source}` : 'no source yet'} · observed {ago(p.lastObservedAt)}{p.detail ? ` · ${p.detail}` : ''}</div>
          </div>
        ))}
      </Card>
      <Card title="Privacy">
        <p>{s.privacy.statement}</p>
        <KV k="Default route"><Chip kind="ok">{s.privacy.defaultRoute}</Chip></KV>
        <KV k="Outbound">{s.privacy.outboundEnabled ? <Chip kind="warn">enabled, review each send</Chip> : <Chip kind="ok">none enabled</Chip>}</KV>
        <KV k="Owner patterns">{s.privacy.confidentialPatterns}</KV>
      </Card>
      <Card title="Offline status">
        <KV k="Mode"><Chip kind={s.offline ? 'ok' : 'warn'}>{s.offline ? 'offline-capable' : 'network on'}</Chip></KV>
        <p class="muted">{s.networkPolicy}</p>
        <KV k="Data root"><code data-testid="data-root">{s.dataRoot}</code></KV>
        {s.dataRootInfo?.warning ? <p class="note warn" data-testid="data-root-warning">{s.dataRootInfo.warning}</p> : null}
        {s.dataRootInfo && s.dataRootInfo.mirrorInboxes.length > 0
          ? <KV k="Also reading"><span class="muted small">{s.dataRootInfo.mirrorInboxes.length} packaged-app inbox mirror(s) for completion events</span></KV> : null}
      </Card>
      <Card title="Last completions" actions={<a class="btn" href="#/completion">Open Catcher</a>}>
        {!done.data || done.data.items.length === 0 ? <Empty>Nothing waiting.</Empty> : done.data.items.slice(0, 4).map((i) => (
          <div class="row" key={i.event.eventId}><Chip kind={i.event.kind === 'failed' ? 'bad' : i.event.kind === 'needsInput' ? 'review' : 'ok'}>{i.event.kind}</Chip> <strong>{i.projectName ?? 'unknown project'}</strong> <span class="muted small">{ago(i.event.occurredAt)}</span></div>
        ))}
        {done.data?.sources.map((x) => <div class="muted small" key={x.sourceTool}>{x.sourceTool}: {x.available ? 'receiving' : x.detail}</div>)}
      </Card>
      <Card title="Experiences">
        <div class="row wrap"><a class="btn" href="#/mastershell">MasterShell</a><a class="btn" href="#/workspace">Ready Workspace</a><a class="btn" href="#/completion">Completion Catcher</a><a class="btn" href="#/forge">Text Forge</a></div>
      </Card>
      <Card title="MasterShell" actions={<a class="btn" href="#/mastershell">Open</a>}>
        <KV k="Active staging">{s.stagingActive}</KV>
        <KV k="Needs review">{s.stagingNeedsReview > 0 ? <Chip kind="review">{s.stagingNeedsReview}</Chip> : 0}</KV>
      </Card>
      <Card title="Profile" actions={<a class="btn" href="#/diagnostics">Details</a>}>
        <KV k="Loaded">{ago(s.profile.loadedAt)}</KV>
        <KV k="Library">{s.counts.actions} actions · {s.counts.recipes} recipes · {s.counts.bindings} bindings</KV>
        <KV k="Projects">{s.counts.projects} · routines {s.counts.routines}</KV>
        <KV k="Issues">{s.profile.errors + s.profile.warnings === 0 ? <Chip kind="ok">none</Chip> : <Chip kind={s.profile.errors > 0 ? 'bad' : 'warn'}>{s.profile.errors} errors · {s.profile.warnings} warnings</Chip>}</KV>
      </Card>
    </div>
  );
}
