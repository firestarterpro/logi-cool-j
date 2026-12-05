import { useEffect, useMemo, useState } from 'preact/hooks';
import type { InvokeResponse, Project, StagingView, WindowInfo } from '@ui';
import { ago, bytes, parseDuration, until } from '@ui';
import { api, ApiException } from '../api';
import { Card, Chip, Empty, KV, StateChip, Toast, type PageProps } from '../components';
import { useNow, useResource, useToast } from '../hooks';

const SHELLS = [
  { v: 'auto', t: 'Auto (marker, project, then Windows PowerShell 5.1)' },
  { v: 'powershell-5.1', t: 'Windows PowerShell 5.1' },
  { v: 'pwsh-7', t: 'PowerShell 7 (pwsh)' },
  { v: 'cmd', t: 'cmd' },
];

// Choosing a project fills the working directory with its root when the box is empty
// or still holds the previous project's root. A directory the owner typed is kept.
function withProject(f: Form, id: string, list: Project[]): Form {
  const root = (pid: string) => list.find((p) => p.id === pid)?.rootPath ?? '';
  const prev = root(f.project);
  const dir = (!f.dir || (prev && f.dir === prev)) && root(id) ? root(id) : f.dir;
  return { ...f, project: id, dir };
}

interface Form { text: string; shell: string; dir: string; project: string; returnHwnd: string }

function formOf(v: StagingView): Form {
  const c = v.transaction.command;
  return { text: c.text, shell: c.shell, dir: c.workingDirectory ?? '', project: c.projectId ?? '', returnHwnd: 'keep' };
}

