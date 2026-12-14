using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// Set Destination's "what the lookout is tracking" (docs/LookoutDestination.md), off Gold Rock: the option and the
    /// exchange, the target standing whatever the lookout sees or forgets, a save, and the arrival near the shore waking a
    /// Captain who is asleep or only just falling asleep.
    /// </summary>
    [Scenario("piloting.lookout_mark", "at_sea_crewed", Tags = "pilot,lookout,chatter", Dirties = true)]
    public sealed class LookoutMarkScenario : Scenario
    {
        public override string Description => "Set Destination offers what the lookout is tracking; the pilot makes for it whatever the lookout sees next; 300 m off its shore the First Officer calls out and the sleeping Captain wakes.";
        public override float TimeoutSec => 420f;

        private const string Dialog = "FirstOfficerDestinationDialog", Arrived = "bark.fo.mark_arrived";

        private ScenarioContext s;
        private object autopilot;

        private bool IsMark => (bool)Services.Read(autopilot, "destinationIsMark");
        private string Key => (string)Services.Read(autopilot, "destinationKey");
        private static Vector3 Ship => GameState.currentBoat.GetComponentInParent<Rigidbody>().position;
        private static string KeyOf(IslandHorizon i) => (string)TaskKit.Internal("LookoutVisibility", "GetIslandKey", i);
        private static float Shore(IslandHorizon i, Vector3 from, float range) => (float)TaskKit.Internal("LookoutMark", "ShoreDistance", i, from, range);

        public override IEnumerator Run(ScenarioContext ctx)
        {
            s = ctx;
            var mgr = s.Mgr;
            autopilot = Services.Get("Autopilot");

            s.Step("a First Officer, a pilot and a lookout on watch who sees land");
            Crewman officer = null, pilot = null, lookout = null;
            yield return s.ReadyCrew(ShipRole.ChiefOfficer, c => officer = c);
            yield return s.ReadyCrew(ShipRole.Pilot, c => pilot = c);
            yield return s.ReadyCrew(ShipRole.Lookout, c => lookout = c);
            mgr.SetFirstOfficerAutoTrimEnabled(false);
            if (mgr.ActivePilotTask != null) mgr.StopPilot();
            if (mgr.ActiveLookoutTask != null) mgr.StopLookout();
            yield return null;
            mgr.StartPilot(pilot);
            mgr.StartLookout(lookout);
            yield return s.WaitUntil(() => Services.Read(autopilot, "steeringWheel") as UnityEngine.Object != null, 60f, "the pilot has the wheel");
            TaskKit.Internal("CrewChats", "RestNear", officer.Id, pilot.Id, 2f);
            object report = Services.Get("LookoutReport");
            IslandHorizon Reported() => Services.Read(report, "ReportedIsland") as IslandHorizon;
            yield return s.WaitUntil(() => Reported() != null, 240f, "the lookout is tracking land", timeScale: 3f);

            // Clear of the shore, so the order isn't already fulfilled.
            var island = Reported();
            Vector3 outward = Ship - island.GetPosition();
            outward.y = 0f;
            yield return s.Cmd("boat", new { offset = outward.normalized * 500f });
            yield return s.Seconds(2f);
            yield return s.WaitUntil(() => Reported() != null, 60f, "and still is, further out", timeScale: 3f);
            island = Reported();
            string key = KeyOf(island);
            s.Note("tracking", key + " " + island.name + ", shore " + Shore(island, Ship, 3000f).ToString("F0") + " m, centre "
                + Vector3.Distance(Ship, island.GetPosition()).ToString("F0") + " m");
            s.Check(Shore(island, Ship, 3000f) < 3000f, "the shore is found from here");
            yield return s.WaitUntil(() => (bool)TaskKit.Internal("ChatterSystem", "CanTalk", officer)
                && (bool)TaskKit.Internal("ChatterSystem", "CanTalk", lookout), 40f, "the First Officer and the lookout can talk");

            // ---------------------------------------------------------- the order
            s.Step("the Captain picks what the lookout is tracking");
            long mark = s.TraceMark();
            TaskKit.Internal(Dialog, "HarnessAsk");
            string state = (string)TaskKit.Internal(Dialog, "State");
            s.Note("question", state);
            s.Require(state.Contains("Let's aim for what the lookout is tracking ("), "the option is offered (" + state + ")");
            yield return s.Seconds(0.5f);
            yield return s.Screenshot("lookout-option", new { ui = true });
            var dialog = UnityEngine.Object.FindObjectOfType(typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew." + Dialog));
            int last = ((IList)Services.Read(dialog, "_regions")).Count;
            TaskKit.Internal(Dialog, "HarnessAnswer", last);
            s.Check(!IsMark, "the order waits for the lookout's answer");
            yield return s.WaitUntil(() => IsMark, 40f, "it is the pilot's destination");
            s.Equal(key, Key, "the land the lookout was tracking");
            s.Check((bool)Services.Read(autopilot, "autopilotEngaged"), "the pilot steers");
            yield return s.WaitUntil(() => Said(mark, "fo.dest.mark.ack").Any(), 10f, "the pilot acknowledges");
            var exchange = s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke") && ((Data(r)["Reason"] as string) ?? "").StartsWith("fo.dest.mark.")).ToList();
            s.Note("exchange", exchange.Select(r => Data(r)["Name"] + ": " + r["text"]).ToList());
            s.Equal("fo.dest.mark.order,fo.dest.mark.sighting,fo.dest.mark.ack", string.Join(",", exchange.Select(r => (string)Data(r)["Reason"]).ToArray()), "order, sighting, acknowledgement");

            // ---------------------------------------------------------- it stands
            s.Step("it stands whatever the lookout sees");
            var other = IslandDistanceTracker.instance.islands.Where(i => i && i != island)
                .OrderBy(i => Vector3.Distance(i.GetPosition(), Ship)).First();
            mgr.SetLookoutCertainty(other, 2f);
            mgr.IgnoreLookoutIsland(island, 5f);
            TaskKit.Internal("LookoutMark", "Current");
            s.Check(Reported() == other, "the lookout tracks other land now");
            Services.Call(autopilot, "UpdateDestinationTarget", true);
            s.Check(IsMark && Key == key, "the order is the same");
            mgr.ClearLookoutIgnore(island);
            mgr.StopLookout();
            mgr.SetLookoutCertainty(island, 0f);
            mgr.SetLookoutCertainty(other, 0f);
            Services.Call(autopilot, "UpdateDestinationTarget", true);
            s.Check(IsMark && Key == key, "nor does it lapse with the lookout gone");

            s.Step("it stands through a save");
            object saved = Services.Call(autopilot, "GetPilotingSaveData");
            Services.Call(autopilot, "ClearDestination");
            s.Check(!IsMark, "cleared");
            Services.Call(autopilot, "RestorePilotingSaveData", saved);
            yield return s.Seconds(2f);
            s.Check(IsMark && Key == key && (bool)Services.Read(autopilot, "holdDestination"), "restored");

            // ---------------------------------------------------------- arriving
            s.Step("close to the shore, the Captain just falling asleep");
            // Held back while she is moved and the Captain nods off.
            Services.Write(autopilot, "nextDestinationEvalTime", Time.time + 100000f);
            Vector3 inward = island.GetPosition() - Ship;
            inward.y = 0f;
            float run = 0f, length = inward.magnitude;
            while (run < length && Shore(island, Ship + inward.normalized * run, 400f) > 290f) run += 20f;
            s.Note("movedIn", run);
            yield return s.Cmd("boat", new { offset = inward.normalized * run });
            yield return s.Seconds(2f);
            float shore = Shore(island, Ship, 400f), centre = Vector3.Distance(Ship, island.GetPosition());
            s.Note("arrivingAt", "shore " + shore.ToString("F0") + " m, centre " + centre.ToString("F0") + " m");
            s.Check(shore <= 300f, "within 300 m of the shore");
            s.Check(centre > 300f, "which is not within 300 m of the centre");
            s.Check(IsMark, "not arrived yet");
            try
            {
                mark = s.TraceMark();
                Sleep.instance.FallAsleep();
                yield return s.Seconds(0.5f);
                s.Check(GameState.sleeping && !GameState.eyesFullyClosed, "falling asleep");
                Services.Write(autopilot, "nextDestinationEvalTime", 0f);
                yield return s.WaitUntil(() => !IsMark, 5f, "arrived");
                yield return s.WaitUntil(() => !GameState.sleeping, 8f, "the Captain wakes, though their eyes were still closing");
                yield return s.WaitUntil(() => Said(mark, Arrived).Any(), 8f, "the First Officer calls it");
                yield return s.Screenshot("arrived-waking", new { ui = true });
                var call = Said(mark, Arrived).First();
                s.Equal(officer.Name, Data(call)["Name"] as string, "it is the First Officer");
                s.Equal("We've arrived where the lookout was pointing us, Captain!", Data(call)["Text"] as string, "the words");
                s.Near(1f, Time.timeScale, 0.01f, "time runs normally");
                yield return s.Seconds(8f);
                s.Equal(1, Said(mark, Arrived).Count(), "called once");
                s.Check(!(bool)Services.Read(autopilot, "holdDestination") && (bool)Services.Read(autopilot, "autopilotEngaged"), "the pilot holds the last course");

                s.Step("the Captain fast asleep");
                mark = s.TraceMark();
                Sleep.instance.FallAsleep();
                yield return s.WaitUntil(() => GameState.eyesFullyClosed, 10f, "fast asleep");
                s.Check(Command("SetDestinationMark", CommandSource.Harness, key, "the lookout's mark"), "ordered again, on top of it");
                yield return s.WaitUntil(() => !GameState.sleeping, 5f, "woken");
                yield return s.WaitUntil(() => Said(mark, Arrived).Any(), 8f, "and told");
            }
            finally
            {
                if (GameState.sleeping && GameState.eyesFullyClosed) Sleep.instance.WakeUp();
            }
        }

        private static bool Command(string method, params object[] args) => (bool)TaskKit.Internal("CrewCommands", method, args);

        private IEnumerable<Dictionary<string, object>> Said(long mark, string reason) =>
            s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke") && Equals(Data(r)["Reason"], reason));

        private static Dictionary<string, object> Data(Dictionary<string, object> r) =>
            r.TryGetValue("data", out var d) ? d as Dictionary<string, object> ?? new Dictionary<string, object>() : new Dictionary<string, object>();
    }
}
