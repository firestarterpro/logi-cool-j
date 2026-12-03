import type { AppState } from '@ui';
import { ago } from '@ui';
import { Card, Chip, Empty, KV, StateChip, type PageProps } from '../components';
import { useNow, useResource } from '../hooks';

export function Home(_: PageProps) {
  const { data: s, error } = useResource<AppState>('/state', ['device.', 'profile.', 'staging.', 'runtime.']);
  useNow(5000);
  if (error) return <p class="error">Cannot reach the host: {error}</p>;
  if (!s) return <p class="muted">Loading…</p>;
  return (
    <div class="grid">
      <h1 class="page-title">Home</h1>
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
        <KV k="Data root"><code>{s.dataRoot}</code></KV>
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
