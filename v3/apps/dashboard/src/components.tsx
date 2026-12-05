import type { ComponentChildren } from 'preact';
import type { Availability, LiveState, StagingState } from '@ui';

export function Chip(props: { kind?: 'ok' | 'warn' | 'bad' | 'review' | 'info' | 'muted'; children: ComponentChildren; title?: string }) {
  return <span class={`chip chip-${props.kind ?? 'muted'}`} title={props.title}>{props.children}</span>;
}

export function stateKind(s: StagingState | LiveState | Availability | string): 'ok' | 'warn' | 'bad' | 'review' | 'info' | 'muted' {
  switch (s) {
    case 'succeeded': case 'completed': case 'available': case 'claimed': case 'current': return 'ok';
    case 'failed': case 'unavailable': case 'faulted': return 'bad';
    case 'needsReview': case 'staged': case 'needsInput': return 'review';
    case 'approved': case 'running': return 'info';
    case 'expired': case 'invalidated': case 'stale': case 'degraded': case 'waiting': return 'warn';
    default: return 'muted';
  }
}

export function StateChip(props: { state: string }) { return <Chip kind={stateKind(props.state)}>{props.state}</Chip>; }

export function Card(props: { title: string; children: ComponentChildren; actions?: ComponentChildren; class?: string }) {
  return (
    <section class={`card ${props.class ?? ''}`}>
      <header class="card-head"><h2>{props.title}</h2><div class="card-actions">{props.actions}</div></header>
      <div class="card-body">{props.children}</div>
    </section>
  );
}

export function Empty(props: { children: ComponentChildren }) { return <p class="empty">{props.children}</p>; }

export function Toast(props: { msg: { text: string; kind: string } | null }) {
  return props.msg ? <div class={`toast toast-${props.msg.kind}`} role="status">{props.msg.text}</div> : null;
}

export function KV(props: { k: string; children: ComponentChildren }) {
  return <div class="kv"><span class="k">{props.k}</span><span class="v">{props.children}</span></div>;
}

export interface PageProps { reviewTx: string | null; clearReview: () => void }
