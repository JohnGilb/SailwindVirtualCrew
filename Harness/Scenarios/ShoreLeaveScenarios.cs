using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // Shore leave (docs/ShoreLeave.md, section 12). The service and its spots are internal to the mod, so they are
    // reached by reflection through ShoreKit.

    internal static class ShoreKit
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        public static object Call(string method, params object[] args) => TaskKit.Internal("ShoreLeave", method, args);

        public static IDictionary<string, object> Describe() => (IDictionary<string, object>)Call("Describe");

        public static bool Active => (bool)Describe()["active"];
        public static bool Recalling => (bool)Describe()["recalling"];
        public static bool CanGive() => (bool)Call("CanGive");
        public static bool Give() => (bool)Call("Give");
        public static void Recall(string why = "scenario") => Call("Recall", why);

        public static ShoreLeaveTask TaskOf(Crewman c) => c?.CurrentTask as ShoreLeaveTask;

        public static bool IsAshore(Crewman c)
        {
            var t = TaskOf(c);
            return t != null && (bool)H.Get(t, "IsAshore");
        }

        /// <summary>The spot a crewman has arrived at (null while walking, or not on leave).</summary>
        public static object SpotOf(Crewman c)
        {
            var t = TaskOf(c);
            return t == null ? null : H.Get(t, "Spot");
        }

        public static string Activity(object spot) => spot == null ? null : H.Get(spot, "Activity").ToString();

        public static float PathMetres(object spot) => (float)H.Get(spot, "PathMetres");

        public static bool Seated(object spot) => spot != null && H.Get(spot, "SeatHips") != null;

        public static bool HoldingDrink(Crewman c)
        {
            var t = TaskOf(c);
            return t != null && (bool)H.Get(t, "holdingDrink");
        }

        public static bool Sipping(Crewman c)
        {
            var t = TaskOf(c);
            return t != null && (float)H.Get(t, "sipStart") >= 0f;
        }

        /// <summary>Real seconds left at the current spot.</summary>
        public static float DwellLeft(Crewman c)
        {
            var t = TaskOf(c);
            return t == null ? 0f : (float)H.Get(t, "dwellUntil") - Time.unscaledTime;
        }

        public static float MinutesAshore(Crewman c)
        {
            var minutes = (IDictionary<string, float>)Describe()["minutesAshore"];
            return minutes != null && minutes.TryGetValue(c.Id, out float m) ? m : 0f;
        }

        /// <summary>Where the crewman's body is drawn (world), or null without one.</summary>
        public static Vector3? Pose(Crewman c)
        {
            object nav = H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance");
            if (nav == null) return null;
            var args = new object[] { c, null, null };
            bool ok = (bool)nav.GetType().GetMethod("TryGetCrewWorldPose", Any).Invoke(nav, args);
            return ok ? (Vector3?)(Vector3)args[1] : null;
        }

        public static Transform Boat() => TaskKit.Internal("CrewBoatContextResolver", "GetActiveWorldBoat") as Transform;

        /// <summary>The active boat's mooring ropes (and anchor).</summary>
        public static BoatMooringRopes Ropes()
        {
            var boat = Boat();
            var ropes = boat ? boat.GetComponentInParent<BoatMooringRopes>() ?? boat.GetComponentInChildren<BoatMooringRopes>() : null;
            if (!ropes && GameState.currentBoat) ropes = GameState.currentBoat.GetComponentInChildren<BoatMooringRopes>();
            if (!ropes && GameState.lastBoat) ropes = GameState.lastBoat.GetComponentInChildren<BoatMooringRopes>();
            return ropes;
        }

        public static bool Moored() => (bool)TaskKit.Internal("MooringLocator", "IsCurrentBoatMooredFast");

        public static List<Crewman> OnLeave(VirtualCrewManager mgr) => mgr.Crew.Where(c => TaskOf(c) != null).ToList();

        /// <summary>Lines said since <paramref name="mark"/> for one reason (bark section).</summary>
        public static List<Dictionary<string, object>> Spoke(ScenarioContext s, long mark, string reason) =>
            s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke") && Equals(Data(r).TryGetValue("Reason", out var v) ? v : null, reason)).ToList();

        private static Dictionary<string, object> Data(Dictionary<string, object> r) =>
            r.TryGetValue("data", out var d) ? d as Dictionary<string, object> ?? new Dictionary<string, object>() : new Dictionary<string, object>();

        public static Dictionary<string, int> Activities(IEnumerable<Crewman> crew) =>
            crew.Select(c => Activity(SpotOf(c)) ?? "walking").GroupBy(a => a).ToDictionary(g => g.Key, g => g.Count());

        /// <summary>Give leave at <paramref name="hour"/> and wait until the whole crew is ashore.</summary>
        public static IEnumerator GiveAndWaitAshore(ScenarioContext s, float hour)
        {
            yield return Clean(s);
            yield return s.Cmd("time", new { hour = hour });
            s.Step("give shore leave");
            s.Require(CanGive(), "Shore Leave is offered");
            s.Require(Give(), "leave given");
            var party = s.Mgr.Crew.ToList();
            s.Note("party", party.Count);
            yield return s.WaitUntil(() => party.All(IsAshore), 180f, "every crewman ashore", 2f);
            s.Check(party.All(c => TaskOf(c) != null), "every crewman is on leave (posts included)");
        }

        /// <summary>
        /// Scenarios on one fixture share a launch: whatever leave an earlier one left behind (it failed mid-way) is
        /// called back first, and time runs at its normal rate.
        /// </summary>
        public static IEnumerator Clean(ScenarioContext s)
        {
            yield return s.Cmd("time", new { rate = 1f });
            if (!Active && !(bool)Describe()["resumePending"] && OnLeave(s.Mgr).Count == 0)
                yield break;
            s.Step("clean up an earlier scenario's leave");
            Recall("scenario cleanup");
            yield return TaskKit.WaitQuiet(() => !Active && OnLeave(s.Mgr).Count == 0, 150f, 2f);
            foreach (var t in s.Mgr.Crew.Select(TaskOf).Where(t => t != null).ToList())
                s.Mgr.Tasks.Cancel(t, "scenario cleanup");
            Call("Shutdown");
            yield return s.WaitUntil(() => OnLeave(s.Mgr).Count == 0, 60f, "no leave left over", 2f);
        }

        /// <summary>The island object (a child of the shifting world) a point is on, to measure against across a shift.</summary>
        public static Transform IslandRoot(Transform t)
        {
            Transform world = Refs.shiftingWorld;
            while (t && t.parent && t.parent != world) t = t.parent;
            return t;
        }

        /// <summary>All Hands Return and wait for the leave to end.</summary>
        public static IEnumerator RecallAndWait(ScenarioContext s)
        {
            Recall();
            yield return s.WaitUntil(() => !Active, 150f, "everyone back aboard, leave over", 2f);
            s.Check(OnLeave(s.Mgr).Count == 0, "nobody left on a leave task");
        }

        /// <summary>Every crewman's body within <paramref name="metres"/> of the boat.</summary>
        public static void CheckAboard(ScenarioContext s, float metres = 20f)
        {
            var boat = Boat();
            if (!boat) return;
            var away = s.Mgr.Crew.Where(c => Pose(c) is Vector3 p && (p - boat.position).magnitude > metres).Select(c => c.Name).ToList();
            s.Check(away.Count == 0, "every crewman back by the boat" + (away.Count > 0 ? " (not: " + string.Join(", ", away.ToArray()) + ")" : ""));
        }
    }

    [Scenario("shore_leave.give_and_return", "goldrock_dhow_moored", Tags = "shore_leave,smoke")]
    public sealed class ShoreLeaveGiveAndReturnScenario : Scenario
    {
        public override string Description => "Moored at Gold Rock by day: Shore Leave takes the whole crew ashore (the lookout and pilot too), they spread over stalls, the tavern and wander spots within 150 m of walking, and stall lines name goods; All Hands Return brings everyone back aboard and the posts are taken up again.";
        public override float TimeoutSec => 420f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            long mark = s.TraceMark();
            yield return ShoreKit.GiveAndWaitAshore(s, 10f);
            s.Check(!ShoreKit.CanGive(), "not offered again while under way");
            s.Check(ShoreKit.Spoke(s, mark, "bark.shore.leave").Count > 0, "someone hails the leave (bark.shore.leave)");

            s.Step("activities");
            var party = mgr.Crew.ToList();
            yield return s.WaitUntil(() => party.Count(c => ShoreKit.SpotOf(c) != null) >= Math.Max(1, party.Count * 2 / 3), 120f, "two thirds at a spot", 2f);
            yield return TaskKit.WaitQuiet(() => ShoreKit.Activities(party).ContainsKey("Shop"), 60f);
            var activities = ShoreKit.Activities(party);
            s.Note("activities", activities.Select(kv => kv.Key + "=" + kv.Value).ToList());
            s.Check(activities.ContainsKey("Shop"), "someone at a stall by day");
            var spots = party.Select(ShoreKit.SpotOf).Where(x => x != null).ToList();
            float farthest = spots.Count > 0 ? spots.Max(ShoreKit.PathMetres) : 0f;
            s.Note("farthestPath", farthest);
            s.Check(farthest <= ShoreLeaveRules.MaxWalkMetres + 1f, "every spot within 150 m of walking (" + farthest.ToString("0") + " m)");
            yield return TaskKit.WaitQuiet(() => ShoreKit.Spoke(s, mark, "shore.shop").Count > 0, 60f);
            var shop = ShoreKit.Spoke(s, mark, "shore.shop");
            s.Check(shop.Count > 0, "a stall line was said");
            if (shop.Count > 0) s.Note("stallLine", shop[0]["text"]);
            var shopper = party.FirstOrDefault(c => ShoreKit.Activity(ShoreKit.SpotOf(c)) == "Shop");
            if (shopper != null) yield return TaskKit.ShowCrew(s, shopper, "at-the-stall");

            s.Step("captain's look ashore");
            // Right-clicking a crewman on leave: a line about what they're doing there (look.shore), not deck talk.
            var looked = party.Where(c => ShoreKit.SpotOf(c) != null).ToList();
            foreach (var c in looked.GroupBy(c => (string)H.Get(ShoreKit.TaskOf(c), "LookActivity")).Select(g => g.First()))
            {
                long lookMark = s.TraceMark();
                string activity = (string)H.Get(ShoreKit.TaskOf(c), "LookActivity");
                string said = (string)TaskKit.Internal("CrewChats", "SayStatusById", c.Id);
                // The trace takes the line a frame or so later.
                yield return TaskKit.WaitQuiet(() => ShoreKit.Spoke(s, lookMark, "look.shore").Count > 0
                                                     || ShoreKit.Spoke(s, lookMark, "look.status").Count > 0, 3f);
                var line = ShoreKit.Spoke(s, lookMark, "look.shore").FirstOrDefault();
                s.Note("look." + activity, line != null ? line["text"] : said);
                s.Check(line != null, c.Name + " (" + activity + ") answers from look.shore: " + said);
                yield return TaskKit.WaitQuiet(() => false, 2f);
            }

            s.Step("all hands return");
            yield return ShoreKit.RecallAndWait(s);
            ShoreKit.CheckAboard(s);
            s.Check(ShoreKit.CanGive(), "Shore Leave offered again");
            var posts = mgr.Crew.Where(c => c.Role == ShipRole.Lookout || c.Role == ShipRole.Pilot).ToList();
            if (posts.Count > 0)
            {
                yield return TaskKit.WaitQuiet(() => posts.Any(c => c.CurrentTask != null), 30f);
                s.Check(posts.Any(c => c.CurrentTask != null), "a lookout or pilot back at a post");
            }
        }
    }

    [Scenario("shore_leave.tavern_night", "goldrock_dhow_moored", Tags = "shore_leave")]
    public sealed class ShoreLeaveTavernNightScenario : Scenario
    {
        public override string Description => "Leave at night: nobody goes to a closed stall; drinkers go into the inn (through its doorway, which the NavMesh doesn't cross), hold a copy of a drink the bar sells, sip it now and then, and some sit at the tables.";
        public override float TimeoutSec => 480f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var party = s.Mgr.Crew.ToList();
            yield return ShoreKit.GiveAndWaitAshore(s, 21f);

            s.Step("the tavern");
            yield return s.WaitUntil(() => party.Any(c => ShoreKit.Activity(ShoreKit.SpotOf(c)) == "Tavern" && ShoreKit.HoldingDrink(c)), 150f, "a drinker at the tavern with a drink", 2f);
            s.Note("activities", ShoreKit.Activities(party).Select(kv => kv.Key + "=" + kv.Value).ToList());
            yield return TaskKit.WaitQuiet(() => party.Any(c => ShoreKit.Sipping(c)), 40f);
            s.Check(party.Any(ShoreKit.Sipping), "a drinker sips");
            var inside = party.Where(c => ShoreKit.SpotOf(c) is object sp && ShoreKit.Activity(sp) == "Tavern" && H.Get(sp, "WayIn") != null).ToList();
            s.Note("insideOrSeated", inside.Count);

            s.Step("someone sits at a table");
            yield return TaskKit.WaitQuiet(() => party.Any(c => ShoreKit.Seated(ShoreKit.SpotOf(c))), 150f, 2f);
            var seated = party.FirstOrDefault(c => ShoreKit.Seated(ShoreKit.SpotOf(c)));
            s.Check(seated != null, "a drinker sits on a stool");
            if (seated != null)
            {
                yield return s.Seconds(2f);
                yield return TaskKit.ShowCrew(s, seated, "seated-at-the-inn");
            }

            s.Step("no stalls at night");
            var atStalls = party.Where(c => ShoreKit.Activity(ShoreKit.SpotOf(c)) == "Shop").Select(c => c.Name).ToList();
            s.Check(atStalls.Count == 0, "nobody at a stall at night" + (atStalls.Count > 0 ? " (" + string.Join(", ", atStalls.ToArray()) + ")" : ""));

            s.Step("all hands return");
            yield return ShoreKit.RecallAndWait(s);
            s.Check(!GameObject.FindObjectsOfType<Transform>().Any(t => t.name.StartsWith("VC_TempItem_drink")), "every drink copy is gone");
        }
    }

    [Scenario("shore_leave.stalls_close", "goldrock_dhow_moored", Tags = "shore_leave")]
    public sealed class ShoreLeaveStallsCloseScenario : Scenario
    {
        public override string Description => "Late afternoon leave: a crewman at a stall moves on within seconds of the keepers going home at 18:00, and no stall is chosen afterwards.";
        public override float TimeoutSec => 360f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var party = s.Mgr.Crew.ToList();
            yield return ShoreKit.GiveAndWaitAshore(s, 14f);
            yield return s.WaitUntil(() => party.Any(c => ShoreKit.Activity(ShoreKit.SpotOf(c)) == "Shop"), 120f, "someone at a stall", 2f);
            var shopper = party.First(c => ShoreKit.Activity(ShoreKit.SpotOf(c)) == "Shop");
            object stall = ShoreKit.SpotOf(shopper);
            s.Note("shopper", shopper.Name);

            s.Step("the keepers go home");
            yield return s.Cmd("time", new { hour = 18.3f });
            yield return s.WaitUntil(() => !ReferenceEquals(ShoreKit.SpotOf(shopper), stall), 20f, shopper.Name + " leaves the closed stall");
            yield return s.Seconds(30f);
            var atStalls = party.Where(c => ShoreKit.Activity(ShoreKit.SpotOf(c)) == "Shop").Select(c => c.Name).ToList();
            s.Check(atStalls.Count == 0, "nobody at a stall after closing" + (atStalls.Count > 0 ? " (" + string.Join(", ", atStalls.ToArray()) + ")" : ""));

            yield return ShoreKit.RecallAndWait(s);
        }
    }

    [Scenario("shore_leave.unmoor_waits", "goldrock_dhow_moored", Tags = "shore_leave,mooring", Dirties = true)]
    public sealed class ShoreLeaveUnmoorWaitsScenario : Scenario
    {
        public override string Description => "Unmoor from the command wheel during leave: the crew are called back first (no stranding), and the lines are cast off once everyone is aboard.";
        public override float TimeoutSec => 420f;

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return ShoreKit.GiveAndWaitAshore(s, 10f);
            yield return s.Seconds(5f);
            long mark = s.TraceMark();

            var ropes = ShoreKit.Ropes();
            s.Require(ropes && ropes.ropes != null, "the boat's mooring ropes");
            Func<int> tied = () => ropes.ropes.Count(r => r && r.IsMoored());
            int tiedBefore = tied();
            s.Note("tiedBefore", tiedBefore);

            s.Step("unmoor from the wheel");
            var wheel = H.Type("SailwindVirtualCrew.UI.CommandWheelController");
            s.Require(wheel != null, "the command wheel controller");
            var execute = wheel.GetMethod("ExecuteShipOrder", BindingFlags.Static | BindingFlags.NonPublic);
            var option = new WheelOption { Id = "moor", Action = WheelAction.Moor, Order = "Unmoor", Short = "Unmoor" };
            bool handled = (bool)execute.Invoke(null, new object[] { s.Mgr, option, CommandSource.Player("scenario"), "Unmoor" });
            s.Check(handled, "the wheel took the order");
            s.Check(ShoreKit.Recalling, "the crew are called back first");
            s.Check(ShoreKit.Moored(), "still moored while they come back");
            yield return s.Seconds(5f);
            s.Equal(tiedBefore, tied(), "no line cast off while crew are ashore");

            yield return s.WaitUntil(() => !ShoreKit.Active, 150f, "everyone aboard", 2f);
            s.Check(ShoreKit.Spoke(s, mark, "bark.shore.stranded").Count == 0, "nobody stranded");
            ShoreKit.CheckAboard(s);

            // The wheel's Unmoor casts off one side's lines (the option's side, port here).
            s.Step("the lines come off");
            yield return s.WaitUntil(() => tied() < tiedBefore, 150f, "lines cast off", 2f);
            s.Note("tiedAfter", tied());
        }
    }

    [Scenario("shore_leave.stranded", "goldrock_dhow_moored", Tags = "shore_leave,mooring", Dirties = true)]
    public sealed class ShoreLeaveStrandedScenario : Scenario
    {
        public override string Description => "Lines cast off by hand during leave: everyone ashore is put by the ship and leaps aboard, one of them calls 'Don't forget about us, captain!', and the leave ends.";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return ShoreKit.GiveAndWaitAshore(s, 10f);
            yield return s.Seconds(10f);
            long mark = s.TraceMark();

            s.Step("cast off by hand");
            var ropes = ShoreKit.Ropes();
            s.Require(ropes, "the boat's mooring ropes");
            ropes.UnmoorAllRopes();
            yield return s.WaitUntil(() => !ShoreKit.Active, 30f, "leave over");
            s.Check(ShoreKit.Spoke(s, mark, "bark.shore.stranded").Count == 1, "one stranded bark");
            yield return s.Seconds(3f);
            ShoreKit.CheckAboard(s);
        }
    }

    [Scenario("shore_leave.save_resume", "goldrock_dhow_moored", Tags = "shore_leave,save")]
    public sealed class ShoreLeaveSaveResumeScenario : Scenario
    {
        public override string Description => "Saving mid-leave writes the leave (and each crewman's time ashore) into the mod's JSON; restoring it, as a load does, sends the crew ashore again with their time kept.";
        public override float TimeoutSec => 480f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            yield return ShoreKit.GiveAndWaitAshore(s, 10f);
            yield return s.Seconds(15f);

            s.Step("save");
            string file = Path.Combine(SandboxRedirect.SandboxPath, "slot" + SaveSlots.currentSlot, "com.zorkinian.virtualcrew.save");
            yield return s.Cmd("save");
            yield return s.Seconds(1f);
            s.Require(File.Exists(file), "mod save written");
            string text = Encoding.UTF8.GetString(File.ReadAllBytes(file));
            int start = text.IndexOf("{\"format\":\"SailwindVirtualCrew\"", StringComparison.Ordinal);
            int end = text.LastIndexOf('}');
            s.Require(start >= 0 && end > start, "the JSON envelope");
            var data = (VirtualCrewSaveData)TaskKit.Internal("ModSaveIO", "FromJson", text.Substring(start, end - start + 1));
            s.Require(data.shoreLeave != null && data.shoreLeave.active, "the save says leave is under way");
            var saved = data.shoreLeave.minutesAshore ?? new Dictionary<string, float>();
            s.Check(mgr.Crew.All(c => saved.ContainsKey(c.Id) && saved[c.Id] > 0f), "every crewman's time ashore saved");

            s.Step("as a load: the crew aboard, then the leave restored");
            // The service lets go first (as a teardown does), so the cancelled crew aren't sent ashore again.
            ShoreKit.Call("Shutdown");
            foreach (var t in mgr.Crew.Select(ShoreKit.TaskOf).Where(t => t != null).ToList())
                mgr.Tasks.Cancel(t, "scenario: as if reloaded");
            yield return s.WaitUntil(() => ShoreKit.OnLeave(mgr).Count == 0, 150f, "everyone back aboard", 2f);
            ShoreKit.Call("RestoreSave", data.shoreLeave);
            s.Check((bool)ShoreKit.Describe()["resumePending"] || ShoreKit.Active, "the leave resumes");
            yield return s.WaitUntil(() => mgr.Crew.All(ShoreKit.IsAshore), 180f, "everyone ashore again", 2f);
            var lost = mgr.Crew.Where(c => saved.ContainsKey(c.Id) && ShoreKit.MinutesAshore(c) + 0.01f < saved[c.Id]).Select(c => c.Name).ToList();
            s.Check(lost.Count == 0, "time ashore kept" + (lost.Count > 0 ? " (lost: " + string.Join(", ", lost.ToArray()) + ")" : ""));

            yield return ShoreKit.RecallAndWait(s);
        }
    }

    [Scenario("shore_leave.hire_joins", "goldrock_dhow_moored", Tags = "shore_leave,hiring", Dirties = true)]
    public sealed class ShoreLeaveHireJoinsScenario : Scenario
    {
        public override string Description => "Hired by the Gold Rock trader while the crew are on shore leave, a recruit joins them from where they stand, without boarding first; one hired away from any trader goes ashore from the ship. One fired ashore goes to the trader from there, off leave at once. The rest come back at All Hands Return; one hired as they return comes aboard as usual, and an order waiting for the crew waits for them too.";
        public override float TimeoutSec => 600f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            yield return ShoreKit.Clean(s);
            s.Step("two recruits waiting by the trader");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 3);
            var hands = mgr.Crew.Where(c => c.Role == ShipRole.Deckhand).Take(3).ToList();
            s.Require(hands.Count == 3, "three deckhands aboard");
            yield return s.WaitUntil(() => Recruits.ActivePort() != null, 10f, "recruits out");
            // The third is hired with no body ashore, as another mod's trade office does it.
            mgr.RemoveFromRoster(hands[2]);
            foreach (var c in hands.Take(2))
                mgr.FireCrew(c);
            yield return s.WaitUntil(() => hands.Take(2).All(c => Recruits.Body(c) != null && !Recruits.IsWalking(c)), 180f, "both reach the trader", 1f);

            yield return ShoreKit.GiveAndWaitAshore(s, 10f);

            s.Step("hire " + hands[0].Name + " by the trader");
            Vector3 spot = Recruits.Body(hands[0]).transform.position;
            s.Check((bool)TaskKit.Internal("PortRecruits", "TryHire", hands[0]), "TryHire");
            s.Check(ShoreKit.IsAshore(hands[0]), "on leave and ashore at once (" + (hands[0].CurrentTask?.Label ?? "no task") + ")");
            yield return s.Frames(2);
            s.Check(ShoreKit.Pose(hands[0]) is Vector3 p && Vector3.Distance(p, spot) < 1.5f, "they start where they stood by the trader");
            yield return TaskKit.ShowCrew(s, hands[0], "hired-on-leave");
            yield return s.WaitUntil(() => ShoreKit.SpotOf(hands[0]) != null, 120f, hands[0].Name + " gets to a spot ashore", 1f);
            s.Check(ShoreKit.MinutesAshore(hands[0]) > 0f, "their time ashore counts");

            s.Step("take on " + hands[2].Name + " with nobody seeing it");
            H.Call(mgr, "TakeOn", hands[2]);
            yield return s.WaitUntil(() => ShoreKit.IsAshore(hands[2]), 60f, hands[2].Name + " goes ashore from the ship", 1f);

            s.Step("fire " + hands[0].Name + " ashore");
            Vector3 firedAt = ShoreKit.Pose(hands[0]) ?? Vector3.zero;
            var leave = ShoreKit.TaskOf(hands[0]);
            mgr.FireCrew(hands[0]);
            s.Check(leave != null && leave.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished, "their leave is over at once (" + leave?.Status + ")");
            yield return s.WaitUntil(() => Recruits.Body(hands[0]) != null, 10f, "they turn up as a recruit");
            float off = Vector3.Distance(Recruits.Body(hands[0]).transform.position, firedAt);
            s.Check(off < 4f, "from where they stood in town, " + off.ToString("F1") + " m off");
            yield return s.WaitUntil(() => !Recruits.IsWalking(hands[0]), 180f, "they reach the trader", 1f);

            s.Step("hire " + hands[1].Name + " as all hands return");
            bool ordered = false, early = false;
            ShoreKit.Call("RecallThen", (System.Action)(() => { ordered = true; early = hands[1].CurrentTask is BoardTask; }), "a test order");
            s.Check((bool)TaskKit.Internal("PortRecruits", "TryHire", hands[1]), "TryHire");
            s.Check(hands[1].CurrentTask is BoardTask, "they come aboard as usual (" + (hands[1].CurrentTask?.Label ?? "no task") + ")");
            yield return s.WaitUntil(() => !ShoreKit.Active && !(hands[1].CurrentTask is BoardTask), 180f, "leave over, everyone aboard", 2f);
            s.Check(ordered && !early, "the order waited for the new hire as well (" + (ordered ? early ? "ran while they walked" : "ran after" : "never ran") + ")");
            ShoreKit.CheckAboard(s);
        }
    }

    [Scenario("shore_leave.refreshment", "goldrock_dhow_moored", Tags = "shore_leave")]
    public sealed class ShoreLeaveRefreshmentScenario : Scenario
    {
        public override string Description => "Eight game hours ashore (time run fast) restore tired crew to full stamina and, on All Hands Return, give each the refreshment for their time ashore (+1 for 3 days at 8 h) with a refreshed bark; four days later it has worn off.";
        public override float TimeoutSec => 480f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            foreach (var c in mgr.Crew)
            {
                c.SetStaminaToZero();
                c.RestoreStamina(c.MaxStamina * 0.4f);
            }
            yield return ShoreKit.GiveAndWaitAshore(s, 9f);

            s.Step("eight hours ashore");
            yield return s.Cmd("time", new { rate = 40f });
            float target = (float)ShoreLeaveRules.MinutesFor(1) + 20f;
            yield return s.WaitUntil(() => mgr.Crew.All(c => ShoreKit.MinutesAshore(c) >= target), 200f, "everyone 8 h ashore");
            yield return s.Cmd("time", new { rate = 1f });
            var minutes = mgr.Crew.ToDictionary(c => c, ShoreKit.MinutesAshore);
            s.Note("minutes", minutes.Values.Select(m => Mathf.RoundToInt(m)).ToList());
            var tired = mgr.Crew.Where(c => c.CurrentStamina < c.MaxStamina - 0.5f).Select(c => c.Name + " " + c.CurrentStamina.ToString("0.0")).ToList();
            s.Check(tired.Count == 0, "stamina full after 8 h ashore" + (tired.Count > 0 ? " (" + string.Join(", ", tired.ToArray()) + ")" : ""));

            s.Step("back aboard: refreshed");
            long mark = s.TraceMark();
            yield return ShoreKit.RecallAndWait(s);
            double now = GameState.day + Sun.sun.globalTime / 24.0;
            foreach (var kv in minutes)
            {
                var expected = ShoreLeaveRules.ForMinutesAshore(kv.Value);
                s.Equal(expected.Bonus, kv.Key.RefreshBonus, kv.Key.Name + "'s bonus for " + Mathf.RoundToInt(kv.Value) + " min");
            }
            var sample = minutes.Keys.First();
            var tier = ShoreLeaveRules.ForMinutesAshore(minutes[sample]);
            s.Near((float)(now + tier.Days), (float)sample.RefreshUntilDay, 0.2f, "lasts " + tier.Days + " days");
            // Said a moment after the last crewman is aboard.
            Func<int> refreshedBarks = () => s.TraceSince(mark).Count(r => Equals(r["type"], "CrewSpoke") && ((r.TryGetValue("data", out var d) ? (d as Dictionary<string, object>)?["Reason"] as string : null) ?? "").StartsWith("bark.shore.refreshed"));
            yield return TaskKit.WaitQuiet(() => refreshedBarks() > 0, 10f);
            s.Check(refreshedBarks() > 0, "a refreshed bark");
            int over = mgr.Crew.Count(c => c.Strength > Math.Max(7, (int)H.Get(c, "_strength")) || c.Wisdom > Math.Max(7, (int)H.Get(c, "_wisdom")));
            s.Equal(0, over, "no stat raised above 7");

            s.Step("four days later");
            yield return s.Cmd("time", new { day = GameState.day + 4 });
            yield return s.Seconds(3f);
            s.Check(mgr.Crew.All(c => c.RefreshBonus == 0), "the refreshment has worn off");
        }
    }

    [Scenario("shore_leave.world_shift", "goldrock_dhow_moored", Tags = "shore_leave,movement")]
    public sealed class ShoreLeaveWorldShiftScenario : Scenario
    {
        public override string Description => "A floating-origin shift while the crew stand ashore moves nobody relative to the island.";
        public override float TimeoutSec => 360f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var party = s.Mgr.Crew.ToList();
            yield return ShoreKit.GiveAndWaitAshore(s, 10f);
            yield return s.WaitUntil(() => party.Count(c => ShoreKit.SpotOf(c) != null && ShoreKit.DwellLeft(c) > 25f) >= 3, 150f, "three crew settled at their spots", 2f);
            var still = party.Where(c => ShoreKit.SpotOf(c) != null && ShoreKit.DwellLeft(c) > 25f).Take(6).ToList();
            var dude = TaskKit.NearestPortDude(ShoreKit.Boat().position, out _);
            s.Require(dude, "the port's trader");
            Transform world = ShoreKit.IslandRoot(dude.transform);
            s.Note("measuredAgainst", world.name);
            var before = still.ToDictionary(c => c, c => ShoreKit.Pose(c).Value - world.position);

            s.Step("shift the world");
            Vector3 origin = world.position;
            var shift = typeof(FloatingOriginManager).GetMethod("ShiftSmoothly", BindingFlags.Instance | BindingFlags.NonPublic);
            s.Require(shift != null && FloatingOriginManager.instance, "FloatingOriginManager.ShiftSmoothly");
            shift.Invoke(FloatingOriginManager.instance, new object[] { 1, 0 });
            yield return s.WaitUntil(() => (world.position - origin).magnitude > 100f, 30f, "the world moved");
            Vector3 last = world.position;
            float steadySince = Time.realtimeSinceStartup;
            yield return s.WaitUntil(() =>
            {
                if ((world.position - last).sqrMagnitude > 1e-6f) { last = world.position; steadySince = Time.realtimeSinceStartup; }
                return Time.realtimeSinceStartup - steadySince > 2f;
            }, 60f, "the shift settled");
            s.Note("shifted", (world.position - origin).ToString("F1"));

            foreach (var c in still.Where(c => ShoreKit.SpotOf(c) != null))
            {
                Vector3 moved = (ShoreKit.Pose(c).Value - world.position) - before[c];
                s.Check(moved.magnitude < 0.05f, c.Name + " stayed put relative to the island (" + moved.magnitude.ToString("0.000") + " m)");
            }
            yield return ShoreKit.RecallAndWait(s);
        }
    }

    [Scenario("shore_leave.wild_anchor", "goldrock_dhow_moored", Tags = "shore_leave,anchor", Dirties = true)]
    public sealed class ShoreLeaveWildAnchorScenario : Scenario
    {
        public override string Description => "Anchored off a beach with no trader in reach: a wild shore bake around the boat, leave offered, the crew land on the island (not their own deck) and roam it; All Hands Return brings them back.";
        public override float TimeoutSec => 480f;

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return ShoreKit.Clean(s);
            s.Step("anchor off Gold Rock's east beach");
            var dude = TaskKit.NearestPortDude(ShoreKit.Boat().position, out _);
            s.Require(dude, "Gold Rock's trader");
            Vector3 spot = dude.transform.position + new Vector3(303f, 0f, 0f);
            var ropes = ShoreKit.Ropes();
            s.Require(ropes && ropes.anchor, "the boat's ropes and anchor");
            ropes.UnmoorAllRopes();
            yield return s.Cmd("boat", new { position = new[] { spot.x, 0f, spot.z }, yaw = 0f, unmoor = true });
            // Set it once the boat has settled from the move (set in the same frame, the move releases it again).
            yield return s.Seconds(3f);
            float setSince = Time.realtimeSinceStartup;
            yield return s.WaitUntil(() =>
            {
                if (!ropes.anchor.IsSet()) { ropes.anchor.OnLoad(true, 10f); setSince = Time.realtimeSinceStartup; }
                return Time.realtimeSinceStartup - setSince > 4f;
            }, 30f, "the anchor holds");
            yield return s.WaitUntil(() => ShoreKit.CanGive(), 90f, "leave offered once the shore is surveyed");
            string nav = (string)ShoreKit.Describe()["navmesh"];
            s.Note("navmesh", nav);
            s.Check(nav.Contains("(wild)"), "a wild bake");

            s.Step("ashore");
            var party = s.Mgr.Crew.ToList();
            s.Require(ShoreKit.Give(), "leave given");
            yield return s.WaitUntil(() => party.All(ShoreKit.IsAshore), 180f, "everyone ashore", 2f);
            yield return s.WaitUntil(() => party.Count(c => ShoreKit.SpotOf(c) != null) >= party.Count / 2, 150f, "half at a spot", 2f);
            var boat = ShoreKit.Boat();
            var onDeck = party.Where(c =>
            {
                var p = ShoreKit.Pose(c);
                if (!p.HasValue) return false;
                if (!Physics.Raycast(p.Value + Vector3.up * 0.5f, Vector3.down, out var hit, 3f, ~0, QueryTriggerInteraction.Ignore)) return false;
                int layer = hit.collider.gameObject.layer;
                return hit.collider.transform.IsChildOf(boat) || layer == LayerMask.NameToLayer("OnlyPlayerCol+Paintable") || layer == LayerMask.NameToLayer("BoatCapsule");
            }).Select(c => c.Name).ToList();
            s.Check(onDeck.Count == 0, "nobody 'ashore' on a boat" + (onDeck.Count > 0 ? " (" + string.Join(", ", onDeck.ToArray()) + ")" : ""));
            float far = party.Select(ShoreKit.Pose).Where(p => p.HasValue).Max(p => (p.Value - boat.position).magnitude);
            s.Note("farthestFromBoat", far);
            s.Check(far > 20f, "the crew roam the island");
            yield return s.Screenshot("wild-shore", new { position = boat.position + new Vector3(-20f, 15f, 20f), lookAt = boat.position + new Vector3(-50f, 5f, 30f) });

            s.Step("all hands return");
            yield return ShoreKit.RecallAndWait(s);
            ShoreKit.CheckAboard(s);
        }
    }
}
