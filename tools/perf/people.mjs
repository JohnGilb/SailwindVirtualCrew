// Where the rest of the people's cost is once they are merged, pictures, and which rope bones differ. node people.mjs [variant] <scene>
import { call, launch, quit } from './perf.mjs'; import { SCENES } from './survey.mjs'; import { TUNED } from './ab-mods.mjs'; import { ab } from './ab.mjs'; import { row } from './survey.mjs';
const [, , variant = 'modretail', s = 'goldrock_day'] = process.argv; const mod = variant.startsWith('mod');
const ty = n => `HarmonyLib.AccessTools.TypeByName("SailwindPerformance.${n}")`;
const set = (n, on) => `{ var e = HarmonyLib.AccessTools.Field(${ty('Plugin')}, "${n}").GetValue(null); e.GetType().GetProperty("Value").SetValue(e, ${on}, null); } `;
const loop = m => '    ' + Object.entries(m.loop).slice(0, 14).map(([k, v]) => k.split('.')[1] + ' ' + v).join(', ');
const skin = f => `var l = Object.FindObjectsOfType<SkinnedMeshRenderer>().Where(r => r.enabled && ${f}).ToList(); P.Vars["k"] = l; foreach (var r in l) r.enabled = false; P.Result = l.Count;`;
const back = 'object o; if (P.Vars.TryGetValue("k", out o)) { foreach (var r in (List<SkinnedMeshRenderer>)o) if (r) r.enabled = true; P.Vars.Remove("k"); }';
const bones = 'var F = HarmonyLib.AccessTools.Field(typeof(RopeEffect), "clothRope"); var O = HarmonyLib.AccessTools.Field(typeof(RopeEffect), "outOfRange"); var rs = Object.FindObjectsOfType<RopeEffect>().Where(r => r.attachment && !(bool)O.GetValue(r) && (ClothRope)F.GetValue(r)).OrderBy(r => r.GetInstanceID()).ToList(); ';
console.log((await launch({ variant, ...TUNED })).out);
try {
  await call('load', { slot: mod ? 3 : 2, raw: mod }, 300); await call('eval', { code: SCENES[s] }, 300); await call('eval', { code: 'yield return P.Seconds(55f);' }, 120);
  console.log(await call('eval', { code: bones + `P.Vars["ts"] = Time.timeScale; Time.timeScale = 0f; yield return P.Seconds(1f); Func<List<Quaternion[]>> rot = () => rs.Select(r => ((ClothRope)F.GetValue(r)).bones.Select(b => b.rotation).Concat(new[] { r.transform.rotation, r.attachment.rotation }).ToArray()).ToList(); ${ty('Ropes')}.GetMethod("Clear", HarmonyLib.AccessTools.all).Invoke(null, null); for (int i = 0; i < 5; i++) yield return null; var a = rot(); ${set('CheaperRopes', false)} for (int i = 0; i < 5; i++) yield return null; var b = rot(); ${set('CheaperRopes', true)}
    P.Result = string.Join("\\n", Enumerable.Range(0, rs.Count).SelectMany(i => Enumerable.Range(0, a[i].Length).Where(j => Quaternion.Angle(a[i][j], b[i][j]) > 0.5f).Select(j => rs[i].name + " <" + rs[i].transform.parent.name + " -> " + rs[i].attachment.name + " bone " + j + " off " + Quaternion.Angle(a[i][j], b[i][j]).ToString("0.0") + " len " + (rs[i].transform.position - rs[i].attachment.position).magnitude.ToString("0.000") + " slack " + rs[i].totalRopeLength + " sheet " + rs[i].sheet + " dir " + (rs[i].attachment.position - rs[i].transform.position).normalized.ToString("F4") + " shared end " + rs.Count(x => x != rs[i] && (x.attachment == rs[i].attachment || x.transform == rs[i].attachment)))).Take(25).ToArray());` }));
  await call('shot', { name: s + '_merged' }); await call('shot', { name: s + '_merged2' });
  await call('eval', { code: set('MergePeople', false) + ' yield return P.Seconds(0.5f);' }); await call('shot', { name: s + '_parts' });
  await call('eval', { code: ' Time.timeScale = (float)P.Vars["ts"];' });
  let m = await call('measure', { seconds: 8 }); console.log(row('parts', m)); console.log(loop(m));
  await call('eval', { code: set('MergePeople', true) + 'yield return P.Seconds(45f);' }, 100);
  m = await call('measure', { seconds: 8 }); console.log(row('merged', m)); console.log(loop(m));
  const R = { rounds: 3, seconds: 5 };
  await ab('merged people hidden', skin('r.name == "SP whole person"').replace('r.enabled = false', 'r.gameObject.SetActive(false)'), back.replace('r.enabled = true', 'r.gameObject.SetActive(true)'), R);
  await ab('citizens hidden', skin('r.name == "VC_CitizenSkin"'), back, R);
  await ab('people cast no shadow', 'var l = Object.FindObjectsOfType<SkinnedMeshRenderer>().Where(r => r.enabled && (r.name == "SP whole person" || r.name == "VC_CitizenSkin")).ToList(); P.Vars["k"] = l; foreach (var r in l) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; P.Result = l.Count;', back.replace('r.enabled = true', 'r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On'), R);
  await ab('NPCAnimations off', 'var l = Object.FindObjectsOfType<NPCAnimations>().Where(r => r.enabled).ToList(); P.Vars["n"] = l; foreach (var r in l) r.enabled = false; P.Result = l.Count;', 'object o; if (P.Vars.TryGetValue("n", out o)) { foreach (var r in (List<NPCAnimations>)o) if (r) r.enabled = true; P.Vars.Remove("n"); }', R);
  console.log(await call('eval', { code: 'var w = Object.FindObjectsOfType<SkinnedMeshRenderer>().Where(r => r.enabled && r.isVisible).ToList(); P.Result = "visible skinned " + string.Join(", ", w.GroupBy(r => r.name).OrderByDescending(g => g.Count()).Take(12).Select(g => g.Key + "=" + g.Count()).ToArray()) + "; quality " + QualitySettings.names[QualitySettings.GetQualityLevel()] + " blendWeights " + QualitySettings.blendWeights + " cascades " + QualitySettings.shadowCascades + " dist " + QualitySettings.shadowDistance + " pixel lights " + QualitySettings.pixelLightCount + " gpu skin?";' }));
} catch (e) { console.log('FAILED', e.message.slice(0, 2500)); }
await quit();
