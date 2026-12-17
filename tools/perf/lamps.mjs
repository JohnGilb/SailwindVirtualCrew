// Which lamps are lit by day, and what each kind costs. node lamps.mjs [variant] [scene]
import { call, launch, quit } from './perf.mjs'; import { ab } from './ab.mjs'; import { SCENES } from './survey.mjs'; import { TUNED } from './ab-mods.mjs';
const [, , variant = 'modretail', scenes = 'goldrock_day,goldrock_night'] = process.argv; const mod = variant.startsWith('mod');
console.log((await launch({ variant, ...TUNED })).out);
const lit = 'Object.FindObjectsOfType<Light>().Where(x => x.enabled && x.type != LightType.Directional)';
const off = sel => `var l = ${lit}.Where(x => ${sel}).ToList(); foreach (var x in l) x.enabled = false; P.Vars["a"] = (Action)(() => { foreach (var x in l) if (x) x.enabled = true; }); P.Result = l.Count + "";`;
const set = (sel, change, back) => `var l = ${lit}.Where(x => ${sel}).ToDictionary(x => x, x => new { x.shadows, x.renderMode, x.shadowResolution }); foreach (var x in l.Keys) { ${change} } P.Vars["a"] = (Action)(() => { foreach (var k in l) if (k.Key) { var x = k.Key; var v = k.Value; ${back} } });`;
const on = 'object o; if (P.Vars.TryGetValue("a", out o)) { ((Action)o)(); P.Vars.Remove("a"); }';
try {
  await call('load', { slot: mod ? 3 : 2, raw: mod }, 300);
  for (const s of scenes.split(',')) {
    await call('eval', { code: SCENES[s] }, 300); console.log('==', s);
    console.log(await call('eval', { code: `var cam = Camera.main.transform.position; P.Result = "pixelLights " + QualitySettings.pixelLightCount + "\\n" + string.Join("\\n", ${lit}.OrderBy(x => Vector3.Distance(x.transform.position, cam)).Take(70).Select(x => (int)Vector3.Distance(x.transform.position, cam) + " m  " + (x.transform.parent ? x.transform.parent.name : "") + "/" + x.name + " " + x.type + " range " + x.range.ToString("0") + " int " + x.intensity.ToString("0.00") + " " + x.renderMode + " " + x.shadows + " item=" + (x.GetComponentInParent<ShipItemLight>() ? "sold " + x.GetComponentInParent<ShipItemLight>().sold : "-")).ToArray());` }));
    const r = { rounds: 2, seconds: 4 };
    await ab('all lamps off', off('true'), on, r);
    await ab('lamps in shops off', off('x.GetComponentInParent<ShipItemLight>() && !x.GetComponentInParent<ShipItemLight>().sold'), on, r);
    await ab('owned lamps off', off('x.GetComponentInParent<ShipItemLight>() && x.GetComponentInParent<ShipItemLight>().sold'), on, r);
    await ab('other lamps off', off('!x.GetComponentInParent<ShipItemLight>()'), on, r);
    await ab('lamp shadows off', set('x.shadows != LightShadows.None', 'x.shadows = LightShadows.None;', 'x.shadows = v.shadows;'), on, r);
    await ab('lamps all per vertex', set('true', 'x.renderMode = LightRenderMode.ForceVertex;', 'x.renderMode = v.renderMode;'), on, r);
    await ab('lamps over 60 m off', off('Vector3.Distance(x.transform.position, Camera.main.transform.position) > 60f'), on, r);
  }
} catch (e) { console.log('FAILED', e.message.slice(0, 2500)); }
await quit();
