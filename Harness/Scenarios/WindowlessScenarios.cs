using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // Logic that used to live in windows (architecture step 2) must work with its window closed or absent.
    // These pass with the windows present (window closed) and under `run --no-windows` (no windows at all).

    internal static class Services
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>A service the runtime owns (Autopilot, NavigatorTools, LookoutReport); internal to the mod.</summary>
        internal static object Get(string name)
        {
            Type runtime = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.CrewRuntime", true);
            object current = runtime.GetProperty("Current", Any).GetValue(null, null);
            return runtime.GetProperty(name, Any).GetValue(current, null);
        }

        internal static object Call(object target, string method, params object[] args) =>
            target.GetType().GetMethod(method, Any).Invoke(target, args);

        internal static object Read(object target, string member)
        {
            Type t = target.GetType();
            FieldInfo f = t.GetField(member, Any);
            return f != null ? f.GetValue(target) : t.GetProperty(member, Any).GetValue(target, null);
        }

        internal static void Write(object target, string field, object value) => target.GetType().GetField(field, Any).SetValue(target, value);

        /// <summary>Hides a window if this launch has one (none under -vcNoWindows).</summary>
        internal static string CloseWindow(string typeName)
        {
            Type t = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew." + typeName);
            var window = t != null ? UnityEngine.Object.FindObjectOfType(t) : null;
            if (window == null) return "absent";
            t.GetField("showWindow", Any).SetValue(window, false);
            return "closed";
        }
    }

    [Scenario("windowless.lookout_identifies", "at_sea_crewed", Tags = "quick,tasks,windowless,lookout")]
    public sealed class LookoutIdentifiesWithoutWindow : Scenario
    {
        public override string Description => "With the Lookout window closed (or absent), a posted lookout still identifies Gold Rock, 1.1 km off, and remembers its name. Before step 2 identification only ran in the window's OnGUI.";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Note("lookoutWindow", Services.CloseWindow("LookoutWindow"));

            s.Step("forget every identified island");
            var before = mgr.GetLookoutIdentifiedNamesSnapshot();
            s.Note("rememberedBefore", before.Count);
            mgr.StoreLookoutIdentifiedNames(new Dictionary<string, string>());
            s.Require(mgr.GetLookoutIdentifiedNamesSnapshot().Count == 0, "lookout memory cleared");

            s.Step("post a lookout");
            if (mgr.ActiveLookoutTask != null) mgr.StopLookout();
            yield return null;
            Crewman lookout = null;
            yield return s.ReadyCrew(ShipRole.Lookout, c => lookout = c);
            mgr.StartLookout(lookout);
            s.Require(mgr.ActiveLookoutTask != null, "lookout task started");

            s.Step("lookout identifies land");
            yield return s.WaitUntil(() => mgr.GetLookoutIdentifiedNamesSnapshot().Count > 0, 240f, "an island identified and remembered", timeScale: 3f);
            var names = mgr.GetLookoutIdentifiedNamesSnapshot();
            s.Note("identified", names.Values.ToList());
            object report = Services.Get("LookoutReport");
            s.Note("report", Services.Read(report, "Text"));
            s.Check(Convert.ToString(Services.Read(report, "Text")).StartsWith("Land Sighted", StringComparison.Ordinal), "the lookout report calls land sighted");

            mgr.StopLookout();
            mgr.StoreLookoutIdentifiedNames(before);
        }
    }

    [Scenario("windowless.autopilot_holds_heading", "at_sea_crewed", Tags = "quick,tasks,windowless,piloting")]
    public sealed class AutopilotHoldsHeadingWithoutWindow : Scenario
    {
        public override string Description => "With the Piloting window closed (or absent), the autopilot turns the dhow 40 degrees away from the wind to an ordered heading under sail and holds it. Before step 2 the autopilot was PilotingWindow.Update.";
        public override float TimeoutSec => 360f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Note("pilotingWindow", Services.CloseWindow("PilotingWindow"));

            s.Step("sails up for steerage");
            yield return s.Cmd("crew", new { action = "wake", role = "Deckhand", shift = "AdHoc" });
            yield return s.Seconds(2f);
            var orders = new List<SailWorkTask>();
            foreach (var sail in mgr.AllSails.Where(x => x.getRealSail() != null && x.getHalyardWinch() != null))
            {
                var req = new SailWorkTask(sail, "Halyard raise", new WinchTarget(sail.getHalyardWinch(), 1f));
                mgr.AddWorkRequest(req);
                if (mgr.SailWorkTasks.Contains(req)) orders.Add(req);
            }
            yield return s.WaitUntil(() => orders.All(o => o.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished || !mgr.SailWorkTasks.Contains(o)), 150f, "sails raised", timeScale: 3f);

            s.Step("pilot at the helm");
            if (mgr.ActivePilotTask != null) mgr.StopPilot();
            Crewman pilot = null;
            yield return s.ReadyCrew(ShipRole.Pilot, c => pilot = c);
            mgr.StartPilot(pilot);
            object ap = Services.Get("Autopilot");
            yield return s.WaitUntil(() => Services.Read(ap, "steeringWheel") as UnityEngine.Object != null, 20f, "the autopilot found the helm");
            // A newly observed pilot task resets the order (Autopilot.SyncActivePilotTask), so order after it has seen it,
            // as a player does.
            yield return s.Seconds(1f);

            s.Step("order a heading 40 degrees away from the wind and engage");
            float start = (float)Services.Call(ap, "GetCurrentHeading");
            // The autopilot's heading convention differs from compass bearings; the fixture's wind blows from 045 (compass).
            float compassOffset = Mathf.DeltaAngle(start, (float)Services.Call(ap, "GetCompassHeading"));
            float windFrom = 45f - compassOffset;
            float ordered = Mathf.Abs(Mathf.DeltaAngle(start + 40f, windFrom)) >= Mathf.Abs(Mathf.DeltaAngle(start - 40f, windFrom)) ? start + 40f : start - 40f;
            s.Note("compassOffset", Math.Round(compassOffset, 1));
            Services.Call(ap, "SetPlayerTarget", ordered);
            Services.Write(ap, "autopilotEngaged", true);
            var controller = Services.Read(ap, "controller");
            float target = ((float?)Services.Read(controller, "TargetHeading")).Value;
            s.Note("startHeading", Math.Round(start, 1));
            s.Note("pilotTarget", Math.Round(target, 1));

            float Error() => Mathf.Abs(Mathf.DeltaAngle((float)Services.Call(ap, "GetCurrentHeading"), target));
            yield return s.WaitUntil(() => Error() < 10f, 200f, "heading within 10 degrees of the pilot's target", timeScale: 3f);
            float until = Time.time + 30f;
            float worst = 0f;
            yield return s.WaitUntil(() => { worst = Mathf.Max(worst, Error()); return Time.time >= until; }, 30f, "30 s holding", timeScale: 3f);
            s.Note("worstErrorWhileHolding", Math.Round(worst, 1));
            s.Check(worst < 20f, "held within 20 degrees for 30 s (worst " + worst.ToString("F1") + ")");
            s.Check((bool)Services.Read(ap, "autopilotEngaged"), "autopilot still engaged");

            Services.Write(ap, "autopilotEngaged", false);
            mgr.StopPilot();
        }
    }

    [Scenario("windowless.captain_response", "at_sea_crewed", Tags = "quick,tasks,windowless,piloting")]
    public sealed class CaptainResponseScenario : Scenario
    {
        public override string Description => "The Captain takes the wheel from a steering pilot and lets go: by default the pilot takes it back and holds the ship's heading, an order given meanwhile is followed instead, a wheel left locked (right click) is left alone, and with Captain Response off they stand by the wheel with their hands off it.";
        public override float TimeoutSec => 180f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            object ap = Services.Get("Autopilot");
            bool Engaged() => (bool)Services.Read(ap, "autopilotEngaged");
            float Ordered() => (float)Services.Read(ap, "playerSelectedHeading");
            float Heading() => (float)Services.Call(ap, "GetCurrentHeading");
            string Hands()
            {
                var actors = (IDictionary)Services.Read(H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance"), "_actorsByOwner");
                var actor = mgr.ActivePilotTask != null && actors.Contains(mgr.ActivePilotTask) ? actors[mgr.ActivePilotTask] : null;
                return actor == null ? "no body" : Services.Read(actor, "_bodyAction").ToString();
            }

            s.Step("a pilot at the helm, not steering");
            if (mgr.ActivePilotTask != null) mgr.StopPilot();
            Crewman pilot = null;
            yield return s.ReadyCrew(ShipRole.Pilot, c => pilot = c);
            mgr.StartPilot(pilot);
            yield return s.WaitUntil(() => Services.Read(ap, "steeringWheel") as UnityEngine.Object != null, 20f, "the autopilot found the helm");
            yield return s.Seconds(1f);
            s.Check(!Engaged() && Hands() == "None", "hands off the wheel before any order (" + Hands() + ")");
            var wheel = (GPButtonSteeringWheel)Services.Read(ap, "steeringWheel");
            var pointer = UnityEngine.Object.FindObjectOfType<GoPointer>();
            s.Require(pointer != null, "the player's pointer");

            s.Step("the Captain takes the wheel and lets go");
            Services.Call(ap, "SetPlayerTarget", Heading() + 60f);
            Services.Write(ap, "autopilotEngaged", true);
            yield return s.Seconds(1f);
            s.Check(Hands() == "Helm", "hands on the wheel while steering (" + Hands() + ")");
            wheel.StickyClick(pointer);
            yield return s.Seconds(1f);
            s.Check(!Engaged(), "the pilot let go");
            wheel.UnStickyClick();
            yield return s.Seconds(2f);
            s.Check(!Engaged(), "not yet: the Captain has only just let go");
            yield return s.WaitUntil(Engaged, 5f, "the pilot takes the wheel back");
            s.Check(Mathf.Abs(Mathf.DeltaAngle(Ordered(), Heading())) < 5f, "holding her present heading");
            yield return s.Seconds(1f);
            s.Check(Hands() == "Helm", "hands on the wheel again (" + Hands() + ")");

            s.Step("an order given at the wheel stands");
            wheel.StickyClick(pointer);
            yield return s.Seconds(1f);
            float wanted = Mathf.Repeat(Heading() + 50f, 360f);
            Services.Call(ap, "OrderHeading", wanted, SailwindVirtualCrew.Core.HeadingManoeuvre.None, true);
            wheel.UnStickyClick();
            yield return s.WaitUntil(Engaged, 7f, "the pilot takes the wheel back");
            s.Check(Mathf.Abs(Mathf.DeltaAngle(Ordered(), wanted)) < 0.5f, "for the order given meanwhile");

            s.Step("the Captain locks the wheel (right click)");
            wheel.StickyClick(pointer);
            yield return s.Seconds(1f);
            bool Locked() => (bool)Services.Read(wheel, "locked");
            Services.Call(wheel, "Lock");
            s.Check(Locked() && !wheel.IsStickyClicked(), "locked and let go");
            yield return s.Seconds(8f);
            s.Check(!Engaged() && Locked(), "the pilot leaves a locked wheel as it is");
            wheel.OnActivate(pointer);
            if (!wheel.IsStickyClicked()) wheel.StickyClick(pointer);
            yield return s.Seconds(1f);
            s.Check(!Locked(), "taking it again unlocks it");
            wheel.UnStickyClick();
            yield return s.WaitUntil(Engaged, 7f, "let go by left click, the pilot takes the wheel");

            s.Step("Captain Response off");
            mgr.Settings.Pilot.TakesHelmBack = false;
            wheel.StickyClick(pointer);
            yield return s.Seconds(1f);
            wheel.UnStickyClick();
            yield return s.Seconds(8f);
            s.Check(!Engaged(), "the pilot stays off the helm");
            s.Check(mgr.ActivePilotTask != null && Hands() == "None", "at their post with their hands off the wheel (" + Hands() + ")");

            mgr.Settings.Pilot.TakesHelmBack = true;
            mgr.StopPilot();
        }
    }
}
