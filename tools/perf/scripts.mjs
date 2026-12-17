// Every script's share of a frame, the game's and the mods': node scripts.mjs [variant] [scene] [seconds]
import { call, launch, quit } from './perf.mjs'; import { SCENES, row } from './survey.mjs'; import { TUNED } from './ab-mods.mjs';
const [, , variant = 'modretail', s = 'goldrock_day', seconds = 12] = process.argv; const mod = variant.startsWith('mod');
const loop = m => '    ' + Object.entries(m.loop).slice(0, 16).map(([k, v]) => k.split('.')[1] + ' ' + v).join(', ');
console.log((await launch({ variant, ...TUNED })).out);
try {
  await call('load', { slot: mod ? 3 : 2, raw: mod }, 300); await call('eval', { code: SCENES[s] }, 300); await call('eval', { code: 'yield return P.Seconds(60f);' }, 120);
  let m = await call('measure', { seconds: 10 }); console.log(row('before', m)); console.log(loop(m));
  console.log(await call('eval', { code: `yield return AsmProf.Scripts(${seconds}f);` }, 500));
  m = await call('measure', { seconds: 10 }); console.log(row('after', m)); console.log(loop(m));
} catch (e) { console.log('FAILED', e.message.slice(0, 2500)); }
await quit();
