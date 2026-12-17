// The noisier script ceilings again, split up, with more rounds; then a long run without any profiler. node script-more.mjs [variant] [soak minutes]
import { call, launch, quit } from './perf.mjs'; import { SCENES, row } from './survey.mjs'; import { TUNED } from './ab-mods.mjs'; import { ab } from './ab.mjs';
const [, , variant = 'modretail', soak = 12] = process.argv; const mod = variant.startsWith('mod');
const off = sel => `var l = (${sel}).Where(b => b && b.enabled).ToList(); foreach (var b in l) b.enabled = false; P.Vars["off"] = l; P.Result = l.Count;`;
const on = 'object o; if (P.Vars.TryGetValue("off", out o)) { foreach (var b in (List<MonoBehaviour>)o) if (b) b.enabled = true; P.Vars.Remove("off"); }';
const all = t => `Object.FindObjectsOfType<MonoBehaviour>().Where(b => "${t}".Split(',').Contains(b.GetType().Name))`;
const R = { rounds: 6, seconds: 5 };
console.log((await launch({ variant, ...TUNED })).out);
try {
  await call('load', { slot: mod ? 3 : 2, raw: mod }, 300); await call('eval', { code: SCENES.goldrock_day }, 300); await call('eval', { code: 'yield return P.Seconds(60f);' }, 120);
  console.log(await call('eval', { code: 'var c = Object.FindObjectsOfType<CrateInventory>(); P.Result = c.Length + " crates holding " + c.Sum(x => x.containedItems.Count) + " things, " + c.Count(x => x.containedItems.Count > 0) + " not empty; spawners " + Object.FindObjectsOfType<ShopItemSpawner>().Length + "; buttons " + string.Join(", ", Object.FindObjectsOfType<GoPointerButton>().Where(b => b.enabled).GroupBy(b => b.GetType().Name).OrderByDescending(g => g.Count()).Take(12).Select(g => g.Key + " " + g.Count()).ToArray());' }));
  await ab('crates only', off(all('CrateInventory')), on, R);
  await ab('shop spawners only', off(all('ShopItemSpawner')), on, R);
  await ab('buttons that are not items', off('Object.FindObjectsOfType<GoPointerButton>().Where(b => !(b is ShipItem)).Cast<MonoBehaviour>()'), on, R);
  await ab('items still awake', off('Object.FindObjectsOfType<ShipItem>().Cast<MonoBehaviour>()'), on, R);
  await ab('performance mod itself', 'var l = Object.FindObjectsOfType<MonoBehaviour>().Where(b => b.GetType().FullName == "SailwindPerformance.Plugin").ToList(); foreach (var b in l) b.enabled = false; P.Vars["off"] = l; P.Result = l.Count;', on, R);
  const end = Date.now() + soak * 60000; let i = 0;
  while (Date.now() < end) { const s = ['goldrock_day', 'dragon_day'][i++ % 2]; await call('eval', { code: SCENES[s] }, 300); await call('eval', { code: 'yield return P.Seconds(60f);' }, 120); console.log(row('long run ' + i + ' ' + s, await call('measure', { seconds: 8 }))); }
  console.log('long run finished');
} catch (e) { console.log('FAILED', e.message.slice(0, 1500)); }
await quit();
