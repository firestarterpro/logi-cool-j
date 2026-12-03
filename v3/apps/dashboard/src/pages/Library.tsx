import { useMemo, useState } from 'preact/hooks';
import type { ActionBinding, Library, LibraryAction, LibraryRecipe } from '@ui';
import { api } from '../api';
import { Card, Chip, Empty, KV, Toast, type PageProps } from '../components';
import { useResource, useToast } from '../hooks';

type Row = { kind: 'action'; a: LibraryAction } | { kind: 'recipe'; r: LibraryRecipe };

export function LibraryPage(_: PageProps) {
  const lib = useResource<Library>('/library', ['profile.']);
  const [q, setQ] = useState('');
  const [tab, setTab] = useState<'all' | 'actions' | 'recipes'>('all');
  const [open, setOpen] = useState<string | null>(null);
  const [viewId, setViewId] = useState<string>('');
  const [tile, setTile] = useState<number | null>(null);
  const toast = useToast();
  const L = lib.data;

  const rows = useMemo<Row[]>(() => {
    if (!L) return [];
    const term = q.trim().toLowerCase();
    const match = (...parts: (string | null | undefined)[]) => !term || parts.some((p) => p?.toLowerCase().includes(term));
    const out: Row[] = [];
    if (tab !== 'recipes') for (const a of L.actions) if (match(a.id, a.name, a.description, a.category, a.providerId, ...a.contexts)) out.push({ kind: 'action', a });
    if (tab !== 'actions') for (const r of L.recipes) if (match(r.id, r.name, r.description, r.category)) out.push({ kind: 'recipe', r });
    return out;
  }, [L, q, tab]);

  if (lib.error) return <p class="error">{lib.error}</p>;
  if (!L) return <p class="muted">Loading…</p>;
  const view = L.hardware.views.find((v) => v.viewId === (viewId || L.hardware.homeViewId))!;
  const bindingOf = (id: string): ActionBinding | undefined => L.bindings.find((b) => b.actionId === id);
  const pinnedAt = (id: string) => L.hardware.views.flatMap((v) => v.slots.filter((s) => s.actionId === id).map((s) => `${v.viewId}:${s.tileIndex + 1}`));

  async function setSlot(actionId: string | null, role?: string) {
    if (tile == null) { toast.show('Pick a tile in the layout first.', 'info'); return; }
    try {
      await api.post('/library/slot', { viewId: view.viewId, tileIndex: tile, actionId, role: role ?? (actionId ? 'pinned' : 'empty'), label: null, icon: null });
      toast.show(actionId ? `Tile ${tile + 1} on "${view.title}" now runs ${actionId}.` : `Tile ${tile + 1} cleared.`, 'ok');
      await lib.reload();
    } catch (e) { toast.show((e as Error).message, 'bad'); }
  }

  async function run(id: string, risk: string, confirmation: string) {
    try {
      // The server issues a one-time nonce for the review step; consequential actions run only with it (typed ones also need the phrase).
      const rv = await api.post<{ required: boolean; typed: boolean; nonce: string | null; phrase: string | null }>('/actions/review', { actionId: id });
      let typedPhrase: string | undefined;
      if (rv.required) {
        if (rv.typed) {
          const t = prompt(`${id} is risk "${risk}" and needs typed confirmation. Type ${rv.phrase} to run it now.`);
          if (t == null) return;
          typedPhrase = t;
        } else if (!confirm(`${id} is risk "${risk}" (${confirmation}). Run it now?`)) return;
      }
      const r = await api.post<{ result: { outcome: string; message: string } }>('/invoke', { actionId: id, arguments: {}, confirmationNonce: rv.nonce, typedPhrase });
      toast.show(`${r.result.outcome}: ${r.result.message}`, r.result.outcome === 'done' ? 'ok' : 'info');
    } catch (e) { toast.show((e as Error).message, 'bad'); }
  }

  return (
    <div>
      <h1 class="page-title">Library</h1>
      <Toast msg={toast.msg} />
      <div class="lib-grid">
        <Card title={`Actions and recipes (${rows.length})`} actions={
          <div class="row">
            <input type="search" placeholder="Search name, id, category, context…" value={q} onInput={(e) => setQ((e.target as HTMLInputElement).value)} aria-label="Search library" data-testid="lib-search" />
            <select value={tab} onChange={(e) => setTab((e.target as HTMLSelectElement).value as typeof tab)} aria-label="Kind">
              <option value="all">All</option><option value="actions">Actions</option><option value="recipes">Recipes</option>
            </select>
          </div>}>
          {rows.length === 0 ? <Empty>No matches.</Empty> : (
            <table class="tbl">
              <thead><tr><th>Name</th><th>Category</th><th>Risk</th><th>Binding</th><th>Pinned</th><th /></tr></thead>
              <tbody>
                {rows.map((row) => {
                  const id = row.kind === 'action' ? row.a.id : row.r.id;
                  const name = row.kind === 'action' ? row.a.name : row.r.name;
                  const risk = row.kind === 'action' ? row.a.risk : row.r.risk;
                  const conf = row.kind === 'action' ? row.a.confirmation : row.r.confirmation;
                  const ready = row.kind === 'action' ? row.a.readiness : row.r.readiness;
                  const b = bindingOf(id);
                  const pins = pinnedAt(id);
                  return (
                    <>
                      <tr key={id} class={open === id ? 'open' : ''} onClick={() => setOpen(open === id ? null : id)} data-testid="lib-row">
                        <td><strong>{name}</strong><div class="muted small mono">{id}</div></td>
                        <td>{row.kind === 'recipe' ? 'Recipe' : row.a.category}</td>
                        <td><Chip kind={risk === 'read' ? 'ok' : risk === 'destructive-prohibited' ? 'bad' : 'warn'}>{risk}</Chip> <span class="muted small">{conf}</span></td>
                        <td>{b ? <Chip kind="info">{b.kind}</Chip> : row.kind === 'recipe' ? <Chip kind="info">recipe</Chip> : <Chip>none</Chip>} {ready !== 'working' ? <Chip kind="warn">{ready}</Chip> : null}</td>
                        <td class="small">{pins.length ? pins.join(', ') : '—'}</td>
                        <td class="nowrap">
                          <button class="small-btn" onClick={(e) => { e.stopPropagation(); void run(id, risk, conf); }}>Run</button>
                          <button class="small-btn" onClick={(e) => { e.stopPropagation(); void setSlot(id); }} title="Pin to the selected tile">Pin</button>
                          {pins.length ? <button class="small-btn" onClick={(e) => { e.stopPropagation(); const [v, t] = pins[0].split(':'); void api.post('/library/slot', { viewId: v, tileIndex: Number(t) - 1, actionId: null, role: 'empty' }).then(() => lib.reload()); }}>Unpin</button> : null}
                        </td>
                      </tr>
                      {open === id ? (
                        <tr class="detail"><td colSpan={6}>
                          {row.kind === 'action' ? (
                            <>
                              <p>{row.a.description || <span class="muted">No description.</span>}</p>
                              <KV k="Provider">{row.a.providerId}</KV>
                              <KV k="Contexts">{row.a.contexts.join(', ') || '—'}</KV>
                              <KV k="Surfaces">{row.a.surfaces.join(', ') || '—'}</KV>
                              {b ? <KV k="Binding"><code>{b.kind} {JSON.stringify(b.parameters)}</code></KV> : null}
                              <KV k="Evidence">{row.a.evidence.map((e) => `${e.projectId}:${e.path}`).join(', ') || '—'}</KV>
                            </>
                          ) : (
                            <>
                              <p>{row.r.description}</p>
                              <ol class="steps">{row.r.deterministicSteps.map((s) => (
                                <li key={s.step}>{s.instruction} <span class="muted small">{s.capabilityRefs.join(', ') || 'manual'}{s.dependsOn?.length ? ` · after ${s.dependsOn.join(', ')}` : ' · starts immediately (parallel)'}</span></li>
                              ))}</ol>
                              <KV k="Failure behavior">{row.r.failureBehavior ?? '—'}</KV>
                            </>
                          )}
                        </td></tr>
                      ) : null}
                    </>
                  );
                })}
              </tbody>
            </table>
          )}
        </Card>

        <div class="stack">
          <Card title="Tile layout" actions={
            <select value={view.viewId} onChange={(e) => { setViewId((e.target as HTMLSelectElement).value); setTile(null); }} aria-label="View">
              {L.hardware.views.map((v) => <option value={v.viewId} key={v.viewId}>{v.title}</option>)}
            </select>}>
            <div class="layout-grid">
              {view.slots.map((s) => (
                <button key={s.tileIndex} class={`slot role-${s.role} ${tile === s.tileIndex ? 'sel' : ''}`} onClick={() => setTile(s.tileIndex)} data-testid={`slot-${s.tileIndex}`}>
                  <span class="small muted">{s.tileIndex + 1} · {s.role}</span>
                  <span class="ellipsis">{s.label ?? L.actions.find((a) => a.id === s.actionId)?.display?.label ?? s.actionId ?? '—'}</span>
                </button>
              ))}
            </div>
            <div class="actions">
              <button disabled={tile == null} onClick={() => void setSlot(null)}>Clear tile</button>
              <button disabled={tile == null} onClick={() => void setSlot(null, 'suggestion')}>Make suggestion slot</button>
            </div>
            <p class="muted small">Pinned tiles never move. Only suggestion slots follow context. Pick a tile, then press Pin on an action.</p>
          </Card>
          <Card title="Allowlisted routines">
            {L.routines.length === 0 ? <Empty>None.</Empty> : L.routines.map((r) => (
              <div class="row" key={r.id}><strong>{r.name}</strong> <span class="muted small">{r.shell} · sha256 {r.scriptSha256Prefix}… · {r.parameters.map((p) => `${p.name}:${p.type}`).join(', ')}</span></div>
            ))}
          </Card>
        </div>
      </div>
    </div>
  );
}
