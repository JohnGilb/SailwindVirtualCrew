using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Api;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// The game's own things worth looking at (docs/DowntimeApi.md, Built-in sights): a painting hung facing the
    /// deck, a big model ship on it and a chronocompass at table height each offer somewhere to stand with a view; the
    /// painting turned face down and the compass on the deck offer nothing; a crewman browses one.
    /// </summary>
    [Scenario("downtime.sights", "at_sea_crewed", Tags = "downtime", Dirties = true)]
    public sealed class DowntimeSightsScenario : Scenario
    {
        public override string Description => "A stock painting, model ship and chronocompass put down aboard offer Browse spots in front of or round them; a face-down painting and a compass on the deck offer none; a crewman goes and looks.";
        public override float TimeoutSec => 200f;

        private readonly List<ShipItem> _made = new List<ShipItem>();
        private Transform _boat;

        public override IEnumerator Run(ScenarioContext s)
        {
            try
            {
                var watched = new List<Crewman>();
                yield return DowntimeBaselineScenario.Gather(s, watched);
                _boat = CrewStations.CrewBoat;
                s.Require(_boat, "the crew's boat");
                Vector3 near = DowntimeBaselineScenario.Head(watched[0]).Value - _boat.up * 1.6f;
                Vector3? found = null;
                foreach (float r in new[] { 0f, 2f, 3.5f, 5f })
                    foreach (float a in new[] { 0f, 90f, 180f, 270f })
                        found = found ?? CrewDeck.FindSpot(near + Quaternion.AngleAxis(a, _boat.up) * _boat.forward * r, 2f, 1f);
                s.Require(found.HasValue, "a clear spot on the deck");
                Vector3 spotLocal = _boat.InverseTransformPoint(found.Value);

                // One at a time in the same clear spot: (prefab, height, rotation in the boat's axes, key, spots expected).
                foreach (var t in new[]
                {
                    new Trial("painting hung", 245, 1.4f, Quaternion.identity, "vc.sight.painting", true),
                    new Trial("painting face down", 245, 1.0f, Quaternion.LookRotation(Vector3.up, Vector3.forward), "vc.sight.painting", false),
                    new Trial("compass on the deck", 83, 0.05f, Quaternion.identity, "vc.sight.instrument", false),
                    new Trial("compass at table height", 83, 0.85f, Quaternion.identity, "vc.sight.instrument", true),
                    new Trial("big model on the deck", 137, 0.2f, Quaternion.identity, "vc.sight.modelship", true),
                })
                {
                    s.Step(t.Name);
                    Clear();
                    yield return Put(s, t, spotLocal);
                    CrewDowntime.Invalidate();
                    var item = Offered(t);
                    s.Note(t.Name, item == null ? "nothing" : string.Join("; ", item.Places.Select(p => p.ToString()).ToArray()));
                    if (!t.Expected)
                    {
                        s.Check(item == null, t.Name + " offers nothing");
                        continue;
                    }
                    s.Check(item != null && item.Places.Any(p => p.Usable), t.Name + " can be looked at");
                    if (item == null)
                        continue;
                    foreach (var p in item.Places)
                    {
                        Vector3 d = _boat.InverseTransformPoint(p.ApproachWorld) - (spotLocal + Vector3.up * t.Height);
                        float flat = new Vector2(d.x, d.z).magnitude;
                        s.Check(flat > 0.4f && flat < 2.3f, t.Name + ": stands " + flat.ToString("0.00") + " m off");
                        if (t.Prefab == 245)
                            s.Check(d.z < -0.5f, t.Name + ": stands on its painted side");
                    }
                }

                // The model is still there: someone goes to look at it.
                s.Step("browse");
                var browser = watched[0];
                TaskKit.Internal("CrewNavigationCoordinator", "SetWanderRadius", browser.Id, -1f);
                s.Check((bool)TaskKit.Internal("CrewNavigationCoordinator", "ForceDowntimeActivity", browser.Id, CrewDowntime.Browse), browser.Name + " starts Browse");
                yield return s.WaitUntil(() => State(browser).Contains(", at vc.sight."), 40f, browser.Name + " gets there");
                s.Note("state", State(browser));
                s.Check(State(browser).Contains(", at vc.sight."), browser.Name + " looks at it");
                foreach (var key in new[] { "bark.browse.art", "bark.browse.model", "bark.browse.tool", "bark.browse.furniture", "bark.browse" })
                    s.Note(key, TaskKit.Internal("ChatterSystem", "SayNow", browser.Id, key));
            }
            finally
            {
                Clear();
                CrewDowntime.Invalidate();
            }
        }

        private sealed class Trial
        {
            internal readonly string Name, Key;
            internal readonly int Prefab;
            internal readonly float Height;
            internal readonly Quaternion Rotation;
            internal readonly bool Expected;
            internal Trial(string name, int prefab, float height, Quaternion rotation, string key, bool expected)
            {
                Name = name; Prefab = prefab; Height = height; Rotation = rotation; Key = key; Expected = expected;
            }
        }

        // Spawned over the spot, then held there as if hung or on a table (attached items don't fall).
        private IEnumerator Put(ScenarioContext s, Trial t, Vector3 spotLocal)
        {
            Vector3 local = spotLocal + Vector3.up * t.Height;
            var go = UnityEngine.Object.Instantiate(PrefabsDirectory.instance.directory[t.Prefab], _boat.TransformPoint(local), _boat.rotation * t.Rotation);
            var item = go.GetComponent<ShipItem>();
            item.sold = true;
            go.GetComponent<SaveablePrefab>().RegisterToSave();
            _made.Add(item);
            yield return s.WaitUntil(() => item.itemRigidbodyC && item.currentWalkCol, 10f, t.Name + ": aboard");
            s.Require(item.currentWalkCol, t.Name + " comes aboard");
            item.itemRigidbodyC.attached = true;
            var body = item.itemRigidbodyC.transform;
            body.SetPositionAndRotation(item.currentWalkCol.TransformPoint(local), item.currentWalkCol.rotation * t.Rotation);
            yield return s.Seconds(1f);
            float off = Vector3.Distance(_boat.InverseTransformPoint(item.transform.position), local);
            s.Require(off < 0.2f, t.Name + " stays where it was put (" + off.ToString("0.00") + " m off)");
        }

        // Others aboard the fixture's boat don't count: the one within half a metre of ours.
        private DowntimeItemInfo Offered(Trial t)
        {
            Vector3 at = _boat.InverseTransformPoint(_made.Last().transform.position);
            string key = t.Key + "@" + F(at.x) + "," + F(at.y) + "," + F(at.z);
            return CrewDowntime.OnBoat().FirstOrDefault(i => i.Key == key);
        }

        private static string F(float v) => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

        private void Clear()
        {
            foreach (var item in _made)
                if (item)
                    item.DestroyItem();
            _made.Clear();
        }

        private static string State(Crewman c) => DowntimeBaselineScenario.States().FirstOrDefault(l => l.StartsWith(c.Name + ":")) ?? "";
    }
}
