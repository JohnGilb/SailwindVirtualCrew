using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// Put to Sea (docs/Departure.md) from the dock the fixture's ship lies at: sail is set while she is made
    /// fast, the lines come off, she is shoved clear and sailed out to open water without touching anything.
    /// </summary>
    public abstract class DepartureScenarioBase : Scenario
    {
        protected const string Order = "SailwindVirtualCrew.PutToSeaOrder";

        public override string Description => "Put to Sea, from the dock to open water: sail set on the lines, cast off, shoved clear (bow swung out when the wind asks for it), no hull damage, the pilot left holding her heading.";
        public override float TimeoutSec => 1500f;

        /// <summary>Where the wind blows from, degrees off her bow toward open water; and m/s.</summary>
        protected abstract float WindOff { get; }
        protected virtual float WindSpeed => 8f;
        /// <summary>She can't leave without swinging her bow out.</summary>
        protected virtual bool MustSwing => false;

        /// <summary>Another berth for her: x, z from the island and her heading; null where the fixture has her.</summary>
        protected virtual float[] Berth => null;

        // Lays her alongside there, made fast fore and aft with the lines she was made fast with.
        private static IEnumerator LayAlongside(ScenarioContext s, Rigidbody body, BoatMooringRopes ropes, float[] berth)
        {
            var fast = ropes.ropes.Where(r => r && r.IsMoored()).ToList();
            ropes.UnmoorAllRopes();
            var island = Nearest(body.position).transform.position;
            var at = new Vector3(island.x + berth[0], body.position.y, island.z + berth[1]);
            var turned = Quaternion.Euler(0f, berth[2], 0f);
            body.transform.SetPositionAndRotation(at, turned);
            body.position = at;
            body.rotation = turned;
            body.velocity = body.angularVelocity = Vector3.zero;
            Physics.SyncTransforms();
            SafetyMonitor.Moved(body);
            yield return s.Seconds(1f);
            var cleats = UnityEngine.Object.FindObjectsOfType<GPButtonDockMooring>();
            for (int i = 0; i < fast.Count && i < 2; i++)
            {
                var from = body.position + body.transform.forward * (i == 0 ? 10f : -10f);
                var cleat = cleats.OrderBy(c => (c.transform.position - from).sqrMagnitude).First();
                s.Note("cleat" + i, (cleat.transform.position - from).magnitude);
                fast[i].MoorTo(cleat);
            }
            yield return s.Seconds(2f);
            s.Require(Vector3.Distance(body.position, at) < 6f, "she lies where she was put");
        }

        private static IslandHorizon Nearest(Vector3 to) =>
            IslandDistanceTracker.instance.islands.Where(i => i != null).OrderBy(i => (i.transform.position - to).sqrMagnitude).First();

        protected static string Stage() => H.Get(Order + ".Current.Now").ToString();

        protected Rigidbody Body;
        protected BoatMooringRopes Lines;

        /// <summary>A crew, the ship at her berth, the wind, and a sounding.</summary>
        protected IEnumerator Ready(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("a crew, as she lies");
            yield return s.Cmd("weather", new { preset = "clear" });
            yield return TaskKit.ReadyRole(s, ShipRole.ChiefOfficer, 1);
            yield return TaskKit.ReadyRole(s, ShipRole.Pilot, 1);
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 4);
            foreach (var stale in mgr.MooringTasks.ToList()) mgr.Tasks.Cancel(stale, "scenario setup");
            var ropes = HeaveKit.Ropes();
            s.Require(ropes != null && ropes.ropes.Any(r => r && r.IsMoored()), "made fast (fixture)");
            var body = ropes.ropes.First(r => r && r.IsMoored()).GetBoatRigidbody();
            yield return TaskKit.WaitQuiet(() => !body.isKinematic, 20f, 3f);
            Body = body;
            Lines = ropes;
            if (Berth != null) yield return LayAlongside(s, body, ropes, Berth);
            var ship = TaskKit.ActiveTopBoat();
            object quay = TaskKit.Internal("ShoveOff", "QuaySide");
            s.Note("quay", quay == null ? "none" : quay.ToString());
            float seaward = quay != null && quay.ToString() == "Starboard" ? -1f : 1f, from = Mathf.Repeat(ship.eulerAngles.y + seaward * WindOff, 360f);
            yield return s.Cmd("wind", new { from, speed = WindSpeed });
            s.Note("heading", ship.eulerAngles.y);
            s.Note("windFrom", from);
            yield return s.Seconds(3f);

            s.Step("the Captain has a sounding");
            var island = Nearest(ship.position);
            string key = (string)TaskKit.Internal("LookoutVisibility", "GetIslandKey", island), problem = null;
            IslandSurvey taken = null;
            s.Require((bool)TaskKit.Internal("IslandSurveyCapture", "Begin", island, (Action<IslandSurvey>)(x => taken = x), (Action<string>)(x => problem = x), null), "the survey starts");
            yield return s.WaitUntil(() => taken != null || problem != null, 120f, "the survey is taken");
            s.Require(taken != null, "sounded: " + problem);
            H.Call(H.CallStatic("SailwindVirtualCrew.NavigatorMapService", "get_Instance"), "StoreSurvey", key, taken);

        }

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Ready(s);
            var body = Body;
            s.Step("the order");
            var damage = body.GetComponent<BoatDamage>();
            float hurt = damage ? damage.hullDamage : 0f, start = Time.time, off = 0f;
            s.Check((bool)TaskKit.Internal("CrewCommands", "PutToSea", CommandSource.Harness), "the crew take the order");
            string was = "";
            var stages = new List<string>();
            while (Stage() != "None" && Time.time - start < 1300f)
            {
                string now = Stage();
                if (now != was)
                {
                    stages.Add((Time.time - start).ToString("0") + " s " + now);
                    s.Step(now);
                    if (now == "Sailing") yield return s.Screenshot("shoved_off", new { target = TaskKit.BoatTarget(), distance = 60, elevation = 60, azimuth = 150 });
                    was = now;
                }
                yield return s.Seconds(0.25f);
            }
            string report = (string)H.CallStatic(Order, "Report");
            s.Note("stages", stages);
            s.Note("report", report);
            s.Note("hullDamage", damage ? damage.hullDamage - hurt : 0f);
            yield return s.Screenshot("end", new { target = TaskKit.BoatTarget(), distance = 60, elevation = 40, azimuth = 150 });
            s.Check(report != null && report.Contains("out in open water"), "she gets out to open water");
            s.Check(!damage || damage.hullDamage <= hurt + 0.001f, "no hull damage");
            off = new Vector2(body.velocity.x, body.velocity.z).magnitude;
            s.Check(off > 1f, "and is sailing (" + off.ToString("0.0") + " m/s)");
            s.Check((bool)H.Get("SailwindVirtualCrew.Autopilot.Instance.autopilotEngaged"), "the pilot has her");
            if (MustSwing) s.Check(report != null && System.Text.RegularExpressions.Regex.IsMatch(report, "swung -?[1-9]"), "her bow was swung out");
        }
    }

    /// <summary>The wind on the quarter, from seaward: the plain case.</summary>
    [Scenario("departure.put_to_sea", "goldrock_dhow_moored", Tags = "departure,pilot,mooring", Dirties = true)]
    public sealed class DepartureScenario : DepartureScenarioBase { protected override float WindOff => 135f; }

    /// <summary>The way out drawn on a docking chart.</summary>
    [Scenario("departure.docking_chart", "goldrock_dhow_moored", Tags = "departure,maps", Dirties = true)]
    public sealed class DepartureDockingChartScenario : DepartureScenarioBase
    {
        public override string Description => "Short: a docking chart asked of the First Officer and set out aboard is blank until Put to Sea is ordered; then they walk over and sketch the shore and the way out on it, once.";
        public override float TimeoutSec => 500f;
        protected override float WindOff => 135f;
        private const string Policies = "FirstOfficerPoliciesDialog";

        private static object Task(object chart) => TaskKit.Internal("DockingSketches", "TaskFor", chart);

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Ready(s);
            s.Step("asked for");
            TaskKit.Internal(Policies, "HarnessAsk");
            s.Note("policies", TaskKit.Internal(Policies, "State"));
            string sizes = (string)TaskKit.Internal(Policies, "HarnessAnswer", 4);
            s.Check(sizes.StartsWith("docking chart"), sizes);
            TaskKit.Internal(Policies, "HarnessAnswer", 1);
            int id = NavigatorMapsHarness.HeldMapId();
            s.Require(id != 0, "in the Captain's hands");
            yield return s.Seconds(0.5f);
            s.Note("placed", NavigatorMapsHarness.PlaceHeldMap(1.2f, 0.4f));
            yield return s.WaitUntil(() => NavigatorMapsHarness.OnDisplay(id), 10f, "set out aboard");
            var chart = ((IEnumerable)H.Get(H.CallStatic("SailwindVirtualCrew.NavigatorMapService", "get_Instance"), "Items")).Cast<Component>().First(c => (int)H.Get(c, "InstanceId") == id);
            s.Check(H.Get(H.Get(chart, "Record"), "docking") == null && Task(chart) == null, "blank, and nobody at it");
            yield return s.Seconds(1f);
            yield return s.Screenshot("blank");

            s.Step("the order");
            s.Check((bool)TaskKit.Internal("CrewCommands", "PutToSea", CommandSource.Harness), "the crew take the order");
            yield return s.WaitUntil(() => Task(chart) != null, 60f, "the First Officer goes to draw it");
            yield return s.WaitUntil(() => H.Get(H.Get(chart, "Record"), "docking") != null, 90f, "drawn");
            yield return s.Seconds(2f);
            object sketch = H.Get(H.Get(chart, "Record"), "docking");
            s.Note("sketch", (bool)H.Get(sketch, "outward") + ", route " + ((float[])H.Get(sketch, "route")).Length / 2 + " points");
            s.Check((bool)H.Get(sketch, "outward") && ((float[])H.Get(sketch, "route")).Length >= 4, "a way out");
            s.Check(((IEnumerable)H.Get(sketch, "coast")).Cast<object>().Any(), "and the shore");
            s.Check(Task(chart) == null, "drawn once");
            var at = chart.transform.position;
            yield return s.Cmd("screenshot", new { name = "drawn", position = at - chart.transform.forward * 0.8f + Vector3.up * 0.05f, lookAt = at, fov = 60f });
            yield return s.Cmd("screenshot", new { name = "drawn_other_side", position = at + chart.transform.forward * 0.8f + Vector3.up * 0.05f, lookAt = at, fov = 60f });
            TaskKit.Internal("CrewCommands", "BelayPutToSea", CommandSource.Harness);
            yield return s.Seconds(1f);
            s.Check(H.Get(H.Get(chart, "Record"), "docking") != null, "belayed, the drawing stays");
        }
    }

    /// <summary>Head to wind: there is no way out but by swinging her.</summary>
    [Scenario("departure.head_to_wind", "goldrock_dhow_moored", Tags = "departure,pilot,mooring", Dirties = true)]
    public sealed class DepartureHeadToWindScenario : DepartureScenarioBase
    {
        protected override float WindOff => 10f;
        protected override float[] Berth => new[] { 756.7f, -246.2f, 74f };
        protected override bool MustSwing => true;
    }

    /// <summary>The wind square onto the quay.</summary>
    [Scenario("departure.onto_the_quay", "goldrock_dhow_moored", Tags = "departure,pilot,mooring", Dirties = true)]
    public sealed class DepartureOntoTheQuayScenario : DepartureScenarioBase { protected override float WindOff => 90f; }

    /// <summary>Hard up against the side of the slip, the wind holding her there: she may scrape along it, but not be hurt.</summary>
    [Scenario("departure.pinned", "goldrock_dhow_moored", Tags = "departure,pilot,mooring", Dirties = true)]
    public sealed class DeparturePinnedScenario : DepartureScenarioBase
    {
        protected override float WindOff => 100f;
        protected override float[] Berth => new[] { 826.5f, -197f, 144f };
    }

    /// <summary>No way out: she stays as she is. Belayed while still tied up, and on the way out; and a game saved and loaded on the way out.</summary>
    [Scenario("departure.belayed", "goldrock_dhow_moored", Tags = "departure,pilot,mooring", Dirties = true)]
    public sealed class DepartureBelayedScenario : DepartureScenarioBase
    {
        public override string Description => "Put to Sea refused head to wind in a slip (still tied up, no sail set), belayed while sail is being set (sails come in again), taken up again after loading, and belayed on the way out (the pilot holds her heading).";
        protected override float WindOff => 10f;

        private static bool Give() => (bool)TaskKit.Internal("CrewCommands", "PutToSea", CommandSource.Harness);
        private static bool Belay() => (bool)TaskKit.Internal("CrewCommands", "BelayPutToSea", CommandSource.Harness);
        private bool Fast => Lines.ropes.Any(r => r && r.IsMoored());

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Ready(s);
            var sails = s.Mgr.AllSails.Where(x => x.getRealSail() != null && x.getHalyardWinch()?.rope != null).ToList();
            Func<float> set = () => sails.Max(x => x.getRealSail().currentUnroll);
            float before = set();

            s.Step("head to wind, nothing to shove off from");
            s.Check(Give(), "the order is taken");
            yield return s.WaitUntil(() => Stage() == "None", 60f, "they make up their minds");
            s.Check(((string)H.CallStatic(Order, "Report")).Contains("HeadToWind"), "they say the wind is ahead");
            s.Check(Fast && set() <= before + 0.01f, "she is as she was");

            s.Step("belayed at the quay");
            yield return s.Cmd("wind", new { from = Mathf.Repeat(TaskKit.ActiveTopBoat().eulerAngles.y + 135f, 360f), speed = WindSpeed });
            yield return s.Seconds(6f);
            s.Check(Give(), "the order is taken again");
            yield return s.WaitUntil(() => Stage() == "MakingSail" && set() > 0.3f, 60f, "sail is being set");
            s.Check(Belay(), "belayed");
            s.Check(Stage() == "None" && Fast, "still tied up");
            yield return s.WaitUntil(() => set() < 0.1f, 120f, "the sails come in again");

            s.Step("on the way out");
            s.Check(Give(), "and once more");
            yield return s.WaitUntil(() => Stage() == "Sailing" || Stage() == "None", 300f, "she is away");
            s.Require(Stage() == "Sailing", "sailing out");
            yield return s.Seconds(40f);
            string saved = (string)H.Get(Order + ".Current.Saved");
            s.Check(saved != null, "a save keeps the order (" + saved + ")");
            H.Call(H.Get(Order + ".Current"), "Restore", saved);
            s.Check(Stage() == "Resuming", "loaded: " + Stage());
            yield return s.WaitUntil(() => Stage() == "Sailing" || Stage() == "None", 30f, "they take it up again");
            s.Check(Stage() == "Sailing", "on her way again");
            yield return s.Seconds(5f);

            s.Step("belayed on the way out");
            float heading = Body.transform.eulerAngles.y;
            s.Check(Belay(), "belayed");
            s.Check(Stage() == "None" && (bool)H.Get("SailwindVirtualCrew.Autopilot.Instance.autopilotEngaged"), "the pilot still has her");
            yield return s.Seconds(8f);
            s.Check(Mathf.Abs(Mathf.DeltaAngle(heading, Body.transform.eulerAngles.y)) < 40f, "and holds her heading");
            s.Note("report", H.CallStatic(Order, "Report"));
        }
    }

    /// <summary>Set Destination at the dock: they put to sea first, and the exchange over the course waits until she is out.</summary>
    [Scenario("departure.set_destination", "goldrock_dhow_moored", Tags = "departure,pilot,mooring,dialog", Dirties = true)]
    public sealed class DepartureSetDestinationScenario : DepartureScenarioBase
    {
        private const string Dialog = "FirstOfficerDestinationDialog";
        public override string Description => "Set Destination while made fast (what the lookout is tracking): the First Officer says they put to sea first, she goes out, and only then the First Officer, the lookout and the pilot have their exchange; the pilot makes for the destination.";
        protected override float WindOff => 135f;

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Ready(s);
            var mgr = s.Mgr;
            s.Step("the lookout tracks other land");
            Crewman lookout = null;
            yield return s.ReadyCrew(ShipRole.Lookout, c => lookout = c);
            if (mgr.ActiveLookoutTask != null) mgr.StopLookout();
            yield return null;
            mgr.StartLookout(lookout);
            var near = IslandDistanceTracker.instance.islands.Where(i => i).OrderBy(i => Vector3.Distance(i.GetPosition(), Body.position)).ToList();
            var bound = near.First(i => Vector3.Distance(i.GetPosition(), Body.position) > 3000f);
            foreach (var i in near.Where(i => i != bound && Vector3.Distance(i.GetPosition(), Body.position) < 6000f)) mgr.IgnoreLookoutIsland(i, 5f);
            mgr.SetLookoutCertainty(bound, 2f);
            string key = (string)TaskKit.Internal("LookoutVisibility", "GetIslandKey", bound);
            s.Note("bound", key);

            s.Step("Set Destination");
            long mark = s.TraceMark();
            TaskKit.Internal(Dialog, "HarnessAsk");
            s.Require(((string)TaskKit.Internal(Dialog, "State")).Contains("what the lookout is tracking ("), "the option is offered");
            var dialog = UnityEngine.Object.FindObjectOfType(typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew." + Dialog));
            TaskKit.Internal(Dialog, "HarnessAnswer", ((IList)Services.Read(dialog, "_regions")).Count);
            s.Check(Stage() != "None", "they are putting to sea");
            s.Check((string)H.Get("SailwindVirtualCrew.Autopilot.Instance.destinationKey") == key, "with the destination set");
            yield return s.WaitUntil(() => Said(s, mark).Contains("fo.dest.depart"), 10f, "the First Officer says they go out first");
            yield return s.WaitUntil(() => Stage() == "None", 900f, "the departure ends");
            string report = (string)H.CallStatic(Order, "Report");
            s.Note("report", report);
            s.Require(report != null && report.Contains("out in open water"), "she gets out to open water");
            s.Check(!Said(s, mark).Any(r => r == "fo.dest.mark.ack" || r == "fo.dest.mark.sighting"), "the exchange waited");

            s.Step("the exchange");
            yield return s.WaitUntil(() => Said(s, mark).Contains("fo.dest.mark.ack"), 40f, "the pilot acknowledges");
            var said = Said(s, mark);
            s.Note("said", said);
            s.Check(said.Contains("fo.dest.mark.order"), "after the First Officer's order");
            s.Check(!said.Any(r => r.StartsWith("fo.depart.done")), "in place of the usual call");
            s.Check((bool)H.Get("SailwindVirtualCrew.Autopilot.Instance.autopilotEngaged") && (bool)H.Get("SailwindVirtualCrew.Autopilot.Instance.HasDestination"), "the pilot makes for it");
        }

        private static List<string> Said(ScenarioContext s, long mark) =>
            s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke"))
                .Select(r => r.TryGetValue("data", out var d) && d is Dictionary<string, object> data && data.TryGetValue("Reason", out var why) ? why as string ?? "" : "").ToList();
    }

    [Scenario("departure.put_to_sea_junk", "goldrock_junk_moored", Tags = "departure,pilot,mooring", Dirties = true)]
    public sealed class DepartureJunkScenario : DepartureScenarioBase { protected override float WindOff => 135f; }
}
