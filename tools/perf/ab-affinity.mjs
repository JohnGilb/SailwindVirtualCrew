// Core affinity in the current scene. Masks are for a 12-core, 24-thread, two-cluster CPU (Ryzen 9900X).
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { ab } from './ab.mjs';
import { ROOT } from './perf.mjs';
const pid = JSON.parse(fs.readFileSync(path.join(ROOT, 'state.json'))).pid;
const set = mask => () => execFileSync('powershell.exe', ['-NoProfile', '-Command', `(Get-Process -Id ${pid}).ProcessorAffinity = ${mask}`]);
const all = set(0xFFFFFF);
for (const [n, m] of [['cluster 0, 12 threads', 0xFFF], ['cluster 0, 6 cores no SMT', 0x555], ['cluster 1, 12 threads', 0xFFF000], ['cluster 0, 4 cores 8 threads', 0xFF], ['12 cores no SMT', 0x555555]])
  await ab(n, set(m), all, { rounds: 2, seconds: 5 });
