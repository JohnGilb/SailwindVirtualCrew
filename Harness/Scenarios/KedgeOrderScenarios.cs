using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>The kedging feature itself (KedgeOperation, KedgeSwimTask, KedgeHaulTask), driven by its orders.</summary>
    internal static class KedgeKit
    {
        private const string Type = "SailwindVirtualCrew.KedgeOperation";

        public static object Op => H.Get(Type + ".Current");
        public static string Stage => Op is object op ? H.Get(op, "At").ToString() : "None";
        public static object Of(string member) => Op is object op ? H.Get(op, member) : null;
        public static bool SkipSwim { set => H.Set(Type + ".SkipSwim", value); }
        public static string Describe => Op is object op ? (string)H.Call(op, "Describe") : "no kedge";

        public static bool Order(Vector3 spot) => (bool)TaskKit.Internal("CrewCommands", "Kedge", CommandSource.Harness, spot);
        public static bool Stop() => (bool)TaskKit.Internal("CrewCommands", "StopKedging", CommandSource.Harness);

        public static KedgeSwimTask Swim(VirtualCrewManager mgr) => mgr.Tasks.Tasks.OfType<KedgeSwimTask>().FirstOrDefault(t => t.Status != CrewTaskStatus.Finished);
        public static KedgeHaulTask Haul(VirtualCrewManager mgr) => mgr.Tasks.Tasks.OfType<KedgeHaulTask>().FirstOrDefault(t => t.Status != CrewTaskStatus.Finished);
        public static string StepOf(KedgeSwimTask swim) => swim == null ? "none" : H.Get(swim, "At").ToString();

        public static List<string> Said(ScenarioContext s, long mark) =>
            s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke"))
                .Select(r => (r.TryGetValue("data", out var d) ? d as Dictionary<string, object> : null)?["Reason"]?.ToString())
                .Where(k => k != null && k.Contains("kedge")).ToList();

        public static bool CountsAsHeld() =>
            (bool)TaskKit.Internal("MooringLocator", "IsCurrentBoatAnchoredFast")
            || (bool)H.CallStatic("SailwindVirtualCrew.VirtualCrewManager", "IsCurrentBoatMooredOrAnchored");

        /// <summary>Everything the kedge took hold of is let go.</summary>
        public static void CheckLetGo(ScenarioContext s, KedgeLab lab, string name)
        {
            s.Check(!s.Mgr.crewWinchInstructions.ContainsKey(lab.Winch), name + ": the anchor winch is let go");
            s.Check(Haul(s.Mgr) == null, name + ": nobody is hauling any more");
            s.Check(!GameObject.Find("VC_KedgeMarker"), name + ": the marker is gone");
            s.Check(!lab.Helm || !(bool)H.Get(lab.Helm, "locked"), name + ": the helm is free");
        }

        public static IEnumerator Ready(ScenarioContext s, KedgeLab lab, int deckhands)
        {
            yield return lab.Quiet();
            TaskKit.Internal("ChatterSystem", "ResetGate");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, deckhands);
        }

        /// <summary>A spot so far off the bow, a little to one side of dead ahead.</summary>
        public static Vector3 Ahead(KedgeLab lab, KedgeLab.Track track, float distance, float off = 0f)
        {
            Vector3 dir = KedgeLab.SpotOf(track) - lab.BowPoint;
            dir.y = 0f;
            return lab.BowPoint + Quaternion.Euler(0f, off, 0f) * dir.normalized * distance;
        }
    }

    /// <summary>Phase 2: the order, its refusals, the haul and its end, without the swim.</summary>
    [Scenario("kedge.order", "at_sea_crewed", Tags = "kedge,tasks", Dirties = true)]
    public sealed class KedgeOrderScenario : Scenario
    {
        public override string Description => "Kedge here, with the anchor put straight on the spot: spots out of reach or too near become the nearest that works, a rope that reaches no ground is refused with a line, the wheel offers the order over open water, the crew haul her home on the winch with the helm amidships and she doesn't count as anchored meanwhile; stopped half way the anchor stays down and counts again; an order to raise the anchor takes it over.";
        public override float TimeoutSec => 900f;

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Step("ship and water");
            var lab = new KedgeLab(s);
            yield return KedgeKit.Ready(s, lab, 2);
            s.Note("safetyMonitors", SafetyMonitor.Carriers());
            var track = lab.OpenWater(7f, 60f);
            yield return lab.MoveTo(track, 60f);
            KedgeKit.SkipSwim = true;
            try
            {
                yield return Body(s, lab, track);
            }
            finally
            {
                KedgeKit.SkipSwim = false;
            }
        }

        private static IEnumerator Body(ScenarioContext s, KedgeLab lab, KedgeLab.Track track)
        {
            s.Step("too close and too far");
            // With the swim, which stops cleanly before the anchor has left the bow.
            KedgeKit.SkipSwim = false;
            foreach (float asked in new[] { 0f, 5f, 120f, 1000f })
            {
                Vector3 pick = KedgeKit.Ahead(lab, track, asked);
                s.Require(KedgeKit.Order(pick), "an order for " + asked + " m off is taken");
                Vector3 went = (Vector3)KedgeKit.Of("SpotWorld");
                float off = KedgeLab.Flat(lab.BowPoint, went), height = lab.BowPoint.y - lab.Sea + lab.DepthAt(went.x, went.z);
                s.Note("asked " + asked, "goes " + KedgeLab.F(off) + " m off, bow " + KedgeLab.F(height) + " m above the ground");
                s.Check(KedgeRules.Check(off, height, lab.Rope.maxLength) == KedgeRefusal.None, "it goes to a spot that works");
                s.Check(asked < off ? off - KedgeRules.NearestDistance(height) < 5f : KedgeRules.FurthestDistance(lab.Rope.maxLength, height) - off < 5f,
                    "the nearest to the one asked for");
                if (asked > 1f)
                    s.Check(Vector3.Angle(Level(went - lab.BowPoint), Level(pick - lab.BowPoint)) < 1f, "on the same bearing");
                KedgeKit.Stop();
                yield return s.WaitUntil(() => KedgeKit.Op == null, 10f, "stopped");
            }
            KedgeKit.SkipSwim = true;

            s.Step("refusals");
            long mark = s.TraceMark();
            float rope = lab.Rope.maxLength;
            lab.Rope.maxLength = 8f;
            s.Check(!KedgeKit.Order(KedgeKit.Ahead(lab, track, 6f)), "with too little rope for the depth it is refused");
            lab.Rope.maxLength = rope;
            s.Check(KedgeKit.Stage == "None", "nothing under way after a refusal");
            s.Check(!KedgeKit.Stop(), "nothing to stop");
            yield return s.Seconds(1f);
            s.Check(KedgeKit.Said(s, mark).Contains("fail.kedge"), "a deckhand says why");

            s.Step("the wheel");
            // Wherever the sea shows between hull and sails from where the Captain stands.
            object view = null;
            for (int turn = 0; turn < 24 && (view == null || !(bool)H.Get(view, "LookingAtSea")); turn++)
            {
                Vector3 aim = Camera.main.transform.position + Quaternion.Euler(0f, turn * 15f, 0f) * Vector3.forward * 30f;
                yield return s.Cmd("look", new { at = new object[] { aim.x, lab.Sea, aim.z } });
                yield return s.Seconds(0.3f);
                view = H.CallStatic("SailwindVirtualCrew.UI.CommandWheelController", "ReadOpenViewState", s.Mgr);
            }
            s.Check((bool)H.Get(view, "LookingAtSea"), "the Captain can see the water");
            s.Note("wheel", "looking at sea " + H.Get(view, "LookingAtSea") + ", can kedge " + H.Get(view, "CanKedge") + ", " + H.Get(view, "KedgeDistance") + " m, limit " + H.Get(view, "KedgeLimit") + ", refusal " + H.Get(view, "KedgeRefusal"));
            s.Check((bool)H.Get(view, "CanKedge"), "looking at open water, the wheel offers Kedge Here");

            s.Step("hauled home");
            mark = s.TraceMark();
            float start = Time.time;
            s.Require(KedgeKit.Order(KedgeKit.Ahead(lab, track, 50f)), "the order is taken");
            s.Check(!KedgeKit.Order(KedgeKit.Ahead(lab, track, 40f)), "a second is refused");
            yield return s.WaitUntil(() => lab.Anchor.IsSet(), 20f, "the anchor sets");
            s.Check(!KedgeKit.CountsAsHeld(), "she doesn't count as lying at anchor");
            yield return s.WaitUntil(() => KedgeKit.Haul(s.Mgr)?.Status == CrewTaskStatus.Working, 40f, "a deckhand takes the winch");
            s.Check(s.Mgr.crewWinchInstructions.ContainsKey(lab.Winch), "and works it");
            float from = lab.Distance, turnedFrom = lab.Boat.rotation.eulerAngles.y;
            yield return TaskKit.GameSeconds(s, 12f, 40f, 1f);
            s.Check(lab.Distance < from - 2f, "she comes (" + KedgeLab.F(from) + " -> " + KedgeLab.F(lab.Distance) + " m)");
            s.Check(!lab.Helm || Mathf.Abs(lab.Helm.currentInput) < 1f, "the helm is held amidships");
            s.Note("hauling", KedgeKit.Haul(s.Mgr)?.StatusText + "; " + KedgeKit.Describe);
            yield return s.Screenshot("hauling", new { target = TaskKit.BoatTarget(), distance = 45, elevation = 25, azimuth = 120 });
            object op = KedgeKit.Op;
            yield return TaskKit.WaitQuiet(() => KedgeKit.Op == null, 240f, 2f);
            s.Note("home", H.Call(op, "Describe") + " after " + KedgeLab.F(Time.time - start) + " s, top speed " + H.Get(op, "TopSpeed")
                + " m/s, turned " + KedgeLab.F(Mathf.DeltaAngle(turnedFrom, lab.Boat.rotation.eulerAngles.y)) + " deg");
            s.Check(Equals(H.Get(op, "Outcome"), "home"), "she is hauled home (" + H.Get(op, "Outcome") + ")");
            s.Check(lab.RopeOut < 0.05f * lab.Rope.maxLength && !lab.Anchor.IsSet(), "the anchor is up");
            var said = KedgeKit.Said(s, mark);
            s.Note("said", string.Join(", ", said));
            s.Check(said.Contains("bark.kedge.set") && said.Contains("bark.kedge.home"), "the crew say it holds, and that it's home");
            yield return s.Seconds(1.5f);
            KedgeKit.CheckLetGo(s, lab, "home");

            s.Step("stopped half way");
            yield return lab.MoveTo(track, 60f);
            s.Require(KedgeKit.Order(KedgeKit.Ahead(lab, track, 50f)), "ordered again");
            yield return s.WaitUntil(() => KedgeKit.Haul(s.Mgr)?.Status == CrewTaskStatus.Working && lab.Anchor.IsSet(), 60f, "hauling");
            yield return TaskKit.GameSeconds(s, 8f, 30f, 1f);
            s.Check(KedgeKit.Stop(), "stopped");
            yield return s.Seconds(2f);
            s.Check(KedgeKit.Op == null && lab.Anchor.IsSet(), "the anchor stays down");
            s.Check(KedgeKit.CountsAsHeld(), "and she lies at anchor now");
            KedgeKit.CheckLetGo(s, lab, "stopped");
            float ropeOut = lab.RopeOut;
            yield return s.Seconds(5f);
            s.Check(Mathf.Abs(lab.RopeOut - ropeOut) < 0.1f, "the rope is left as it is");
            s.Check(!KedgeKit.Order(KedgeKit.Ahead(lab, track, 40f)), "no kedging with the anchor down");

            s.Step("the anchor wanted");
            yield return lab.MoveTo(track, 60f);
            s.Require(KedgeKit.Order(KedgeKit.Ahead(lab, track, 50f)), "ordered again");
            yield return s.WaitUntil(() => KedgeKit.Haul(s.Mgr)?.Status == CrewTaskStatus.Working && lab.Anchor.IsSet(), 60f, "hauling");
            // With the Captain's rank: one from the crew's own accord is refused, and the haul goes on.
            s.Check(!s.Mgr.Tasks.SubmitOrder(new SailWorkTask(null, "Drop Anchor", new[] { new WinchTarget(lab.Winch, 1f) }), CommandSource.System()).Accepted, "an order nobody gave is refused");
            s.Check(s.Mgr.Tasks.SubmitOrder(new SailWorkTask(null, "Drop Anchor", new[] { new WinchTarget(lab.Winch, 1f) }), CommandSource.Harness).Accepted, "the Captain's is taken");
            yield return s.Seconds(4f);
            s.Check(KedgeKit.Op == null, "an order for the anchor ends the kedge (" + KedgeKit.Describe + ")");
            s.Check(KedgeKit.Haul(s.Mgr) == null, "nobody goes on hauling");
            foreach (var task in s.Mgr.Tasks.Tasks.OfType<SailWorkTask>().ToList()) s.Mgr.Tasks.Cancel(task, "scenario over");
            lab.Stow();
        }

        private static Vector3 Level(Vector3 v) => new Vector3(v.x, 0f, v.z);
    }

    /// <summary>Phase 3: the swim.</summary>
    public abstract class KedgeSwimBase : Scenario
    {
        /// <summary>With one deckhand they haul only once they are back aboard.</summary>
        protected abstract bool Lone { get; }

        public override string Description => "Kedge here in full: a deckhand takes the anchor at the bow, leaps in, swims it to the spot, lets go and comes back aboard by a cleat without ever jumping about, going under the hull or being hit by her, while another hauls; then she is hauled home and the swimmer is free on deck.";
        public override float TimeoutSec => 900f;

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Step("ship and water");
            var lab = new KedgeLab(s);
            yield return KedgeKit.Ready(s, lab, Lone ? 1 : 2);
            if (Lone)
                foreach (var c in s.Mgr.Crew.Where(c => (bool)H.Call(s.Mgr, "IsDeckhandCapable", c)).Skip(1).ToList())
                    s.Mgr.FireCrew(c);
            var track = lab.OpenWater(7f, 60f);
            yield return lab.MoveTo(track, 60f);

            s.Step("the order");
            // The swell surges her about; the order is refused while she makes more than 0.7 m/s.
            yield return s.WaitUntil(() => new Vector2(lab.Boat.velocity.x, lab.Boat.velocity.z).magnitude < 0.5f, 60f, "she lies still");
            long mark = s.TraceMark();
            Vector3 spot = KedgeKit.Ahead(lab, track, 45f, 20f);
            Vector3 island = KedgeLab.IslandRoot().position;
            Vector3 spotFixed = spot - island;
            s.Require(KedgeKit.Order(spot), "the order is taken");
            object op = KedgeKit.Op;
            var boat = (Transform)TaskKit.Internal("CrewBoatContextResolver", "GetActiveWorldBoat");
            var hull = H.Get(H.Get(op, "Survey"), "Hull");
            yield return s.WaitUntil(() => KedgeKit.Swim(s.Mgr) != null && KedgeKit.Swim(s.Mgr).Assigned.Count > 0, 20f, "a deckhand goes");
            var task = KedgeKit.Swim(s.Mgr);
            var swimmer = task.AssignedCrewman;
            s.Note("swimmer", swimmer.Name + ", dexterity " + swimmer.Dexterity);

            // Watch every frame until they are done: where body and anchor are, and what step they are at.
            string step = null;
            float began = Time.time, stepAt = Time.time, letGoOff = float.NaN, anchorAtLetGo = float.NaN;
            float farthestJump = 0f, deepestInHull = 0f, worstGrip = 0f, worstAnchorSpeed = 0f;
            Vector3? last = null, lastAnchor = null;
            string jumpAt = null;
            var steps = new List<string>();
            var shot = new HashSet<string>();
            float deadline = Time.time + 300f;
            Vector3 offsetBefore = FloatingOriginManager.instance.outCurrentOffset;
            while (task.Status != CrewTaskStatus.Finished && Time.time < deadline)
            {
                yield return new WaitForEndOfFrame();
                string now = KedgeKit.StepOf(task);
                if (now != step)
                {
                    if (step != null) steps.Add(step + " " + KedgeLab.F(Time.time - stepAt) + " s");
                    step = now;
                    stepAt = Time.time;
                    s.Note("at " + now, KedgeKit.Describe);
                    // The game moves the world under them while they are out, as it does every 512 m.
                    var origin = FloatingOriginManager.instance;
                    if (now == "Out" && !GameState.waitingForShift)
                        H.Call(origin, "ShiftSmoothly", origin.shifterObject.position.x > 0f ? -1 : 1, 0);
                }
                island = KedgeLab.IslandRoot().position;
                var root = BodyOf(s, swimmer);
                if (!root) continue;
                Vector3 at = root.position - island;
                if (last.HasValue && step != "ToBow")
                {
                    float jump = Vector3.Distance(at, last.Value) - 8f * Time.deltaTime;
                    if (jump > farthestJump) { farthestJump = jump; jumpAt = step + " +" + KedgeLab.F(Time.time - stepAt) + " s"; }
                }
                last = at;
                if (step == "Out" || step == "Back")
                {
                    Vector3 local = boat.InverseTransformPoint((Vector3)H.Get(task, "SwimmerWorld"));
                    float inX = Mathf.Min(local.x - (float)H.Get(hull, "MinX"), (float)H.Get(hull, "MaxX") - local.x);
                    float inZ = Mathf.Min(local.z - (float)H.Get(hull, "MinZ"), (float)H.Get(hull, "MaxZ") - local.z);
                    deepestInHull = Mathf.Max(deepestInHull, Mathf.Min(inX, inZ));
                }
                if (step == "Out" && KedgeKit.Stage == "Carrying")
                {
                    if (Time.time - stepAt > 1f)
                        worstGrip = Mathf.Max(worstGrip, Vector3.Distance(lab.Anchor.transform.position, (Vector3)H.Get(task, "SwimmerWorld")));
                    if (lastAnchor.HasValue && Time.deltaTime > 0f)
                        worstAnchorSpeed = Mathf.Max(worstAnchorSpeed, Vector3.Distance(lab.Anchor.transform.position - island, lastAnchor.Value) / Time.deltaTime);
                }
                lastAnchor = lab.Anchor.transform.position - island;
                if (float.IsNaN(letGoOff) && KedgeKit.Stage == "Settling")
                {
                    letGoOff = KedgeLab.Flat(lab.Anchor.transform.position - island, spotFixed);
                    anchorAtLetGo = lab.Distance;
                }
                if (step != null && step != "ToBow" && Time.time - stepAt > (step == "Out" || step == "Back" ? 4f : 0.35f) && shot.Add(step))
                {
                    yield return TaskKit.ShowCrew(s, swimmer, "swim-" + step);
                    last = lastAnchor = null; // frames went by
                }
            }
            steps.Add(step + " " + KedgeLab.F(Time.time - stepAt) + " s");
            s.Note("steps", string.Join(", ", steps) + "; " + KedgeLab.F(Time.time - began) + " s in all");
            s.Note("swim", "let go " + KedgeLab.F(letGoOff) + " m from the spot, " + KedgeLab.F(anchorAtLetGo) + " m off the bow; furthest jump " + KedgeLab.F(farthestJump) + " m at " + jumpAt
                + "; " + KedgeLab.F(deepestInHull) + " m into the hull's box; anchor up to " + KedgeLab.F(worstGrip) + " m from the swimmer, at " + KedgeLab.F(worstAnchorSpeed) + " m/s");
            s.Check(task.Status == CrewTaskStatus.Finished, "the swimmer is done");
            s.Check(task.Result?.Outcome == CrewTaskOutcome.Completed && task.Result?.Reason == "back aboard", "and back aboard (" + task.Result?.Reason + ")");
            s.Check(letGoOff < 2f, "let go at the spot");
            s.Check((FloatingOriginManager.instance.outCurrentOffset - offsetBefore).magnitude > 100f, "the world was moved meanwhile");
            s.Check(farthestJump < 1f, "the body never jumps");
            s.Check(deepestInHull < 0.05f, "nobody swims through the hull");
            s.Check(worstGrip < 2.5f, "the anchor stays with the swimmer");
            if (Lone) s.Check(lab.Distance > 35f, "nobody hauled meanwhile (" + KedgeLab.F(lab.Distance) + " m off)");
            var said = KedgeKit.Said(s, mark);
            s.Check(said.Contains("bark.kedge.start") && said.Contains("bark.kedge.letgo"), "they answer the order and call out when they let go");

            s.Step("back on deck");
            yield return s.Seconds(2f);
            var body = BodyOf(s, swimmer);
            s.Check(body && body.position.y > lab.Sea - 0.3f, "on deck, not in the water");
            s.Check(swimmer.CurrentTask == null || swimmer.CurrentTask != task, "free for other work");
            yield return TaskKit.ShowCrew(s, swimmer, "aboard");

            s.Step("hauled home");
            yield return TaskKit.WaitQuiet(() => KedgeKit.Op == null, 240f, 2f);
            s.Note("home", H.Call(op, "Describe"));
            s.Check(Equals(H.Get(op, "Outcome"), "home"), "she is hauled home (" + H.Get(op, "Outcome") + ")");
            yield return s.Seconds(1.5f);
            KedgeKit.CheckLetGo(s, lab, "home");
        }

        private static Transform BodyOf(ScenarioContext s, Crewman c)
        {
            var body = s.Body(c);
            return body ? body.transform : null;
        }
    }

    [Scenario("kedge.swim", "at_sea_crewed", Tags = "kedge,tasks", Dirties = true)]
    public sealed class KedgeSwimScenario : KedgeSwimBase { protected override bool Lone => false; }

    [Scenario("kedge.swim_lone_junk", "at_sea_junk", Tags = "kedge,tasks", Dirties = true)]
    public sealed class KedgeSwimLoneScenario : KedgeSwimBase { protected override bool Lone => true; }

    /// <summary>Ground that won't hold.</summary>
    [Scenario("kedge.no_bite", "at_sea_crewed", Tags = "kedge,tasks", Dirties = true)]
    public sealed class KedgeNoBiteScenario : Scenario
    {
        public override string Description => "Kedge here with the anchor kept from setting: the crew haul anyway, for it may yet bite on the way, and when it comes home say the bottom didn't hold.";
        public override float TimeoutSec => 600f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var lab = new KedgeLab(s);
            yield return KedgeKit.Ready(s, lab, 2);
            var track = new KedgeLab.Track { Anchor = new Vector2(-100f, -940f), ToShip = new Vector2(0f, 1f) };
            yield return lab.MoveTo(track, 42f);
            KedgeKit.SkipSwim = true;
            // The game won't let it set while its sound plays: a silent one that never ends, for ground that won't hold.
            var sound = lab.Anchor.GetComponent<AudioSource>();
            sound.enabled = true;
            sound.loop = true;
            sound.volume = 0f;
            sound.Play();
            s.Require(sound.isPlaying, "the anchor kept from setting");
            try
            {
                long mark = s.TraceMark();
                s.Require(KedgeKit.Order(KedgeKit.Ahead(lab, track, KedgeLab.Flat(lab.BowPoint, KedgeLab.SpotOf(track)))), "the order is taken");
                object op = KedgeKit.Op;
                yield return s.WaitUntil(() => KedgeKit.Stage == "Hauling", 40f, "hauling starts, set or not");
                s.Note("hauling", KedgeKit.Describe + ", " + (lab.Anchor.IsSet() ? "set" : "not set"));
                bool bit = false;
                float until = Time.time + 240f;
                while (KedgeKit.Op != null && Time.time < until)
                {
                    if (lab.Anchor.IsSet() && !bit) { bit = true; s.Note("bit", KedgeKit.Describe); }
                    yield return null;
                }
                yield return s.Seconds(1f);
                s.Note("end", H.Call(op, "Describe") + "; said " + string.Join(", ", KedgeKit.Said(s, mark)));
                string outcome = (string)H.Get(op, "Outcome");
                s.Check(KedgeKit.Op == null, "it ends");
                s.Check(!bit && outcome == "the bottom didn't hold", "and is called what it was (" + outcome + ")");
                s.Check(KedgeKit.Said(s, mark).SequenceEqual(new[] { "bark.kedge.no_hold" }), "and they say so, and never that it holds");
                KedgeKit.CheckLetGo(s, lab, "over");
            }
            finally
            {
                KedgeKit.SkipSwim = false;
            }
        }
    }

    /// <summary>The Captain falls in while a deckhand is out with the anchor.</summary>
    [Scenario("kedge.overboard", "at_sea_crewed", Tags = "kedge,rescue,tasks", Dirties = true)]
    public sealed class KedgeOverboardScenario : Scenario
    {
        public override string Description => "The Captain goes overboard while a deckhand swims the anchor out: they let it go where they are and come back aboard, another throws the line, and nothing is left held.";
        public override float TimeoutSec => 600f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var lab = new KedgeLab(s);
            yield return KedgeKit.Ready(s, lab, 2);
            var track = lab.OpenWater(7f, 60f);
            yield return lab.MoveTo(track, 60f);
            s.Require(KedgeKit.Order(KedgeKit.Ahead(lab, track, 45f)), "ordered");
            yield return s.WaitUntil(() => KedgeKit.StepOf(KedgeKit.Swim(s.Mgr)) == "Out" && lab.Distance > 15f, 90f, "well on the way out");
            var swim = KedgeKit.Swim(s.Mgr);

            s.Step("Captain overboard");
            var boat = lab.Boat.transform;
            Vector3 beside = boat.position - boat.right * 12f;
            beside.y = lab.Sea;
            yield return s.Cmd("teleport", new { position = beside });
            yield return s.WaitUntil(() => PlayerSwimming.swimming, 5f, "the Captain is swimming");
            // So near land the crew leave a swimming Captain be, and most kedging is near land: call for the line.
            TaskKit.Internal("ManOverboardRescue", "TryStart");
            yield return s.WaitUntil(() => H.Get("SailwindVirtualCrew.ManOverboardRescue.State").ToString() != "Idle", 10f, "the rescue starts");
            yield return s.Seconds(1f);
            s.Check(KedgeKit.Stage != "Carrying", "the anchor is let go at once (" + KedgeKit.Describe + ")");
            s.Check(KedgeKit.StepOf(swim) == "Back", "and the deckhand turns back");
            yield return s.WaitUntil(() => (bool)H.Get("SailwindVirtualCrew.ManOverboardRescue.LoopInWater"), 60f, "the line is thrown");
            yield return s.WaitUntil(() => swim.Status == CrewTaskStatus.Finished, 120f, "the deckhand is back aboard");
            s.Check(swim.Result?.Reason == "back aboard", "by a cleat (" + swim.Result?.Reason + ")");
            s.Note("kedge after", KedgeKit.Describe);
            float held = lab.RopeOut;
            yield return s.Seconds(4f);
            s.Check(lab.RopeOut >= held - 0.2f, "nobody hauls her about while the Captain is in the water (" + KedgeLab.F(held) + " -> " + KedgeLab.F(lab.RopeOut) + " m)");
            yield return s.Cmd("teleport", new { target = H.Path(boat), offset = new Vector3(0f, 2.5f, 0f) });
            yield return s.WaitUntil(() => H.Get("SailwindVirtualCrew.ManOverboardRescue.State").ToString() == "Idle", 60f, "the rescue is over");
            if (KedgeKit.Op != null) s.Check(KedgeKit.Stop(), "stopped");
            yield return s.Seconds(1.5f);
            KedgeKit.CheckLetGo(s, lab, "after");
        }
    }

    /// <summary>The swim interrupted: called off, all stop, and struck off the work list.</summary>
    [Scenario("kedge.interrupted", "at_sea_crewed", Tags = "kedge,tasks", Dirties = true)]
    public sealed class KedgeInterruptedScenario : Scenario
    {
        public override string Description => "Kedge here broken off: stopped while the deckhand is still on the way to the bow, while they swim out (they bring the anchor back), struck off the work list, and by All Stop (the anchor goes down where they are). Each time they come back aboard and the anchor, winch and helm are free.";
        public override float TimeoutSec => 900f;

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Step("ship and water");
            var lab = new KedgeLab(s);
            yield return KedgeKit.Ready(s, lab, 2);
            var track = lab.OpenWater(7f, 60f);
            yield return lab.MoveTo(track, 60f);

            s.Step("stopped before the bow");
            s.Require(KedgeKit.Order(KedgeKit.Ahead(lab, track, 45f)), "ordered");
            yield return s.WaitUntil(() => KedgeKit.Swim(s.Mgr)?.Assigned.Count > 0, 20f, "a deckhand goes");
            s.Check(KedgeKit.Stop(), "stopped");
            yield return s.Seconds(2f);
            s.Check(KedgeKit.Op == null && KedgeKit.Swim(s.Mgr) == null && lab.RopeOut < 0.5f, "nothing has happened to the anchor");
            KedgeKit.CheckLetGo(s, lab, "before the bow");

            foreach (string how in new[] { "stopped", "struck off" })
            {
                s.Step(how + " while swimming out");
                yield return SwimOut(s, lab, track, 12f);
                var task = KedgeKit.Swim(s.Mgr);
                if (how == "stopped") s.Check(KedgeKit.Stop(), "stopped");
                else TaskKit.Internal("CrewCommands", "CancelTask", CommandSource.Harness, task);
                yield return s.Seconds(1f);
                s.Check(KedgeKit.Stage == "Carrying", how + ": the anchor is brought back, not dropped (" + KedgeKit.Describe + ")");
                yield return TaskKit.WaitQuiet(() => task.Status == CrewTaskStatus.Finished, 120f, 2f);
                s.Check(task.Status == CrewTaskStatus.Finished, how + ": back aboard (" + task.Result?.Outcome + ", " + task.Result?.Reason + ")");
                s.Check(KedgeKit.Op == null && !lab.Anchor.IsSet() && lab.RopeOut < 0.5f, how + ": the anchor is home");
                yield return s.Seconds(4f);
                s.Check(KedgeLab.Flat(lab.Anchor.transform.position, lab.BowPoint) < 2.5f, how + ": hanging at the bow ("
                    + KedgeLab.F(Vector3.Distance(lab.Anchor.transform.position, lab.BowPoint)) + " m from it)");
                KedgeKit.CheckLetGo(s, lab, how);
            }

            s.Step("all stop while swimming out");
            yield return SwimOut(s, lab, track, 15f);
            var swim = KedgeKit.Swim(s.Mgr);
            long mark = s.TraceMark();
            TaskKit.Internal("CrewCommands", "StopShip", CommandSource.Harness);
            yield return s.WaitUntil(() => KedgeKit.Op == null, 10f, "the kedge is over");
            s.Check(lab.Distance > 12f, "the anchor goes down where they are (" + KedgeLab.F(lab.Distance) + " m off)");
            s.Check(KedgeKit.StepOf(swim) == "Back", "and they turn back at once");
            yield return s.WaitUntil(() => lab.Anchor.IsSet(), 25f, "and sets");
            s.Check(KedgeKit.CountsAsHeld(), "she lies at anchor");
            yield return TaskKit.WaitQuiet(() => swim.Status == CrewTaskStatus.Finished, 120f, 2f);
            s.Check(swim.Status == CrewTaskStatus.Finished, "the swimmer is back aboard (" + swim.Result?.Reason + ")");
            s.Check(KedgeKit.Said(s, mark).Count(k => k == "bark.kedge.letgo") == 1, "they let go once");
            foreach (var t in s.Mgr.Tasks.Tasks.OfType<SailWorkTask>().ToList()) s.Mgr.Tasks.Cancel(t, "scenario over");
            lab.Stow();
        }

        private static IEnumerator SwimOut(ScenarioContext s, KedgeLab lab, KedgeLab.Track track, float until)
        {
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 2);
            s.Require(KedgeKit.Order(KedgeKit.Ahead(lab, track, 45f)), "ordered");
            yield return s.WaitUntil(() => KedgeKit.StepOf(KedgeKit.Swim(s.Mgr)) == "Out" && lab.Distance > until, 90f, "well on the way out");
        }
    }

    /// <summary>The turn off the dock: the stern line kept, the bow hauled out, then that line cast off.</summary>
    [Scenario("kedge.off_dock", "goldrock_dhow_moored", Tags = "kedge,mooring,tasks", Dirties = true)]
    public sealed class KedgeOffDockScenario : Scenario
    {
        public override string Description => "The large dhow kedged off Gold Rock's dock with one line kept: her bow comes round until the line holds her, the crew report she won't come, and the hand at the winch leaves it to cast the line off when nobody else can; then she is hauled clear.";
        public override float TimeoutSec => 900f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var lab = new KedgeLab(s);
            yield return KedgeKit.Ready(s, lab, 1);
            foreach (var stale in s.Mgr.MooringTasks.ToList()) s.Mgr.Tasks.Cancel(stale, "scenario setup");
            var moored = lab.Ropes.ropes.Where(r => r && r.IsMoored()).ToList();
            s.Require(moored.Count >= 2, "two lines made fast");
            yield return TaskKit.WaitQuiet(() => !lab.Boat.isKinematic, 20f, 3f);
            var survey = TaskKit.Internal("HeaveInSurvey", "Survey");
            s.Require(survey != null, "the dock surveyed");
            Vector3 away = -(Vector3)H.Get(survey, "TowardDockWorld");
            var line = moored.OrderBy(r => lab.Boat.transform.InverseTransformPoint(HeaveKit.Fairlead(r)).z).First();
            foreach (var r in moored.Where(r => r != line))
            {
                r.Unmoor();
                r.ResetRopePos();
            }

            s.Step("the order");
            long mark = s.TraceMark();
            bool taken = false;
            foreach (float off in new[] { -30f, -15f, 0f, 15f, 30f, 45f, -45f })
            {
                for (float d = 40f; d >= 25f && !taken; d -= 5f)
                    taken = KedgeKit.Order(lab.BowPoint + Quaternion.Euler(0f, off, 0f) * away * d);
                if (taken) { s.Note("spot", KedgeKit.Describe + ", " + off + " deg from square to the dock"); break; }
            }
            s.Require(taken, "a spot off the dock to kedge to");
            object op = KedgeKit.Op;
            yield return s.WaitUntil(() => KedgeKit.Stage == "Hauling", 150f, "the anchor is swum out");
            s.Note("after the swim", KedgeKit.Describe);

            s.Step("held by the line");
            float yaw = lab.Boat.rotation.eulerAngles.y;
            yield return TaskKit.WaitQuiet(() => Equals(KedgeKit.Of("Stalled"), true), 180f, 2f);
            s.Check(Equals(KedgeKit.Of("Stalled"), true), "the line stops her, and the crew see it (" + KedgeKit.Describe + ")");
            yield return s.Seconds(2f);
            s.Check(KedgeKit.Said(s, mark).Contains("bark.kedge.stalled"), "and say so");
            s.Check(KedgeKit.Haul(s.Mgr)?.Status == CrewTaskStatus.Working, "still hauling");
            s.Note("turned", KedgeLab.F(Mathf.DeltaAngle(yaw, lab.Boat.rotation.eulerAngles.y)) + " deg, line " + HeaveKit.Describe(lab.Ropes));
            yield return s.Screenshot("held", new { target = TaskKit.BoatTarget(), distance = 60, elevation = 60, azimuth = 150 });

            s.Step("the line cast off by the only hand");
            yield return s.WaitUntil(() => KedgeKit.Swim(s.Mgr) == null, 120f, "the swimmer is back aboard");
            var hand = KedgeKit.Haul(s.Mgr).AssignedCrewman;
            foreach (var other in s.Mgr.Crew.Where(c => c != hand && (bool)H.Call(s.Mgr, "IsDeckhandCapable", c)).ToList())
                s.Mgr.FireCrew(other);
            s.Require(KedgeKit.Haul(s.Mgr)?.AssignedCrewman == hand, "the last deckhand is at the winch");
            var side = lab.Boat.transform.InverseTransformPoint(HeaveKit.Fairlead(line)).x > 0f ? MooringSide.Starboard : MooringSide.Port;
            bool cast = (bool)TaskKit.Internal("CrewCommands", "Moor", CommandSource.Harness, side);
            s.Check(cast, "cast off ordered");
            yield return s.WaitUntil(() => !line.IsMoored(), 90f, "the line is let go");
            yield return TaskKit.WaitQuiet(() => KedgeKit.Op == null, 240f, 2f);
            s.Note("end", H.Call(op, "Describe"));
            s.Check(Equals(H.Get(op, "Outcome"), "home"), "then she is hauled clear (" + H.Get(op, "Outcome") + ")");
            KedgeKit.CheckLetGo(s, lab, "clear");
            yield return s.Screenshot("clear", new { target = TaskKit.BoatTarget(), distance = 60, elevation = 60, azimuth = 150 });
        }
    }
}
