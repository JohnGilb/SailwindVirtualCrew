// A/B of each SailwindPerformance switch, live. node opt-mod.mjs <retail|modretail> [scene,...]
import { call, launch, quit } from './perf.mjs';
import { ab } from './ab.mjs'; import { SCENES } from './survey.mjs';
const [, , variant, scenes = 'sea,goldrock_day'] = process.argv;
const T = 'HarmonyLib.AccessTools.TypeByName("SailwindPerformance.Plugin")';
const keys = (process.argv[4] || 'SkipIdleOutline,SkipPaintCamera,SkipUnderPixels').split(',');
const value = (n, on) => n === 'SkipUnderPixels' ? (on ? '2f' : '0f') : String(on);
const set = (names, on) => names.map(n => `{ var e = HarmonyLib.AccessTools.Field(${T}, "${n}").GetValue(null); e.GetType().GetProperty("Value").SetValue(e, ${value(n, on)}, null); }`).join(' ') + (names.includes('SkipUnderPixels') && on ? ` yield return P.Seconds(0.3f); var walk = (Stack<Transform>)HarmonyLib.AccessTools.Field(HarmonyLib.AccessTools.TypeByName("SailwindPerformance.TinyThings"), "Walk").GetValue(null); float t0 = Time.realtimeSinceStartup; while (walk.Count > 0 && Time.realtimeSinceStartup < t0 + 90f) yield return null; yield return P.Seconds(6f); P.Result = "walk " + (Time.realtimeSinceStartup - t0).ToString("0.0") + " s, groups " + HarmonyLib.AccessTools.Property(HarmonyLib.AccessTools.TypeByName("SailwindPerformance.TinyThings"), "Count").GetValue(null, null);` : ` yield return P.Seconds(1.2f);`);
const look = 'var isl = Object.FindObjectsOfType<IslandHorizon>().First(i => i.islandIndex == 1).transform.position; GameState.lastBoat.GetComponent<Rigidbody>().isKinematic = true; P.Look(isl + Vector3.up * 5f); yield return P.Seconds(3f);';
console.log((await launch({ variant, args: ['-force-gfx-jobs', 'legacy'] })).out);
try {
  await call('load', { slot: variant.startsWith('mod') ? 3 : 2, raw: variant.startsWith('mod') }, 300);
  for (const s of scenes.split(',')) {
    await call('eval', { code: SCENES[s] }, 300); if (s === 'sea') await call('eval', { code: look }); console.log('==', s);
    for (const k of keys) { await call('eval', { code: set(keys, false) }); await ab(k, set([k], true), set([k], false), { rounds: 3, seconds: 4 }); }
    await ab('all', set(keys, true), set(keys, false), { rounds: 3, seconds: 5 });
    // the same frozen moment with the mod off and on
    await call('eval', { code: set(keys, false) + ' P.Vars["ts"] = Time.timeScale; Time.timeScale = 0f;' });
    await call('shot', { name: s + '_off' }); await call('shot', { name: s + '_off2' });
    console.log(await call('eval', { code: set(keys, true) })); await call('shot', { name: s + '_on' });
    await call('eval', { code: 'Time.timeScale = (float)P.Vars["ts"];' });
  }
} catch (e) { console.log('FAILED', e.message.slice(0, 2000)); }
await quit();
