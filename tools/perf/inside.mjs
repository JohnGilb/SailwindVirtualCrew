// What a script's time is made of, method by method: node inside.mjs [variant] [scene] Assembly[:Type,Type] ...
import { call, launch, quit } from './perf.mjs'; import { SCENES } from './survey.mjs'; import { TUNED } from './ab-mods.mjs';
const [, , variant = 'modretail', s = 'goldrock_day', ...what] = process.argv; const mod = variant.startsWith('mod');
console.log((await launch({ variant, ...TUNED })).out);
try {
  await call('load', { slot: mod ? 3 : 2, raw: mod }, 300); await call('eval', { code: SCENES[s] }, 300); await call('eval', { code: 'yield return P.Seconds(60f);' }, 120);
  for (const w of what) { const [a, t] = w.split(':'); console.log('== ' + w); console.log((await call('eval', { code: `AccessTools.Field(typeof(AsmProf), "Map").GetValue(null).GetType().GetMethod("Clear").Invoke(AccessTools.Field(typeof(AsmProf), "Map").GetValue(null), null); yield return AsmProf.Run("${a}", 10f, 12${t ? `, "${t}"` : ''});` }, 400)).split('\n').slice(0, 48).join('\n')); }
} catch (e) { console.log('FAILED', e.message.slice(0, 2500)); }
await quit();
