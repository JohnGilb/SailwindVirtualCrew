// Ceilings for shop items, stowed cargo, other buttons and ropes, and an LOD group check. node items.mjs
import { call } from './perf.mjs'; import { inScenes, TUNED } from './ab-mods.mjs'; import { ab } from './ab.mjs';
const r = { rounds: 3, seconds: 4 };
const ON = 'object o; if (P.Vars.TryGetValue("l", out o)) { foreach (var b in (List<Behaviour>)o) if (b) b.enabled = true; P.Vars.Remove("l"); }';
const t = (pick, body) => `var eye = Camera.main.transform.position; var l = new List<Behaviour>(); foreach (var i in Object.FindObjectsOfType<ItemRigidbody>().Where(x => x.enabled && x.GetShipItem())) { var s = i.GetShipItem(); if (!(${pick}) || Vector3.Distance(s.transform.position, eye) < 15f) continue; ${body} } l.RemoveAll(b => !b || !b.enabled); foreach (var b in l) b.enabled = false; P.Vars["l"] = l; P.Result = l.Count;`;
const rb = 'l.Add(i); l.Add(i.GetComponent<PickupableItemCollisionChecker>()); l.Add(i.GetComponent<Crest.SimpleFloatingObject>());';
await inScenes({ variant: 'modretail', ...TUNED }, ['goldrock_day', 'sea'], async s => {
  console.log('== ' + s); await call('eval', { code: 'yield return P.Seconds(15f);' });
  await ab('unsold >15 m: body scripts', t('!s.sold', rb), ON, r);
  await ab('unsold >15 m: and plain ShipItem', t('!s.sold', rb + ' if (s.GetType() == typeof(ShipItem)) l.Add(s);'), ON, r);
  await ab('unsold >15 m: and every ShipItem', t('!s.sold', rb + ' l.Add(s);'), ON, r);
  await ab('owned >15 m: body scripts', t('s.sold', rb), ON, r);
  await ab('owned >15 m: and every ShipItem', t('s.sold', rb + ' l.Add(s);'), ON, r);
  await ab('winches', 'var l = Object.FindObjectsOfType<GPButtonRopeWinch>().Where(x => x.enabled).Cast<Behaviour>().ToList(); foreach (var b in l) b.enabled = false; P.Vars["l"] = l;', ON, r);
  await ab('RopeEffect', 'var l = Object.FindObjectsOfType<RopeEffect>().Where(x => x.enabled).Cast<Behaviour>().ToList(); foreach (var b in l) b.enabled = false; P.Vars["l"] = l;', ON, r);
  if (s === 'goldrock_day') console.log('LOD thresholds over 1:', await call('eval', { code: 'var g = GameObject.CreatePrimitive(PrimitiveType.Cube); var h = GameObject.CreatePrimitive(PrimitiveType.Cube); h.transform.SetParent(g.transform, false); g.transform.position = Camera.main.transform.position + Camera.main.transform.forward * 3f; var lod = g.AddComponent<LODGroup>(); lod.SetLODs(new[] { new LOD(1000f, new[] { g.GetComponent<Renderer>() }), new LOD(0.0001f, new[] { h.GetComponent<Renderer>() }) }); lod.RecalculateBounds(); for (int i = 0; i < 4; i++) yield return null; string a = "heights " + string.Join(",", lod.GetLODs().Select(x => x.screenRelativeTransitionHeight.ToString()).ToArray()) + " 3 m: first " + g.GetComponent<Renderer>().isVisible + " second " + h.GetComponent<Renderer>().isVisible; g.transform.position = Camera.main.transform.position + Camera.main.transform.forward * 0.9f; for (int i = 0; i < 4; i++) yield return null; a += "; 0.9 m: " + g.GetComponent<Renderer>().isVisible + " " + h.GetComponent<Renderer>().isVisible; Object.Destroy(g); P.Result = a;' }));
});
