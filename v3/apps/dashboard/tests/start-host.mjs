// Starts the Logi Cool J host headless in simulator mode against a throwaway data root (synthetic profile only).
import { spawn } from 'node:child_process';
import { cpSync, mkdirSync, mkdtempSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const v3 = resolve(here, '..', '..', '..');
const exe = process.env.LOGICOOLJ_HOST_EXE ?? join(v3, 'apps', 'host', 'LogiCoolJ.Host', 'bin', 'Debug', 'net8.0-windows', 'LogiCoolJ.Host.exe');
const port = process.env.LOGICOOLJ_TEST_PORT ?? '5898';
const token = process.env.LOGICOOLJ_TEST_TOKEN ?? 'smoke-test-token';

const home = mkdtempSync(join(tmpdir(), 'logicoolj-smoke-'));
const work = join(home, 'work', 'alpha');
mkdirSync(work, { recursive: true });
mkdirSync(join(home, 'profile'), { recursive: true });
cpSync(join(v3, 'local.example', 'profile'), join(home, 'profile'), { recursive: true });
writeFileSync(join(home, 'profile', 'projects.json'), JSON.stringify({
  projects: [{ id: 'example-alpha', name: 'Alpha', rootPath: work, defaultShell: 'powershell-5.1', aliases: [], titleHints: ['alpha'] }],
}));

const child = spawn(exe, ['--headless', '--simulator', '--port', port, '--token', token, '--dashboard-dir', join(v3, 'apps', 'dashboard', 'dist')], {
  env: { ...process.env, LOGICOOLJ_HOME: home }, stdio: 'inherit',
});
child.on('exit', (code) => process.exit(code ?? 0));
for (const sig of ['SIGINT', 'SIGTERM']) process.on(sig, () => child.kill());
