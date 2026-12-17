// Upper limits: switch whole groups of objects off and see what that would save. node limits.mjs [retail|modretail] [scene,...]
import { call, launch, quit } from './perf.mjs'; import { ab } from './ab.mjs'; import { SCENES } from './survey.mjs'; import { TUNED } from './ab-mods.mjs';
const [, , variant = 'modretail', scenes = 'sea,goldrock_day'] = process.argv; const mod = variant.startsWith('mod');
const B = n => `Object.FindObjectsOfType<${n}>().Where(x => x.enabled)`;
const tests = {
  'shop items (ItemRigidbody, unsold)': `${B('ItemRigidbody')}.Where(x => x.GetShipItem() && !x.GetShipItem().sold).Cast<Behaviour>()`,
  'all ItemRigidbody': `${B('ItemRigidbody')}.Cast<Behaviour>()`,
  'far terrains (> 3 km)': `Object.FindObjectsOfType<Terrain>().Where(x => x.enabled && Vector3.Distance(x.transform.position, Camera.main.transform.position) > 3000f).Cast<Behaviour>()`,
  'ropes': `${B('RopeEffect')}.Cast<Behaviour>()`,
  'rope winches': `${B('GPButtonRopeWinch')}.Cast<Behaviour>()`,
  'crate inventories': `${B('CrateInventory')}.Cast<Behaviour>()`,
  'animators': `${B('Animator')}.Cast<Behaviour>()`,
  'lamps': `Object.FindObjectsOfType<Light>().Where(x => x.enabled && x.type != LightType.Directional).Cast<Behaviour>()`,
  'shop spawners': `${B('ShopItemSpawner')}.Cast<Behaviour>()`,
  'SimpleFloatingObject': `${B('SimpleFloatingObject')}.Cast<Behaviour>()`,
  'audio sources': `Object.FindObjectsOfType<AudioSource>().Where(x => x.enabled).Cast<Behaviour>()`,
};
const ON = 'object o; if (P.Vars.TryGetValue("l", out o)) { foreach (var x in (List<Behaviour>)o) if (x) x.enabled = true; P.Vars.Remove("l"); }';
const RON = ON.replace('List<Behaviour>', 'List<Renderer>');
console.log((await launch({ variant, ...TUNED })).out);
try {
  await call('load', { slot: mod ? 3 : 2, raw: mod }, 300);
  for (const s of scenes.split(',')) {
    await call('eval', { code: SCENES[s] }, 300); console.log('==', s);
    console.log(await call('eval', { code: 'var k = Object.FindObjectsOfType<SkinnedMeshRenderer>(); P.Result = "skinned " + k.Length + " visible " + k.Count(x => x.isVisible) + " updateWhenOffscreen " + k.Count(x => x.updateWhenOffscreen) + "; by root: " + string.Join(", ", k.GroupBy(x => x.transform.root.name + "/" + x.name).OrderByDescending(g => g.Count()).Take(12).Select(g => g.Key + "=" + g.Count()).ToArray()) + "\\nterrains " + string.Join(", ", Object.FindObjectsOfType<Terrain>().GroupBy(x => x.name).Select(g => g.Key + "=" + g.Count() + "@" + (int)g.Min(t => Vector3.Distance(t.transform.position, Camera.main.transform.position))).Take(60).ToArray()) + "\\nparticles " + Object.FindObjectsOfType<ParticleSystem>().Length + " animators " + Object.FindObjectsOfType<Animator>().GroupBy(a => a.cullingMode).Select(g => g.Key + "=" + g.Count()).Aggregate("", (a, b) => a + " " + b);' }));
    const r = { rounds: 2, seconds: 3 };
    for (const [n, sel] of Object.entries(tests)) await ab(n, `var l = (${sel}).ToList(); P.Vars["l"] = l; foreach (var x in l) x.enabled = false;`, ON, r);
    await ab('skinned: no update offscreen', 'var l = Object.FindObjectsOfType<SkinnedMeshRenderer>().Where(x => x.updateWhenOffscreen).ToList(); P.Vars["u"] = l; foreach (var x in l) x.updateWhenOffscreen = false;', 'object o; if (P.Vars.TryGetValue("u", out o)) { foreach (var x in (List<SkinnedMeshRenderer>)o) if (x) x.updateWhenOffscreen = true; P.Vars.Remove("u"); }', r);
    await ab('skinned: all off', 'var l = Object.FindObjectsOfType<SkinnedMeshRenderer>().Where(x => x.enabled).Cast<Renderer>().ToList(); P.Vars["l"] = l; foreach (var x in l) x.enabled = false;', RON, r);
    await ab('skinned: unseen off', 'var l = Object.FindObjectsOfType<SkinnedMeshRenderer>().Where(x => x.enabled && !x.isVisible).Cast<Renderer>().ToList(); P.Vars["l"] = l; foreach (var x in l) x.enabled = false;', RON, r);
    await ab('unseen renderers off', 'var l = Object.FindObjectsOfType<Renderer>().Where(x => x.enabled && !x.isVisible).ToList(); P.Vars["l"] = l; foreach (var x in l) x.enabled = false;', RON, r);
  }
} catch (e) { console.log('FAILED', e.message.slice(0, 2500)); }
await quit();
