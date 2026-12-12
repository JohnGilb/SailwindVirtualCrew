using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // Phase 3 probes: baselines for the 1.0 feature work. Each records how things behave today, so the
    // feature's own scenario can start from a measured "before". Run: vc-harness run --tag probe

    [Scenario("probe.player_pickup", "beside_port_trader", Tags = "probe,smoke,input")]
    public sealed class PlayerPickup : Scenario
    {
        public override string Description => "Acting like a player works: aim at a spawned item, press the game's PickUp input, hold it, throw it.";

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Step("spawn an item in reach");
            yield return s.Cmd("look", new { pitch = -35f });
            yield return s.Cmd("spawnItem", new { item = "rum" });
            string item = ((List<object>)((Dictionary<string, object>)s.Last)["spawned"])[0] as string;
            yield return s.Seconds(1.5f);

            s.Step("pick up");
            yield return s.Cmd("interact", new { target = item });
            var after = (Dictionary<string, object>)((Dictionary<string, object>)s.Last)["after"];
            var before = (Dictionary<string, object>)((Dictionary<string, object>)s.Last)["before"];
            s.Check(((string)before["uiControls"] ?? "").Contains("pick up"), "look text offers 'pick up' (" + before["uiControls"] + ")");
            s.Check(after["held"] != null && ((string)after["held"]).EndsWith(item), "item is held after PickUp (" + after["held"] + ")");
            yield return s.Screenshot("holding", new { ui = true });

            s.Step("throw");
            yield return s.Cmd("press", new { input = "Throw" });
            s.Check(Commands.PointerState()["held"] == null, "nothing held after Throw");
        }
    }

    [Scenario("probe.crew_focus_on_deck", "at_sea_crewed", Tags = "probe,crew")]
    public sealed class CrewFocusOnDeck : Scenario
    {
        public override string Description => "Baseline for on-deck crew interaction: stand next to a working crewman and point at them; record what the pointer and look text show.";

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Step("a crewman at the helm");
            Crewman pilot = null;
            yield return s.ReadyCrew(ShipRole.Pilot, c => pilot = c);
            s.Mgr.StartPilot(pilot);
            yield return s.WaitUntil(() => s.Body(pilot) != null, 20f, "pilot body spawned");
            string body = ScenarioContext.BodyName(pilot);
            yield return s.Seconds(8f); // walk to the helm

            s.Step("stand next to them, aboard");
            yield return s.Cmd("teleport", new { aboardNear = body, offset = new Vector3(0f, 0f, 1.1f) });
            s.Note("teleport", s.Last);
            yield return s.Cmd("aim", new { target = body });
            var aim = (Dictionary<string, object>)s.Last;
            s.Note("pointer", aim);
            s.Check((float)aim["distance"] <= 1.8f, "crewman within pointer reach (" + aim["distance"] + " m)");
            bool focusable = (bool)aim["onTarget"];
            s.KnownIssue(!focusable, "crew bodies cannot be focused with the pointer (no clickable collider); on-deck interaction is not built yet");
            if (focusable) s.Note("lookText", aim["lookText"]);
            yield return s.Screenshot("crew-focus", new { ui = true });
            s.Mgr.StopPilot();
        }
    }

    [Scenario("probe.sleep_pose_exhausted", "goldrock_dhow_crewed", Tags = "probe,sleep")]
    public sealed class SleepPoseExhausted : Scenario
    {
        public override string Description => "The sleeping-pose lead: crew that collapse from exhaustion are auto-sent to bed; measure each sleeper's pose against their bed.";
        public override float TimeoutSec => 200f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("exhaust idle crew");
            var idle = mgr.Crew.Where(c => !c.IsOccupied).Take(6).ToList();
            s.Require(idle.Count > 0, "some idle crew to exhaust");
            foreach (var c in idle) c.SetStaminaToZero();
            s.Note("exhausted", idle.Select(c => c.Name).ToList());

            s.Step("auto-sleep puts them to bed");
            yield return s.WaitUntil(() => idle.Any(c => c.CurrentTask is SleepTask r && r.Asleep)
                                           && !idle.Any(c => c.CurrentTask is SleepTask r && r.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Positioning && !r.WaitingForBed),
                90f, "exhausted crew in bed");
            yield return s.Seconds(2f);

            s.Step("measure poses");
            var report = new List<object>();
            var notLying = new List<string>();
            foreach (Crewman c in idle)
            {
                if (!(c.CurrentTask is SleepTask req) || !req.Asleep) { report.Add(c.Name + ": not in bed (" + (c.CurrentTask?.GetType().Name ?? "idle") + ")"); continue; }
                GameObject b = s.Body(c);
                if (!b) { report.Add(c.Name + ": no body"); continue; }
                var pose = Commands.MeasurePose(b, req.AssignedBed);
                report.Add(c.Name + ": " + pose.Posture + " spineUp=" + pose.SpineUp.ToString("F2") + " height=" + pose.Height.ToString("F2")
                           + " hipsToBed=" + pose.HipsToBed.ToString("F2") + " hipsAboveBedTop=" + pose.HipsAboveBedTop.ToString("F2"));
                if (pose.Posture != "lying") notLying.Add(c.Name + " (" + pose.Posture + ")");
            }
            s.Note("poses", report);
            s.KnownIssue(notLying.Count > 0, "exhausted sleepers not lying in bed: " + string.Join(", ", notLying.ToArray()));
            GameObject shown = idle.Select(s.Body).FirstOrDefault(g => g != null);
            if (shown) yield return s.Orbit(shown.name, new { distance = 1.6f, elevation = 60, flash = 1.5f, targetOffset = new Vector3(0, 0.3f, 0) });
        }
    }

    [Scenario("probe.trader_surroundings", "beside_port_trader", Tags = "probe,crew")]
    public sealed class TraderSurroundings : Scenario
    {
        public override string Description => "Baseline for unhired crew near the port trader: the trader's footing and overlaps, the floor around him, and a top-down view of the office.";

        public override IEnumerator Run(ScenarioContext s)
        {
            GameObject dude = H.Find("island 1 A (gold rock)/port dude/Modular NPC");
            s.Require(dude != null, "port trader model found");

            s.Step("trader placement");
            var place = Commands.MeasurePlacement(dude);
            s.Note("trader", place);
            s.Check(place["gapToGround"] is float gap && Mathf.Abs(gap) < 0.15f, "trader stands on the floor (gap " + place["gapToGround"] + ")");

            s.Step("free floor around the trader");
            // Sample a ring 1.5 m out: standable floor near his height with 2 m of headroom and no solid overlap.
            var spots = new List<object>();
            Vector3 c = dude.transform.position;
            for (int deg = 0; deg < 360; deg += 30)
            {
                Vector3 p = c + Quaternion.Euler(0, deg, 0) * Vector3.forward * 1.5f;
                bool floor = Physics.Raycast(p + Vector3.up * 1.5f, Vector3.down, out RaycastHit hit, 3f, ~0, QueryTriggerInteraction.Ignore)
                             && Mathf.Abs(hit.point.y - c.y) < 0.4f && Vector3.Angle(hit.normal, Vector3.up) < 20f;
                bool clear = floor && !Physics.CheckCapsule(hit.point + Vector3.up * 0.35f, hit.point + Vector3.up * 1.7f, 0.25f, ~0, QueryTriggerInteraction.Ignore);
                spots.Add(deg + "°: " + (clear ? "free" : floor ? "blocked" : "no floor"));
            }
            s.Note("ring1_5m", spots);
            s.Check(spots.Any(x => ((string)x).EndsWith("free")), "at least one free standing spot 1.5 m from the trader");

            s.Step("views");
            yield return s.Cmd("screenshot", new { name = "office-topdown", target = "island 1 A (gold rock)/port dude", distance = 7f, elevation = 85f, azimuth = 0f, flash = 1f });
            yield return s.Orbit("island 1 A (gold rock)/port dude/Modular NPC", new { distance = 3f, elevation = 15, targetOffset = new Vector3(0, 1f, 0) });
        }
    }
}
