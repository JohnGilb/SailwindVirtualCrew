// Who owns the tiny things drawn at sea, and whether LOD groups can skip them. node who.mjs [variant]
import { call, launch, quit } from './perf.mjs'; import { ab } from './ab.mjs'; import { SCENES } from './survey.mjs'; import { TUNED } from './ab-mods.mjs';
const [, , variant = 'retail'] = process.argv; const mod = variant.startsWith('mod');
const look = 'var isl = Object.FindObjectsOfType<IslandHorizon>().First(i => i.islandIndex == 1).transform.position; GameState.lastBoat.GetComponent<Rigidbody>().isKinematic = true; P.Look(isl + Vector3.up * 5f); yield return P.Seconds(3f);';
const px = 'var cam = Camera.main; float k = cam.pixelHeight / (2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad)); var eye = cam.transform.position; Func<Renderer, float> px = r => k * r.bounds.size.magnitude / Mathf.Max(0.1f, Vector3.Distance(r.bounds.center, eye)); ';
const make = sel => `var made = new List<LODGroup>(); var taken = new HashSet<Renderer>(Object.FindObjectsOfType<LODGroup>().SelectMany(g => g.GetLODs()).SelectMany(l => l.renderers)); foreach (var r in Object.FindObjectsOfType<Renderer>()) { if (!r.enabled || taken.Contains(r) || r.GetComponent<LODGroup>() || !(${sel})) continue; var g = r.gameObject.AddComponent<LODGroup>(); g.SetLODs(new[] { new LOD(2f / Screen.height * QualitySettings.lodBias, new[] { r }) }); g.RecalculateBounds(); made.Add(g); } P.Vars["g"] = made; P.Result = made.Count + "";`;
const drop = 'object o; if (P.Vars.TryGetValue("g", out o)) { foreach (var g in (List<LODGroup>)o) if (g) Object.DestroyImmediate(g); P.Vars.Remove("g"); }';
console.log((await launch({ variant, ...TUNED })).out);
try {
  await call('load', { slot: mod ? 3 : 2, raw: mod }, 300); await call('eval', { code: SCENES.sea }, 300); await call('eval', { code: look });
  console.log(await call('eval', { code: px + `Func<Transform, string> path = t => { var n = new List<string>(); for (; t; t = t.parent) n.Insert(0, t.name); return string.Join("/", n.Take(3).ToArray()); };
    var v = Object.FindObjectsOfType<Renderer>().Where(r => r.enabled && r.isVisible && px(r) < 2f).ToList();
    P.Result = "existing lod groups " + Object.FindObjectsOfType<LODGroup>().Length + "\\n" + string.Join("\\n", v.GroupBy(r => r.gameObject.scene.name + " | " + r.GetType().Name + " | static " + r.gameObject.isStatic + " batched " + r.isPartOfStaticBatch + " | " + path(r.transform)).OrderByDescending(g => g.Count()).Take(45).Select(g => g.Count() + "  " + g.Key + "  ~" + (int)Vector3.Distance(g.First().bounds.center, eye) + " m").ToArray());` }));
  const r = { rounds: 2, seconds: 4 };
  const isl = 'r.gameObject.scene.name != "the ocean"';
  await ab('LOD: island meshes', make(`${isl} && r is MeshRenderer`), drop, r);
  await ab('LOD: island skinned', make(`${isl} && r is SkinnedMeshRenderer`), drop, r);
  await ab('LOD: island meshes + skinned', make(`${isl} && !(r is ParticleSystemRenderer)`), drop, r);
  await ab('LOD: all but particles', make('!(r is ParticleSystemRenderer)'), drop, r);
  await ab('hide: particles under 2 px', px + 'var l = Object.FindObjectsOfType<ParticleSystemRenderer>().Where(r => r.enabled && px(r) < 2f).ToList(); foreach (var r in l) r.enabled = false; P.Vars["p"] = l;', 'object o; if (P.Vars.TryGetValue("p", out o)) { foreach (var r in (List<ParticleSystemRenderer>)o) if (r) r.enabled = true; P.Vars.Remove("p"); }', r);
  await call('eval', { code: 'P.Vars["ts"] = Time.timeScale; Time.timeScale = 0f;' });
  await call('shot', { name: 'frozen_a' }); await call('shot', { name: 'frozen_b' });
  await call('eval', { code: make('!(r is ParticleSystemRenderer)') }); await call('shot', { name: 'frozen_lod' });
  await call('eval', { code: drop + ' Time.timeScale = (float)P.Vars["ts"];' });
} catch (e) { console.log('FAILED', e.message.slice(0, 2500)); }
await quit();
