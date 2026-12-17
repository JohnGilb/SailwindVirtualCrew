// What is still drawn under 2 px with the performance mod on, and what the mod's bookkeeping costs. node left.mjs [variant] [scene]
import { call, launch, quit } from './perf.mjs'; import { SCENES } from './survey.mjs'; import { TUNED } from './ab-mods.mjs'; import { ab } from './ab.mjs';
const [, , variant = 'retail', s = 'goldrock_day'] = process.argv; const mod = variant.startsWith('mod');
const px = 'var cam = Camera.main; float k = cam.pixelHeight / (2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad)); var eye = cam.transform.position; Func<Renderer, float> px = r => k * r.bounds.size.magnitude / Mathf.Max(0.1f, Vector3.Distance(r.bounds.center, eye)); ';
console.log((await launch({ variant, ...TUNED })).out);
try {
  await call('load', { slot: mod ? 3 : 2, raw: mod }, 300); await call('eval', { code: SCENES[s] }, 300); await call('eval', { code: 'yield return P.Seconds(30f);' });
  const who = px + `Func<Transform, string> path = t => { var n = new List<string>(); for (; t; t = t.parent) n.Insert(0, t.name); return string.Join("/", n.Take(4).ToArray()); };
    var all = Object.FindObjectsOfType<Renderer>().Where(r => r.enabled && r.isVisible).ToList(); var v = all.Where(r => px(r) < 2f).ToList(); var gs = Object.FindObjectsOfType<LODGroup>();
    P.Result = "visible " + all.Count + ", under 2 px " + v.Count + ", groups " + gs.Length + " on " + gs.Count(g => g.enabled) + "\\n" + string.Join("\\n", v.GroupBy(r => r.GetType().Name + " lod " + (r.GetComponentInParent<LODGroup>() ? (r.GetComponentInParent<LODGroup>().enabled ? "on" : "off") : "none") + " | " + path(r.transform)).OrderByDescending(g => g.Count()).Take(30).Select(g => g.Count() + "  " + g.Key + "  ~" + (int)Vector3.Distance(g.First().bounds.center, eye) + " m, size " + g.First().bounds.size.magnitude.ToString("0.000")).ToArray());`;
  console.log(await call('eval', { code: who }));
  const T = 'HarmonyLib.AccessTools.TypeByName("SailwindPerformance.TinyThings")';
  console.log(await call('eval', { code: `var m = HarmonyLib.AccessTools.Method(${T}, "Update"); var walk = (Stack<Transform>)HarmonyLib.AccessTools.Field(${T}, "Walk").GetValue(null); double a = 0, b = 0; int na = 0, nb = 0; var w = new System.Diagnostics.Stopwatch(); for (int i = 0; i < 1500; i++) { bool busy = walk.Count > 0; w.Reset(); w.Start(); m.Invoke(null, null); w.Stop(); if (busy) { a += w.Elapsed.TotalMilliseconds; na++; } else { b += w.Elapsed.TotalMilliseconds; nb++; } yield return null; } P.Result = "Update ms walking " + (a / Math.Max(1, na)).ToString("0.000") + " x" + na + ", resting " + (b / Math.Max(1, nb)).ToString("0.000") + " x" + nb;` }));
  const r = { rounds: 3, seconds: 4 };
  await ab('hide what is left under 2 px', px + 'var l = Object.FindObjectsOfType<Renderer>().Where(r => r.enabled && r.isVisible && px(r) < 2f).ToList(); foreach (var r in l) r.enabled = false; P.Vars["l"] = l;', 'object o; if (P.Vars.TryGetValue("l", out o)) { foreach (var r in (List<Renderer>)o) if (r) r.enabled = true; P.Vars.Remove("l"); }', r);
  await ab('all groups resting', 'var l = Object.FindObjectsOfType<LODGroup>().Where(g => g.enabled).ToList(); foreach (var g in l) g.enabled = false; P.Vars["l"] = l;', 'object o; if (P.Vars.TryGetValue("l", out o)) { foreach (var r in (List<LODGroup>)o) if (r) r.enabled = true; P.Vars.Remove("l"); }', r);
} catch (e) { console.log('FAILED', e.message.slice(0, 2500)); }
await quit();
