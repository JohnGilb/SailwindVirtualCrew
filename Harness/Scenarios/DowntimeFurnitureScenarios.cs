using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// Downtime steps D3 and D4 (docs/DowntimeApi.md): places, through the public API. Test furniture in the shapes
    /// measured from Kemy's Furniture (a Z-up chair, a navigator's desk with its "Collider top", a Z-up carpet) is
    /// marked with CrewDowntime.Mark, as a furniture mod would mark its prefabs. Idle crew relax on the chair and the
    /// carpet rather than the deck, browse at the desk, keep company across the chair and the desk, get up when the
    /// chair topples, ignore a carpet on its edge, run a mod's activity, and stand down under a hold.
    /// </summary>
    [Scenario("downtime.furniture", "at_sea_crewed", Tags = "downtime,api", Dirties = true)]
    public sealed class DowntimeFurnitureScenario : Scenario
    {
        public override string Description => "Marked test furniture (Kemy's shapes): Relax takes the chair and the carpet over the deck with hips on the seat, Browse takes the desk, chair and desk keep company, a toppled chair stands its sitter up within 1 s, a carpet on edge offers nothing, a mod's activity runs, and a hold stands everyone down.";
        public override float TimeoutSec => 300f;

        private readonly List<GameObject> _made = new List<GameObject>();
        private Transform _boat;

        private sealed class Whistle : DowntimeActivity
        {
            internal bool Offered;
            internal int Begun, Frames;
            internal DowntimeEnd? Ended;
            public override string Id => "test.whistle";
            public override string Label => "whistling a tune";
            public override bool CanStart(DowntimeContext ctx) => Offered;
            public override bool Joinable => false;
            public override DowntimePlan Plan(DowntimeContext ctx) => DowntimePlan.Here(DowntimePosture.Stand, 4f);
            protected override void OnBegin(IDowntimeCrew crew) { Begun++; crew.Nod(); }
            protected override void OnFrame(IDowntimeCrew crew, float deltaTime) => Frames++;
            protected override void OnEnd(IDowntimeCrew crew, DowntimeEnd why) => Ended = why;
        }

        public override IEnumerator Run(ScenarioContext s)
        {
            var events = new List<CrewDowntimeChanged>();
            var subscription = VirtualCrewApi.Events?.Subscribe<CrewDowntimeChanged>(e => events.Add(e));
            var whistle = new Whistle();
            try
            {
                var watched = new List<Crewman>();
                yield return DowntimeBaselineScenario.Gather(s, watched);
                s.Require(watched.Count >= 3, "three idle crew");
                _boat = CrewStations.CrewBoat;
                s.Require(_boat, "the crew's boat");

                // ---------------------------------------------------------------- furniture
                s.Step("furniture");
                Vector3 near = DowntimeBaselineScenario.Head(watched[0]).Value - _boat.up * 1.6f;
                GameObject chair = null, desk = null, carpet = null;
                Vector3 front = Vector3.zero;
                foreach (var spot in Spots(near, 1.1f))
                {
                    foreach (var f in Directions())
                    {
                        Clear();
                        chair = MakeChair(spot, f);
                        desk = MakeDesk(spot + Vector3.Cross(_boat.up, f) * 1.4f - f * 0.6f, f);
                        if (AllUsable("test.chair", 1) && AllUsable("test.navdesk", 1))
                        {
                            front = f;
                            break;
                        }
                        chair = desk = null;
                    }
                    if (chair)
                        break;
                }
                s.Require(chair, "room for a chair with a desk beside it");
                Vector3 chairAt = chair.transform.position, deskAt = desk.transform.position;
                foreach (var spot in Spots(near, 1.2f).Where(p => Vector3.Distance(p, chairAt) > 2.6f && Vector3.Distance(p, deskAt) > 2.4f))
                {
                    foreach (var f in Directions())
                    {
                        carpet = MakeCarpet(spot, f);
                        if (AllUsable("test.carpet", 3))
                            break;
                        _made.Remove(carpet);
                        carpet.SetActive(false);
                        UnityEngine.Object.Destroy(carpet);
                        carpet = null;
                    }
                    if (carpet)
                        break;
                }
                s.Require(carpet, "room for a carpet");
                s.Note("places", Report());
                string chairGroup = CrewDowntime.OnBoat().First(i => i.Key.StartsWith("test.chair")).Group;
                string deskGroup = CrewDowntime.OnBoat().First(i => i.Key.StartsWith("test.navdesk")).Group;
                s.Check(chairGroup == deskGroup, "the chair by the desk is grouped with it");
                s.Check(CrewDowntime.OnBoat().First(i => i.Key.StartsWith("test.carpet")).Group != chairGroup, "the carpet across the deck is not");

                // ---------------------------------------------------------------- relax at places
                s.Step("relax");
                foreach (var c in watched)
                    TaskKit.Internal("CrewNavigationCoordinator", "SetWanderRadius", c.Id, -1f);
                var relaxers = new[] { watched[1], watched[2] };
                foreach (var c in relaxers)
                {
                    bool forced = (bool)TaskKit.Internal("CrewNavigationCoordinator", "ForceDowntimeActivity", c.Id, CrewDowntime.Relax);
                    s.Check(forced, c.Name + " starts Relax");
                    yield return s.WaitUntil(() => AtPlace(c) != null || !Going(c), 40f, c.Name + " settles");
                    s.Check(AtPlace(c) != null, c.Name + " relaxes at a place, not on the deck (" + State(c) + ")");
                }
                yield return s.Seconds(3f);   // the last step and the sit-down blend
                string hips = TaskKit.Internal("CrewNavigationCoordinator", "DowntimeHips") as string;
                s.Note("hips", hips);
                foreach (var c in relaxers.Where(c => AtPlace(c) != null))
                {
                    string line = (hips ?? "").Split('\n').FirstOrDefault(l => l.StartsWith(c.Name + ":"));
                    if (line == null)
                    {
                        s.Note("hips " + c.Name, "standing or no body: " + State(c));
                        continue;
                    }
                    // Across the seat within 5 cm. The hip bone sits a few cm over the point the body is seated at, the
                    // same on a chair, a carpet and the deck (the rig's own offset), so height gets 8 cm.
                    float flatErr = Field(line, "flat="), dy = Field(line, "dy=");
                    s.Check(flatErr <= 0.05f && Mathf.Abs(dy) <= 0.08f, c.Name + "'s hips are on the place (" + line + ")");
                }

                // ---------------------------------------------------------------- browse, company
                s.Step("browse");
                var browser = watched[0];
                bool browsing = (bool)TaskKit.Internal("CrewNavigationCoordinator", "ForceDowntimeActivity", browser.Id, CrewDowntime.Browse);
                s.Check(browsing, browser.Name + " starts Browse");
                yield return s.WaitUntil(() => AtPlace(browser) != null || !Going(browser), 40f, browser.Name + " settles");
                s.Check((AtPlace(browser) ?? "").StartsWith("test.navdesk"), browser.Name + " browses at the desk (" + State(browser) + ")");
                var sitter = watched.FirstOrDefault(c => (AtPlace(c) ?? "").StartsWith("test.chair"));
                s.Note("on the chair", sitter?.Name);
                if (sitter != null && (AtPlace(browser) ?? "").StartsWith("test.navdesk"))
                {
                    yield return s.WaitUntil(() => Together(sitter, browser), 10f, sitter.Name + " and " + browser.Name + " keep company");
                    s.Note("pairs", TaskKit.Internal("CrewChats", "Pairs"));
                }

                // ---------------------------------------------------------------- the chair topples
                if (sitter != null)
                {
                    s.Step("topple");
                    Quaternion upright = chair.transform.rotation;
                    chair.transform.rotation = Quaternion.AngleAxis(90f, front) * upright;
                    float t0 = Time.unscaledTime;
                    yield return s.WaitUntil(() => !(AtPlace(sitter) ?? "").StartsWith("test.chair"), 3f, sitter.Name + " gets up");
                    float took = Time.unscaledTime - t0;
                    s.Note("got up after", took.ToString("0.00") + " s");
                    s.Check(took <= 1f, sitter.Name + " stands within 1 s of the chair toppling (" + took.ToString("0.00") + " s)");
                    s.Check(CrewDowntime.OnBoat().First(i => i.Key.StartsWith("test.chair")).Places.All(p => !p.Usable), "a toppled chair offers nothing");
                    chair.transform.rotation = upright;
                }
                else
                    s.Note("topple", "nobody took the chair this run");

                // ---------------------------------------------------------------- a carpet on its edge
                s.Step("carpet on edge");
                Quaternion flat = carpet.transform.rotation;
                // Its up (+Z) turned level: hung on a wall.
                carpet.transform.rotation = Quaternion.AngleAxis(90f, carpet.transform.up) * flat;
                CrewDowntime.Invalidate();
                yield return s.Seconds(1.5f);
                var onEdge = CrewDowntime.OnBoat().FirstOrDefault(i => i.Key.StartsWith("test.carpet"));
                s.Note("carpet on edge", onEdge?.Places.Select(p => p.ToString()).ToArray());
                s.Check(onEdge != null && onEdge.Places.All(p => !p.Usable), "a carpet on its edge offers nothing");
                s.Check(watched.All(c => !(AtPlace(c) ?? "").StartsWith("test.carpet")), "nobody stays on a carpet on its edge");
                carpet.transform.rotation = flat;

                // ---------------------------------------------------------------- a mod's activity
                s.Step("mod activity");
                s.Check(CrewDowntime.RegisterActivity(whistle), "a mod's activity registers");
                s.Check(!CrewDowntime.RegisterActivity(new Whistle()), "the same id twice is refused");
                s.Check(CrewDowntime.Activities().Contains("test.whistle"), "it is listed");
                whistle.Offered = true;
                var whistler = watched[1];
                bool started = (bool)TaskKit.Internal("CrewNavigationCoordinator", "ForceDowntimeActivity", whistler.Id, "test.whistle");
                s.Check(started, whistler.Name + " starts it");
                s.Check(CrewDowntime.ActivityOf(whistler.Id) == "test.whistle", "ActivityOf says so");
                yield return s.WaitUntil(() => whistle.Ended.HasValue, 15f, "it ends");
                s.Note("whistle", "begun=" + whistle.Begun + " frames=" + whistle.Frames + " ended=" + whistle.Ended);
                s.Check(whistle.Begun == 1 && whistle.Frames > 10 && whistle.Ended == DowntimeEnd.Finished, "OnBegin, OnFrame and OnEnd run, and it finishes");
                s.Check(events.Any(e => e.ActivityId == "test.whistle" && e.How == DowntimeChange.Began)
                    && events.Any(e => e.ActivityId == "test.whistle" && e.How == DowntimeChange.Ended), "CrewDowntimeChanged reports it began and ended");
                whistle.Offered = false;

                // ---------------------------------------------------------------- hold
                s.Step("hold");
                foreach (var c in relaxers)
                    TaskKit.Internal("CrewNavigationCoordinator", "ForceDowntimeActivity", c.Id, CrewDowntime.Relax);
                yield return s.Seconds(2f);
                using (CrewDowntime.Hold("test", "scenario"))
                {
                    s.Check(CrewDowntime.IsHeld, "held");
                    yield return s.Seconds(2f);
                    s.Note("states held", DowntimeBaselineScenario.States());
                    s.Check(watched.All(c => CrewDowntime.ActivityOf(c.Id) == null && AtPlace(c) == null && !Going(c)),
                        "while held, nobody is in downtime or holds a place");
                    s.Check(CrewDowntime.OnBoat().SelectMany(i => i.Places).All(p => p.Occupant == null), "every place is free");
                }
                s.Check(!CrewDowntime.IsHeld, "released");
                s.Note("events", events.Count);
            }
            finally
            {
                subscription?.Dispose();
                CrewDowntime.UnregisterActivity(whistle.Id);
                Clear();
                foreach (var key in new[] { "test.chair", "test.navdesk", "test.carpet" })
                    CrewDowntime.Unmark(key);
                CrewDowntime.Invalidate();
            }
        }

        // ------------------------------------------------------------------ furniture in Kemy's measured shapes

        // ChairEA: Z-up, front +Y, a box over the seat 0.63 x 0.61, 0.47 high.
        private GameObject MakeChair(Vector3 floor, Vector3 front)
        {
            var root = Item("test chair", floor, Quaternion.LookRotation(_boat.up, front));
            var box = Box(root, new Vector3(0f, -0.01f, 0.23f), new Vector3(0.63f, 0.61f, 0.47f));
            CrewDowntime.Mark(root, new DowntimeItemSpec
            {
                Key = "test.chair", DisplayName = "Chair", Appeal = 1.3f, Up = Vector3.forward,
                Places = new[] { DowntimePlaces.Seat(box, Vector3.forward, Vector3.up) },
            });
            return root;
        }

        // NavigatorDesk: Y-up, front +Z, 2.2 x 1.1, a trigger child "Collider top" at 0.617.
        private GameObject MakeDesk(Vector3 floor, Vector3 front)
        {
            var root = Item("test desk", floor, Quaternion.LookRotation(front, _boat.up));
            Box(root, new Vector3(0f, 0.3f, 0f), new Vector3(2.2f, 0.6f, 1.1f));
            var top = new GameObject("Collider top");
            top.transform.SetParent(root.transform, false);
            top.transform.localPosition = new Vector3(0f, 0.617f, 0f);
            var topBox = top.AddComponent<BoxCollider>();
            topBox.size = new Vector3(2.2f, 0.03f, 1.1f);
            topBox.isTrigger = true;
            top.layer = 2;
            CrewDowntime.Mark(root, new DowntimeItemSpec
            {
                Key = "test.navdesk", DisplayName = "Navigator's desk", Appeal = 1.2f, Activities = new[] { CrewDowntime.Browse },
                Places = DowntimePlaces.AlongEdge(topBox, Vector3.up, Vector3.forward, 1.0f, DowntimePosture.Stand, 0.3f, root.transform),
            });
            return root;
        }

        // Carpet: Z-up, 1.98 x 0.98, 4 cm thick, either face up.
        private GameObject MakeCarpet(Vector3 floor, Vector3 along)
        {
            var root = Item("test carpet", floor + _boat.up * 0.02f, Quaternion.LookRotation(_boat.up, Vector3.Cross(_boat.up, along)));
            var box = Box(root, Vector3.zero, new Vector3(1.98f, 0.98f, 0.04f));
            CrewDowntime.Mark(root, new DowntimeItemSpec
            {
                Key = "test.carpet", DisplayName = "Carpet", Up = Vector3.forward, EitherFaceUp = true,
                Places = DowntimePlaces.Over(box, Vector3.forward, 0.9f, DowntimePosture.SitFloor, DowntimePosture.SitFloor, DowntimePosture.Lie),
            });
            return root;
        }

        private GameObject Item(string name, Vector3 at, Quaternion rotation)
        {
            var root = new GameObject(name);
            root.transform.SetParent(_boat, true);
            root.transform.SetPositionAndRotation(at, rotation);
            root.layer = 2;   // Ignore Raycast: the crew's sight lines and the player's pointer pass through
            _made.Add(root);
            return root;
        }

        private static BoxCollider Box(GameObject root, Vector3 centre, Vector3 size)
        {
            var box = root.AddComponent<BoxCollider>();
            box.center = centre;
            box.size = size;
            box.isTrigger = true;
            var shape = GameObject.CreatePrimitive(PrimitiveType.Cube);
            UnityEngine.Object.Destroy(shape.GetComponent<Collider>());
            shape.layer = 2;
            shape.transform.SetParent(root.transform, false);
            shape.transform.localPosition = centre;
            shape.transform.localScale = size;
            return box;
        }

        private void Clear()
        {
            // Off at once (the scan skips inactive objects); destroyed at the end of the frame.
            foreach (var go in _made)
                if (go)
                {
                    go.SetActive(false);
                    UnityEngine.Object.Destroy(go);
                }
            _made.Clear();
            CrewDowntime.Invalidate();
        }

        // Clear spots on the deck round the crew, nearest first.
        private IEnumerable<Vector3> Spots(Vector3 near, float clear)
        {
            var seen = new List<Vector3>();
            foreach (float r in new[] { 0f, 2f, 3.5f, 5f })
                foreach (float a in new[] { 0f, 90f, 180f, 270f, 45f, 135f, 225f, 315f })
                {
                    Vector3 probe = near + Quaternion.AngleAxis(a, _boat.up) * _boat.forward * r;
                    var spot = CrewDeck.FindSpot(probe, 2f, clear);
                    if (spot.HasValue && !seen.Any(p => Vector3.Distance(p, spot.Value) < 0.5f))
                    {
                        seen.Add(spot.Value);
                        yield return spot.Value;
                    }
                    if (r == 0f)
                        break;
                }
        }

        private IEnumerable<Vector3> Directions()
        {
            yield return _boat.forward;
            yield return _boat.right;
            yield return -_boat.forward;
            yield return -_boat.right;
        }

        private static bool AllUsable(string keyPrefix, int atLeast)
        {
            CrewDowntime.Invalidate();
            var item = CrewDowntime.OnBoat().FirstOrDefault(i => i.Key.StartsWith(keyPrefix + "@"));
            return item != null && item.Places.Count(p => p.Usable) >= Math.Min(atLeast, item.Places.Count)
                && (atLeast > 1 || item.Places.All(p => p.Usable));
        }

        private static string Report() => TaskKit.Internal("CrewNavigationCoordinator", "DowntimePlacesReport") as string;

        private static string State(Crewman c) => DowntimeBaselineScenario.States().FirstOrDefault(l => l.StartsWith(c.Name + ":")) ?? "";

        // The place they are at (arrived), or null.
        private static string AtPlace(Crewman c)
        {
            string state = State(c);
            int i = state.IndexOf(", at ", StringComparison.Ordinal);
            if (i < 0)
                return null;
            string rest = state.Substring(i + 5);
            int end = rest.IndexOf(',');
            return end < 0 ? rest : rest.Substring(0, end);
        }

        private static bool Going(Crewman c)
        {
            string state = State(c);
            return state.Contains(", walking") || state.Contains(", going to ");
        }

        private static bool Together(Crewman a, Crewman b)
        {
            string pairs = (TaskKit.Internal("CrewChats", "Pairs") as string) ?? "";
            return pairs.Contains(a.Name + "+" + b.Name) || pairs.Contains(b.Name + "+" + a.Name);
        }

        private static float Field(string line, string key)
        {
            int i = line.IndexOf(key, StringComparison.Ordinal);
            if (i < 0)
                return float.NaN;
            string rest = line.Substring(i + key.Length);
            int end = rest.IndexOf(' ');
            float.TryParse(end < 0 ? rest : rest.Substring(0, end), NumberStyles.Float, CultureInfo.InvariantCulture, out float v);
            return v;
        }
    }
}
