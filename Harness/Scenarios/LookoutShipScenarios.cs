using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// The lookout's ship report and ship bell (docs/LookoutShipReport.md), with stand-ins made as Economy Overhaul's
    /// traders are: an object named "BOAT … (trader)" under the shifting world, with nothing of a boat but renderers.
    /// </summary>
    [Scenario("lookout.ships", "at_sea_crewed", Tags = "lookout,chatter", Dirties = true)]
    public sealed class LookoutShipsScenario : Scenario
    {
        public override string Description => "A ship crossing 500 m off is named with her bearing and heading, behind land or far off she isn't; only with the Ship Bell policy does a new one ring the bell and wake the Captain, once an hour, leaving the land bell alone; an object used again is a new ship.";
        public override float TimeoutSec => 420f;

        private const string Dialog = "LookoutPoliciesDialog", Sail = "bark.lookout.sail";

        private ScenarioContext s;
        private object ships;
        private readonly List<StandIn> _standIns = new List<StandIn>();

        private sealed class StandIn : MonoBehaviour
        {
            internal Vector3 Velocity;
            private void Update() => transform.position += Velocity * Time.deltaTime;
        }

        private static Vector3 Ship => GameState.currentBoat.GetComponentInParent<Rigidbody>().position;
        private object Seen(StandIn ship) => Services.Call(ships, "Find", ship.transform.GetInstanceID());

        // A 20 m masted box, by compass: where from us, and the way she goes.
        private StandIn Make(string name, float bearing, float metres, float course, float speed)
        {
            var go = new GameObject(name);
            go.transform.SetParent(Refs.shiftingWorld, false);
            var mast = GameObject.CreatePrimitive(PrimitiveType.Cube);
            UnityEngine.Object.Destroy(mast.GetComponent<Collider>());
            mast.transform.SetParent(go.transform, false);
            mast.transform.localScale = new Vector3(2f, 20f, 12f);
            mast.transform.localPosition = new Vector3(0f, 10f, 0f);
            var ship = go.AddComponent<StandIn>();
            _standIns.Add(ship);
            Place(ship, bearing, metres, course, speed);
            return ship;
        }

        private static void Place(StandIn ship, float bearing, float metres, float course, float speed)
        {
            var at = Ship + Quaternion.Euler(0f, bearing, 0f) * Vector3.forward * metres;
            ship.transform.SetPositionAndRotation(new Vector3(at.x, (float)TaskKit.Internal("DockingSurvey", "SeaNow"), at.z), Quaternion.Euler(0f, course, 0f));
            ship.Velocity = ship.transform.forward * speed;
        }

        public override IEnumerator Run(ScenarioContext ctx)
        {
            s = ctx;
            var mgr = s.Mgr;
            ships = Services.Get("LookoutShips");

            s.Step("a lookout on watch by day");
            yield return s.Cmd("time", new { hour = 11f });
            Crewman lookout = null;
            yield return s.ReadyCrew(ShipRole.Lookout, c => lookout = c);
            if (mgr.ActiveLookoutTask != null) mgr.StopLookout();
            yield return null;
            mgr.StartLookout(lookout);
            mgr.Settings.Lookout.RingBellForShips = false;
            // A window of its own that covers the shots.
            foreach (var window in UnityEngine.Object.FindObjectsOfType<MonoBehaviour>().Where(b => b && b.GetType().Assembly.GetName().Name.Contains("ModUpdater")))
                window.enabled = false;
            TaskKit.Internal("LookoutShips", "ResetForHarness");
            var first = Make("BOAT medi small (40) (trader)", 180f, 300f, 0f, 3f);
            long mark = s.TraceMark();
            yield return s.Seconds(13f);
            s.Check(Seen(first) != null, "she sees the ship already there");
            s.Equal(0, Said(mark, Sail).Count(), "which is no news");
            s.Note("hulls", (string)TaskKit.Internal("LookoutShips", "DescribeHulls"));
            first.gameObject.SetActive(false);

            try
            {
                // ---------------------------------------------------------- the call and the report
                s.Step("a brig crosses, with the bell off");
                float rang = BellSound;
                mark = s.TraceMark();
                var brig = Make("BOAT medi medium (50) (trader)", 270f, 500f, 135f, 3f);
                yield return s.WaitUntil(() => Seen(brig) != null, 8f, "the brig is in sight");
                yield return s.WaitUntil(() => Said(mark, Sail).Any(), 40f, "the lookout remarks on her");
                s.Note("remark", Text(Said(mark, Sail).First()));
                s.Check(Text(Said(mark, Sail).First()).Contains("a brig"), "by what she is");
                s.Equal(rang, BellSound, "no bell");

                mark = s.TraceMark();
                TaskKit.Internal("LookoutReports", "GiveFullReport", lookout);
                yield return s.WaitUntil(() => Said(mark, "look.lookout.report").Any(), 10f, "the full report");
                string report = Text(Said(mark, "look.lookout.report").First());
                s.Note("report", report);
                s.Check(report.Contains("Brig to the west, heading southeast."), "has the brig, her bearing and her heading");
                yield return s.Screenshot("full-report", new { ui = true });

                s.Step("the Captain looks at the lookout until they have told everything");
                TaskKit.Internal("ChatterSystem", "ResetGate");
                mark = s.TraceMark();
                float until = Time.unscaledTime + 60f;
                while (Time.unscaledTime < until && !Said(mark, "look.lookout.ships").Any())
                {
                    var head = Head(lookout);
                    if (head == null) break;
                    if ((TaskKit.Internal("CrewChats", "LookedAtName") as string) != lookout.Name)
                    {
                        Vector3 away = Camera.main.transform.position - head.Value;
                        away.y = 0f;
                        if (away.magnitude > 3f)
                            yield return s.Cmd("teleport", new { position = head.Value + away.normalized * 2f + Vector3.down * 0.2f, lookAt = head.Value });
                    }
                    yield return s.Cmd("look", new { at = head.Value });
                    yield return s.Seconds(0.1f);
                }
                s.Note("told", s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke") && ((Data(r)["Reason"] as string) ?? "").StartsWith("look.lookout."))
                    .Select(r => Data(r)["Reason"] + ": " + Text(r)).ToList());
                s.Check(Said(mark, "look.lookout.ships").Any(), "the ships come last");

                brig.Velocity = Vector3.zero;
                yield return s.Seconds(5f);
                mark = s.TraceMark();
                TaskKit.Internal("LookoutReports", "GiveFullReport", lookout);
                yield return s.WaitUntil(() => Said(mark, "look.lookout.report").Any(), 10f, "another, with her stopped");
                report = Text(Said(mark, "look.lookout.report").First());
                s.Check(report.Contains("Lying still:") && report.Contains("a brig"), "she lies still (" + report + ")");

                s.Step("out of sight");
                Place(brig, 270f, 15000f, 135f, 3f);
                yield return s.Seconds(5f);
                s.Check(Seen(brig) == null, "15 km off she is below the horizon, whatever the spyglass");
                // On the far side of the nearest land.
                var island = IslandDistanceTracker.instance.islands.Where(i => i).OrderBy(i => Vector3.Distance(i.GetPosition(), Ship)).First();
                Vector3 to = island.GetPosition() - Ship;
                to.y = 0f;
                float behind = to.magnitude + 1500f, toward = Quaternion.LookRotation(to).eulerAngles.y;
                s.Note("island", island.name + " " + to.magnitude.ToString("F0") + " m, the brig at " + behind.ToString("F0") + " m");
                Place(brig, toward, behind, toward + 90f, 0.6f);
                yield return s.Seconds(5f);
                s.Check(Seen(brig) == null, "behind land she can't be seen");
                Place(brig, toward + 180f, behind, toward + 90f, 0.6f);
                yield return s.Seconds(5f);
                s.Check(Seen(brig) != null, "as far off over open water she can");

                // ---------------------------------------------------------- the policy and the bell
                s.Step("the Captain asks for the bell");
                TaskKit.Internal(Dialog, "HarnessAsk");
                s.Check(((string)TaskKit.Internal(Dialog, "State")).Contains("Ship Bell"), "the policy is offered");
                string answers = (string)TaskKit.Internal(Dialog, "HarnessAnswer", 0);
                s.Check(answers.Contains("No, the bell's for land.  (current)"), "off stands (" + answers + ")");
                yield return s.Seconds(0.5f);
                yield return s.Screenshot("policy", new { ui = true });
                s.Equal("closed", (string)TaskKit.Internal(Dialog, "HarnessAnswer", 0), "answered yes");
                s.Check(mgr.Settings.Lookout.RingBellForShips, "the bell is wanted");
                yield return s.Seconds(5f);

                s.Step("a ship sighted while the Captain sleeps");
                Sleep.instance.FallAsleep();
                yield return s.WaitUntil(() => GameState.eyesFullyClosed, 10f, "fast asleep");
                float landBell = LandBell;
                rang = BellSound;
                mark = s.TraceMark();
                // The same object, as Economy Overhaul would use it again for another ship.
                Place(brig, 90f, 500f, 0f, 3f);
                yield return s.WaitUntil(() => !GameState.sleeping, 20f, "the bell wakes the Captain");
                s.Check(BellSound > rang, "it rang");
                s.Equal(landBell, LandBell, "the land bell's own spacing is untouched");
                yield return s.WaitUntil(() => Said(mark, Sail).Any(), 15f, "and the lookout calls her");
                s.Note("call", Text(Said(mark, Sail).First()));

                s.Step("another within the hour");
                rang = BellSound;
                var dhow = Make("BOAT dhow small (10) (trader)", 45f, 400f, 180f, 3f);
                yield return s.Seconds(6f);
                s.Check(Seen(dhow) != null, "she is in sight");
                s.Equal(rang, BellSound, "no second bell");
            }
            finally
            {
                mgr.Settings.Lookout.RingBellForShips = false;
                foreach (var ship in _standIns)
                    if (ship) UnityEngine.Object.Destroy(ship.gameObject);
                if (GameState.sleeping && GameState.eyesFullyClosed) Sleep.instance.WakeUp();
            }
        }

        private static Vector3? Head(Crewman c) => TaskKit.Internal("CrewChats", "Head", c.Id) as Vector3?;

        private static string LookedAt() => TaskKit.Internal("CrewChats", "LookedAtName") as string;

        private static object Coordinator => typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.CrewNavigationCoordinator")
            .GetProperty("Instance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public).GetValue(null, null);
        private static float BellSound => (float)Services.Read(Coordinator, "_lastBellSound");
        private static float LandBell => (float)Services.Read(Coordinator, "_lastBellRealTime");

        private IEnumerable<Dictionary<string, object>> Said(long mark, string reason) =>
            s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke") && Equals(Data(r)["Reason"], reason));

        private static string Text(Dictionary<string, object> r) => Data(r)["Text"] as string;

        private static Dictionary<string, object> Data(Dictionary<string, object> r) =>
            r.TryGetValue("data", out var d) ? d as Dictionary<string, object> ?? new Dictionary<string, object>() : new Dictionary<string, object>();
    }
}
