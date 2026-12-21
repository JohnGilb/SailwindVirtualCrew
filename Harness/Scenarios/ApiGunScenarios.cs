using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>A gun as DW would serve it (step M1): named places, a loader's stage, waiting stages, a traverse.</summary>
    internal sealed class GunDrillTask : StationTask
    {
        private readonly int _needed, _wanted;
        public Func<bool> RunOut = () => false;
        public Func<bool> Traversed = () => false;
        public readonly Dictionary<string, Vector3?> Seen = new Dictionary<string, Vector3?>();
        public string LoaderDoer;
        public double RunOutWaited;
        public bool TimedOut;
        public bool AfterTimeout;
        public int CrewAtWork;

        public GunDrillTask(CrewStationRef station, int needed, int wanted) : base(station) { _needed = needed; _wanted = wanted; }

        public override string Label => "Gun drill";
        public override int Priority => CrewPriorities.Lanterns + 1;
        public override int CrewNeeded => _needed;
        public override int CrewWanted => _wanted;

        // A stage's callback runs inside the board's tick, where a drawn pose can read stale: the scenario samples
        // every frame instead (Watch), keeping the last pose seen during each stage.
        private void Note(WorkContext c, string what) { }

        private static readonly Dictionary<string, string> Keys = new Dictionary<string, string>
        {
            { "laying", "laid" }, { "loading", "loaded" }, { "traversing", "traversed" }, { "steady", "steady" },
        };

        public bool Sample() { Watch(); return false; }

        public void Watch()
        {
            if (Status != CrewTaskStatus.Working || CurrentStage == null || !Keys.TryGetValue(CurrentStage.Label, out var key) || StatusText != CurrentStage.Label)
                return;
            for (int i = 0; i < Assigned.Count; i++)
                Seen[key + ":" + i] = ShoreKit.Pose(Assigned[i] as Crewman);
        }

        protected override IEnumerable<WorkStage> Stages
        {
            get
            {
                yield return WorkStage.Work("laying", 2, CrewPose.Work, c => { CrewAtWork = c.CrewAtWork; Note(c, "laid"); });
                yield return new WorkStage
                {
                    Label = "loading", Duration = new GameSeconds(2), Pose = CrewPose.Work, Slot = "loader",
                    OnDone = c => { LoaderDoer = (c.At("loader") ?? c.Crew[0]).Name; Note(c, "loaded"); },
                };
                yield return new WorkStage
                {
                    Label = "running out", Until = () => RunOut(), Timeout = new RealSeconds(30), Pose = CrewPose.Heave,
                    Team = new[] { new SlotWork("captain", CrewPose.Stand) },
                    OnDone = c => RunOutWaited = c.WaitedSeconds,
                };
                yield return new WorkStage
                {
                    Label = "waiting in vain", Until = () => false, Timeout = new RealSeconds(2),
                    OnTimeout = c => TimedOut = c.TimedOut,
                };
                yield return WorkStage.Work("after the timeout", 0, CrewPose.Stand, c => AfterTimeout = true);
                yield return new WorkStage
                {
                    Label = "traversing", Until = () => Traversed(), Timeout = new RealSeconds(30), Pose = CrewPose.Work,
                    StayWithAnchor = true, OnDone = c => Note(c, "traversed"),
                };
                yield return WorkStage.Work("steady", 2, CrewPose.Work, c => Note(c, "steady"));
            }
        }
    }

    internal sealed class GunStationProvider : IStationProvider
    {
        public string ModId => "vc.scenario";
        public Transform Anchor;
        public const string Key = "vc.scenario.gun";

        // Anchor at hand height; the crew stand a metre below it.
        public static readonly StationSlot[] Places =
        {
            new StationSlot("captain", new Vector3(0f, -1f, -0.9f), Vector3.zero),
            new StationSlot("loader", new Vector3(-0.7f, -1f, 0f), Vector3.zero, optional: true),
        };

        public IEnumerable<StationSpec> GetStations(Transform boat)
        {
            if (!Anchor) yield break;
            yield return new StationSpec { Key = Key, DisplayName = "Scenario gun", Anchor = Anchor, Slots = Places };
        }
    }

    [Scenario("api.gun_team", "at_sea_crewed", Tags = "api,tasks", Dirties = true)]
    public sealed class ApiGunTeamScenario : Scenario
    {
        public override string Description => "Crew API step M1: a mod's gun station with named places (a captain, and an optional loader). A crew of one serves it alone, covering the loader's stage at the loader's place; a team of two splits the places. Stages that wait (Until) end when the mod says so, a timeout goes to OnTimeout and the work goes on, and during a StayWithAnchor stage the crew keep their places as the gun turns, without jumping back afterwards.";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("deckhands awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 2);
            var boat = ShoreKit.Boat();
            s.Require(boat, "the crew's boat");

            var failures = new List<string>();
            Action<string, Exception> onFailed = (who, ex) => failures.Add(ex.Message);
            ApiHost.HandlerFailed += onFailed;
            var provider = new GunStationProvider();
            GameObject gun = null;
            var made = new List<CrewTask>();
            try
            {
                var helm = CrewStations.OnBoat().FirstOrDefault(x => x.Key.StartsWith("helm|", StringComparison.Ordinal) && x.Reachable);
                s.Require(helm != null, "a reachable helm station to work beside");
                var helmStand = CrewStations.OnBoat().Count > 0 ? HelmStand(helm.Key) : Vector3.zero;
                gun = new GameObject("vc_scenario_gun");
                gun.transform.SetParent(boat, false);
                // Open main deck on the dhow's starboard side amidships (the fixture's boat); elsewhere, behind the helm.
                Vector3 open = new Vector3(1.5f, 1.14f, 1.0f);
                bool dhow = boat.name == "dhow large";
                gun.transform.localPosition = (dhow ? open : helmStand + Vector3.back * 1.6f) + Vector3.up;
                s.Note("gunAt", gun.transform.localPosition.ToString("F2"));
                gun.transform.localRotation = Quaternion.identity;
                provider.Anchor = gun.transform;
                CrewStations.Register(provider);
                s.Check(CrewStations.OnBoat().Any(x => x.Key == GunStationProvider.Key && x.Reachable), "the gun station is listed and on deck");

                // ------------------------------------------------------------ one man alone
                s.Step("a crew of one");
                bool runOut = false;
                var alone = new GunDrillTask(CrewStations.Get(GunStationProvider.Key), 1, 1) { RunOut = () => runOut };
                float turned = 0f;
                alone.Traversed = () => turned >= 40f;
                VirtualCrewApi.Tasks.Submit(alone, "vc.scenario");
                made.Add(alone);
                yield return s.WaitUntil(() => alone.Sample() || alone.Status == CrewTaskStatus.Finished || alone.CurrentStage?.Label == "running out" && alone.Status == CrewTaskStatus.Working, 120f, "at the run-out stage");
                yield return s.Seconds(3f);
                s.Check(alone.Status != CrewTaskStatus.Finished && alone.CurrentStage?.Label == "running out", "the run-out stage waits for the mod");
                runOut = true;
                yield return s.WaitUntil(() => alone.Sample() || alone.Status == CrewTaskStatus.Finished || alone.CurrentStage?.Label == "traversing" && alone.Progress.HasValue, 30f, "at the traverse");

                // The gun turns 40 degrees, at 15 a second, about its own vertical axis.
                Vector3 before = alone.Status != CrewTaskStatus.Finished ? Flat(boat, ShoreKit.Pose(alone.Assigned[0] as Crewman)) : Vector3.zero;
                Vector3 expected = Vector3.zero;
                var path = new List<string>();
                float nextSample = 0f;
                while (alone.Status != CrewTaskStatus.Finished && turned < 40f)
                {
                    turned = Mathf.Min(40f, turned + 15f * Time.deltaTime);
                    gun.transform.localRotation = Quaternion.Euler(0f, turned, 0f);
                    alone.Watch();
                    if (turned >= nextSample)
                    {
                        nextSample += 5f;
                        path.Add(turned.ToString("F0") + ":" + Flat(boat, ShoreKit.Pose(alone.Assigned[0] as Crewman)).ToString("F2"));
                    }
                    yield return null;
                }
                s.Note("path", path);
                expected = boat.InverseTransformPoint(gun.transform.TransformPoint(GunStationProvider.Places[1].Offset));
                yield return s.WaitUntil(() => alone.Sample() || alone.Status == CrewTaskStatus.Finished, 60f, "the drill finished");

                s.Check(alone.Result?.Outcome == CrewTaskOutcome.Completed, "completed (" + alone.Result + ")");
                s.Check(alone.CrewAtWork == 1, "one at work (" + alone.CrewAtWork + ")");
                s.Check(alone.LoaderDoer == alone.Assigned[0].Name, "the lead loaded (" + alone.LoaderDoer + ")");
                var laid = Flat(boat, alone.Seen.TryGetValue("laid:0", out var l) ? l : null);
                var loaded = Flat(boat, alone.Seen.TryGetValue("loaded:0", out var ld) ? ld : null);
                var traversed = Flat(boat, alone.Seen.TryGetValue("traversed:0", out var tr) ? tr : null);
                var steady = Flat(boat, alone.Seen.TryGetValue("steady:0", out var st) ? st : null);
                s.Note("alone", new { laid, loaded, before, traversed, expected, steady, alone.RunOutWaited });
                s.Check(Vector3.Distance(laid, loaded) > 0.5f, "he moved to the loader's place to load (" + Vector3.Distance(laid, loaded).ToString("F2") + " m)");
                s.Check(alone.RunOutWaited >= 2.5, "the run-out stage lasted until the mod said so (" + alone.RunOutWaited.ToString("F1") + " s)");
                s.Check(alone.TimedOut && alone.AfterTimeout, "the timeout went to OnTimeout, then the next stage ran");
                s.Check(Vector3.Distance(before, traversed) > 0.3f, "he moved with the turning gun (" + Vector3.Distance(before, traversed).ToString("F2") + " m)");
                s.Check(Flat2(traversed, expected) < 0.35f, "he kept his place at the gun (" + Flat2(traversed, expected).ToString("F2") + " m off)");
                s.Check(Flat2(traversed, steady) < 0.25f, "no jump back after the traverse (" + Flat2(traversed, steady).ToString("F2") + " m)");

                // ------------------------------------------------------------ a team of two
                s.Step("a team of two");
                gun.transform.localRotation = Quaternion.identity;
                CrewStations.Invalidate();
                var team = new GunDrillTask(CrewStations.Get(GunStationProvider.Key), 1, 2) { RunOut = () => true, Traversed = () => true };
                VirtualCrewApi.Tasks.Submit(team, "vc.scenario");
                made.Add(team);
                yield return s.WaitUntil(() => team.Sample() || team.Status == CrewTaskStatus.Finished, 120f, "the team's drill finished");
                s.Check(team.Result?.Outcome == CrewTaskOutcome.Completed, "completed (" + team.Result + ")");
                s.Check(team.Assigned.Count == 2 && team.CrewAtWork == 2, "two took it (" + team.Assigned.Count + ")");
                if (team.Assigned.Count == 2)
                {
                    s.Check(team.LoaderDoer == team.Assigned[1].Name, "the second man loaded (" + team.LoaderDoer + ")");
                    var lead = Flat(boat, team.Seen.TryGetValue("loaded:0", out var a) ? a : null);
                    var leadLaid = Flat(boat, team.Seen.TryGetValue("laid:0", out var b) ? b : null);
                    var other = Flat(boat, team.Seen.TryGetValue("laid:1", out var c1) ? c1 : null);
                    var otherLoaded = Flat(boat, team.Seen.TryGetValue("loaded:1", out var c2) ? c2 : null);
                    s.Note("team", new { leadLaid, lead, other, otherLoaded, stand0 = Stand(0), stand1 = Stand(1) });
                    s.Check(Flat2(lead, leadLaid) < 0.3f, "the lead stayed at his place while the loader loaded (" + Flat2(lead, leadLaid).ToString("F2") + " m)");
                }
                s.Check(failures.Count == 0, "no handler failures (" + string.Join("; ", failures.ToArray()) + ")");
            }
            finally
            {
                foreach (var t in made.Where(t => t.Status != CrewTaskStatus.Finished)) mgr.Tasks.Cancel(t, "scenario cleanup");
                CrewStations.Unregister(provider);
                if (gun) Object.Destroy(gun);
                ApiHost.HandlerFailed -= onFailed;
            }
        }

        private static string Stand(int slot)
        {
            object nav = H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance");
            var args = new object[] { GunStationProvider.Key, slot, null, null, null, null };
            bool ok = (bool)nav.GetType().GetMethod("TryResolveKeyedStation", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public).Invoke(nav, args);
            return ok ? ((Vector3)args[2]).ToString("F2") : "none";
        }

        private static Vector3 HelmStand(string key)
        {
            object nav = H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance");
            var args = new object[] { key, 0, null, null, null, null };
            bool ok = (bool)nav.GetType().GetMethod("TryResolveKeyedStation", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public).Invoke(nav, args);
            return ok ? (Vector3)args[2] : Vector3.zero;
        }

        private static Vector3 Flat(Transform boat, Vector3? world) => world.HasValue ? boat.InverseTransformPoint(world.Value) : Vector3.zero;

        private static float Flat2(Vector3 a, Vector3 b)
        {
            a.y = 0f; b.y = 0f;
            return Vector3.Distance(a, b);
        }
    }
}

