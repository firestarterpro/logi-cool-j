import { useState } from 'preact/hooks';
import type { Diagnostics } from '@ui';
import { ago } from '@ui';
import { api } from '../api';
import { Card, Chip, Empty, Toast, type PageProps } from '../components';
import { useResource, useToast } from '../hooks';

export function DiagnosticsPage(_: PageProps) {
  const { data, error, reload } = useResource<Diagnostics>('/diagnostics', ['diagnostic', 'profile.', 'device.']);
  const [busy, setBusy] = useState<string | null>(null);
  const toast = useToast();
  async function recover(id: string) {
    setBusy(id);
    try { const r = await api.post<{ message: string }>(`/recovery/${id}`); toast.show(r.message, 'ok'); await reload(); }
    catch (e) { toast.show((e as Error).message, 'bad'); }
    finally { setBusy(null); }
  }
  if (error) return <p class="error">{error}</p>;
  if (!data) return <p class="muted">Loading…</p>;
  return (
    <div>
      <h1 class="page-title">Diagnostics &amp; Recovery</h1>
      <Toast msg={toast.msg} />
      <div class="grid">
        <Card title="Recovery actions">
          {data.recovery.map((r) => (
            <div class="row between" key={r.id}>
              <div><strong>{r.title}</strong><div class="muted small">{r.description}</div></div>
              <button disabled={busy === r.id} onClick={() => void recover(r.id)} data-testid={`recover-${r.id}`}>Run</button>
            </div>
          ))}
        </Card>
        <Card title={`Profile issues (${data.profileIssues.length})`}>
          {data.profileIssues.length === 0 ? <Empty>The profile loaded with no problems.</Empty> : data.profileIssues.map((i, n) => (
            <div class="row" key={n}><Chip kind={i.severity === 'error' ? 'bad' : 'warn'}>{i.severity}</Chip> <strong>{i.file}</strong> <span class="muted">{i.message}</span></div>
          ))}
        </Card>
        <Card title="Recent events" class="wide">
          {data.events.length === 0 ? <Empty>No diagnostics recorded.</Empty> : (
            <table class="tbl dense"><tbody>
              {data.events.map((e) => (
                <tr key={e.eventId}>
                  <td class="nowrap small">{ago(e.at)}</td><td><Chip kind={e.level === 'error' ? 'bad' : e.level === 'warning' ? 'warn' : 'info'}>{e.level}</Chip></td>
                  <td class="small">{e.component}</td><td class="small">{e.message}</td>
                  <td>{e.recoveryActionId ? <button class="small-btn" onClick={() => void recover(e.recoveryActionId!)}>Fix: {e.recoveryActionId}</button> : null}</td>
                </tr>
              ))}
            </tbody></table>
          )}
        </Card>
      </div>
    </div>
  );
}
