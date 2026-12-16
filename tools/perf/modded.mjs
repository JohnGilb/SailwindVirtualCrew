// Measures the installed, modded game through the harness (sandbox saves only; nothing is built or deployed).
// node modded.mjs <label> <seconds> [affinity mask] [profile] [-- engine switches]
import fs from 'node:fs'; import path from 'node:path';
import { launch, quit, call } from '../harness/lib.mjs';
import { ROOT, setAffinity } from './perf.mjs';
import { SCENES, row } from './survey.mjs';
const argv = process.argv.slice(2); const cut = argv.indexOf('--'); const gameArgs = cut < 0 ? [] : argv.splice(cut).slice(1);
const [label, secs, mask, profile] = argv;
const src = fs.readFileSync(new URL('./PerfProbe.cs', import.meta.url), 'utf8');
const between = (a, b) => src.slice(src.indexOf(a), src.indexOf(b));
// The scene helpers of PerfProbe.cs, retargeted at the harness (whose WorldControl is internal).
const WC = 'SailwindVirtualCrew.Harness.WorldControl.';
const P = 'public static class P { public static object Result; public static object Get(object o, string f) => Traverse.Create(o).Field(f).GetValue(); public static void Set(object o, string f, object v) => Traverse.Create(o).Field(f).SetValue(v); public static void Call(object o, string m) { AccessTools.Method(o.GetType(), m).Invoke(o, null); }\n'
  + (between('public static IEnumerator Seconds(', 'private static IEnumerator Menu(') + between('public static IEnumerator Measure(', 'public static IEnumerator Shot('))
    .replace(/WorldControl\.FrozenWind = (.*);/, `H.Set("${WC}FrozenWind", $1);`).replace('WorldControl.WeatherFrozen = true;', `H.Set("${WC}WeatherFrozen", true);`)
    .replace(/Stopwatch\./g, 'System.Diagnostics.Stopwatch.').replace(/FloatingOriginManager/g, 'global::FloatingOriginManager') + '}\n' + between('public static class Loop', '/// <summary>Helpers for snippets').replace(/PlayerLoopSystem/g, 'UnityEngine.Experimental.LowLevel.PlayerLoopSystem').replace(/PlayerLoop\.(Get|Set)/g, 'UnityEngine.Experimental.LowLevel.PlayerLoop.$1').replace(/Stopwatch\./g, 'System.Diagnostics.Stopwatch.');
const run = (body, extra = '', timeoutSec = 240) => call('eval', { depth: 4, wait: true, code: `return Main_.Z(); } }\n${P}${extra}\npublic static class Main_ { public static IEnumerator Z() { yield return null; ${body}\n } }\npublic static class Tail_ { public static object T() {` }, { timeoutSec });
const val = r => r && typeof r === 'object' && 'value' in r ? r.value : r;
const measure = async () => val(await run(`Loop.Install(); yield return P.Measure(${secs}f); H.Result = P.Result;`));
try {
  const l = await launch({ window: 'bottom', fps: 0, width: 2560, height: 1440, buildFirst: false, fixture: 'goldrock_brig_crewed', gameArgs });
  console.log(l.runDir); if (Number(mask)) setAffinity(l.pid, Number(mask));
  for (const s of ['sea', 'goldrock_day']) {
    console.log(s, JSON.stringify(val(await run(SCENES[s] + '\nH.Result = P.Result;'))));
    const m = await measure(); console.log(typeof m === 'object' && m.fps ? row(label + ' ' + s, m) : JSON.stringify(m).slice(0, 600));
    if (m.loop) console.log('   ', m.screen, Object.entries(m.loop).slice(0, 14).map(([k, v]) => k + ' ' + v).join(', '));
    try { console.log(JSON.stringify(await call('screenshot', { name: label + '_' + s }, { timeoutSec: 60 })).slice(0, 300)); } catch (e) { console.log('shot', e.message); }
    if (profile === 'probe') { const p = val(await run(fs.readFileSync(new URL('./snippets/modprobe.cs', import.meta.url), 'utf8'), '', 500)); console.log(typeof p === 'string' ? p : JSON.stringify(p)); }
    else if (profile) { const p = val(await run('yield return Prof.Run(8f);', fs.readFileSync(new URL('./snippets/modprof.cs', import.meta.url), 'utf8'))); fs.writeFileSync(path.join(ROOT, `modprof-${label}-${s}.txt`), typeof p === 'string' ? p : JSON.stringify(p)); }
  }
} catch (e) { console.log('FAILED', e.message.slice(0, 3000)); }
await quit();
