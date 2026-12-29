using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // Smoke suite: broad, fast checks that the mod's main loops still work end to end. Run before and after
    // architecture refactors: node tools/harness/vc-harness.mjs run --tag smoke

    [Scenario("smoke.load_clean", "goldrock_dhow_crewed", Tags = "smoke,save")]
    public sealed class LoadClean : Scenario
    {
        public override string Description => "The save loads with the crew, sails and groups the fixture had, and the mod logged no errors while loading.";

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Step("manager state");
            s.Require(s.Mgr != null && s.Mgr.Crew != null, "VirtualCrewManager initialised");
            s.Equal(17, s.Mgr.Crew.Count, "crew count from the fixture");
            s.Check(s.Mgr.Crew.Select(c => c.Id).Distinct().Count() == s.Mgr.Crew.Count, "crew ids are unique");
            s.Check(s.Mgr.AllSails != null && s.Mgr.AllSails.Count > 0, "sails discovered on the current vessel");
            s.Check(s.Mgr.SailGroups.Count > 0 && s.Mgr.SailGroups[0].IsAllSails, "the All Sails group is first");
            s.Note("sails", s.Mgr.AllSails.Select(x => x.getDefaultIdentifier()).ToList());
            s.Note("groups", s.Mgr.SailGroups.Select(g => g.Name).ToList());
            s.Note("roles", s.Mgr.Crew.GroupBy(c => c.Role.ToString()).ToDictionary(g => g.Key, g => (object)g.Count()));

            s.Step("no mod errors since launch");
            var errors = HarnessPlugin.Logs.Read(0, "SailwindVirtualCrew", BepInEx.Logging.LogLevel.Error, 50, out _, out _);
            s.Note("modErrorsSinceLaunch", errors.Select(e => e.Text.Split('\n')[0]).ToList());
            s.Check(errors.Count == 0, "no error-level log lines mention SailwindVirtualCrew since launch");

            yield return s.Screenshot("deck");
        }
    }

    [Scenario("smoke.save_writes_mod_data", "goldrock_dhow_crewed", Tags = "smoke,save")]
    public sealed class SaveWritesModData : Scenario
    {
        public override string Description => "Saving writes the mod's save file in the sandbox slot, and it names every hired crewman.";

        public override IEnumerator Run(ScenarioContext s)
        {
            string file = Path.Combine(SandboxRedirect.SandboxPath, "slot" + SaveSlots.currentSlot, "com.zorkinian.virtualcrew.save");
            DateTime before = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;

            s.Step("save");
            yield return s.Cmd("save");
            yield return s.Seconds(1f);
            s.Require(File.Exists(file), "mod save exists at " + file);
            s.Check(File.GetLastWriteTimeUtc(file) > before, "mod save was rewritten by this save");

            s.Step("crew in the mod save");
            // BinaryFormatter stores strings as UTF-8, so ids and names are searchable in the bytes.
            string text = Encoding.UTF8.GetString(File.ReadAllBytes(file));
            var missing = s.Mgr.Crew.Where(c => text.IndexOf(c.Id, StringComparison.Ordinal) < 0).Select(c => c.Name).ToList();
            s.Note("bytes", new FileInfo(file).Length);
            s.Check(missing.Count == 0, "every crewman's id is in the mod save" + (missing.Count > 0 ? " (missing: " + string.Join(", ", missing.ToArray()) + ")" : ""));

            // Since step 8 the stored value is the save's JSON (a string inside ModSaveBackups' file).
            s.Step("the save is JSON");
            int start = text.IndexOf("{\"format\":\"SailwindVirtualCrew\"", StringComparison.Ordinal);
            int end = text.LastIndexOf('}');
            s.Require(start >= 0 && end > start, "the mod save holds the JSON envelope");
            string json = text.Substring(start, end - start + 1);
            var data = (VirtualCrewSaveData)TaskKit.Internal("ModSaveIO", "FromJson", json);
            s.Note("jsonCharacters", json.Length);
            s.Equal(s.Mgr.Crew.Count, data.shipCrew.Count, "crew in the JSON");
            s.Check(data.shipCrew.Select(c => c.id).SequenceEqual(s.Mgr.Crew.Select(c => c.Id)), "the same crew, in order");
            string again = (string)TaskKit.Internal("ModSaveIO", "ToJson", data);
            s.Equal(json, again, "the JSON reads back to the same data");
        }
    }

    [Scenario("smoke.hire_and_fire", "beside_port_trader", Tags = "smoke,crew")]
    public sealed class HireAndFire : Scenario
    {
        public override string Description => "Standing at the port trader registers the port; a pooled crewman can be hired and fired back into the pool.";

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Step("port registered by the trader trigger");
            yield return s.WaitUntil(() => s.Mgr.CurrentPort != null, 15f, "CurrentPort set by PortDude.OnTriggerEnter");
            s.Note("port", s.Mgr.CurrentPort.GetPortName());
            s.Require(s.Mgr.AvailableAtPort.Count > 0, "the port has crew for hire");
            s.Note("availableAtPort", s.Mgr.AvailableAtPort.Select(c => c.Name + " (" + c.Role + ")").ToList());

            Crewman candidate = s.Mgr.AvailableAtPort.FirstOrDefault(c => c.Role != ShipRole.ChiefOfficer) ?? s.Mgr.AvailableAtPort[0];
            int before = s.Mgr.Crew.Count;

            s.Step("hire " + candidate.Name);
            s.Require(s.Mgr.CanHireCrew(candidate, out string reason), "CanHireCrew (" + reason + ")");
            s.Mgr.HireCrew(candidate);
            s.Equal(before + 1, s.Mgr.Crew.Count, "crew count after hiring");
            s.Check(s.Mgr.Crew.Contains(candidate), "hired crewman is on the roster");
            s.Check(!s.Mgr.AvailableAtPort.Contains(candidate), "hired crewman left the port pool");
            yield return s.Seconds(2f);

            s.Step("fire " + candidate.Name);
            s.Mgr.FireCrew(candidate);
            s.Equal(before, s.Mgr.Crew.Count, "crew count after firing");
            s.Check(s.Mgr.AvailableAtPort.Contains(candidate), "fired crewman is back in the port pool");
            yield return s.Screenshot("port-trader");
        }
    }

    [Scenario("smoke.sails_raise_and_reef", "at_sea_crewed", Tags = "quick,smoke,sails")]
    public sealed class SailsRaiseAndReef : Scenario
    {
        public override string Description => "At sea, deckhands raise every sail fully on order and then reef them, reaching each halyard target.";
        public override float TimeoutSec => 420f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("deckhands available");
            // The fixture's save was taken with the deckhands in bed; wake them onto the ad-hoc shift.
            yield return s.Cmd("crew", new { action = "wake", role = "Deckhand", shift = "AdHoc" });
            yield return s.Seconds(2f); // one manager tick, so a shift rule that re-beds them would show
            int deckhands = mgr.Crew.Count(c => c.Role == ShipRole.Deckhand && mgr.IsCrewAssignable(c));
            s.Note("assignableDeckhands", deckhands);
            if (deckhands < 2)
            {
                yield return s.Cmd("crew", new { action = "add", role = "Deckhand", count = 2 - deckhands, shift = "AdHoc" });
                s.Note("addedDeckhands", 2 - deckhands);
            }
            s.Require(mgr.Crew.Count(c => c.Role == ShipRole.Deckhand && mgr.IsCrewAssignable(c)) >= 2, "at least two deckhands awake and free");

            var sails = mgr.AllSails.Where(x => x.getRealSail() != null && x.getHalyardWinch() != null).ToList();
            s.Require(sails.Count > 0, "the vessel has sails with halyards");

            foreach (float target in new[] { 1f, 0f })
            {
                string label = target > 0.5f ? "raise" : "reef";
                s.Step(label + " " + sails.Count + " sail(s)");
                var orders = new List<KeyValuePair<SailWorkTask, WinchTarget>>();
                foreach (var sail in sails)
                {
                    var wt = new WinchTarget(sail.getHalyardWinch(), target);
                    var req = new SailWorkTask(sail, "Halyard " + label, wt);
                    mgr.AddWorkRequest(req);
                    if (mgr.SailWorkTasks.Contains(req)) orders.Add(new KeyValuePair<SailWorkTask, WinchTarget>(req, wt));
                    else s.Note(label + " not queued: " + sail.getDefaultIdentifier(), wt.IsAtTarget() ? "already at target" : "blocked");
                }
                s.Note(label + "Queued", orders.Count);

                yield return s.WaitUntil(() => orders.All(o => o.Key.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished || !mgr.SailWorkTasks.Contains(o.Key)),
                    240f, "all " + label + " orders complete", timeScale: 3f);

                foreach (var o in orders)
                    s.Check(o.Value.IsAtTarget(), label + " " + o.Key.Sail.getDefaultIdentifier() + " halyard at target (length "
                        + o.Value.Winch.rope.currentLength.ToString("F3") + " vs " + o.Value.TargetLength.ToString("F3") + ")");
                yield return s.Cmd("screenshot", new { name = label, target = "BOAT dhow large (30)", distance = 45, elevation = 20, azimuth = 210 });
            }
        }
    }

    [Scenario("smoke.pilot_takes_helm", "at_sea_crewed", Tags = "quick,smoke,piloting")]
    public sealed class PilotTakesHelm : Scenario
    {
        public override string Description => "Ordering a pilot to the helm creates the pilot task, spawns the body, and the task survives a minute of play.";
        public override float TimeoutSec => 200f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("choose a pilot");
            if (mgr.ActivePilotTask != null) mgr.StopPilot();
            Crewman pilot = null;
            yield return s.ReadyCrew(ShipRole.Pilot, c => pilot = c);
            s.Note("pilot", pilot.Name);

            s.Step("start pilot");
            mgr.StartPilot(pilot);
            s.Require(mgr.ActivePilotTask != null && mgr.ActivePilotTask.AssignedCrewman == pilot, "ActivePilotTask assigned to the pilot");
            yield return s.WaitUntil(() => s.Body(pilot) != null, 20f, "pilot body spawned");

            s.Step("hold for a minute of game time");
            float until = Time.time + 60f;
            yield return s.WaitUntil(() => Time.time >= until, 60f, "60 s of game time", timeScale: 3f);
            s.Check(mgr.ActivePilotTask != null && mgr.ActivePilotTask.AssignedCrewman == pilot, "pilot task still active");
            s.Check(pilot.CurrentTask is PilotTask, "pilot's current task is PilotTask");
            GameObject body = s.Body(pilot);
            s.Check(body != null, "pilot body exists");
            if (body) s.Note("bodyLocal", body.transform.localPosition);
            yield return s.Orbit(ScenarioContext.BodyName(pilot), new { distance = 3, elevation = 25, targetOffset = new Vector3(0, 0.9f, 0) });

            s.Step("stop pilot");
            mgr.StopPilot();
            s.Check(mgr.ActivePilotTask == null, "pilot task cleared");
            s.Check(!(pilot.CurrentTask is PilotTask), "pilot released");
        }
    }

    [Scenario("smoke.lookout_posts", "at_sea_crewed", Tags = "quick,smoke,lookout")]
    public sealed class LookoutPosts : Scenario
    {
        public override string Description => "Ordering a lookout creates the lookout task and a body that keeps the post.";
        public override float TimeoutSec => 150f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("choose a lookout");
            if (mgr.ActiveLookoutTask != null) mgr.StopLookout();
            yield return null;
            Crewman lookout = null;
            yield return s.ReadyCrew(ShipRole.Lookout, c => lookout = c);
            s.Note("lookout", lookout.Name);

            s.Step("start lookout");
            mgr.StartLookout(lookout);
            s.Require(mgr.ActiveLookoutTask != null && mgr.ActiveLookoutTask.AssignedCrewman == lookout, "ActiveLookoutTask assigned");
            yield return s.WaitUntil(() => s.Body(lookout) != null, 20f, "lookout body spawned");
            float until = Time.time + 30f;
            yield return s.WaitUntil(() => Time.time >= until, 40f, "30 s of game time", timeScale: 3f);
            s.Check(lookout.CurrentTask is LookoutTask, "lookout still on watch");
            yield return s.Orbit(ScenarioContext.BodyName(lookout), new { distance = 3, elevation = 20, targetOffset = new Vector3(0, 0.9f, 0) });

            s.Step("stop lookout");
            mgr.StopLookout();
            s.Check(mgr.ActiveLookoutTask == null, "lookout task cleared");
        }
    }

    [Scenario("smoke.crew_sleep_at_night", "night_crew_asleep", Tags = "smoke,sleep")]
    public sealed class CrewSleepAtNight : Scenario
    {
        public override string Description => "At night the off-duty crew are in bed (SleepTask asleep) next to their bed. Records the known standing-sleeper pose bug.";

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Step("sleepers");
            var all = s.Mgr.Crew.Select(c => c.CurrentTask).OfType<SleepTask>().ToList();
            s.Note("sleepTasks", all.GroupBy(x => x.StatusText ?? x.Status.ToString()).ToDictionary(g => g.Key, g => (object)g.Count()));
            s.Check(!all.Any(x => x.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Positioning && !x.WaitingForBed), "nobody is still walking to a bed");
            // Waiting for a free bed (the dhow has fewer beds than crew): only judge the ones in bed.
            var sleeps = all.Where(x => x.Asleep).ToList();
            s.Require(sleeps.Count > 0, "some crew are in bed");

            s.Step("bodies at their beds");
            var standing = new List<string>();
            var report = new List<object>();
            foreach (SleepTask req in sleeps)
            {
                Crewman c = req.AssignedCrewman;
                GameObject body = s.Body(c);
                s.Check(body != null, c.Name + " has a body");
                s.Check(req.AssignedBed != null, c.Name + " has a bed");
                if (!body || !req.AssignedBed) continue;
                float dist = Vector3.Distance(body.transform.position, req.AssignedBed.transform.position);
                s.Check(dist < 1.5f, c.Name + " is within 1.5 m of the bed (" + dist.ToString("F2") + " m)");
                // Pose from the skeleton (spine direction); rendered height is skewed by hats and hair.
                var pose = Commands.MeasurePose(body, req.AssignedBed);
                report.Add(c.Name + ": bed " + dist.ToString("F2") + " m, " + pose.Posture + " spineUp=" + pose.SpineUp.ToString("F2")
                           + " hipsAboveBedTop=" + pose.HipsAboveBedTop.ToString("F2"));
                if (pose.Posture != "lying") standing.Add(c.Name + " (" + pose.Posture + ")");
            }
            s.Note("bodies", report);
            s.KnownIssue(standing.Count > 0, "sleepers in bed but not lying down: " + string.Join(", ", standing.ToArray()));

            if (sleeps.Count > 0)
            {
                Crewman shown = sleeps.Select(x => x.AssignedCrewman).FirstOrDefault(c => standing.Contains(c.Name)) ?? sleeps[0].AssignedCrewman;
                yield return s.Orbit(ScenarioContext.BodyName(shown), new { distance = 2.2f, elevation = 40, flash = 1.5f, targetOffset = new Vector3(0, 0.3f, 0) });
            }
        }
    }

    [Scenario("crew.sleep_through_reset", "night_crew_asleep", Tags = "sleep,crew", Dirties = true)]
    public sealed class SleepThroughReset : Scenario
    {
        public override string Description => "Short: work for another ship leaves the crew's bodies alone, and sleepers whose bodies are made anew (a refit) lie in their beds again.";

        public override IEnumerator Run(ScenarioContext s)
        {
            var sleeps = s.Mgr.Crew.Select(c => c.CurrentTask).OfType<SleepTask>().Where(x => x.Asleep).ToList();
            s.Require(sleeps.Count > 0, "some crew are in bed");
            object nav = H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance");
            var before = sleeps.ToDictionary(x => x, x => s.Body(x.AssignedCrewman));

            s.Step("work for another ship");
            var here = TaskKit.ActiveTopBoat();
            object other = UnityEngine.Object.FindObjectsOfType<BoatRefs>().Where(b => b.transform != here)
                .Select(b => TaskKit.Internal("CrewBoatContextResolver", "ResolveFor", b.transform)).FirstOrDefault(c => c != null);
            s.Require(other != null, "another ship is in the scene");
            using ((IDisposable)TaskKit.Internal("CrewBoatContextResolver", "For", other))
                s.Check((bool)H.Call(nav, "EnsureRuntimeReady"), "the deck map is ready meanwhile");
            s.Check(H.Get(nav, "_context.TopBoat") as Transform == here, "and is still the flagship's");
            yield return s.Seconds(2f);
            s.Check(sleeps.All(x => before[x] && s.Body(x.AssignedCrewman) == before[x]), "nobody's body was made anew");

            s.Step("bodies made anew");
            H.Call(nav, "ResetForNewDeck");
            yield return s.Seconds(4f);
            foreach (var x in sleeps.Where(x => x.Asleep))
            {
                var c = x.AssignedCrewman;
                var body = s.Body(c);
                s.Check(body && body != before[x], c.Name + " has a new body");
                if (!body) continue;
                var pose = Commands.MeasurePose(body, x.AssignedBed);
                s.Check(pose.Posture == "lying", c.Name + " lies in bed: " + pose.Posture);
            }
        }
    }
}
