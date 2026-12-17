// What the townspeople cost: posing, their whole life, and drawing the ones behind buildings. node town-cost.mjs
import { call, launch, quit } from './perf.mjs'; import { SCENES } from './survey.mjs'; import { TUNED } from './ab-mods.mjs'; import { ab } from './ab.mjs';
console.log((await launch({ variant: 'modretail', ...TUNED })).out); const R = { rounds: 8, seconds: 5 };
const T = n => `AccessTools.TypeByName("SailwindVirtualCrew.${n}")`;
const skip = (t, m) => `var h = new Harmony("perf.skip"); h.Patch(AccessTools.Method(${T(t)}, "${m}"), new HarmonyMethod(typeof(P), "SkipIt")); P.Vars["h"] = h;`, back = 'object o; if (P.Vars.TryGetValue("h", out o)) { ((Harmony)o).UnpatchSelf(); P.Vars.Remove("h"); }';
const skins = `var ct = ${T('Citizen')}; var B = AccessTools.Field(ct, "Body"); var H = AccessTools.Field(ct, "Hidden"); var A = AccessTools.Field(ct, "Ahead"); var O = AccessTools.Property(B.FieldType, "Root"); var cs = ((IList)AccessTools.Field(${T('Citizens')}, "_out").GetValue(null)).Cast<object>(); `;
const hide = w => skins + `var l = cs.Where(c => ${w}).Select(c => ((Transform)O.GetValue(B.GetValue(c), null)).GetComponentInChildren<SkinnedMeshRenderer>()).ToList(); foreach (var r in l) r.enabled = false; P.Vars["r"] = l; P.Vars["n"] = l.Count;`, show = 'object o; if (P.Vars.TryGetValue("r", out o)) { foreach (var r in (List<SkinnedMeshRenderer>)o) if (r) r.enabled = true; P.Vars.Remove("r"); }';
try {
  await call('load', { slot: 3, raw: true }, 300); await call('eval', { code: SCENES.goldrock_day }, 300); await call('eval', { code: 'yield return P.Seconds(70f);' }, 120);
  await ab('no posing at all', skip('CitizenBody', 'Tick'), back, R);
  await ab('townspeople stand still (no life)', skip('Citizens', 'Tick'), back, R);
  await ab('those behind buildings not drawn', hide('(bool)H.GetValue(c) && (bool)A.GetValue(c)'), show, R);
  console.log('hidden ' + await call('eval', { code: 'P.Result = P.Vars["n"];' }));
  await ab('nobody drawn', hide('true'), show, R);
} catch (e) { console.log('FAILED', e.message.slice(0, 1500)); }
await quit();
