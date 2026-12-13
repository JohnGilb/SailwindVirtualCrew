using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// Pre-Tack and Post-Tack standing orders (docs/TackStandingOrders.md) on the large dhow, the Captain ordering wind angles:
    /// <list type="bullet">
    /// <item>a tack: the pilot holds the course until the Pre-Tack work is done, Post-Tack orders follow once she is through
    /// the wind, a sail they don't mention stays as Pre-Tack left it, and the standing orders for the new side close it;</item>
    /// <item>a tack called off while the sails are got ready: the helm never moves and the work is withdrawn;</item>
    /// <item>no tack orders saved: no sequence at all.</item>
    /// </list>
    /// </summary>
    [Scenario("trim.tack_orders", "at_sea_crewed", Tags = "sails,crew,pilot", Dirties = true)]
    public sealed class TackOrdersScenario : Scenario
    {
        public override string Description => "Pre-Tack and Post-Tack standing orders: the helm waits for the sails, Post-Tack follows once through the wind, a called-off tack is withdrawn, and without orders nothing changes.";
        public override float TimeoutSec => 900f;

        private const float WindSpeed = 12f, Angle = 50f, Half = 0.5f;

        private ScenarioContext s;
        private object autopilot, tack;

        private string Phase => Services.Read(tack, "Phase").ToString();
        private bool Active => (bool)Services.Read(tack, "Active");
        private float Heading => (float)Services.Call(autopilot, "GetCurrentHeading");
        private float Wind => (float)Services.Call(autopilot, "GetApparentWindAngle");

        public override IEnumerator Run(ScenarioContext ctx)
        {
            s = ctx;
            var mgr = s.Mgr;

            s.Step("crew on deck, sails full, pilot close-hauled on the port side of the wind");
            yield return s.Cmd("weather", new { preset = "clear" });
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            var rb = GameState.currentBoat.GetComponentInParent<Rigidbody>();
            var sails = mgr.AllSails.Where(x => x.getRealSail() != null && x.getHalyardWinch()?.rope != null).ToList();
            s.Require(sails.Count >= 2, "the vessel has two sails with halyards");
            foreach (var sail in sails) SailPlanDiagnostics.SetHoist(sail, 1f);
            var back = sails[0];   // Post-Tack sets it again
            var left = sails[1];   // nothing sets it again
            s.Note("setAgain", back.getSailName());
            s.Note("leftReefed", left.getSailName());

            if (mgr.ActivePilotTask != null) mgr.StopPilot();
            Crewman pilot = null;
            yield return s.ReadyCrew(ShipRole.Pilot, c => pilot = c);
            s.Require(Command("PostPilot", CommandSource.Harness, pilot), "pilot posted");
            autopilot = Services.Get("Autopilot");
            tack = Services.Read(mgr, "Tack");
            yield return s.WaitUntil(() => Services.Read(autopilot, "steeringWheel") as UnityEngine.Object != null, 60f, "the pilot has the wheel");
            mgr.SetFirstOfficerAutoTrimEnabled(false);
            ClearOrders(mgr, sails);
            mgr.SetFirstOfficerStandingOrdersEnabled(true);
            yield return s.Cmd("wind", new { from = rb.rotation.eulerAngles.y - Angle, speed = WindSpeed });
            s.Check(Command("SetWindAngle", CommandSource.Harness, -Angle), "wind angle ordered");
            s.Check(Command("EngageAutopilot", CommandSource.Harness), "autopilot engaged");
            yield return s.WaitUntil(() => Mathf.Abs(Wind + Angle) < 8f, 120f, "she settles on the port side");

            // ---------------------------------------------------------- a whole tack
            s.Step("tack with orders saved");
            Save(mgr, StandingOrderWindState.PortPreTack, back, Half);
            Save(mgr, StandingOrderWindState.PortPreTack, left, Half);
            Save(mgr, StandingOrderWindState.StbdPostTack, back, 1f);
            float course = Heading, strayed = 0f;
            s.Check(Command("SetWindAngle", CommandSource.Harness, Angle), "the other side ordered");
            yield return s.WaitUntil(() => Active, 5f, "the sequence starts");
            s.Equal("Preparing", Phase, "the sails come first");
            yield return s.WaitUntil(() =>
            {
                if (Phase == "Preparing") strayed = Mathf.Max(strayed, Mathf.Abs(Mathf.DeltaAngle(course, Heading)));
                return Phase != "Preparing";
            }, 70f, "the helm goes over");
            s.Check(strayed < 12f, "the course was held meanwhile (strayed " + strayed.ToString("F1") + " degrees)");
            s.Near(Half, back.getRealSail().currentUnroll, 0.06f, "the first sail was reefed before the helm went over");
            s.Near(Half, left.getRealSail().currentUnroll, 0.06f, "and the second");
            yield return s.WaitUntil(() => Phase != "ComingAbout", 70f, "through the wind, or given up");
            s.Require(Phase == "Settling", "she went through the wind");
            s.Check(Wind > 0f, "the wind is to starboard (" + Wind.ToString("F0") + ")");
            yield return s.WaitUntil(() => !Active, 40f, "she is round");
            s.Note("windWhenRound", Wind.ToString("F0"));
            yield return s.WaitUntil(() => back.getRealSail().currentUnroll > 0.94f, 90f, "Post-Tack's sail is set again, even after the sequence ended");
            s.Near(Half, left.getRealSail().currentUnroll, 0.06f, "the sail nothing mentions stays reefed");

            // ---------------------------------------------------------- called off
            s.Step("a tack called off while the sails are got ready");
            yield return s.WaitUntil(() => Mathf.Abs(Wind - Angle) < 8f, 120f, "she settles on the starboard side");
            Save(mgr, StandingOrderWindState.StbdPreTack, back, 0f);
            course = Heading;
            Command("SetWindAngle", CommandSource.Harness, -Angle);
            yield return s.WaitUntil(() => Phase == "Preparing", 5f, "the sequence starts");
            Command("SetWindAngle", CommandSource.Harness, Angle);
            yield return s.WaitUntil(() => !Active, 5f, "the sequence ends");
            yield return s.Seconds(5f);
            s.Check(Mathf.Abs(Mathf.DeltaAngle(course, Heading)) < 12f, "she never turned");
            s.Check(!mgr.Tasks.Tasks.Any(t => t.Status != CrewTaskStatus.Finished && t.Label.Contains("Standing Order Halyard")), "the Pre-Tack work is withdrawn");

            // ---------------------------------------------------------- no orders
            s.Step("a tack with no orders saved");
            ClearOrders(mgr, sails);
            bool began = false;
            Command("SetWindAngle", CommandSource.Harness, -Angle);
            yield return s.WaitUntil(() => { began |= Active; return Mathf.Abs(Mathf.DeltaAngle(course, Heading)) > 15f; }, 60f, "the helm goes over at once");
            s.Check(!began, "no sequence");
        }

        private static void Save(VirtualCrewManager mgr, StandingOrderWindState state, ICommonSailActions sail, float halyard) =>
            mgr.StandingOrders.Save(state, sail.getDefaultIdentifier(), new StandingOrderTargets { HasHalyard = true, Halyard = halyard });

        private static void ClearOrders(VirtualCrewManager mgr, List<ICommonSailActions> sails)
        {
            foreach (var sail in sails)
                mgr.StandingOrders.ClearSail(sail.getDefaultIdentifier());
        }

        private static bool Command(string method, params object[] args)
        {
            Type commands = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.CrewCommands", true);
            MethodInfo m = commands.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).First(x => x.Name == method && x.GetParameters().Length == args.Length);
            return (bool)m.Invoke(null, args);
        }
    }
}
