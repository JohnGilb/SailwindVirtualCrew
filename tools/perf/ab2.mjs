import { execFileSync } from 'node:child_process';
import fs from 'node:fs'; import path from 'node:path';
import { ab } from './ab.mjs'; import { ROOT, setAffinity } from './perf.mjs';
const pid = JSON.parse(fs.readFileSync(path.join(ROOT, 'state.json'))).pid;
for (const [n, m] of [['cl1 no SMT', 0x555000], ['cl1 4 cores no SMT', 0x055000], ['cl0 no SMT', 0x555], ['cl1 8 threads', 0xFF000]]) await ab(n + ' vs cl1 all', () => setAffinity(pid, m), () => setAffinity(pid, 0xFFF000), { rounds: 2, seconds: 4 });
// quarter of the pixels: is the GPU the limit anywhere?
await ab('1280x720', 'Screen.SetResolution(1280,720,false); yield return P.Seconds(2f);', 'Screen.SetResolution(2560,1440,false); yield return P.Seconds(2f);', { rounds: 2, seconds: 4 });
