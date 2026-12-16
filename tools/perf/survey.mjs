// Sets up each test scene in the running copy, measures and screenshots it. node survey.mjs [seconds] [scene,...]
import fs from 'node:fs';
import { call } from './perf.mjs';
const snip = n => fs.readFileSync(new URL('./snippets/' + n + '.cs', import.meta.url), 'utf8');
const town = (port, island, hour) => snip('town').replace(/PORT\b/g, port).replace(/ISLAND/g, island).replace(/HOUR/g, hour);
export const SCENES = {
  sea: snip('sea'),
  goldrock_day: town(0, 1, 10), goldrock_night: town(0, 1, 22),
  fort_day: town(15, 15, 10), fort_night: town(15, 15, 22),
  dragon_day: town(9, 9, 10),
};
export const row = (n, m) => `${n.padEnd(34)} ${String(m.fps).padStart(6)} fps  ${String(m.meanMs).padStart(6)} ms  p95 ${String(m.p95).padStart(6)}  p99 ${String(m.p99).padStart(6)}  fixed/plain ${m.fixedFrameMs}/${m.plainFrameMs}  alloc ${m.allocKBPerFrame}KB`;
if (process.argv[1]?.endsWith('survey.mjs')) {
  const seconds = Number(process.argv[2]) || 15; const pick = process.argv[3]?.split(',') || Object.keys(SCENES); const out = {};
  for (const n of pick) {
    console.log(n, await call('eval', { code: SCENES[n] }, 300));
    out[n] = await call('measure', { seconds }, 120);
    await call('shot', { name: n });
    console.log(row(n, out[n]), '\n   ', Object.entries(out[n].loop).slice(0, 11).map(([k, v]) => k.split('.')[1] + ' ' + v).join(', '));
  }
  fs.writeFileSync(new URL('../../.harness/perf/last-survey.json', import.meta.url), JSON.stringify(out, null, 1));
}
