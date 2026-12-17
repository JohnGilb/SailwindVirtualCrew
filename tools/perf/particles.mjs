// What idle particle systems cost. node particles.mjs [variant] [scene,...]
import { call, launch, quit } from './perf.mjs'; import { ab } from './ab.mjs'; import { SCENES } from './survey.mjs'; import { TUNED } from './ab-mods.mjs';
const [, , variant = 'retail', scenes = 'sea,goldrock_day'] = process.argv; const mod = variant.startsWith('mod');
console.log((await launch({ variant, ...TUNED })).out);
const on = 'object o; if (P.Vars.TryGetValue("a", out o)) { ((Action)o)(); P.Vars.Remove("a"); }';
const off = sel => `var l = Object.FindObjectsOfType<ParticleSystem>().Where(p => p.isPlaying && (${sel})).ToList(); foreach (var p in l) p.Pause(false); P.Vars["a"] = (Action)(() => { foreach (var p in l) if (p) p.Play(false); }); P.Result = l.Count + "";`;
const hide = sel => `var l = Object.FindObjectsOfType<ParticleSystem>().Where(p => ${sel}).Select(p => p.GetComponent<ParticleSystemRenderer>()).Where(r => r.enabled).ToList(); foreach (var r in l) r.enabled = false; P.Vars["a"] = (Action)(() => { foreach (var r in l) if (r) r.enabled = true; }); P.Result = l.Count + "";`;
try {
  await call('load', { slot: mod ? 3 : 2, raw: mod }, 300);
  for (const s of scenes.split(',')) {
    await call('eval', { code: SCENES[s] }, 300); console.log('==', s);
    console.log(await call('eval', { code: `var l = Object.FindObjectsOfType<ParticleSystem>().ToList(); P.Result = l.Count + " systems, playing " + l.Count(p => p.isPlaying) + ", empty " + l.Count(p => p.isPlaying && p.particleCount == 0) + ", emission off " + l.Count(p => p.isPlaying && !p.emission.enabled) + "\\n" + string.Join("\\n", l.Where(p => p.isPlaying && p.particleCount == 0).GroupBy(p => (p.GetComponentInParent<ShipItem>() ? p.GetComponentInParent<ShipItem>().name : p.transform.root.name) + "/" + p.name + " emission " + p.emission.enabled + " rate " + p.emission.rateOverTimeMultiplier + " visible " + p.GetComponent<Renderer>().isVisible + " bounds " + p.GetComponent<Renderer>().bounds.size).OrderByDescending(g => g.Count()).Take(16).Select(g => g.Count() + " " + g.Key).ToArray());` }));
    const r = { rounds: 3, seconds: 4 };
    await ab('pause empty, not emitting', off('p.particleCount == 0 && !p.emission.enabled'), on, r);
    await ab('hide empty renderers', hide('p.particleCount == 0 && !p.emission.enabled'), on, r);
    await ab('pause all', off('true'), on, r);
    await ab('hide all', hide('true'), on, r);
  }
} catch (e) { console.log('FAILED', e.message.slice(0, 2500)); }
await quit();
