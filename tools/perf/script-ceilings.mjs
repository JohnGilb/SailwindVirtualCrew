// What each of the costliest scripts saves when it is switched off, without any profiler: node script-ceilings.mjs [variant] [scene]
import { call, launch, quit } from './perf.mjs'; import { SCENES, row } from './survey.mjs'; import { TUNED } from './ab-mods.mjs'; import { ab } from './ab.mjs';
const [, , variant = 'modretail', s = 'goldrock_day'] = process.argv; const mod = variant.startsWith('mod');
const off = sel => `var l = (${sel}).Where(b => b && b.enabled).ToList(); foreach (var b in l) b.enabled = false; P.Vars["off"] = l; P.Result = l.Count;`;
const on = 'object o; if (P.Vars.TryGetValue("off", out o)) { foreach (var b in (List<MonoBehaviour>)o) if (b) b.enabled = true; P.Vars.Remove("off"); }';
const all = t => `Object.FindObjectsOfType<MonoBehaviour>().Where(b => "${t}".Split(',').Contains(b.GetType().Name))`;
const plugin = a => `Object.FindObjectsOfType<MonoBehaviour>().Where(b => b.GetType().Assembly.GetName().Name == "${a}" && b.GetType().Name == "Plugin")`;
const R = { rounds: 3, seconds: 5 };
const lod = f => [`var f = AccessTools.Field(typeof(Crest.OceanRenderer), "${f}"); var v = f.GetValue(Crest.OceanRenderer.Instance); P.Result = v == null ? "absent" : v.GetType().Name; if (v != null) AccessTools.Property(v.GetType(), "enabled").SetValue(v, false, null);`, `var v = AccessTools.Field(typeof(Crest.OceanRenderer), "${f}").GetValue(Crest.OceanRenderer.Instance); if (v != null) AccessTools.Property(v.GetType(), "enabled").SetValue(v, true, null);`];
console.log((await launch({ variant, ...TUNED })).out);
try {
  await call('load', { slot: mod ? 3 : 2, raw: mod }, 300); await call('eval', { code: SCENES[s] }, 300); await call('eval', { code: 'yield return P.Seconds(60f);' }, 120);
  const m = await call('measure', { seconds: 8 }); console.log(row(s, m));
  console.log(await call('eval', { code: 'var o = Crest.OceanRenderer.Instance; P.Result = "ocean: lods " + o.CurrentLodCount + ", res " + AccessTools.Property(typeof(Crest.OceanRenderer), "LodDataResolution").GetValue(o, null) + ", wave shapes " + Object.FindObjectsOfType<Crest.ShapeGerstnerBatched>().Length + ", inputs " + string.Join(", ", Object.FindObjectsOfType<MonoBehaviour>().Where(b => b.GetType().Namespace == "Crest" && b.GetType().Name.StartsWith("Register")).GroupBy(b => b.GetType().Name).Select(g => g.Key + " " + g.Count()).ToArray());' }).catch(e => e.message.slice(0, 400)));
  const tests = [
    ['ocean renderer (whole)', off(all('OceanRenderer')).replace('b.enabled = false', 'AccessTools.Field(typeof(Crest.OceanRenderer), "_commandbufferBuilder").GetValue(b).ToString()') , on, 'skip'],
    ['ocean: sea floor depth', ...lod('_lodDataSeaDepths')], ['ocean: foam', ...lod('_lodDataFoam')], ['ocean: clip surface', ...lod('_lodDataClipSurface')], ['ocean: dynamic waves', ...lod('_lodDataDynWaves')], ['ocean: waves themselves', ...lod('_lodDataAnimWaves')],
    ['ocean: graphics work, all of it', 'var h = new Harmony("perf.nobuild"); h.Patch(AccessTools.Method(typeof(Crest.BuildCommandBuffer), "BuildAndExecute"), new HarmonyMethod(typeof(P), "SkipIt")); P.Vars["h"] = h;', 'object o; if (P.Vars.TryGetValue("h", out o)) { ((Harmony)o).UnpatchSelf(); P.Vars.Remove("h"); }'],
    ['sail shadow checks', 'foreach (var b in Object.FindObjectsOfType<SailShadowCol>()) b.StopAllCoroutines(); ' + off(all('SailShadowCol')), on + ' foreach (var b in Object.FindObjectsOfType<SailShadowCol>()) P.Set(b, "checking", false);'],
    ['VirtualCrew main update', off(plugin('SailwindVirtualCrew')), on],
    ['all VirtualCrew scripts', off('Object.FindObjectsOfType<MonoBehaviour>().Where(b => b.GetType().Assembly.GetName().Name.StartsWith("SailwindVirtualCrew"))'), on],
    ['GoPointerButtons', off('Object.FindObjectsOfType<GoPointerButton>().Cast<MonoBehaviour>()'), on],
    ['pointer (GoPointer)', off(all('GoPointer')), on],
    ['shop spawners and crates', off(all('ShopItemSpawner,CrateInventory')), on],
    ['weather', off(all('Weather')), on],
    ['food', off(all('CookableFood,FoodState')), on],
  ].filter(t => t[3] !== 'skip' && (mod || !/VirtualCrew/.test(t[0])));
  for (const [n, a, b] of tests) try { await ab(n, a, b, R); } catch (e) { console.log(n + ' FAILED ' + e.message.slice(0, 300)); }
} catch (e) { console.log('FAILED', e.message.slice(0, 2500)); }
await quit();
