#!/usr/bin/env node
// Detached helper started by the harness launcher: waits for the harness game process to exit, then
// re-imports the registry snapshot taken before launch (Unity writes the harness window size and other
// settings to HKCU while running) and deletes the snapshot. It also puts back any installed plugins that
// launch swapped out for other builds (lib.mjs, "plugin overrides").
// Node, not PowerShell: a detached PowerShell process dies immediately when started without a console.
//
//   node registry-watcher.mjs <pid> [<backup.reg>]      (an empty backup argument: plugins only)

import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { restorePluginOverrides, PLUGIN_SWAP } from './lib.mjs';

const [pidArg, backup] = process.argv.slice(2);
const pid = Number(pidArg);

function alive() {
  try { process.kill(pid, 0); return true; } catch (e) { return e.code === 'EPERM'; }
}

const timer = setInterval(() => {
  if (alive()) return;
  clearInterval(timer);
  if (backup && fs.existsSync(backup)) {
    const r = spawnSync('reg', ['import', backup], { windowsHide: true });
    if (r.status === 0) fs.rmSync(backup, { force: true });
  }
  // Only this launch's overrides: a newer launch may already have put its own in place. The game's DLL locks can
  // outlive the process by a moment, so try a few times.
  let tries = 0;
  const retry = setInterval(() => {
    tries++;
    try { restorePluginOverrides({ pid }); } catch { /* still locked: try again */ }
    const manifest = path.join(PLUGIN_SWAP, 'manifest.json');
    let pending = false;
    try { pending = JSON.parse(fs.readFileSync(manifest, 'utf8')).pid === pid; } catch { /* none left */ }
    if (!pending || tries >= 15) clearInterval(retry);
  }, 1000);
}, 1000);
