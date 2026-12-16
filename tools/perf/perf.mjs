// Vanilla profiling copy of Sailwind: launch / rpc. See README.md.
import { spawn, spawnSync, execFileSync } from 'node:child_process';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { cscPath, gamePids } from '../harness/lib.mjs';

const REPO = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
export const ROOT = path.join(REPO, '.harness', 'perf');
const PORT = 47822;
const STATE = path.join(ROOT, 'state.json');
const sleep = ms => new Promise(r => setTimeout(r, ms));

export function call(cmd, args = {}, timeoutSec = 120) {
  const body = JSON.stringify({ cmd, args, timeoutSec });
  return new Promise((resolve, reject) => {
    const req = http.request({ host: '127.0.0.1', port: PORT, path: '/rpc', method: 'POST', headers: { 'Content-Type': 'application/json', 'Content-Length': Buffer.byteLength(body) } }, res => {
      let t = ''; res.setEncoding('utf8'); res.on('data', d => t += d);
      res.on('end', () => { const j = JSON.parse(t); j.ok ? resolve(j.result) : reject(new Error(j.error)); });
    });
    req.on('error', reject); req.end(body);
  });
}

export const setAffinity = (pid, mask) => execFileSync('powershell.exe', ['-NoProfile', '-Command', `(Get-Process -Id ${pid}).ProcessorAffinity = ${mask}`]);

/** variant: 'retail' (true numbers) or 'dev' (development player, engine profiler markers). */
export async function launch({ variant = 'retail', width = 2560, height = 1440, args = [], window = 'bottom', affinity = 0 } = {}) {
  if (gamePids().length) throw new Error('Sailwind is running; close it first.');
  const dir = path.join(ROOT, variant);
  fs.mkdirSync(path.join(dir, 'BepInEx', 'plugins'), { recursive: true });
  fs.copyFileSync(path.join(ROOT, 'plugin', 'PerfProbe.dll'), path.join(dir, 'BepInEx', 'plugins', 'PerfProbe.dll'));
  const out = path.join(ROOT, 'runs', new Date().toISOString().replace(/[:.]/g, '-').slice(0, 19) + '-' + variant);
  fs.mkdirSync(out, { recursive: true });
  let focus = 0;
  try { focus = Number(execFileSync('powershell.exe', ['-NoProfile', '-Command', 'Add-Type -Name W -Namespace U -MemberDefinition \'[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();\'; [U.W]::GetForegroundWindow().ToInt64()'], { encoding: 'utf8', windowsHide: true }).trim()) || 0; } catch { }
  const child = spawn(path.join(dir, 'Sailwind.exe'), ['-perfPort', String(PORT), '-perfOut', out, '-perfCsc', cscPath(), '-perfWindow', window, '-perfRestoreFocus', String(focus),
    '-screen-fullscreen', '0', '-screen-width', String(width), '-screen-height', String(height), '-logFile', path.join(out, 'Player.log'), ...args],
    { cwd: dir, detached: true, stdio: 'ignore', windowsHide: true });
  child.unref();
  if (affinity) setAffinity(child.pid, affinity);
  fs.writeFileSync(STATE, JSON.stringify({ pid: child.pid, out, variant }));
  for (let i = 0; i < 120; i++) {
    await sleep(1000);
    if (!gamePids().includes(child.pid)) throw new Error('exited during startup; see ' + out);
    try { await call('eval', { code: 'P.Result = Application.version;' }, 60); return { pid: child.pid, out }; } catch (e) { if (!/ECONNREFUSED|hang up|ECONNRESET/.test(e.message)) throw e; }
  }
  throw new Error('no answer');
}

export async function quit() {
  const st = JSON.parse(fs.readFileSync(STATE, 'utf8'));
  try { await call('quit', {}, 10); } catch { }
  for (let i = 0; i < 40 && gamePids().includes(st.pid); i++) await sleep(500);
  if (gamePids().includes(st.pid)) spawnSync('taskkill', ['/PID', String(st.pid), '/F']);
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const [, , cmd, a, b] = process.argv;
  const read = s => s && s.startsWith('@') ? fs.readFileSync(s.slice(1), 'utf8') : s;
  try {
    let r;
    if (cmd === 'launch') r = await launch(a ? JSON.parse(a) : {});
    else if (cmd === 'quit') r = await quit();
    else if (cmd === 'eval') r = await call('eval', { code: read(a) }, Number(b) || 180);
    else r = await call(cmd, a ? JSON.parse(a) : {}, Number(b) || 300);
    console.log(typeof r === 'string' ? r : JSON.stringify(r, null, 1));
  } catch (e) { console.error('ERROR ' + e.message); process.exitCode = 1; }
}
