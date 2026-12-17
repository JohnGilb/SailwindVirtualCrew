// Runs a mod's old and new DLL on the same game state and compares what they do. node same-results.mjs  (new DLLs in modretail, old in .harness/perf/old-mods)
import path from 'path'; import { call } from './perf.mjs'; import { inScenes, TUNED } from './ab-mods.mjs'; import { ROOT } from './perf.mjs';
const old = m => path.join(ROOT, 'old-mods', m + '.dll').replace(/\\/g, '/');
await inScenes({ variant: 'modretail', ...TUNED }, ['sea'], async () => {
  console.log(await call('eval', { code: `
var oldA = System.Reflection.Assembly.Load(System.IO.File.ReadAllBytes("${old('PhysicsTuning-renamed')}")); var newT = HarmonyLib.AccessTools.TypeByName("PhysicsTuning.SailPhysicsTuning"); var oldT = oldA.GetTypes().FirstOrDefault(x => HarmonyLib.AccessTools.Method(x, "PrefixApplyForce") != null);
if (newT == oldT) throw new Exception("same assembly");
var oldM = HarmonyLib.AccessTools.Method(oldT, "PrefixApplyForce"); var newM = HarmonyLib.AccessTools.Method(newT, "PrefixApplyForce");
var F = HarmonyLib.AccessTools.Field(typeof(Sail), "unamplifiedForwardForce"); var S = HarmonyLib.AccessTools.Field(typeof(Sail), "unamplifiedSidewayForce");
int n = 0, bonus = 0, differ = 0; float worst = 0f; var wind0 = Wind.currentWind; var seen = new HashSet<string>();
var body = GameState.lastBoat.GetComponent<Rigidbody>();
foreach (var c in Object.FindObjectsOfType<GPButtonRopeWinch>()) if (c.rope && c.GetComponentInParent<Rigidbody>() == body) c.rope.currentLength = 1f;
for (int a = 0; a < 360; a += 20) {
  float end = Time.realtimeSinceStartup + 1.5f; while (Time.realtimeSinceStartup < end) { Wind.currentWind = Quaternion.Euler(0f, a, 0f) * Vector3.forward * 9f; yield return new WaitForFixedUpdate(); }
  foreach (var s in Object.FindObjectsOfType<Sail>()) {
    if (!s.shipRigidbody) continue; float f0 = (float)F.GetValue(s), s0 = (float)S.GetValue(s); var r = new float[4];
    for (int k = 0; k < 2; k++) { F.SetValue(s, 1000f); S.SetValue(s, 500f); (k == 0 ? oldM : newM).Invoke(null, new object[] { s }); r[k * 2] = (float)F.GetValue(s); r[k * 2 + 1] = (float)S.GetValue(s); }
    F.SetValue(s, f0); S.SetValue(s, s0); n++; if (r[0] > 1000f) { bonus++; seen.Add(s.name); } float d = Mathf.Abs(r[0] - r[2]) + Mathf.Abs(r[1] - r[3]); worst = Mathf.Max(worst, d); if (d > 0.001f) differ++;
  } }
Wind.currentWind = wind0; P.Result = "PhysicsTuning: " + n + " sail checks, " + bonus + " with a slot bonus, " + differ + " differ, worst " + worst + " | " + string.Join(", ", seen.ToArray());` }, 200));
  console.log(await call('eval', { code: `
var t = HarmonyLib.AccessTools.TypeByName("KiteCannon") ?? HarmonyLib.AccessTools.AllTypes().First(x => x.Name == "KiteCannon"); var patch = HarmonyLib.AccessTools.AllTypes().First(x => x.Name == "GPButtonRopeWinch_Update_Patch");
var d = (Dictionary<int, bool>)HarmonyLib.AccessTools.Field(patch, "OnCannon").GetValue(null); int n = 0, on = 0, wrong = 0;
foreach (var w in Object.FindObjectsOfType<GPButtonRopeWinch>()) { bool v; if (!d.TryGetValue(w.GetInstanceID(), out v)) continue; n++; bool real = w.GetComponentInParent(t) != null; if (real) on++; if (real != v) wrong++; }
P.Result = "KiteMod: " + n + " winches known, " + on + " on cannons, " + wrong + " wrong, cannons in the world " + Object.FindObjectsOfType(t).Length;` }));
});
