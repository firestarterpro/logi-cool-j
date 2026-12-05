import { useEffect, useState } from 'preact/hooks';
import { config, onConnection, startEvents } from './api';
import { Home } from './pages/Home';
import { MasterShell } from './pages/MasterShell';
import { HardwarePage } from './pages/Hardware';
import { LibraryPage } from './pages/Library';
import { HistoryPage } from './pages/History';
import { DiagnosticsPage } from './pages/Diagnostics';
import { CompletionPage } from './pages/Completion';
import { WorkspacePage } from './pages/Workspace';
import { ForgePage } from './pages/Forge';
import { SettingsPage } from './pages/Settings';
import { KeysButtonsPage } from './pages/KeysButtons';
import { api, onEvent } from './api';

const pages = [
  { id: 'home', label: 'Home', view: Home },
  { id: 'mastershell', label: 'MasterShell', view: MasterShell },
  { id: 'workspace', label: 'Workspace', view: WorkspacePage },
  { id: 'completion', label: 'Catcher', view: CompletionPage },
  { id: 'forge', label: 'Text Forge', view: ForgePage },
  { id: 'hardware', label: 'Hardware', view: HardwarePage },
  { id: 'library', label: 'Library', view: LibraryPage },
  { id: 'history', label: 'History', view: HistoryPage },
  { id: 'diagnostics', label: 'Diagnostics', view: DiagnosticsPage },
  { id: 'keys', label: 'Keys & Buttons', view: KeysButtonsPage },
  { id: 'settings', label: 'Settings', view: SettingsPage },
] as const;

function currentPage(): string { const h = location.hash.replace(/^#\/?/, '').split(/[?/]/)[0]; return pages.some((p) => p.id === h) ? h : 'home'; }

function initialTheme(): 'light' | 'dark' | 'auto' {
  try { const t = localStorage.getItem('lcj.theme'); if (t === 'light' || t === 'dark') return t; } catch { /* ignore */ }
  return 'auto';
}

export function App() {
  const [page, setPage] = useState(currentPage());
  const [connected, setConnected] = useState(false);
  const [theme, setTheme] = useState(initialTheme());
  const [review, setReview] = useState<string | null>(null);
  const [caught, setCaught] = useState(false);

  useEffect(() => { startEvents(); window.addEventListener('hashchange', () => setPage(currentPage())); }, []);
  useEffect(() => onConnection(setConnected), []);
  useEffect(() => onEvent((e) => { if (e.type === 'completion.accepted') setCaught(true); if (e.type === 'completion.acked') setCaught(false); if (e.type === 'reconnected') {
      // Resync the header dots after a dropped socket.
      void api.get<{ items: unknown[] }>('/completion').then((c) => setCaught(c.items.length > 0)).catch(() => undefined);
      void api.get<{ transaction: { transactionId: string; state: string } }[]>('/mastershell/staging').then((l) => setReview(l.find((t) => t.transaction.state === 'staged')?.transaction.transactionId ?? null)).catch(() => undefined);
    }
    if (e.type === 'review.requested') setReview((e.payload as { transactionId: string }).transactionId); }), []);
  useEffect(() => {
    const el = document.documentElement;
    if (theme === 'auto') el.removeAttribute('data-theme'); else el.setAttribute('data-theme', theme);
    try { if (theme === 'auto') localStorage.removeItem('lcj.theme'); else localStorage.setItem('lcj.theme', theme); } catch { /* ignore */ }
  }, [theme]);

  const Page = pages.find((p) => p.id === page)!.view;
  if (!config) {
    return (
      <main class="boot">
        <h1>Logi Cool J</h1>
        <p>No host connection. Open the Dashboard from the Logi Cool J tray icon, or add <code>?token=...</code> from a headless launch.</p>
      </main>
    );
  }
  return (
    <div class="shell">
      <nav class="nav" aria-label="Pages">
        <div class="brand">Logi Cool J</div>
        {pages.map((p) => (
          <a key={p.id} href={`#/${p.id}`} class={p.id === page ? 'active' : ''} aria-current={p.id === page ? 'page' : undefined}>{p.label}
            {p.id === 'mastershell' && review ? <span class="dot" title="Review requested" /> : null}
            {p.id === 'completion' && caught ? <span class="dot" title="New completion" /> : null}
          </a>
        ))}
        <div class="spacer" />
        <button class="ghost" onClick={() => setTheme(theme === 'auto' ? 'dark' : theme === 'dark' ? 'light' : 'auto')} title="Theme">Theme: {theme}</button>
        <div class={`conn ${connected ? 'on' : 'off'}`} role="status">{connected ? 'Live' : 'Reconnecting…'}</div>
      </nav>
      <main class="main" data-page={page}>
        <Page reviewTx={review} clearReview={() => setReview(null)} />
      </main>
    </div>
  );
}
