using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// Crew API step J: the sample mod (Samples/CrewApiSample), built and loaded as another author's would be. Its own
    /// members are reached by name, as the harness can't be compiled against a mod that is usually absent.
    /// </summary>
    [Scenario("api.sample", "at_sea_crewed", Tags = "api,crew,lookout", Dirties = true, Sample = true)]
    public sealed class ApiSampleScenario : Scenario
    {
        public override string Description => "Crew API step J: the sample mod's Signaller: registered as the save loads, hoists a signal at the mod's flag locker, with its own lines; its buoy and flare are sighted and set its trigger and alert; Dress ship holds the sails, finishes, and strikes the flags when stopped.";
        public override float TimeoutSec => 420f;

        private const string Plugin = "CrewApiSample.SamplePlugin", World = "CrewApiSample.SignalWorld";
        private const string Signaller = "sample.signaller", Sighted = "sample.signal_sighted", Dress = "sample.dress_ship";

        private static List<string> Hoisted => ((IEnumerable)H.Get(World + ".Hoisted")).Cast<string>().ToList();

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            var fo = VirtualCrewApi.FirstOfficer;
            s.Require(H.Type(Plugin) != null, "the sample mod is loaded");
            var sightings = new List<CrewSightingChanged>();
            var finished = new List<CrewTaskFinished>();
            var subs = new[]
            {
                VirtualCrewApi.Events.Subscribe<CrewSightingChanged>(e => { if (e.Kind.StartsWith("sample.")) sightings.Add(e); }),
                VirtualCrewApi.Events.Subscribe<CrewTaskFinished>(e => { if (e.Label == "Hoist signal") finished.Add(e); }),
            };
            try
            {
                s.Step("registered");
                var role = VirtualCrewApi.Roles.All.FirstOrDefault(r => r.Id == Signaller);
                s.Require(role != null, "the Signaller is a role");
                s.Check(role.HireFilter(new PortInfo("A hub", true)) && !role.HireFilter(new PortInfo("A village", false)), "offered only at hubs");
                s.Check(fo.Triggers.Any(t => t.Id == Sighted) && fo.Operations.Any(o => o.Id == Dress), "its trigger and operation are offered");
                var locker = CrewStations.OnBoat().FirstOrDefault(x => x.Key == "sample.flag_locker");
                s.Note("locker", locker?.ToString());
                s.Require(locker != null && locker.Reachable, "its flag locker is a station the crew can reach");
                s.Check(CrewStations.CrewBoat && CrewStations.CrewBoat == TaskKit.ActiveTopBoat(), "CrewBoat is the crew's boat");

                s.Step("a signaller aboard");
                TaskKit.Internal("ChatterSystem", "SetAlwaysBark", true);
                yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 2);
                var signaller = mgr.CreateRandomCrewman(ShipRole.Other);
                signaller.SetRoleId(Signaller);
                signaller.SetShift(CrewShift.AdHoc);
                mgr.AddToRoster(signaller);
                signaller.SetStaminaToMax();
                yield return s.Seconds(1.5f);
                s.Check(VirtualCrewApi.Crew.Aboard().Any(c => c.RoleId == Signaller && c.Free), "aboard and free");

                s.Step("hoist a signal");
                long mark = s.TraceMark();
                H.CallStatic(Plugin, "HoistSignal", "blue ensign");
                var task = mgr.Tasks.Tasks.FirstOrDefault(t => t.Label == "Hoist signal" && t.Status != CrewTaskStatus.Finished);
                s.Require(task != null, "the crew were given it");
                s.Check(task.Issuer.Kind == CommandSourceKind.Mod && task.Issuer.Detail == "sample", "issued as the sample (" + task.Issuer + ")");
                yield return s.WaitUntil(() => task.Status != CrewTaskStatus.Open, 5f, "taken within 5 s");
                s.Equal(signaller.Name, task.Assigned.FirstOrDefault()?.Name, "the signaller takes it, not a deckhand");
                float from = Time.time;
                yield return s.WaitUntil(() => task.Status == CrewTaskStatus.Finished, 60f, "it finishes", timeScale: 2f);
                s.Note("took", Math.Round(Time.time - from, 1) + " game seconds, Wisdom " + signaller.Wisdom);
                s.Check(task.Result?.Outcome == CrewTaskOutcome.Completed && Time.time - from < 60f, "completed within 60 game seconds (" + task.Result + ")");
                s.Check(Hoisted.SequenceEqual(new[] { "blue ensign" }), "the flag is up (" + string.Join(", ", Hoisted.ToArray()) + ")");
                s.Check(finished.Count == 1, "one finished event");
                yield return s.Seconds(1f);
                var said = SpeechKit.Spoke(s, mark, r => r == "sample.signal_up" || r.StartsWith("bark.task"));
                s.Note("said", string.Join(" | ", said.Select(SpeechKit.Describe).ToArray()));
                s.Check(said.Any(l => (string)SpeechKit.Data(l)["Reason"] == "bark.task.hoist_signal"), "starting it has the mod's own line, by its label");
                s.Check(said.Any(l => (string)SpeechKit.Data(l)["Reason"] == "sample.signal_up" && ((string)l["text"]).Contains("blue ensign")), "Crew.Say spoke the mod's line, with its token");

                s.Step("a buoy");
                Crewman lookout = null;
                yield return s.ReadyCrew(ShipRole.Lookout, c => lookout = c);
                if (mgr.ActiveLookoutTask != null) mgr.StopLookout();
                yield return null;
                mgr.StartLookout(lookout);
                yield return s.Seconds(12f);   // the first seconds of a watch are quiet
                var boat = CrewStations.CrewBoat;
                s.Check(!fo.GetCondition(Sighted), "nothing sighted yet");
                H.CallStatic(World, "DropBuoy", boat.position + boat.forward * 40f);
                yield return s.WaitUntil(() => sightings.Any(e => e.Kind == "sample.buoy" && e.Identified), 10f, "the lookout makes it out");
                s.Check(fo.GetCondition(Sighted), "the first officer's trigger holds");
                H.CallStatic(World, "RemoveBuoy");
                yield return s.WaitUntil(() => !fo.GetCondition(Sighted), 10f, "and stops when it is lost");

                s.Step("a flare");
                H.CallStatic(World, "FireFlare", boat.position + boat.right * 20000f);
                yield return s.WaitUntil(() => VirtualCrewApi.Alerts.Active.Any(a => a.Id == "sample.distress"), 6f, "seen at once, 20 km off, and an alert raised");
                s.Equal(AlertLevel.Watch, VirtualCrewApi.Alerts.Level, "a watch alert");
                yield return s.WaitUntil(() => VirtualCrewApi.Alerts.Active.Count == 0, 30f, "cleared when it burns out");
                mgr.StopLookout();

                s.Step("dress ship");
                mark = s.TraceMark();
                yield return s.WaitUntil(() => fo.WhyNot(Dress) == null || fo.Running.Count > 0, 5f, "it can start (" + fo.WhyNot(Dress) + ")");
                var dress = mgr.Operations.Start(Dress, CommandSource.Player("first officer window"), out string why);
                s.Require(dress != null, "started (" + why + ")");
                s.Check(!VirtualCrewApi.Controls.CanAct(ControlKey.AllSails, CommandSource.AutoTrim), "auto-trim leaves the sails alone");
                s.Check(VirtualCrewApi.Controls.CanAct(ControlKey.AllSails, CommandSource.Player()), "the Captain needn't");
                yield return s.WaitUntil(() => !dress.IsRunning, 90f, "both flags hoisted", timeScale: 2f);
                s.Equal(OperationStatus.Finished, dress.Status, "finished (" + dress.Outcome + ")");
                s.Equal(3, Hoisted.Count, "two more flags");
                s.Check(VirtualCrewApi.Controls.CanAct(ControlKey.AllSails, CommandSource.AutoTrim), "the sails are released");
                yield return s.Seconds(1f);
                said = SpeechKit.Spoke(s, mark, r => r.StartsWith("op."));
                s.Note("saidDressing", string.Join(" | ", said.Select(SpeechKit.Describe).ToArray()));
                s.Check(said.Any(l => (string)SpeechKit.Data(l)["Reason"] == "op.sample.dress_ship.done"), "done, in the mod's own words");
                yield return s.Screenshot("dressed");

                s.Step("stopped half-way");
                int before = finished.Count;
                dress = fo.StartOperation(Dress, out why);
                s.Require(dress != null, "started again (" + why + ")");
                yield return s.Seconds(3f);
                dress.Stop("scenario");
                yield return s.Seconds(1.5f);
                s.Equal(OperationStatus.Stopped, dress.Status, "stopped");
                s.Equal(0, Hoisted.Count, "the flags are struck");
                s.Check(finished.Skip(before).Any(e => e.Outcome == CrewTaskOutcome.Cancelled), "its task is cancelled with it");
            }
            finally
            {
                foreach (var sub in subs) sub.Dispose();
                H.CallStatic(World, "RemoveBuoy");
                H.CallStatic(World, "StrikeAll");
                foreach (var op in VirtualCrewApi.FirstOfficer?.Running.Where(o => o.Id == Dress).ToList() ?? new List<CrewOperation>()) op.Stop();
                TaskKit.Internal("ChatterSystem", "SetAlwaysBark", false);
            }
        }
    }

    /// <summary>The API's two clocks apart: at the speed the game runs while the Captain sleeps, work keeps game time and a time-out play time.</summary>
    [Scenario("api.sleep_warp", "at_sea_crewed", Tags = "api,tasks")]
    public sealed class ApiSleepWarpScenario : Scenario
    {
        public override string Description => "Crew API: with time running 16x, as while the Captain sleeps, a 120 s work stage takes 120 game seconds, while an alert's 20 s time-out takes 20 real ones.";
        public override float TimeoutSec => 180f;

        public override IEnumerator Run(ScenarioContext s)
        {
            const string alert = "vc_scenario.warp";
            const float stage = 120f, timeout = 20f;
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 2);
            var post = CrewStations.OnBoat().FirstOrDefault(x => x.Reachable && !x.Key.StartsWith("helm|", StringComparison.Ordinal));
            s.Require(post != null, "a station to work at");
            var task = VirtualCrewApi.Tasks.Submit(new SimpleStationTask(CrewStations.Get(post.Key), seconds: stage), "vc_scenario");
            float prevScale = Time.timeScale, prevStep = Time.fixedDeltaTime;
            try
            {
                yield return s.WaitUntil(() => task.StatusText == "working", 60f, "at work", timeScale: 2f);
                s.Step("time at the speed of sleep");
                VirtualCrewApi.Alerts.Raise(alert, AlertLevel.Watch, "scenario", "vc_scenario", new RealSeconds(timeout));
                float game = Time.time, real = Time.realtimeSinceStartup;
                Time.fixedDeltaTime = prevStep * 10f;
                Time.timeScale = 16f;
                yield return s.WaitUntil(() => task.Status == CrewTaskStatus.Finished, 60f, "the stage ends");
                float gameTook = Time.time - game, realTook = Time.realtimeSinceStartup - real;
                s.Note("stage", gameTook + " game s in " + realTook + " real s");
                s.Near(stage, gameTook, 6f, "the stage took its game seconds");
                s.Check(realTook < timeout, "which is much less real time");
                s.Check(VirtualCrewApi.Alerts.Active.Any(a => a.Id == alert), "the alert still stands");
                yield return s.WaitUntil(() => VirtualCrewApi.Alerts.Active.All(a => a.Id != alert), 30f, "the alert runs out");
                realTook = Time.realtimeSinceStartup - real;
                s.Near(timeout, realTook, 2.5f, "after its real seconds");
                s.Note("alert", realTook + " real s, " + (Time.time - game) + " game s");
            }
            finally
            {
                Time.timeScale = prevScale;
                Time.fixedDeltaTime = prevStep;
                VirtualCrewApi.Alerts?.Clear(alert);
                if (task.Status != CrewTaskStatus.Finished) VirtualCrewApi.Tasks.Cancel(task, "scenario cleanup");
            }
        }
    }
}
