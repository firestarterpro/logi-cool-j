import { useCallback, useEffect, useRef, useState } from 'preact/hooks';
import { api, onEvent } from './api';

/** Fetch a resource, refetch when a matching WebSocket event arrives (debounced) and on demand. */
export function useResource<T>(path: string, eventPrefixes: string[] = []) {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<string | null>(null);
  const timer = useRef<number | undefined>(undefined);
  const load = useCallback(async () => {
    try { setData(await api.get<T>(path)); setError(null); }
    catch (e) { setError((e as Error).message); }
  }, [path]);
  useEffect(() => { void load(); }, [load]);
  useEffect(() => onEvent((e) => {
    if (e.type !== 'reconnected' && !eventPrefixes.some((p) => e.type.startsWith(p))) return;
    window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => void load(), 120);
  }), [load, eventPrefixes.join('|')]);
  return { data, error, reload: load, setData };
}

export function useNow(intervalMs = 1000): number {
  const [now, setNow] = useState(Date.now());
  useEffect(() => { const t = window.setInterval(() => setNow(Date.now()), intervalMs); return () => window.clearInterval(t); }, [intervalMs]);
  return now;
}

export function useToast() {
  const [msg, setMsg] = useState<{ text: string; kind: 'ok' | 'bad' | 'info' } | null>(null);
  const timer = useRef<number | undefined>(undefined);
  const show = useCallback((text: string, kind: 'ok' | 'bad' | 'info' = 'info') => {
    setMsg({ text, kind });
    window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => setMsg(null), 6000);
  }, []);
  return { msg, show };
}
