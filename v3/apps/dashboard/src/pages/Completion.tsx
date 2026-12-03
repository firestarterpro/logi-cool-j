import type { CompletionState } from '@ui';
import { ago } from '@ui';
import { api } from '../api';
import { Card, Chip, Empty, Toast, type PageProps } from '../components';
import { useNow, useResource, useToast } from '../hooks';

const kindLabel: Record<string, { text: string; kind: 'ok' | 'bad' | 'review' | 'warn' }> = {
  completed: { text: 'Finished', kind: 'ok' }, failed: { text: 'Failed', kind: 'bad' }, needsInput: { text: 'Needs input', kind: 'review' },
  stale: { text: 'Stale', kind: 'warn' }, unavailable: { text: 'Unavailable', kind: 'warn' },
};

export function CompletionPage(_: PageProps) {
  const { data, error, reload } = useResource<CompletionState>('/completion', ['completion.']);
  const toast = useToast();
  useNow(10000);
  async function post(path: string, msg?: string) {
    try {
      const r = await api.post<{ result?: { outcome: string; message: string } }>(path);
      if (r?.result) toast.show(r.result.message, r.result.outcome === 'done' ? 'ok' : 'info'); else if (msg) toast.show(msg, 'ok');
      await reload();
    } catch (e) { toast.show((e as Error).message, 'bad'); }
  }
  if (error) return <p class="error">{error}</p>;
  if (!data) return <p class="muted">Loading…</p>;
  return (
    <div>
      <h1 class="page-title">Completion Catcher</h1>
      <Toast msg={toast.msg} />
      <div class="grid">
        <Card title={`Waiting for you (${data.items.length})`} class="wide" actions={<><button onClick={() => void post('/completion/ingest', 'Inbox checked.')}>Check inbox</button><button disabled={data.items.length === 0} onClick={() => void post('/completion/ack-all', 'All acknowledged.')} data-testid="ack-all">Acknowledge all</button></>}>
          {data.items.length === 0 ? <Empty>Nothing waiting. Finished agent work and prompts that need you appear here. The Keypad glows without taking focus.</Empty> : (
            <table class="tbl" data-testid="completion-table">
              <thead><tr><th>State</th><th>Project</th><th>Detail</th><th>Age</th><th /></tr></thead>
              <tbody>
                {data.items.map((i) => {
                  const k = kindLabel[i.event.kind] ?? kindLabel.completed;
                  return (
                    <tr key={i.event.eventId}>
                      <td><Chip kind={k.kind}>{k.text}</Chip> {i.stale ? <Chip kind="warn">stale</Chip> : null}</td>
                      <td>{i.projectName ?? <span class="muted">unknown</span>}<div class="muted small mono">{i.event.workingDirectory ?? ''}</div></td>
                      <td>{i.event.summary ?? <span class="muted">{i.event.sourceTool}</span>}
                        <div class="muted small">{i.windowVerified ? `window: ${i.event.window?.processName} (verified)` : 'window not verified'}</div></td>
                      <td class="nowrap small">{ago(i.event.occurredAt)}</td>
                      <td class="nowrap">
                        <button class="small-btn" disabled={!i.windowVerified} title={i.windowVerified ? 'Activate the window (deliberate)' : 'No verified window to return to'} onClick={() => void post(`/completion/${i.event.eventId}/return`)}>Return to work</button>
                        <button class="small-btn" onClick={() => void post(`/completion/${i.event.eventId}/ack`)} data-testid="ack">Ack</button>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          )}
        </Card>
        <Card title="Sources">
          {data.sources.map((s) => (
            <div class="row" key={s.sourceTool}><strong>{s.sourceTool}</strong> <Chip kind={s.available ? 'ok' : 'warn'}>{s.available ? 'receiving' : 'quiet'}</Chip>
              <div class="muted small">{s.lastObservedAt ? `last event ${ago(s.lastObservedAt)}` : 'no events yet'} · {s.detail}</div></div>
          ))}
          <p class="muted small">Events arrive from the Claude Code hook relay. Return to work only activates a window that is still verified (same window and process).</p>
        </Card>
      </div>
    </div>
  );
}