namespace SailwindVirtualCrew.Harness.Scenarios
{
    [Scenario("api.deck_spots", "at_sea_crewed", Tags = "api,tasks", Dirties = true)]
    public sealed class ApiDeckSpotsScenario : Scenario
    {
        public override string Description => "Crew API step M6: CrewDeck.FindSpot finds a clear, level spot on the crew's deck; a reserved spot is skipped by FindSpot and by the crew picking rest spots; a route over the deck goes from bow to stern.";
        public override float TimeoutSec => 120f;

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Step("a clear spot");
            yield return s.Seconds(2f);
            var boat = ShoreKit.Boat();
            s.Require(boat, "the crew's boat");
            Vector3 amidships = boat.TransformPoint(new Vector3(0f, 1.2f, 0f));
            var t0 = Time.realtimeSinceStartup;
            var spot = CrewDeck.FindSpot(amidships);
            s.Note("findMs", Mathf.RoundToInt((Time.realtimeSinceStartup - t0) * 1000f));
            s.Require(spot.HasValue, "a spot near amidships");
            s.Note("spot", boat.InverseTransformPoint(spot.Value).ToString("F2"));
            s.Check(Vector3.Distance(spot.Value, amidships) < 4f, "near where asked");

            s.Step("reserved");
            using (var held = CrewDeck.Reserve("vc_scenario", spot.Value, 0.6f))
            {
                s.Check(held != null && CrewDeck.IsReserved(spot.Value), "the spot is reserved");
                var next = CrewDeck.FindSpot(spot.Value);
                s.Check(next.HasValue && Vector3.Distance(next.Value, spot.Value) > 0.9f, "FindSpot passes it by (" + (next.HasValue ? Vector3.Distance(next.Value, spot.Value).ToString("F2") : "none") + " m)");
            }
            s.Check(!CrewDeck.IsReserved(spot.Value), "freed when disposed");

