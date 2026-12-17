// What drawing things too small to see costs. node tiny.mjs [variant] [scene,...]
import { call, launch, quit } from './perf.mjs'; import { ab } from './ab.mjs'; import { SCENES } from './survey.mjs'; import { TUNED } from './ab-mods.mjs';
const [, , variant = 'modretail', scenes = 'sea,goldrock_day'] = process.argv; const mod = variant.startsWith('mod');
const look = 'var isl = Object.FindObjectsOfType<IslandHorizon>().First(i => i.islandIndex == 1).transform.position; var b = GameState.lastBoat; b.GetComponent<Rigidbody>().isKinematic = true; P.Look(isl + Vector3.up * 5f); yield return P.Seconds(3f);';
const px = 'var cam = Camera.main; float k = cam.pixelHeight / (2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad)); var eye = cam.transform.position; Func<Renderer, float> px = r => k * r.bounds.size.magnitude / Mathf.Max(0.1f, Vector3.Distance(r.bounds.center, eye)); ';
const hide = sel => px + `var l = Object.FindObjectsOfType<Renderer>().Where(r => r.enabled && (${sel})).ToList(); foreach (var r in l) r.enabled = false; P.Vars["l"] = l; P.Result = l.Count + "";`;
const show = 'object o; if (P.Vars.TryGetValue("l", out o)) { foreach (var r in (List<Renderer>)o) if (r) r.enabled = true; P.Vars.Remove("l"); }';
console.log((await launch({ variant, ...TUNED })).out);
try {
  await call('load', { slot: mod ? 3 : 2, raw: mod }, 300);
  for (const s of scenes.split(',')) {
    await call('eval', { code: SCENES[s] }, 300); if (s === 'sea') await call('eval', { code: look }); console.log('==', s);
    console.log(await call('eval', { code: px + `var v = Object.FindObjectsOfType<Renderer>().Where(r => r.enabled && r.isVisible).ToList(); P.Result = "visible " + v.Count + " of " + Object.FindObjectsOfType<Renderer>().Length + "; under 1px " + v.Count(r => px(r) < 1) + " 2px " + v.Count(r => px(r) < 2) + " 3px " + v.Count(r => px(r) < 3) + " 5px " + v.Count(r => px(r) < 5) + " 10px " + v.Count(r => px(r) < 10) + "\\nby type " + string.Join(", ", v.GroupBy(r => r.GetType().Name).Select(g => g.Key + " " + g.Count() + " (<3px " + g.Count(r => px(r) < 3) + ")").ToArray()) + "\\nshadow casters " + v.Count(r => r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off) + " shadowDistance " + QualitySettings.shadowDistance + " cascades " + QualitySettings.shadowCascades + " lights " + QualitySettings.pixelLightCount + " lodBias " + QualitySettings.lodBias;` }));
    await call('shot', { name: s + '_all' });
    const r = { rounds: 2, seconds: 4 };
    for (const t of [1, 2, 3, 5]) { await ab(`hide everything under ${t} px`, hide(`px(r) < ${t}f`), show, r); await call('eval', { code: hide(`px(r) < ${t}f`) }); await call('shot', { name: `${s}_${t}px` }); await call('eval', { code: show }); }
    const person = 'r is SkinnedMeshRenderer && !r.GetComponent<Cloth>()';
    await ab('hide people (all)', hide(person), show, r);
    await ab('hide people under 5 px', hide(`${person} && px(r) < 5f`), show, r);
    await ab('people in LOD groups (3 px)', `var made = new List<LODGroup>(); foreach (var c in Object.FindObjectsOfType<PsychoticLab.CharacterCustomizer>()) { if (c.GetComponentInParent<LODGroup>()) continue; var g = c.gameObject.AddComponent<LODGroup>(); g.SetLODs(new[] { new LOD(3f / Screen.height / QualitySettings.lodBias, c.GetComponentsInChildren<Renderer>(true)) }); g.RecalculateBounds(); made.Add(g); } P.Vars["g"] = made; P.Result = made.Count + "";`, 'object o; if (P.Vars.TryGetValue("g", out o)) { foreach (var g in (List<LODGroup>)o) if (g) Object.Destroy(g); P.Vars.Remove("g"); }', r);
    await ab('people cast no shadow', `var l = Object.FindObjectsOfType<Renderer>().Where(r => ${person} && r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.On).ToList(); foreach (var r in l) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; P.Vars["s"] = l;`, 'object o; if (P.Vars.TryGetValue("s", out o)) { foreach (var r in (List<Renderer>)o) if (r) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On; P.Vars.Remove("s"); }', r);
  }
} catch (e) { console.log('FAILED', e.message.slice(0, 2500)); }
await quit();
