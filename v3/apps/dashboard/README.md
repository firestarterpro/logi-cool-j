# Dashboard

Vite + TypeScript + Preact. Pages: Home, MasterShell, Hardware, Library, History, Diagnostics.

- `npm ci && npm run build` produces `dist/` (the host serves it through WebView2 virtual host mapping).
- Normal browser: start the host `--headless --simulator --port N --token T`, then open `http://127.0.0.1:N/?token=T`.
- `npm run test:smoke` runs the Playwright smoke test (opt-in; uses installed Edge; starts the host itself).
- API types: `v3/packages/ui/src/api-types.ts`.
