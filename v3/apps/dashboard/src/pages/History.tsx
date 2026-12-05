import { useState } from 'preact/hooks';
import { Card, Chip, Empty, type PageProps } from '../components';
import { useResource } from '../hooks';

type Rec = Record<string, unknown>;

export function HistoryPage(_: PageProps) {
  const [tab, setTab] = useState<'history' | 'events'>('history');
  const { data, error } = useResource<Rec[]>(`/${tab}?max=200`, ['invocation', 'staging.', 'runtime.']);
  if (error) return <p class="error">{error}</p>;
  const rows = data ?? [];
  return (
    <div>
      <h1 class="page-title">History</h1>
      <Card title={tab === 'history' ? 'Invocations and executions' : 'Runtime events'} actions={
        <div class="tabs"><button class={tab === 'history' ? 'on' : ''} onClick={() => setTab('history')}>History</button><button class={tab === 'events' ? 'on' : ''} onClick={() => setTab('events')}>Events</button></div>}>
        {rows.length === 0 ? <Empty>Nothing recorded yet. Raw clipboard text is never logged; commands appear redacted and shortened.</Empty> : (
          <table class="tbl dense" data-testid="history-table">
            <thead><tr><th>When</th><th>Kind</th><th>Detail</th></tr></thead>
            <tbody>{rows.map((r, i) => {
              const at = String(r.at ?? '');
              const kind = String(r.kind ?? r.type ?? '');
              const detail = tab === 'history'
                ? kind === 'execution'
                  ? `${r.shell} · exit ${r.exitCode ?? '—'}${r.timedOut ? ' · timed out' : ''}${r.cancelled ? ' · cancelled' : ''} · ${r.durationMs} ms · ${r.commandPreview}`
                  : kind === 'invocation' ? `${r.actionId} (${r.source}) → ${r.outcome}: ${r.message}` : JSON.stringify(r)
                : JSON.stringify(r.payload ?? {});
              return <tr key={i}><td class="nowrap small">{at ? new Date(at).toLocaleTimeString() : ''}</td><td><Chip kind={kind === 'execution' ? 'info' : 'muted'}>{kind}</Chip></td><td class="mono small">{detail}</td></tr>;
            })}</tbody>
          </table>
        )}
      </Card>
    </div>
  );
}
