import type { ApiError, WsEvent } from '@ui';

interface Config { api: string; token: string }

declare global { interface Window { __LOGICOOLJ__?: Config } }

/** Config comes from the WebView2 host (injected), or from `?token=...&api=...` / sessionStorage in a normal browser. */
function loadConfig(): Config | null {
  if (window.__LOGICOOLJ__) return window.__LOGICOOLJ__;
  const q = new URLSearchParams(location.search);
  let token = q.get('token');
  let api = q.get('api');
  try {
    if (token) sessionStorage.setItem('lcj.token', token); else token = sessionStorage.getItem('lcj.token');
    if (api) sessionStorage.setItem('lcj.api', api); else api = sessionStorage.getItem('lcj.api');
    if (q.has('token')) history.replaceState(null, '', location.pathname + location.hash); // keep the token out of the URL bar
  } catch { /* storage may be blocked */ }
  if (!token) return null;
  return { api: api ?? location.origin, token };
}

export const config: Config | null = loadConfig();

export class ApiException extends Error {
  constructor(public status: number, public code: string, message: string) { super(message); }
}

async function call<T>(method: string, path: string, body?: unknown): Promise<T> {
  if (!config) throw new ApiException(0, 'no-config', 'No host connection. Open the Dashboard from the Logi Cool J host.');
  const res = await fetch(config.api + '/api' + path, {
    method,
    headers: { Authorization: `Bearer ${config.token}`, ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}) },
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  if (!res.ok) {
    let err: ApiError = { code: String(res.status), message: res.statusText };
    try { err = await res.json(); } catch { /* not json */ }
    throw new ApiException(res.status, err.code, err.message);
  }
  const text = await res.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export const api = {
  get: <T>(path: string) => call<T>('GET', path),
  post: <T>(path: string, body: unknown = {}) => call<T>('POST', path, body),
  put: <T>(path: string, body: unknown) => call<T>('PUT', path, body),
};

type Listener = (e: WsEvent) => void;
const listeners = new Set<Listener>();
const statusListeners = new Set<(connected: boolean) => void>();
let socket: WebSocket | null = null;
let connected = false;
let hasOpened = false;

function setConnected(v: boolean) { connected = v; statusListeners.forEach((l) => l(v)); }

export function startEvents() {
  if (!config || socket) return;
  const url = config.api.replace(/^http/, 'ws') + '/ws?token=' + encodeURIComponent(config.token);
  const open = () => {
    socket = new WebSocket(url);
    socket.onopen = () => {
      const again = hasOpened; hasOpened = true;
      setConnected(true);
      // After a reconnect every page may have missed events: tell listeners to resync (useResource reloads on this).
      if (again) listeners.forEach((l) => l({ type: 'reconnected', at: new Date().toISOString(), payload: null }));
    };
    socket.onmessage = (m) => { try { const e = JSON.parse(m.data) as WsEvent; listeners.forEach((l) => l(e)); } catch { /* ignore */ } };
    socket.onclose = () => { socket = null; setConnected(false); setTimeout(open, 2000); };
    socket.onerror = () => socket?.close();
  };
  open();
}

export function onEvent(l: Listener): () => void { listeners.add(l); return () => listeners.delete(l); }
export function onConnection(l: (c: boolean) => void): () => void { statusListeners.add(l); l(connected); return () => statusListeners.delete(l); }
