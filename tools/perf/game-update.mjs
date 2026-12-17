// A game update against the version before: settings, what is in the scenes, mod errors, frame times. node game-update.mjs variant [scene,...]
import fs from 'node:fs'; import { call, launch, quit } from './perf.mjs'; import { SCENES, row } from './survey.mjs'; import { TUNED } from './ab-mods.mjs'; import { ab } from './ab.mjs';
const [, , variant, scenes = 'goldrock_day,sea,dragon_day'] = process.argv; const mod = variant.startsWith('mod');
const run = await launch({ variant, ...TUNED }); console.log('#### ' + variant + ' ' + run.out);
try {
  await call('load', { slot: mod ? 3 : 2, raw: mod }, 300);
  console.log(await call('eval', { code: 'P.Result = Application.version + "; step " + Time.fixedDeltaTime + ", max step " + Time.maximumDeltaTime + ", solver " + Physics.defaultSolverIterations + "/" + Physics.defaultSolverVelocityIterations + ", auto sync " + Physics.autoSyncTransforms + ", quality " + QualitySettings.GetQualityLevel() + ", shadows " + QualitySettings.shadowDistance + " x" + QualitySettings.shadowCascades + " " + QualitySettings.shadowResolution + ", lod " + QualitySettings.lodBias + ", lights " + QualitySettings.pixelLightCount + ", aa " + QualitySettings.antiAliasing + ", far " + Camera.main.farClipPlane + ", player " + (Refs.charController ? Refs.charController.radius.ToString("0.00") : "");' }));
  for (const s of scenes.split(',')) {
    try { await call('eval', { code: SCENES[s] }, 300); } catch (e) { console.log(s + ' FAILED to set up: ' + e.message.slice(0, 200)); continue; }
    await call('eval', { code: 'yield return P.Seconds(60f);' }, 120);
    for (let i = 0; i < 3; i++) console.log(row(s, await call('measure', { seconds: 6 })));
    console.log(await call('eval', { code: 'var bs = Object.FindObjectsOfType<Rigidbody>(); var t = AccessTools.TypeByName("RigidbodySafetyMonitor"); int mon = t == null ? -1 : Object.FindObjectsOfType(t).Length; P.Result = "renderers " + Object.FindObjectsOfType<Renderer>().Length + " (seen " + Object.FindObjectsOfType<Renderer>().Count(r => r.isVisible) + "), colliders " + Object.FindObjectsOfType<Collider>().Length + ", lights " + Object.FindObjectsOfType<Light>().Length + ", scripts " + Object.FindObjectsOfType<MonoBehaviour>().Length + ", cameras " + Camera.allCamerasCount + "; bodies " + bs.Length + ", interpolated " + bs.Count(b => b.interpolation != RigidbodyInterpolation.None) + ", of those moving freely " + bs.Count(b => b.interpolation != RigidbodyInterpolation.None && !b.isKinematic) + ", awake " + bs.Count(b => !b.isKinematic && !b.IsSleeping()) + "; safety monitors " + mon;' }));
    if (/new/.test(variant)) await ab('items not interpolated, ' + s, 'var l = Object.FindObjectsOfType<ItemRigidbody>().Select(i => i.GetBody()).Where(b => b && b.interpolation != RigidbodyInterpolation.None).ToList(); foreach (var b in l) b.interpolation = RigidbodyInterpolation.None; P.Vars["ib"] = l;', 'object o; if (P.Vars.TryGetValue("ib", out o)) { foreach (var b in (List<Rigidbody>)o) if (b) b.interpolation = RigidbodyInterpolation.Interpolate; P.Vars.Remove("ib"); }', { rounds: 6, seconds: 5 });
  }
} catch (e) { console.log('FAILED', e.message.slice(0, 1200)); }
await quit();
const log = fs.readFileSync(run.out + '/Player.log', 'utf8').split('\n'); const n = {}; for (const l of log) if (/^\[(Error|Warning|Fatal)|Exception/.test(l)) { const k = l.trim().replace(/-?\d+(\.\d+)?/g, '#').slice(0, 170); n[k] = (n[k] || 0) + 1; }
console.log('log:\n' + Object.entries(n).sort((a, b) => b[1] - a[1]).map(([k, v]) => '  ' + v + ' x ' + k).join('\n'));