            // A wide circle amidships: rest spots the crew pick fall outside it.
            Vector3 centre = boat.InverseTransformPoint(spot.Value);
            CrewDeck.Reserve("vc_scenario", spot.Value, 2.5f);
            object nav = H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance");
            var pick = nav.GetType().GetMethod("TryPickRandomRestSpot", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var crewman = s.Mgr.Crew.FirstOrDefault();
            var rng = new System.Random(7);
            int picked = 0, inside = 0;
            for (int i = 0; i < 20; i++)
            {
                var args = new object[] { crewman, rng, 0f, null, null };
                if (!(bool)pick.Invoke(nav, args)) continue;
                picked++;
                var p = (Vector3)args[3];
                if (new Vector2(p.x - centre.x, p.z - centre.z).magnitude < 2.5f && Mathf.Abs(p.y - centre.y) < 1.2f) inside++;
            }
            s.Note("restPicks", new { picked, inside });
            s.Check(picked > 0 && inside == 0, "rest spots avoid the reserved circle (" + inside + " of " + picked + " inside)");
            s.Equal(1, CrewDeck.ReleaseAll("vc_scenario"), "released by owner");

            s.Step("a route");
            var bow = boat.TransformPoint(new Vector3(0f, 1.2f, 4f));
            var stern = boat.TransformPoint(new Vector3(0f, 1.2f, -4f));
            var route = CrewDeck.Route(bow, stern);
            s.Note("route", route == null ? "none" : string.Join(" ", route.Select(p => boat.InverseTransformPoint(p).ToString("F1")).ToArray()));
            s.Check(route != null && route.Count >= 2, "a route from bow to stern");
            s.Check(CrewDeck.Route(bow, boat.TransformPoint(new Vector3(0f, 1.2f, 400f))) == null, "none to a point off the boat");
        }
    }
}

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>Stages that show each kind of pose (step M3), one after another at the scenario gun.</summary>
    internal sealed class FigureDrillTask : StationTask
    {
        public Func<Vector3?> Look;
        public FigureDrillTask(CrewStationRef station) : base(station) { }
        public override string Label => "Pose drill";
        public override int Priority => CrewPriorities.Lanterns + 1;

        protected override IEnumerable<WorkStage> Stages
        {
            get
            {
                yield return WorkStage.Work("standing", 3, CrewPose.Stand);
                yield return new WorkStage { Label = "looking", Duration = new GameSeconds(3), Pose = CrewPose.Stand, LookAt = Look };
                yield return new WorkStage { Label = "raising", Duration = new GameSeconds(3), Pose = CrewPose.Stand, PoseId = ApiFiguresScenario.WaveId };
                yield return new WorkStage { Label = "waving", Duration = new GameSeconds(4), Pose = CrewPose.Stand, PoseId = ApiFiguresScenario.WaveId, LookAt = Look };
                yield return WorkStage.Work("crouching", 3, CrewPose.Crouch);
                yield return WorkStage.Work("ramming", 5, CrewPose.Ram);
                yield return WorkStage.Work("done", 2, CrewPose.Stand);
            }
        }
    }

    [Scenario("api.figures", "at_sea_crewed", Tags = "api,tasks", Dirties = true)]
    public sealed class ApiFiguresScenario : Scenario
    {
        public const string WaveId = "vc_scenario.wave";
        public override string Description => "Crew API step M3: a crewman's figure is looked up by id (root and bones); a hat attached to his head is put back when the figure is re-dressed, with a CrewFigureChanged event; a stage shows a mod's registered pose (right hand raised) while his head turns to a point beside him; the built-in Crouch lowers him and Ram moves his hands in and out along his facing.";
        public override float TimeoutSec => 240f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("a deckhand awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);
            var boat = ShoreKit.Boat();
            s.Require(boat, "the crew's boat");

            var failures = new List<string>();
            Action<string, Exception> onFailed = (who, ex) => failures.Add(ex.Message);
            ApiHost.HandlerFailed += onFailed;
            var events = new List<string>();
            var sub = VirtualCrewApi.Events.Subscribe<CrewFigureChanged>(e => events.Add(e.CrewId + ":" + e.How));
            var provider = new GunStationProvider();
            GameObject gun = null, hatPrefab = null;
            CrewAttachment hat = null;
            FigureDrillTask drill = null;
            try
            {
                gun = new GameObject("vc_scenario_gun");
                gun.transform.SetParent(boat, false);
                gun.transform.localPosition = new Vector3(1.5f, 2.14f, 1.0f);
                provider.Anchor = gun.transform;
                CrewStations.Register(provider);

                CrewFigures.RegisterPose(new CrewPoseDefinition(WaveId, CrewBodyParts.RightArm, f =>
                {
                    var r = f.Root;
                    f.PutHand(true, r.position + r.up * 2.0f + r.right * 0.25f + r.forward * 0.1f, r.position + r.up * 1.4f + r.right * 0.6f);
                }, CrewPose.Stand));
                s.Check(CrewFigures.HasPose(WaveId) && CrewFigures.HasPose(CrewFigures.RamPoseId), "poses registered");
                bool refused = false;
                try { CrewFigures.RegisterPose(new CrewPoseDefinition { Id = "vc.mine" }); } catch (ArgumentException) { refused = true; }
                s.Check(refused, "a 'vc.' id is refused");

                s.Step("the drill");
                drill = new FigureDrillTask(CrewStations.Get(GunStationProvider.Key));
                VirtualCrewApi.Tasks.Submit(drill, "vc.scenario");
                yield return s.WaitUntil(() => drill.Status == CrewTaskStatus.Finished || drill.CurrentStage?.Label == "standing" && drill.Status == CrewTaskStatus.Working, 120f, "at work");
                s.Require(drill.Status != CrewTaskStatus.Finished, "the drill started (" + drill.Result + ")");
                var man = drill.Assigned[0] as Crewman;
                string id = man.Id;
                Transform root = CrewFigures.Root(id), head = CrewFigures.Bone(id, "Head"), handR = CrewFigures.Bone(id, "Hand_R");
                s.Check(root && head && handR, "figure, head and right hand found by id");
                s.Check(CrewFigures.IsPosable(id), "posable (Player Model)");
                s.Check(CrewFigures.Root("nobody") == null && CrewFigures.Bone(id, "NoSuchBone") == null, "nothing for a stranger or a missing bone");
                // The look target: two metres to his right, at eye height, fixed when the wave starts.
                // Kept in the boat's frame: a world point left behind as the ship sails drifts aft and below him.
                Vector3? lookLocal = null;
                drill.Look = () => lookLocal.HasValue ? boat.TransformPoint(lookLocal.Value) : (Vector3?)null;

                // Each frame: the head's height and yaw against the root, and the right hand's height and reach.
                var stats = new Dictionary<string, List<Vector4>>();
                while (drill.Status != CrewTaskStatus.Finished)
                {
                    string stage = drill.Status == CrewTaskStatus.Working && drill.StatusText == drill.CurrentStage?.Label ? drill.CurrentStage.Label : null;
                    if (stage == "standing" && root)
                        lookLocal = boat.InverseTransformPoint(root.position + root.right * 2f + root.up * 1.6f);
                    if (stage != null && root && head && handR)
                    {
                        Quaternion rel = Quaternion.Inverse(root.rotation) * head.rotation;
                        if (!stats.TryGetValue(stage, out var list)) stats[stage] = list = new List<Vector4>();
                        Vector3 hand = root.InverseTransformPoint(handR.position);
                        list.Add(new Vector4(root.InverseTransformPoint(head.position).y, YawOf(rel), hand.y, hand.z));
                    }
                    yield return null;
                }
                s.Check(drill.Result?.Outcome == CrewTaskOutcome.Completed, "completed (" + drill.Result + ")");
                Vector4 Last(string st, int skip = 0) => stats.TryGetValue(st, out var l) && l.Count > 0 ? l[l.Count - 1] : new Vector4(float.NaN, float.NaN, float.NaN, float.NaN);
                float Range(string st, int axis) => stats.TryGetValue(st, out var l) && l.Count > 0 ? l.Max(v => v[axis]) - l.Min(v => v[axis]) : 0f;
                var stand = Last("standing"); var wave = Last("waving"); var crouch = Last("crouching");
                s.Note("poses", new { looking = Last("looking").ToString("F2"), raising = Last("raising").ToString("F2"), stand = stand.ToString("F2"), wave = wave.ToString("F2"), crouch = crouch.ToString("F2"), ramReach = Range("ramming", 3).ToString("F2"), frames = stats.ToDictionary(p => p.Key, p => p.Value.Count) });
                s.Check(wave.z - stand.z > 0.4f, "the mod's pose raised his right hand (" + (wave.z - stand.z).ToString("F2") + " m)");
                float turn = Mathf.Abs(Mathf.DeltaAngle(stand.y, wave.y));
                var looking = Last("looking");
                s.Check(Mathf.Abs(looking.x - stand.x) < 0.1f, "looking level doesn't stoop him (" + (looking.x - stand.x).ToString("F2") + " m)");
                s.Check(turn > 30f, "his head turned toward the point beside him (" + turn.ToString("F0") + "°)");
                s.Check(stand.x - crouch.x > 0.15f, "Crouch lowered his head (" + (stand.x - crouch.x).ToString("F2") + " m)");
                s.Check(Range("ramming", 3) > 0.12f, "Ram moved his hands in and out (" + Range("ramming", 3).ToString("F2") + " m)");
                var after = Last("done");
                s.Check(Mathf.Abs(after.z - stand.z) < 0.25f, "the hand came back down after (" + (after.z - stand.z).ToString("F2") + " m)");

                s.Step("a hat");
                hatPrefab = GameObject.CreatePrimitive(PrimitiveType.Cube);
                hatPrefab.transform.localScale = new Vector3(0.25f, 0.08f, 0.25f);
                hatPrefab.SetActive(false);
                hat = CrewFigures.Attach("vc.scenario", id, "Head", hatPrefab, new Vector3(0f, 0.2f, 0f), Quaternion.identity);
                head = CrewFigures.Bone(id, "Head");
                s.Check(hat.Current && hat.Current.transform.parent && hat.Current.transform.parent.parent == head, "the hat is on his head");
                s.Check(hat.Current && Mathf.Abs(hat.Current.transform.lossyScale.x - 0.25f) < 0.01f && Mathf.Abs((hat.Current.transform.position - head.position).magnitude - 0.2f) < 0.02f,
                    "the hat keeps its own size, 0.2 m from the head bone (" + (hat.Current ? hat.Current.transform.lossyScale.x.ToString("F3") : "-") + ")");
                s.Check(hat.Current && !hat.Current.GetComponent<Collider>().enabled, "its collider is off");
                // Re-dress him as the appearance editor does: the same look, again.
                var body = H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance");
                var bodyOf = body.GetType().GetMethod("TryGetCrewBody", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                var live = bodyOf?.Invoke(body, new object[] { man });
                live?.GetType().GetMethod("RefreshAppearance").Invoke(live, new object[] { man.Appearance });
                Object.Destroy(hat.Current);   // as if it went with the old parts
                yield return null;
                typeof(CrewFigures).GetMethod("Changed", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Invoke(null, new object[] { id, FigureChange.Redressed });
                yield return s.Seconds(0.5f);
                s.Check(hat.Current && hat.Current.transform.parent && hat.Current.transform.parent.parent == CrewFigures.Bone(id, "Head"), "the hat is back after re-dressing");
                s.Check(events.Contains(id + ":Redressed"), "CrewFigureChanged said so (" + string.Join(", ", events.ToArray()) + ")");
                hat.Dispose();
                yield return null;
                s.Check(!hat.Current && CrewFigures.DetachAll("vc.scenario") == 0, "disposed, it's gone");
                s.Check(failures.Count == 0, "no handler failures (" + string.Join("; ", failures.ToArray()) + ")");
            }
            finally
            {
                if (drill != null && drill.Status != CrewTaskStatus.Finished) mgr.Tasks.Cancel(drill, "scenario cleanup");
                CrewFigures.DetachAll("vc.scenario");
                CrewFigures.UnregisterPose(WaveId);
                CrewStations.Unregister(provider);
                if (gun) Object.Destroy(gun);
                if (hatPrefab) Object.Destroy(hatPrefab);
                sub.Dispose();
                ApiHost.HandlerFailed -= onFailed;
            }
        }

        // The head's turn about the root's up: of its local axes, the one lying flattest, measured round from forward.
        // The axis is picked on the first sample (standing) and kept, so every sample measures the same one.
        private Vector3? _axis;

        private float YawOf(Quaternion rel)
        {
            if (!_axis.HasValue)
            {
                float flattest = -1f;
                foreach (var axis in new[] { Vector3.forward, Vector3.right, Vector3.up })
                {
                    Vector3 v = rel * axis;
                    float flat = new Vector2(v.x, v.z).magnitude;
                    if (flat > flattest) { flattest = flat; _axis = axis; }
                }
            }
            Vector3 w = rel * _axis.Value;
            return Mathf.Atan2(w.x, w.z) * Mathf.Rad2Deg;
        }
    }
}

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>Three aims (step M4): a target he can hold, one outside his arc, one lost.</summary>
    internal sealed class AimDrillTask : StationTask
    {
        public Func<Vector3?> Target = () => null;
        public readonly List<string> Results = new List<string>();
        public Transform Held;
        public float HeldOffAim = float.NaN;
        public bool HeldShown;
        public Vector3? AimedAt;
        private readonly GameObject _musket;

        public AimDrillTask(CrewStationRef station, GameObject musket) : base(station) { _musket = musket; }
        public override string Label => "Aim drill";
        public override int Priority => CrewPriorities.Lanterns + 1;

        protected override IEnumerable<WorkStage> Stages
        {
            get
            {
                yield return new WorkStage { Label = "make ready", Duration = new GameSeconds(2), Pose = CrewPose.Stand, HeldPrefab = _musket };
                yield return WorkStage.Aim("aim", () => Target(), toleranceDegrees: 3f, arcDegrees: 70f, holdSeconds: 0.6, giveUpSeconds: 10, onDone: c =>
                {
                    Results.Add("aim:" + c.Aim);
                    Held = c.HeldItem(c.Crew[0]);
                    AimedAt = Target();
                    if (Held && AimedAt.HasValue)
                        HeldOffAim = Vector3.Angle(Held.forward, AimedAt.Value - Held.position);
                    HeldShown = Held && Held.gameObject.activeInHierarchy;
                });
                yield return WorkStage.Aim("behind him", () => Target(), 3f, 30f, 0.6, 3, onDone: c => Results.Add("behind:" + c.Aim));
                yield return WorkStage.Aim("lost", () => null, 3f, 60f, 0.6, 2, CrewFigures.PistolPoseId, c => Results.Add("lost:" + c.Aim));
                yield return WorkStage.Work("stand down", 1, CrewPose.Stand);
            }
        }
    }

    [Scenario("api.aim", "at_sea_crewed", Tags = "api,tasks", Dirties = true)]
    public sealed class ApiAimScenario : Scenario
    {
        public override string Description => "Crew API step M4: an aiming stage turns a crewman toward a moving target off the side, he presents a musket and the stage ends on aim with the musket pointing at it; a target behind him, outside his arc, ends with GaveUp; a lost target (null) ends with Lost.";
        public override float TimeoutSec => 240f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("a deckhand awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);
            var boat = ShoreKit.Boat();
            s.Require(boat, "the crew's boat");
            var failures = new List<string>();
            Action<string, Exception> onFailed = (who, ex) => failures.Add(ex.Message);
            ApiHost.HandlerFailed += onFailed;
            var provider = new GunStationProvider();
            GameObject gun = null, musket = null;
            AimDrillTask drill = null;
            try
            {
                gun = new GameObject("vc_scenario_gun");
                gun.transform.SetParent(boat, false);
                gun.transform.localPosition = new Vector3(1.5f, 2.14f, 1.0f);
                provider.Anchor = gun.transform;
                CrewStations.Register(provider);
                musket = GameObject.CreatePrimitive(PrimitiveType.Cube);
                musket.name = "vc_scenario_musket";
                musket.transform.localScale = new Vector3(0.05f, 0.05f, 1.2f);
                musket.SetActive(false);

                drill = new AimDrillTask(CrewStations.Get(GunStationProvider.Key), musket);
                VirtualCrewApi.Tasks.Submit(drill, "vc.scenario");
                yield return s.WaitUntil(() => drill.Status == CrewTaskStatus.Finished || drill.CurrentStage?.Label == "make ready" && drill.Status == CrewTaskStatus.Working, 120f, "at the station");
                s.Require(drill.Status != CrewTaskStatus.Finished, "the drill started (" + drill.Result + ")");
                var man = drill.Assigned[0] as Crewman;
                Transform root = CrewFigures.Root(man.Id);
                s.Require(root, "his figure");

                // A target 15 m out, 50° to his right, drifting aft at 1 m/s, riding with the boat.
                Vector3 startFwd = boat.InverseTransformDirection(root.forward);
                Vector3 startAt = boat.InverseTransformPoint(root.position);
                Vector3 targetLocal = startAt + Quaternion.Euler(0f, 50f, 0f) * startFwd * 15f + Vector3.up * 1.4f;
                float t0 = -1f;
                drill.Target = () =>
                {
                    if (t0 < 0f) t0 = Time.time;
                    return boat.TransformPoint(targetLocal + Vector3.back * (Time.time - t0));
                };
                float startYaw = root.eulerAngles.y;
                yield return s.WaitUntil(() => drill.Status == CrewTaskStatus.Finished || drill.Results.Count >= 1, 30f, "the first aim");
                float turned = Mathf.Abs(Mathf.DeltaAngle(startYaw, root.eulerAngles.y));
                Vector3 toTarget = drill.AimedAt.HasValue ? drill.AimedAt.Value - root.position : Vector3.zero;
                toTarget = Vector3.ProjectOnPlane(toTarget, root.up);
                float bodyOff = Vector3.Angle(Vector3.ProjectOnPlane(root.forward, root.up), toTarget);
                s.Note("aim", new { turned, bodyOff, drill.HeldOffAim, held = drill.Held ? drill.Held.name : "none" });
                s.Check(drill.Results.FirstOrDefault() == "aim:OnAim", "on aim (" + drill.Results.FirstOrDefault() + ")");
                s.Check(turned > 25f, "he turned toward the target (" + turned.ToString("F0") + "°)");
                s.Check(bodyOff < 8f, "facing it when the stage ended (" + bodyOff.ToString("F1") + "° off)");
                s.Check(drill.Held && drill.HeldOffAim < 10f, "the musket points at it (" + drill.HeldOffAim.ToString("F1") + "° off)");
                s.Check(drill.HeldShown, "the musket is shown (its prefab is kept inactive)");

                // Now the target jumps to behind him: outside a 30° arc.
                targetLocal = startAt - startFwd * 15f + Vector3.up * 1.4f;
                t0 = Time.time;
                yield return s.WaitUntil(() => drill.Status == CrewTaskStatus.Finished, 40f, "the drill finished");
                s.Note("results", drill.Results);
                s.Check(drill.Results.Contains("behind:GaveUp"), "outside his arc he gave up");
                s.Check(drill.Results.Contains("lost:Lost"), "a lost target ends Lost");
                s.Check(drill.Result?.Outcome == CrewTaskOutcome.Completed, "completed (" + drill.Result + ")");
                s.Check(failures.Count == 0, "no handler failures (" + string.Join("; ", failures.ToArray()) + ")");
            }
            finally
            {
                if (drill != null && drill.Status != CrewTaskStatus.Finished) mgr.Tasks.Cancel(drill, "scenario cleanup");
                CrewStations.Unregister(provider);
                if (gun) Object.Destroy(gun);
                if (musket) Object.Destroy(musket);
                ApiHost.HandlerFailed -= onFailed;
            }
        }
    }
}

