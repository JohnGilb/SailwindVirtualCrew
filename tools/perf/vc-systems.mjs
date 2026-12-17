// What VirtualCrew costs per frame in the modded copy: its systems (its own timers), and each method of a mod's
// assembly (Harmony timers). node vc-systems.mjs [label] [assembly] [scene,...]
import fs from 'node:fs'; import path from 'node:path';
import { call, ROOT } from './perf.mjs';
import { inScenes, TUNED } from './ab-mods.mjs'; import { row } from './survey.mjs';
const [, , label = 'vc', asm = 'SailwindVirtualCrew', scenes = 'sea,goldrock_day'] = process.argv;
const systems = `var A = HarmonyLib.AccessTools.all; var T = HarmonyLib.AccessTools.TypeByName("SailwindVirtualCrew.CrewRuntime");
var rt = T.GetProperty("Current", A).GetValue(null, null); var list = ((System.Collections.IEnumerable)HarmonyLib.AccessTools.Field(T, "_systems").GetValue(rt)).Cast<object>().ToList(); var st = list[0].GetType();
foreach (var s in list) st.GetMethod("ResetTimings", A).Invoke(s, null);
int f0 = Time.frameCount; yield return P.Seconds(10f); double f = Time.frameCount - f0;
Func<object, double> ms = s => (long)st.GetProperty("TotalTicks", A).GetValue(s, null) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / f;
P.Result = "total " + list.Sum(ms).ToString("0.000") + " ms/frame\\n" + string.Join("\\n", list.Where(s => ms(s) > 0.004 || (double)st.GetProperty("MaxMs", A).GetValue(s, null) > 1.0).OrderByDescending(ms).Select(s => ms(s).ToString("0.000") + " max " + ((double)st.GetProperty("MaxMs", A).GetValue(s, null)).ToString("0.00") + "  " + st.GetField("Name", A).GetValue(s)).ToArray());`;
await inScenes({ variant: 'modretail', ...TUNED }, scenes.split(','), async s => {
  console.log(row(label + ' ' + s, await call("measure", { seconds: 12 }))); 
  console.log(await call('eval', { code: systems }));
  if (asm !== '-') { const r = await call('eval', { code: `yield return AsmProf.Run("${asm}", 8f);` }, 400); fs.writeFileSync(path.join(ROOT, `asmprof-${label}-${s}.txt`), r); console.log(r.split('\n').slice(0, 45).join('\n')); }
});
