// Watches the frame time at sea for the unexplained rise, then tests the suspects. node rise.mjs [minutes]
import { call } from './perf.mjs'; import { ab } from './ab.mjs'; import { inScenes, TUNED } from './ab-mods.mjs';
const state = `var ls = Object.FindObjectsOfType<Light>().Where(l => l.enabled && l.type != LightType.Directional).ToList(); var cam = Camera.main.transform.position;
var sk = Object.FindObjectsOfType<SkinnedMeshRenderer>(); var cl = Object.FindObjectsOfType<Cloth>();
P.Result = "hour " + Sun.sun.localTime.ToString("0.00") + " lamps " + ls.Count + " shadowed " + ls.Count(l => l.shadows != LightShadows.None) + " near " + ls.Count(l => l.shadows != LightShadows.None && Vector3.Distance(l.transform.position, cam) < 60f)
 + " | skinned visible " + sk.Count(x => x.isVisible) + " | cloth on " + cl.Count(c => c.enabled) + " visible " + cl.Count(c => c.GetComponent<SkinnedMeshRenderer>().isVisible) + " verts " + cl.Sum(c => c.vertices.Length) + " | wind " + Wind.currentWind.magnitude.ToString("0.0")
 + " | settings lantern shadows " + Settings.lanternShadows + " street " + Settings.streetlightQuality + " | particles " + Object.FindObjectsOfType<ParticleSystem>().Count(p => p.isPlaying) + " bodies awake " + Object.FindObjectsOfType<Rigidbody>().Count(r => !r.IsSleeping());`;
const on = k => `object o; if (P.Vars.TryGetValue("${k}", out o)) { ((Action)o)(); P.Vars.Remove("${k}"); }`;
const tests = async r => {
  await ab('lamp shadows off', 'var b = Settings.lanternShadows; var q = Settings.streetlightQuality; Settings.lanternShadows = false; Settings.streetlightQuality = Math.Min(1, q); P.Vars["a"] = (Action)(() => { Settings.lanternShadows = b; Settings.streetlightQuality = q; });', on('a'), r);
  await ab('lamps off', 'var l = Object.FindObjectsOfType<Light>().Where(x => x.enabled && x.type != LightType.Directional).ToList(); foreach (var x in l) x.enabled = false; P.Vars["a"] = (Action)(() => { foreach (var x in l) if (x) x.enabled = true; });', on('a'), r);
  await ab('cloth off', 'var l = Object.FindObjectsOfType<Cloth>().Where(x => x.enabled).ToList(); foreach (var x in l) x.enabled = false; P.Vars["a"] = (Action)(() => { foreach (var x in l) if (x) x.enabled = true; });', on('a'), r);
  await ab('people hidden', 'var l = Object.FindObjectsOfType<SkinnedMeshRenderer>().Where(x => x.enabled && !x.GetComponent<Cloth>()).ToList(); foreach (var x in l) x.enabled = false; P.Vars["a"] = (Action)(() => { foreach (var x in l) if (x) x.enabled = true; });', on('a'), r);
  await ab('cloth meshes hidden', 'var l = Object.FindObjectsOfType<Cloth>().Select(x => x.GetComponent<SkinnedMeshRenderer>()).Where(x => x.enabled).ToList(); foreach (var x in l) x.enabled = false; P.Vars["a"] = (Action)(() => { foreach (var x in l) if (x) x.enabled = true; });', on('a'), r);
};
await inScenes({ variant: 'modretail', ...TUNED }, ['sea'], async () => {
  let first = 0;
  for (let i = 0; i < (Number(process.argv[2]) || 9) * 3; i++) {
    const m = await call('measure', { seconds: 6 }); first = first || m.meanMs;
    console.log(String(i).padStart(3), m.meanMs, 'ms', await call('eval', { code: state }));
    if (m.meanMs > first + 2.5 && i > 1) { console.log('ROSE'); break; }
    await call('eval', { code: 'yield return P.Seconds(12f);' });
  }
  await tests({ rounds: 2, seconds: 4 });
  console.log(await call('eval', { code: state }));
});
