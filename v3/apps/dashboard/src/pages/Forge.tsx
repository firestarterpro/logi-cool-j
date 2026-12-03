import { useMemo, useState } from 'preact/hooks';
import type { ForgeState, InvokeResponse } from '@ui';
import { ago } from '@ui';
import { api } from '../api';
import { wordDiff, type Part } from '../diff';
import { Card, Chip, Empty, Toast, type PageProps } from '../components';
import { useResource, useToast } from '../hooks';

function Parts(props: { parts: Part[] }) {
  return <pre class="out diff">{props.parts.map((p, i) => <span key={i} class={`d-${p.kind}`}>{p.text}</span>)}</pre>;
}

export function ForgePage(_: PageProps) {
  const { data, error, reload } = useResource<ForgeState>('/forge', ['forge.', 'invocation']);
  const [text, setText] = useState('');
  const [template, setTemplate] = useState('corrected-text');
  const [confidential, setConfidential] = useState(false);
  const toast = useToast();
  const cur = data?.current ?? null;
  const diff = useMemo(() => (cur ? wordDiff(cur.originalText, cur.outputText) : null), [cur?.requestId]);

  async function call(path: string, body?: unknown) {
    try {
      const r = await api.post<InvokeResponse>(path, body ?? {});
      toast.show(r.result.message, r.result.outcome === 'done' ? 'ok' : r.result.outcome === 'blocked' ? 'bad' : 'info');
      await reload();
    } catch (e) { toast.show((e as Error).message, 'bad'); }
  }

  if (error) return <p class="error">{error}</p>;
  if (!data) return <p class="muted">Loading…</p>;
  const t = data.templates.find((x) => x.templateId === template);
  return (
    <div>
      <h1 class="page-title">Text Forge</h1>
      <Toast msg={toast.msg} />
      <div class="forge-grid">
        <Card title="Input">
          <textarea rows={8} value={text} placeholder="Paste text, or leave empty to use the clipboard" onInput={(e) => setText((e.target as HTMLTextAreaElement).value)} aria-label="Input text" data-testid="forge-input" />
          <div class="row">
            <select value={template} onChange={(e) => setTemplate((e.target as HTMLSelectElement).value)} aria-label="Template" data-testid="forge-template">
              {data.templates.map((x) => <option value={x.templateId} key={x.templateId}>{x.name}</option>)}
            </select>
            <label class="inline"><input type="checkbox" checked={confidential} onChange={(e) => setConfidential((e.target as HTMLInputElement).checked)} /> Mark confidential</label>
          </div>
          {t ? <p class="muted small">{t.description}</p> : null}
          <div class="actions">
            <button class="primary" onClick={() => void call('/forge/transform', { templateId: template, text: text || null, confidential })} data-testid="forge-run">Transform</button>
          </div>
        </Card>

        <Card title="Result" class="wide-forge" actions={cur ? <Chip kind={cur.route === 'blocked' ? 'bad' : 'ok'}>{cur.routeLabel}</Chip> : null}>
          {!cur || !diff ? <Empty>No transformation yet. The original is always kept.</Empty> : (
            <>
              <div class="sbs">
                <div><h3>Original</h3><Parts parts={diff.left} /></div>
                <div><h3>{data.templates.find((x) => x.templateId === cur.templateId)?.name ?? cur.templateId}</h3><Parts parts={diff.right} /></div>
              </div>
              {cur.notes.length > 0 ? <ul class="notes">{cur.notes.map((n, i) => <li key={i}>{n}</li>)}</ul> : null}
              <div class="actions">
                <button onClick={() => void call('/forge/copy')} data-testid="forge-copy">Copy result</button>
                <button onClick={() => void call('/forge/restore-original')} data-testid="forge-restore">Restore original</button>
              </div>
            </>
          )}
        </Card>

        <Card title="Session history">
          {data.history.length === 0 ? <Empty>Empty. Saved history is redacted.</Empty> : data.history.map((h) => (
            <div class="row between" key={h.requestId}>
              <span><strong>{data.templates.find((x) => x.templateId === h.templateId)?.name}</strong> <span class="muted small">{ago(h.createdAt)} · {h.routeLabel}</span></span>
            </div>
          ))}
        </Card>
      </div>
    </div>
  );
}