namespace SailwindVirtualCrew.Harness.Scenarios
{
    [Scenario("api.hits", "at_sea_crewed", Tags = "api,tasks", Dirties = true)]
    public sealed class ApiHitsScenario : Scenario
    {
        public override string Description => "Crew API step M5: a ray through a working crewman's chest finds him (body), one past his head at eye height finds his head, one over him finds nobody; a blast beside him finds him and one far off doesn't; knocking him down abandons his task, lays him flat, says so by event, and he gets up after the time given.";
        public override float TimeoutSec => 240f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("a deckhand at work");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);
            var boat = ShoreKit.Boat();
            s.Require(boat, "the crew's boat");
            var failures = new List<string>();
            Action<string, Exception> onFailed = (who, ex) => failures.Add(ex.Message);
            ApiHost.HandlerFailed += onFailed;
            var events = new List<string>();
            var sub = VirtualCrewApi.Events.Subscribe<CrewKnockDownChanged>(e => events.Add((e.Down ? "down:" : "up:") + e.Reason));
            var provider = new GunStationProvider();
            GameObject gun = null;
            StationTask work = null;
            try
            {
                gun = new GameObject("vc_scenario_gun");
                gun.transform.SetParent(boat, false);
                gun.transform.localPosition = new Vector3(1.5f, 2.14f, 1.0f);
                provider.Anchor = gun.transform;
                CrewStations.Register(provider);
                work = new FigureDrillTask(CrewStations.Get(GunStationProvider.Key));
                VirtualCrewApi.Tasks.Submit(work, "vc.scenario");
                yield return s.WaitUntil(() => work.Status == CrewTaskStatus.Finished || work.CurrentStage?.Label == "standing" && work.Status == CrewTaskStatus.Working, 120f, "at work");
                s.Require(work.Status != CrewTaskStatus.Finished, "at work (" + work.Result + ")");
                yield return s.Seconds(1f);
                var man = work.Assigned[0] as Crewman;
                Transform root = CrewFigures.Root(man.Id);
                s.Require(root, "his figure");

                s.Step("rays");
                Vector3 chest = root.position + root.up * 1.15f, eye = root.position + root.up * 1.62f;
                var hit = CrewFigures.Raycast(chest + root.forward * 3f, -root.forward, 10f);
                s.Note("chest", hit?.ToString());
                s.Check(hit.HasValue && hit.Value.CrewId == man.Id && hit.Value.Part == "body", "a shot at his chest hits his body (" + hit + ")");
                s.Check(hit.HasValue && Mathf.Abs(hit.Value.Distance - 3f) < 0.35f, "about 3 m along the ray");
                var head = CrewFigures.Raycast(eye + root.right * 3f, -root.right, 10f);
                s.Note("head", head?.ToString());
                s.Check(head.HasValue && head.Value.CrewId == man.Id && head.Value.Part == "head", "a shot across his eyes hits his head (" + head + ")");
                var over = CrewFigures.Raycast(root.position + root.up * 2.6f + root.forward * 3f, -root.forward, 10f);
                s.Check(!over.HasValue || over.Value.CrewId != man.Id, "a shot over him misses him");
                var shortRay = CrewFigures.Raycast(chest + root.forward * 3f, -root.forward, 2f);
                s.Check(!shortRay.HasValue || shortRay.Value.CrewId != man.Id, "a shot that stops short misses him");
                var blast = CrewFigures.Within(chest + root.right * 0.8f, 1f);
                s.Note("blast", blast.Select(b => b.ToString()).ToArray());
                s.Check(blast.Any(b => b.CrewId == man.Id), "a blast beside him finds him");
                s.Check(!CrewFigures.Within(chest + root.right * 6f, 1f).Any(b => b.CrewId == man.Id), "one 6 m off doesn't");

                s.Step("knocked down");
                float t0 = Time.time;
                s.Check(CrewFigures.KnockDown(man.Id, 4, "splinters"), "knocked down");
                s.Check(!CrewFigures.KnockDown(man.Id, 4), "not twice");
                yield return s.Seconds(0.2f);
                s.Check(work.Result?.Outcome == CrewTaskOutcome.Abandoned, "his task was abandoned (" + work.Result + ")");
                yield return s.WaitUntil(() => CrewFigures.IsDown(man.Id) && events.Count > 0, 5f, "down");
                yield return s.Seconds(2f);
                var hips = CrewFigures.Bone(man.Id, "Hips") ?? CrewFigures.Bone(man.Id, "Spine_01");
                float hipsUp = hips ? root.InverseTransformPoint(hips.position).y : float.NaN;
                Vector3 eyeNow = CrewFigures.Bone(man.Id, "Head") ? CrewFigures.Bone(man.Id, "Head").position : Vector3.zero;
                float headUp = root.InverseTransformPoint(eyeNow).y;
                s.Note("down", new { hipsUp, headUp, status = (mgr.Tasks.TasksOf(man).FirstOrDefault()?.StatusText) });
                s.Check(headUp < 0.6f, "he lies flat (head " + headUp.ToString("F2") + " m up)");
                s.Check(events.FirstOrDefault() == "down:splinters", "the event said he went down (" + string.Join(", ", events.ToArray()) + ")");
                yield return s.WaitUntil(() => !CrewFigures.IsDown(man.Id), 10f, "up again");
                float downFor = Time.time - t0;
                s.Check(!CrewFigures.IsDown(man.Id) && downFor >= 3.5f && downFor < 7f, "up after about 4 s (" + downFor.ToString("F1") + " s)");
                s.Check(events.Contains("up:splinters"), "the event said he is up");
                yield return s.Seconds(2.5f);
                head = null;
                float headAfter = CrewFigures.Bone(man.Id, "Head") ? CrewFigures.Root(man.Id).InverseTransformPoint(CrewFigures.Bone(man.Id, "Head").position).y : 0f;
                s.Check(headAfter > 1.3f, "standing again (head " + headAfter.ToString("F2") + " m up)");
                s.Check(failures.Count == 0, "no handler failures (" + string.Join("; ", failures.ToArray()) + ")");
            }
            finally
            {
                if (work != null && work.Status != CrewTaskStatus.Finished) mgr.Tasks.Cancel(work, "scenario cleanup");
                CrewStations.Unregister(provider);
                if (gun) Object.Destroy(gun);
                sub.Dispose();
                ApiHost.HandlerFailed -= onFailed;
            }
        }
    }

    internal sealed class PoseGalleryTask : StationTask
    {
        public static int Stage;
        public Func<Vector3?> Look = () => null;
        public GameObject Musket, Pistol;
        public PoseGalleryTask(CrewStationRef station) : base(station) { }
        public override string Label => "Pose gallery";
        public override int Priority => CrewPriorities.Lanterns + 1;

        private WorkStage S(int n, string label, CrewPose pose, string poseId = null, bool look = false, GameObject held = null) => new WorkStage
        {
            Label = label, Duration = new GameSeconds(1), Pose = pose, PoseId = poseId, HeldPrefab = held,
            LookAt = look ? (Func<Vector3?>)(() => Look()) : null,
            Until = () => Stage > n, Timeout = new RealSeconds(300),
        };

        protected override IEnumerable<WorkStage> Stages
        {
            get
            {
                yield return S(0, "standing", CrewPose.Stand);
                yield return S(1, "looking", CrewPose.Stand, look: true);
                yield return S(2, "waving", CrewPose.Stand, ApiPoseGalleryScenario.WaveId, look: true);
                yield return S(3, "crouching", CrewPose.Crouch);
                yield return S(4, "ramming", CrewPose.Ram);
                yield return S(5, "musket", CrewPose.Stand, CrewFigures.MusketPoseId, held: Musket);
                yield return S(6, "pistol", CrewPose.Stand, CrewFigures.PistolPoseId, held: Pistol);
                yield return S(7, "done", CrewPose.Stand);
            }
        }
    }

    // Not a check: photographs each step M pose from beside the crewman, for looking at by eye.
    [Scenario("api.pose_gallery", "at_sea_crewed", Tags = "gallery", Dirties = true)]
    public sealed class ApiPoseGalleryScenario : Scenario
    {
        public const string WaveId = "vc_gallery.wave";
        public override string Description => "Photographs a crewman in each Crew API step M pose (look, a mod's wave, crouch, ram, musket, pistol, a hat, knocked down), from his front quarter. For review by eye; it checks only that the drill ran.";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Step("a deckhand awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);
            var boat = ShoreKit.Boat();
            s.Require(boat, "the crew's boat");
            var provider = new GunStationProvider();
            GameObject gun = null, hatPrefab = null, musket = null, pistol = null;
            CrewAttachment hat = null;
            PoseGalleryTask drill = null;
            try
            {
                gun = new GameObject("vc_scenario_gun");
                gun.transform.SetParent(boat, false);
                gun.transform.localPosition = new Vector3(1.5f, 2.14f, 1.0f);
                provider.Anchor = gun.transform;
                CrewStations.Register(provider);
                if (!CrewFigures.HasPose(WaveId))
                    CrewFigures.RegisterPose(new CrewPoseDefinition(WaveId, CrewBodyParts.RightArm, f =>
                    {
                        var r = f.Root;
                        f.PutHand(true, r.position + r.up * 2.0f + r.right * 0.25f + r.forward * 0.1f, r.position + r.up * 1.4f + r.right * 0.6f);
                    }, CrewPose.Stand));
                musket = GameObject.CreatePrimitive(PrimitiveType.Cube);
                musket.name = "vc_gallery_musket";
                musket.transform.localScale = new Vector3(0.05f, 0.05f, 1.2f);
                musket.SetActive(false);
                pistol = GameObject.CreatePrimitive(PrimitiveType.Cube);
                pistol.name = "vc_gallery_pistol";
                pistol.transform.localScale = new Vector3(0.04f, 0.08f, 0.3f);
                pistol.SetActive(false);

                PoseGalleryTask.Stage = 0;
                drill = new PoseGalleryTask(CrewStations.Get(GunStationProvider.Key)) { Musket = musket, Pistol = pistol };
                VirtualCrewApi.Tasks.Submit(drill, "vc.scenario");
                yield return s.WaitUntil(() => drill.Status == CrewTaskStatus.Finished || drill.CurrentStage?.Label == "standing" && drill.Status == CrewTaskStatus.Working, 120f, "at work");
                s.Require(drill.Status != CrewTaskStatus.Finished, "the drill started (" + drill.Result + ")");
                string id = (drill.Assigned[0] as Crewman).Id;

                hatPrefab = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                hatPrefab.transform.localScale = new Vector3(0.32f, 0.04f, 0.32f);
                hatPrefab.SetActive(false);
                hat = CrewFigures.Attach("vc.scenario", id, "Head", hatPrefab, new Vector3(0f, 0.2f, 0f), Quaternion.identity);

                Vector3 lookLocal = Vector3.zero;
                drill.Look = () => boat.TransformPoint(lookLocal);
                string[] labels = { "standing", "looking", "waving", "crouching", "ramming", "musket", "pistol" };
                for (int i = 0; i < labels.Length; i++)
                {
                    PoseGalleryTask.Stage = i;
                    float until = Time.realtimeSinceStartup + 20f;
                    while (drill.CurrentStage?.Label != labels[i] && drill.Status != CrewTaskStatus.Finished && Time.realtimeSinceStartup < until) yield return null;
                    var root = CrewFigures.Root(id);
                    if (!root) break;
                    if (i == 0) lookLocal = boat.InverseTransformPoint(root.position + root.right * 2f + Vector3.up * 1.6f);
                    yield return new WaitForSecondsRealtime(i == 4 ? 0.9f : 2f);
                    root = CrewFigures.Root(id);
                    var at = root.position + Vector3.up * 1.0f;
                    yield return s.Screenshot((i + 1) + "-" + labels[i], new { position = V(at + root.forward * 2.4f + root.right * 1.3f + Vector3.up * 0.3f), lookAt = V(at) });
                    if (i == 4)
                    {
                        yield return new WaitForSecondsRealtime(0.8f);
                        root = CrewFigures.Root(id);
                        at = root.position + Vector3.up * 1.0f;
                        yield return s.Screenshot("5b-ramming", new { position = V(at + root.forward * 2.4f + root.right * 1.3f + Vector3.up * 0.3f), lookAt = V(at) });
                    }
                    s.Note(labels[i], drill.CurrentStage?.Label);
                }
                PoseGalleryTask.Stage = 99;
                yield return new WaitForSecondsRealtime(1f);
                s.Step("knocked down");
                CrewFigures.KnockDown(id, 8f, "gallery");
                yield return new WaitForSecondsRealtime(2.5f);
                var r2 = CrewFigures.Root(id);
                if (r2)
                {
                    var at2 = r2.position + Vector3.up * 0.3f;
                    yield return s.Screenshot("8-knocked-down", new { position = V(at2 + r2.right * 2.6f + Vector3.up * 1.6f), lookAt = V(at2) });
                }
                s.Check(true, "photographed");
            }
            finally
            {
                PoseGalleryTask.Stage = 99;
                hat?.Dispose();
                CrewStations.Unregister(provider);
                if (gun) Object.Destroy(gun);
                if (hatPrefab) Object.Destroy(hatPrefab);
                if (musket) Object.Destroy(musket);
                if (pistol) Object.Destroy(pistol);
            }
        }

        private static float[] V(Vector3 v) => new[] { v.x, v.y, v.z };
    }
}
