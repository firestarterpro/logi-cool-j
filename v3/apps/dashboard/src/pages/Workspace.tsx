import type { WorkspaceInfo, WorkspaceItemOutcome, WorkspaceReport } from '@ui';
import { api } from '../api';
import { Card, Chip, Empty, Toast, type PageProps } from '../components';
import { useResource, useToast } from '../hooks';

const outcomeKind = (o: WorkspaceItemOutcome | undefined): 'ok' | 'bad' | 'warn' | 'info' | 'muted' =>
  o === 'opened' || o === 'reused' ? 'ok' : o === 'failed' ? 'bad' : o === 'missing' ? 'warn' : o === 'skipped' ? 'muted' : 'info';

export function WorkspacePage(_: PageProps) {
  const { data, error, reload } = useResource<WorkspaceInfo[]>('/workspaces', ['workspace.', 'profile.']);
  const toast = useToast();
  async function run(id: string, itemIds?: string[]) {
    try {
      const r = await api.post<WorkspaceReport>(itemIds ? `/workspaces/${id}/retry` : `/workspaces/${id}/open`, itemIds ? { itemIds } : {});
      toast.show(r.complete ? 'Workspace ready.' : 'Partly ready: see the items marked missing or failed.', r.complete ? 'ok' : 'info');
      await reload();
    } catch (e) { toast.show((e as Error).message, 'bad'); }
  }
  if (error) return <p class="error">{error}</p>;
  if (!data) return <p class="muted">Loading…</p>;
  return (
    <div>
      <h1 class="page-title">Ready Workspace</h1>
      <Toast msg={toast.msg} />
      {data.length === 0 ? <Card title="Workspaces"><Empty>No workspaces in the profile (workspaces.json).</Empty></Card> : (
        <div class="grid">
          {data.map((w) => (
            <Card key={w.workspaceId} title={`${w.projectName ?? w.projectId} · ${w.workspaceId}`} actions={
              <><Chip kind={w.report ? (w.report.complete ? 'ok' : 'warn') : 'muted'}>{w.report ? (w.report.complete ? 'ready' : 'partial') : 'not opened'}</Chip>
                <button class="primary" onClick={() => void run(w.workspaceId)} data-testid={`open-${w.workspaceId}`}>Open workspace</button></>}>
              <ol class="steps">
                {w.items.map((i) => {
                  const res = w.report?.items.find((r) => r.itemId === i.itemId);
                  return (
                    <li key={i.itemId} data-testid={`item-${i.itemId}`}>
                      <strong>{i.label}</strong> <span class="muted small">{i.kind}{i.required ? ' · required' : ''}</span>
                      <div class="mono small ellipsis" title={i.target}>{i.target}</div>
                      {res ? <div class="row"><Chip kind={outcomeKind(res.outcome)}>{res.outcome}</Chip><span class="muted small">{res.detail}</span>
                        {res.outcome === 'missing' || res.outcome === 'failed' ? <button class="small-btn" onClick={() => void run(w.workspaceId, [i.itemId])}>Retry</button> : null}</div> : null}
                    </li>
                  );
                })}
              </ol>
              <p class="muted small">Opening reuses a verified existing window instead of making a duplicate. Nothing is typed into any terminal.</p>
            </Card>
          ))}
        </div>
      )}
    </div>
  );
}
