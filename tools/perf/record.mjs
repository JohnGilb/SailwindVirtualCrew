// Dev player only: sets up scenes and records an engine profiler capture of each. node record.mjs scene,... [frames]
import fs from 'node:fs';
import path from 'node:path';
import { call, ROOT } from './perf.mjs';
import { SCENES, row } from './survey.mjs';
const out = JSON.parse(fs.readFileSync(path.join(ROOT, 'state.json'))).out.replace(/\\/g, '/');
for (const n of process.argv[2].split(',')) {
  if (SCENES[n]) console.log(n, await call('eval', { code: SCENES[n] }, 300));
  console.log(row(n + ' (dev player)', await call('measure', { seconds: 8 }, 60)));
  const code = fs.readFileSync(new URL('./snippets/record.cs', import.meta.url), 'utf8').replace('H_OUT', `"${out}"`).replace('NAME', n).replace('FRAMES', process.argv[3] || '250');
  console.log(await call('eval', { code }, 120));
}
