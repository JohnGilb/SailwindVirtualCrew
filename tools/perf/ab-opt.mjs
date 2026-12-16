// Measures each prototype optimization (Opt.cs) alone and all together in the current scene.
import { call } from './perf.mjs';
import { ab } from './ab.mjs';
const opts = process.argv[2]?.split(',') || ['Outline', 'Painter', 'Rope', 'Region', 'Sync', 'Weather'];
await call('eval', { code: 'Opt.All(false); yield return P.Seconds(1f);' });
const set = (n, v) => n === 'Painter' ? `Opt.SetPainter(${v});` : `Opt.${n} = ${v};`;
for (const n of opts) await ab(n, set(n, true), set(n, false), { rounds: 3, seconds: 4 });
await ab('ALL', 'Opt.All(true);', 'Opt.All(false);', { rounds: 3, seconds: 5 });
