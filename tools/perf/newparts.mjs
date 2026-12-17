// The people, rope and item switches of SailwindPerformance: what they save, whether ropes keep their shape, and pictures. node newparts.mjs [variant] [scene,...]
import { call, launch, quit } from './perf.mjs'; import { SCENES } from './survey.mjs'; import { TUNED } from './ab-mods.mjs'; import { ab } from './ab.mjs';
const [, , variant = 'modretail', scenes = 'goldrock_day,sea'] = process.argv; const mod = variant.startsWith('mod');
const ty = n => `HarmonyLib.AccessTools.TypeByName("SailwindPerformance.${n}")`;
const set = (n, on) => `{ var e = HarmonyLib.AccessTools.Field(${ty('Plugin')}, "${n}").GetValue(null); e.GetType().GetProperty("Value").SetValue(e, ${on}, null); } `;
const counts = `P.Result = "people " + ${ty('People')}.GetProperty("Count", HarmonyLib.AccessTools.all).GetValue(null, null) + ", resting " + ${ty('RestingItems')}.GetProperty("Resting", HarmonyLib.AccessTools.all).GetValue(null, null) + " of " + ${ty('RestingItems')}.GetProperty("Count", HarmonyLib.AccessTools.all).GetValue(null, null);`;
const settle = { MergePeople: 45, CheaperRopes: 1, RestItems: 12 }; const keys = Object.keys(settle);
const all = on => keys.map(k => set(k, on)).join('');
const bones = 'var F = HarmonyLib.AccessTools.Field(typeof(RopeEffect), "clothRope"); var O = HarmonyLib.AccessTools.Field(typeof(RopeEffect), "outOfRange"); var rs = Object.FindObjectsOfType<RopeEffect>().Where(r => r.attachment && !(bool)O.GetValue(r) && (ClothRope)F.GetValue(r)).OrderBy(r => r.GetInstanceID()).ToList(); Func<List<Vector3>> pos = () => rs.SelectMany(r => ((ClothRope)F.GetValue(r)).bones.Select(b => b.position)).ToList(); Func<List<Quaternion>> rot = () => rs.SelectMany(r => ((ClothRope)F.GetValue(r)).bones.Select(b => b.rotation).Concat(new[] { r.transform.rotation, r.attachment.rotation })).ToList(); ';
console.log((await launch({ variant, ...TUNED })).out);
try {
  await call('load', { slot: mod ? 3 : 2, raw: mod }, 300);
  for (const s of scenes.split(',')) {
    await call('eval', { code: SCENES[s] }, 300); console.log('== ' + s);
    for (const k of keys) await call('eval', { code: set(k, true) });
    await call('eval', { code: 'yield return P.Seconds(50f);' }, 120); console.log(await call('eval', { code: counts }));
    // Frozen time: the same rope shaped by the game and by us.
    console.log(await call('eval', { code: bones + `P.Vars["ts"] = Time.timeScale; Time.timeScale = 0f; yield return P.Seconds(1f); ${ty('Ropes')}.GetMethod("Clear", HarmonyLib.AccessTools.all).Invoke(null, null); for (int i = 0; i < 5; i++) yield return null; var a = pos(); var qa = rot(); ${set('CheaperRopes', false)} for (int i = 0; i < 5; i++) yield return null; var b = pos(); var qb = rot(); ${set('CheaperRopes', true)} Time.timeScale = (float)P.Vars["ts"];
      P.Result = "ropes " + rs.Count + ", bones " + a.Count + ", furthest apart " + (a.Zip(b, (x, y) => (x - y).magnitude).Max() * 1000f).ToString("0.000") + " mm, most turned " + qa.Zip(qb, (x, y) => Quaternion.Angle(x, y)).Max().ToString("0.000") + " degrees";` }));
    // Both sides wait as long before they are measured: the world changes meanwhile.
    const wait = (code, t) => async () => { await call('eval', { code: code + ` yield return P.Seconds(${t}f);` }, 120); };
    for (const k of keys) await ab(k, wait(set(k, true), settle[k]), wait(set(k, false), settle[k]), { rounds: k === 'MergePeople' ? 3 : 4, seconds: 8 }).then(() => call('eval', { code: set(k, true) }));
    await call('eval', { code: 'yield return P.Seconds(40f);' }, 100);
    await ab('all three', wait(all(true), 45), wait(all(false), 45), { rounds: 3, seconds: 8 });
  }
} catch (e) { console.log('FAILED', e.message.slice(0, 2500)); }
await quit();