export function MasterShell({ reviewTx, clearReview }: PageProps) {
  const list = useResource<StagingView[]>('/mastershell/staging', ['staging.']);
  const projects = useResource<Project[]>('/projects', ['profile.']);
  const [selected, setSelected] = useState<string | null>(null);
  const [detail, setDetail] = useState<StagingView | null>(null);
  const [form, setForm] = useState<Form | null>(null);
  const [windows, setWindows] = useState<WindowInfo[]>([]);
  const [busy, setBusy] = useState(false);
  const [newText, setNewText] = useState('');
  const [captureProject, setCaptureProject] = useState('');
  const toast = useToast();
  const now = useNow(1000);

  const items = list.data ?? [];
  useEffect(() => { if (!selected && items.length > 0) setSelected(items[0].transaction.transactionId); }, [items.length]);
  useEffect(() => { if (reviewTx) { setSelected(reviewTx); clearReview(); } }, [reviewTx]);

  async function loadDetail(id: string, resetForm: boolean) {
    try {
      const v = await api.get<StagingView>(`/mastershell/staging/${id}`);
      setDetail(v);
      if (resetForm) setForm(formOf(v));
    } catch (e) { toast.show((e as Error).message, 'bad'); }
  }
  useEffect(() => { if (selected) void loadDetail(selected, true); }, [selected]);
  // Refresh the selected item on staging events without clobbering unsaved edits.
  useEffect(() => { if (selected && list.data) void loadDetail(selected, false); }, [list.data]);

  const tx = detail?.transaction;
  const dirty = useMemo(() => {
    if (!detail || !form) return false;
    const f = formOf(detail);
    return f.text !== form.text || f.shell !== form.shell || f.dir !== form.dir || f.project !== form.project || form.returnHwnd !== 'keep';
  }, [detail, form]);

  async function act<T>(fn: () => Promise<T>, okMsg?: string): Promise<T | undefined> {
    setBusy(true);
    try { const r = await fn(); if (okMsg) toast.show(okMsg, 'ok'); return r; }
    catch (e) { toast.show(e instanceof ApiException ? `${e.message} (${e.code})` : (e as Error).message, 'bad'); }
    finally { setBusy(false); void list.reload(); if (selected) void loadDetail(selected, false); }
  }

  async function invoke(path: string, body?: unknown) {
    const r = await act(() => api.post<InvokeResponse>(path, body));
    if (r) {
      toast.show(r.result.message, r.result.outcome === 'done' || r.result.outcome === 'staged' ? 'ok' : r.result.outcome === 'needsReview' ? 'info' : 'bad');
      if (r.result.transactionId) setSelected(r.result.transactionId);
    }
    return r;
  }

  async function saveEdit() {
    if (!tx || !form) return;
    const body = {
      text: form.text, shell: form.shell === 'auto' ? 'auto' : form.shell, workingDirectory: form.dir || null, projectId: form.project || null,
      returnHwnd: form.returnHwnd === 'keep' || form.returnHwnd === 'none' ? null : Number(form.returnHwnd),
      keepReturnTarget: form.returnHwnd === 'none' ? false : true,
    };
    const v = await act(() => api.post<StagingView>(`/mastershell/${tx.transactionId}/edit`, body), 'Saved. The previous approval no longer applies.');
    if (v) { setDetail(v); setForm(formOf(v)); }
  }

  async function openWindows() { try { setWindows(await api.get<WindowInfo[]>('/windows')); } catch { /* ignore */ } }

  const blocked = (tx?.blockers.length ?? 0) > 0;
  const canApprove = !!tx && tx.state === 'staged' && !blocked && !dirty;
  const resultView = detail?.result;

  return (
    <div class="ms">
      <h1 class="page-title">MasterShell</h1>
      <Toast msg={toast.msg} />
      <div class="ms-grid">
        <Card title="Staging">
          <div class="stack">
            <div class="row">
              <select value={captureProject} onChange={(e) => setCaptureProject((e.target as HTMLSelectElement).value)} aria-label="Project for capture">
                <option value="">Project: detect</option>
                {(projects.data ?? []).map((p) => <option value={p.id} key={p.id}>{p.name}</option>)}
              </select>
              <button class="primary" disabled={busy} onClick={() => void invoke('/mastershell/capture', { projectId: captureProject || null })}>Capture clipboard</button>
            </div>
            <details>
              <summary>Stage text manually</summary>
              <textarea class="mono" rows={4} value={newText} onInput={(e) => setNewText((e.target as HTMLTextAreaElement).value)} placeholder="Command text" aria-label="Manual command text" />
              <button disabled={busy || !newText.trim()} onClick={async () => {
                const v = await act(() => api.post<StagingView>('/mastershell/stage', { text: newText, projectId: captureProject || null }), 'Staged.');
                if (v) { setNewText(''); setSelected(v.transaction.transactionId); }
              }}>Stage</button>
            </details>
          </div>
          {items.length === 0 ? <Empty>Nothing staged. Copy a command, then Capture. Staged commands never run on their own.</Empty> : (
            <ul class="list" role="list">
              {items.map((v) => (
                <li key={v.transaction.transactionId}>
                  <button class={`item ${selected === v.transaction.transactionId ? 'sel' : ''}`} onClick={() => setSelected(v.transaction.transactionId)} data-testid="staging-item">
                    <span class="mono ellipsis">{v.summary || '(empty)'}</span>
                    <span class="meta"><StateChip state={v.transaction.state} />
                      {v.transaction.blockers.length > 0 ? <Chip kind="bad">blocked</Chip> : null}
                      {v.transaction.state === 'approved' || v.transaction.state === 'staged' ? <span class="muted small">{until(v.transaction.expiresAt, now)}</span> : null}
                    </span>
                  </button>
                </li>
              ))}
            </ul>
          )}
        </Card>

        <div class="stack">
          {!tx || !form ? <Card title="Review"><Empty>Select a staged command to review it.</Empty></Card> : (
            <>
              <Card title="Review" actions={<><StateChip state={tx.state} /><span class="muted small">rev {tx.revision} · {tx.transactionId}</span></>}>
                <label class="field"><span>Command (exact text)</span>
                  <textarea class="mono" rows={Math.min(14, Math.max(4, form.text.split('\n').length + 1))} value={form.text} spellcheck={false}
                    onInput={(e) => setForm({ ...form, text: (e.target as HTMLTextAreaElement).value })} data-testid="command-text" />
                </label>
                <div class="cols">
                  <label class="field"><span>Shell</span>
                    <select value={form.shell} onChange={(e) => setForm({ ...form, shell: (e.target as HTMLSelectElement).value })} data-testid="shell">
                      {SHELLS.map((s) => <option value={s.v} key={s.v}>{s.t}</option>)}
                      {!SHELLS.some((s) => s.v === form.shell) ? <option value={form.shell}>{form.shell}</option> : null}
                    </select>
                    <small class="muted">Resolved: <b>{tx.command.shell}</b> ({tx.command.shellReason ?? '—'})</small>
                  </label>
                  <label class="field"><span>Project</span>
                    <select value={form.project} onChange={(e) => setForm(withProject(form, (e.target as HTMLSelectElement).value, projects.data ?? []))} data-testid="project">
                      <option value="">(none)</option>
                      {(projects.data ?? []).map((p) => <option value={p.id} key={p.id}>{p.name}</option>)}
                    </select>
                  </label>
                </div>
                <label class="field"><span>Working directory</span>
                  <input class="mono" value={form.dir} onInput={(e) => setForm({ ...form, dir: (e.target as HTMLInputElement).value })} data-testid="dir" placeholder="Required before Run" />
                </label>
                <label class="field"><span>Return target (where results can go back)</span>
                  <select value={form.returnHwnd} onFocus={openWindows} onChange={(e) => setForm({ ...form, returnHwnd: (e.target as HTMLSelectElement).value })}>
                    <option value="keep">
                      {tx.command.returnTarget.window ? `${tx.command.returnTarget.window.processName} — ${tx.command.returnTarget.window.title} (${tx.command.returnTarget.confidence}${detail?.returnTargetVerified === false ? ', not verified now' : ''})` : 'None: copy-only'}
                    </option>
                    <option value="none">None: copy-only</option>
                    {windows.map((w) => <option value={String(w.hwnd)} key={w.hwnd}>{w.processName} — {w.title.slice(0, 60)}</option>)}
                  </select>
                </label>
                {dirty ? <p class="note warn">Unsaved edits. Saving changes the fingerprint and voids any approval. <button onClick={() => void saveEdit()} disabled={busy} data-testid="save-edit">Save edit</button></p> : null}

                {tx.blockers.length > 0 ? (
                  <ul class="blockers" data-testid="blockers">{tx.blockers.map((b) => <li key={b.code}><Chip kind="bad">{b.code}</Chip> {b.message}</li>)}</ul>
                ) : null}
                {tx.classificationNotes.length > 0 ? <ul class="notes">{tx.classificationNotes.map((n, i) => <li key={i}>{n}</li>)}</ul> : null}
                <KV k="Fingerprint"><code title={tx.fingerprint}>{tx.fingerprint.slice(0, 16)}…</code></KV>
                <KV k="Privacy"><Chip kind={detail!.privacy.sensitivity === 'normal' ? 'ok' : 'warn'}>{detail!.privacy.sensitivity}</Chip> {detail!.privacy.reason}</KV>
                <KV k="Approval">{detail!.hasGrant ? <Chip kind="ok">current · {until(detail!.grantExpiresAt, now)}</Chip> : <Chip kind="muted">none</Chip>} <span class="muted small">Edits, shell, directory, project or return target changes void it. Expires {until(tx.expiresAt, now)}.</span></KV>

                <div class="actions">
                  <button class="primary" disabled={busy || !canApprove} onClick={() => void invoke(`/mastershell/${tx.transactionId}/approve-run`, { fingerprint: tx.fingerprint })} data-testid="approve-run">Approve &amp; Run</button>
                  <button disabled={busy || !canApprove} onClick={() => void act(() => api.post(`/mastershell/${tx.transactionId}/approve`, { fingerprint: tx.fingerprint }), 'Approved. Run it here or press Choose on the Dialpad.')}>Approve only</button>
                  <button disabled={busy || !detail!.hasGrant} onClick={() => void invoke(`/mastershell/${tx.transactionId}/run`)}>Run approved</button>
                  <button disabled={busy || !tx.command.workingDirectory} onClick={() => void invoke(`/mastershell/${tx.transactionId}/open-terminal`)} data-testid="open-terminal">Open in terminal</button>
                  {tx.state === 'expired' || tx.state === 'invalidated'
                    ? <button disabled={busy} onClick={() => void saveEdit()} data-testid="restage">Re-stage</button> : null}
                  <button class="danger" disabled={busy} onClick={() => void invoke(`/mastershell/${tx.transactionId}/cancel`)}>Cancel</button>
                </div>
                <p class="muted small">Open in terminal puts the exact command on the clipboard and opens a terminal in the directory. It never types or sends it.</p>
              </Card>

              {resultView ? (
                <Card title="Result" actions={<StateChip state={tx.state} />}>
                  <div class="row">
                    <Chip kind={resultView.exitCode === 0 ? 'ok' : 'bad'}>{resultView.timedOut ? 'timed out' : resultView.cancelled ? 'cancelled' : `exit ${resultView.exitCode ?? '—'}`}</Chip>
                    <span class="muted small">{parseDuration(resultView.duration)} · {bytes(resultView.totalOutputBytes)} total · finished {ago(resultView.finishedAt, now)}</span>
                    {resultView.truncated ? <Chip kind="warn">preview truncated</Chip> : null}
                  </div>
                  <h3>stdout</h3><pre class="out" data-testid="stdout">{resultView.stdoutPreview || '(empty)'}</pre>
                  {resultView.stderrPreview ? (<><h3>stderr</h3><pre class="out err">{resultView.stderrPreview}</pre></>) : null}
                  {resultView.fullOutputPath ? <p class="muted small">Full output saved to <code>{resultView.fullOutputPath}</code></p> : null}
                  <div class="actions">
                    <button onClick={() => void invoke(`/mastershell/${tx.transactionId}/copy-result`)} data-testid="copy-result">Copy result</button>
                    <button onClick={() => void invoke(`/mastershell/${tx.transactionId}/return`)} data-testid="return">
                      {detail!.returnTargetVerified ? 'Return to source' : 'Return (source not verified: copies instead)'}
                    </button>
                  </div>
                </Card>
              ) : null}
            </>
          )}
        </div>
      </div>
    </div>
  );
}
