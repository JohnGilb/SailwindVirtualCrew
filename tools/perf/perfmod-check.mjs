// Play checks of the performance mod: outlines, cleaning, spyglass. node perfmod-check.mjs [variant]; compare the shots with .harness/perf/diff.ps1
import { call, launch, quit } from './perf.mjs'; import { SCENES } from './survey.mjs'; import { TUNED } from './ab-mods.mjs';
const [, , variant = 'retail'] = process.argv; const mod = variant.startsWith('mod');
const T = 'HarmonyLib.AccessTools.TypeByName("SailwindPerformance.Plugin")';
const set = on => ['SkipIdleOutline', 'SkipPaintCamera', 'SkipUnderPixels'].map(n => `{ var e = HarmonyLib.AccessTools.Field(${T}, "${n}").GetValue(null); e.GetType().GetProperty("Value").SetValue(e, ${n === 'SkipUnderPixels' ? (on ? '2f' : '0f') : on}, null); }`).join(' ') + ' yield return P.Seconds(8f);';
console.log((await launch({ variant, ...TUNED })).out);
const shot = name => call('shot', { name });
try {
  await call('load', { slot: mod ? 3 : 2, raw: mod }, 300); await call('eval', { code: SCENES.sea }, 300);
  await call('eval', { code: 'var isl = Object.FindObjectsOfType<IslandHorizon>().First(i => i.islandIndex == 1).transform.position; GameState.lastBoat.GetComponent<Rigidbody>().isKinematic = true; P.Look(isl + Vector3.up * 12f); yield return P.Seconds(3f); Time.timeScale = 0f; P.Vars["fov"] = Camera.main.fieldOfView;' });
  for (const on of [false, true]) { await call('eval', { code: set(on) });
    console.log('zoomed', on, await call('eval', { code: 'var r = Object.FindObjectsOfType<Renderer>(); int a = r.Count(x => x.isVisible); foreach (var m in Camera.main.GetComponents<MonoBehaviour>()) { } Camera.main.fieldOfView = 3f; Camera.main.transform.position += Vector3.up * 14f; yield return new WaitForEndOfFrame(); yield return null; P.Result = "visible before " + a + ", zoomed " + r.Count(x => x && x.isVisible) + ", fov " + Camera.main.fieldOfView;' }));
    await shot((on ? 'on' : 'off') + '_zoom'); await call('eval', { code: 'Camera.main.fieldOfView = (float)P.Vars["fov"]; Camera.main.transform.position -= Vector3.up * 14f; yield return null;' }); }
  await call('eval', { code: 'Time.timeScale = 1f;' }); await call('eval', { code: SCENES.goldrock_day }, 300);
  await call('eval', { code: 'Time.timeScale = 0f;' });
  const items = 'var cam = Camera.main; var l = Object.FindObjectsOfType<MeshRenderer>().Where(i => { var v = cam.WorldToViewportPoint(i.bounds.center); return i.isVisible && !i.GetComponentInParent<GoPointerButton>() && i.bounds.size.magnitude < 12f && v.z > 1f && v.z < 60f && v.x > 0.1f && v.x < 0.9f && v.y > 0.1f && v.y < 0.9f; }).OrderBy(i => i.name).ThenBy(i => Vector3.Distance(i.bounds.center, cam.transform.position)).Take(12).ToList();';
  for (const on of [false, true]) {
    const p = on ? 'on' : 'off'; await call('eval', { code: set(on) }); await shot(p + '_plain');
    console.log(p, 'outlined', await call('eval', { code: items + ' var os = new List<cakeslice.Outline>(); foreach (var i in l) { var o = i.GetComponent<cakeslice.Outline>(); if (!o) o = i.gameObject.AddComponent<cakeslice.Outline>(); o.enabled = true; os.Add(o); } P.Vars["os"] = os; yield return null; yield return null; P.Result = os.Count + " items, effects " + Object.FindObjectsOfType<cakeslice.OutlineEffect>().Length;' }));
    await shot(p + '_outlined');
    await call('eval', { code: 'foreach (var o in (List<cakeslice.Outline>)P.Vars["os"]) if (o) o.enabled = false; yield return null; yield return null;' }); await shot(p + '_after');
    console.log(p, 'painting:', await call('eval', { code: `var c = Object.FindObjectsOfType<CleanableObject>().OrderBy(x => x.name).ThenBy(x => x.transform.position.sqrMagnitude).First(); var dirt = new Texture2D(128, 128, TextureFormat.ARGB32, false); var px = new Color32[128 * 128]; for (int i = 0; i < px.Length; i++) px[i] = new Color32((byte)(i % 251), 90, 60, 200); dirt.SetPixels32(px); dirt.Apply(); c.ApplyNewDirtTexture(dirt);
      Func<Texture, long> hash = t => { var rt = RenderTexture.GetTemporary(128, 128); Graphics.Blit(t, rt); RenderTexture.active = rt; var x = new Texture2D(128, 128); x.ReadPixels(new Rect(0, 0, 128, 128), 0, 0); RenderTexture.active = null; RenderTexture.ReleaseTemporary(rt); long h = 17; foreach (var b in x.GetPixels32()) h = h * 31 + b.r + b.g * 256 + b.b * 65536 + b.a * 16777216L; return h; };
      long a = hash(c.GetCurrentDirtTex()); for (int i = 0; i < 4; i++) { MasterPainter.instance.PaintObject(c, new Vector2(0.3f + 0.1f * i, 0.5f), null); yield return null; } P.Result = c.name + " before " + a + " after " + hash(c.GetCurrentDirtTex()) + ", paint camera on " + MasterPainter.instance.GetComponent<Camera>().enabled;` }));
  }
} catch (e) { console.log('FAILED', e.message.slice(0, 2500)); }
await quit();
