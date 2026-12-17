// What stands between the modded game and 144 fps: each suspect off alone, then removed one on top of another. node gap.mjs [modretail|retail] [scene,...]
import { call } from './perf.mjs'; import { ab } from './ab.mjs'; import { row } from './survey.mjs'; import { inScenes, TUNED } from './ab-mods.mjs'; import { launch, quit } from './perf.mjs'; import { SCENES } from './survey.mjs';
const [, , variant = 'modretail', scenes = 'sea,goldrock_day'] = process.argv; const mod = variant.startsWith('mod');
const asm = 'Func<Component, string> asm = c => c.GetType().Assembly.GetName().Name; Func<string, bool> game = n => n.StartsWith("Assembly-CSharp") || n.StartsWith("Unity") || n.StartsWith("Oculus") || n.StartsWith("Crest") || n == "PerfProbe" || n.StartsWith("snippet") || n.StartsWith("BepInEx"); ';
const MB = 'Object.FindObjectsOfType<MonoBehaviour>().Where(x => x.enabled)';
const isBody = '(!r.GetComponent<Cloth>() && (r.name.StartsWith("Chr_") || r.name.StartsWith("VC_") || r.GetComponentInParent<Animator>()))';
const ours = 'r.GetComponentsInParent<MonoBehaviour>(true).Any(m => asm(m).StartsWith("SailwindVirtualCrew") || asm(m).StartsWith("SailwindPlayerModel")) || r.name.StartsWith("VC_")';
const skins = f => asm + `var l = Object.FindObjectsOfType<SkinnedMeshRenderer>().Where(r => r.enabled && ${isBody} && (${f})).Cast<Component>().ToList();`;
const beh = f => asm + `var l = ${f}.Cast<Component>().ToList();`;
const tests = {
  'people: game and other': skins(`!(${ours})`), 'people: VirtualCrew, PlayerModel': skins(ours),
  'mod scripts: VirtualCrew': beh(`${MB}.Where(x => asm(x) == "SailwindVirtualCrew")`),
  'mod scripts: all others': beh(`${MB}.Where(x => !game(asm(x)) && !asm(x).StartsWith("SailwindVirtualCrew") && asm(x) != "SailwindPerformance" && asm(x) != "PerfProbe")`),
  'shop and item scripts': beh(`${MB}.Where(x => x is ShipItem || x is ItemRigidbody || x is PickupableItemCollisionChecker || x is SimpleFloatingObject)`),
  'ropes': beh('Object.FindObjectsOfType<RopeEffect>().Where(x => x.enabled)'),
  'lamps': beh('Object.FindObjectsOfType<Light>().Where(x => x.enabled && x.type != LightType.Directional)'),
  'terrains over 3 km': beh('Object.FindObjectsOfType<Terrain>().Where(x => x.enabled && Vector3.Distance(x.transform.position, Camera.main.transform.position) > 3000f)'),
  'particles': beh('Object.FindObjectsOfType<ParticleSystemRenderer>().Where(x => x.enabled)'),
  'cloth': beh('Object.FindObjectsOfType<Cloth>().Where(x => x.enabled)'),
  'audio sources': beh('Object.FindObjectsOfType<AudioSource>().Where(x => x.enabled)'),
};
const SET = v => `foreach (var c in l) { if (!c) continue; var b = c as Behaviour; var r = c as Renderer; var k = c as Cloth; if (b) b.enabled = ${v}; else if (r) r.enabled = ${v}; else if (k) k.enabled = ${v}; }`;
const OFF = sel => sel + ' P.Vars["l"] = l; ' + SET('false') + ' P.Result = l.Count;';
const ON = 'object o; if (P.Vars.TryGetValue("l", out o)) { var l = (List<Component>)o; ' + SET('true') + ' P.Vars.Remove("l"); }';
const loop = m => '    ' + Object.entries(m.loop).slice(0, 9).map(([k, v]) => k.split('.')[1] + ' ' + v).join(', ');
console.log((await launch({ variant, ...TUNED })).out);
try {
  await call('load', { slot: mod ? 3 : 2, raw: mod }, 300);
  for (const s of scenes.split(',')) {
    await call('eval', { code: SCENES[s] }, 300); await call('eval', { code: 'yield return P.Seconds(25f);' });
    let m = await call('measure', { seconds: 8 }); console.log('\n' + row(variant + ' ' + s, m)); console.log(loop(m));
    console.log(await call('eval', { code: asm + `var v = Object.FindObjectsOfType<Renderer>().Where(r => r.enabled && r.isVisible).ToList(); var k = Object.FindObjectsOfType<SkinnedMeshRenderer>().Where(r => r.enabled && ${isBody}).ToList(); P.Result = "visible renderers " + v.Count + ", body parts " + k.Count + " visible " + k.Count(r => r.isVisible) + ", ours " + k.Count(r => ${ours}) + " visible " + k.Count(r => r.isVisible && (${ours})) + "; scripts " + ${MB}.Count() + ": " + string.Join(", ", ${MB}.GroupBy(x => asm(x)).OrderByDescending(g => g.Count()).Take(8).Select(g => g.Key + "=" + g.Count()).ToArray());` }));
    if (mod || s === 'goldrock_day') for (const [n, sel] of Object.entries(tests)) if (!n.startsWith('mod scripts')) await ab(n, OFF(sel), ON, { rounds: 3, seconds: 3 });
    console.log('-- one on top of another, not put back');
    for (const [n, sel] of Object.entries(tests)) {
      const c = await call('eval', { code: OFF(sel) + ' yield return P.Seconds(2f);' }, 120); const b = m; m = await call('measure', { seconds: 6 });
      console.log(`${('- ' + n).padEnd(38)} ${String(c).padStart(5)} off  ${m.meanMs} ms ${m.fps} fps  step ${(b.meanMs - m.meanMs).toFixed(2)}`);
    }
    console.log(loop(m));
    if (scenes.includes(',')) { await quit(); if (s !== scenes.split(',').at(-1)) { await launch({ variant, ...TUNED }); await call('load', { slot: mod ? 3 : 2, raw: mod }, 300); } }
  }
} catch (e) { console.log('FAILED', e.message.slice(0, 2500)); }
await quit();
