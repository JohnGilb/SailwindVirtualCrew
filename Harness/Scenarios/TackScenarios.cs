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

    /// <summary>
    /// In Irons standing orders (docs/TackStandingOrders.md) on the brig, which can back her squares. On plain sail she
    /// sticks short of the wind by herself; if she gets that far, her way is taken off there. With the squares braced square for In Irons she must go astern, pay off on the new
    /// side and take up the closing orders. Then the other tack, stopped the same way with no In Irons orders, for comparison.
    /// </summary>
    [Scenario("trim.tack_in_irons", "at_sea_brig", Tags = "sails,crew,pilot,brig", Dirties = true)]
    public sealed class TackInIronsScenario : Scenario
    {
        public override string Description => "In Irons standing orders: a brig stopped head to wind backs her squares, gathers sternway and finishes the tack.";
        public override float TimeoutSec => 900f;

        private const float WindSpeed = 10f, Angle = 50f, StopWithin = 8f;

        private ScenarioContext s;
        private object autopilot, tack;
        private Rigidbody rb;

        private string Phase => Services.Read(tack, "Phase").ToString();
        private bool Active => (bool)Services.Read(tack, "Active");
        private float Wind => (float)Services.Call(autopilot, "GetApparentWindAngle");
        private float Ahead => rb.transform.InverseTransformDirection(rb.velocity).z;

        public override IEnumerator Run(ScenarioContext ctx)
        {
            s = ctx;
            var mgr = s.Mgr;

            s.Step("crew on deck, plain sail, pilot close-hauled on the port side of the wind");
            yield return s.Cmd("weather", new { preset = "clear" });
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            rb = GameState.currentBoat.GetComponentInParent<Rigidbody>();
            var sails = mgr.AllSails.Where(x => x.getRealSail() != null && x.getHalyardWinch()?.rope != null).ToList();
            var squares = sails.OfType<DualSheetSail>().Where(x => x.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square).ToList();
            s.Require(squares.Count > 0, "the vessel has square sails");
            foreach (var sail in sails) SailPlanDiagnostics.SetHoist(sail, 1f);
            if (mgr.ActivePilotTask != null) mgr.StopPilot();
            Crewman pilot = null;
            yield return s.ReadyCrew(ShipRole.Pilot, c => pilot = c);
            s.Require(Command("PostPilot", CommandSource.Harness, pilot), "pilot posted");
            autopilot = Services.Get("Autopilot");
            tack = Services.Read(mgr, "Tack");
            yield return s.WaitUntil(() => Services.Read(autopilot, "steeringWheel") as UnityEngine.Object != null, 60f, "the pilot has the wheel");
            mgr.SetFirstOfficerAutoTrimEnabled(false);
            foreach (var sail in sails) mgr.StandingOrders.ClearSail(sail.getDefaultIdentifier());
            yield return s.Cmd("wind", new { from = rb.rotation.eulerAngles.y - Angle, speed = WindSpeed });
            s.Check(Command("SetWindAngle", CommandSource.Harness, -Angle), "wind angle ordered");
            s.Check(Command("EngageAutopilot", CommandSource.Harness), "autopilot engaged");
            yield return s.Seconds(5f);
            var built = SailPlanDiagnostics.BuildNow();
            s.Require(built.Error == null, "sail plan built (" + built.Error + ")");
            SailPlanDiagnostics.ApplyPlan(built, SailPlanDiagnostics.FreePlan(built));
            yield return s.WaitUntil(() => Mathf.Abs(Wind + Angle) < 10f && Ahead > 1f, 120f, "she sails on the port side");
            yield return s.Seconds(5f);

            s.Step("save the orders: Close as she is, squares braced square for In Irons, mirrored");
            var all = new SailGroup("harness", isAllSails: true);
            s.Check(mgr.SetStandingOrdersAsNow(StandingOrderWindState.PortClose, all) == sails.Count, "Close saved for every sail");
            foreach (var square in squares)
                mgr.StandingOrders.Save(StandingOrderWindState.PortInIrons, square.getDefaultIdentifier(),
                    new StandingOrderTargets { HasPortSheet = true, PortSheet = 0.5f, HasStarboardSheet = true, StarboardSheet = 0.5f });
            mgr.MirrorPortStandingOrdersToStarboard();
            mgr.SetFirstOfficerStandingOrdersEnabled(true);

            s.Step("stopped head to wind, with In Irons orders");
            yield return StopInTheWind(1);
            yield return s.WaitUntil(() => Phase == "InIrons", 30f, "she is found to be in irons");
            float since = Time.time, astern = 0f, next = since;
            var track = new List<string>();
            yield return s.WaitUntil(() => { astern = Mathf.Min(astern, Ahead); if (Time.time >= next) { next += 5f; track.Add((Time.time - since).ToString("F0") + "s wind " + Wind.ToString("F0") + ", " + Ahead.ToString("F2") + " m/s"); } return Phase != "InIrons"; }, 130f, "out of irons, or given up");
            s.Note("track", string.Join("; ", track));
            s.Note("ironsSeconds", (Time.time - since).ToString("F0"));
            s.Note("mostSternway", astern.ToString("F2"));
            s.Note("windOutOfIrons", Wind.ToString("F0"));
            s.Check(astern < -0.1f, "the backed squares drove her astern (" + astern.ToString("F2") + " m/s)");
            s.Require(Phase == "Settling", "she paid off on the new side (wind " + Wind.ToString("F0") + ")");
            yield return s.WaitUntil(() => !Active, 40f, "the tack is over");
            yield return s.WaitUntil(() => Ahead > 1f && Wind > 25f, 120f, "she sails on, the wind to starboard");

            s.Step("the other tack, stopped the same way, without");
            foreach (var square in squares)
            {
                mgr.StandingOrders.Clear(StandingOrderWindState.StbdInIrons, square.getDefaultIdentifier());
                // Something for the tack, or there is no sequence to watch: the halyard as it is.
                mgr.StandingOrders.Save(StandingOrderWindState.StbdPreTack, square.getDefaultIdentifier(), new StandingOrderTargets { HasHalyard = true, Halyard = 1f });
            }
            yield return StopInTheWind(-1);
            since = Time.time;
            bool irons = false;
            yield return s.WaitUntil(() => { irons |= Phase == "InIrons"; return !Active; }, 100f, "the tack ends one way or the other");
            s.Check(!irons, "no In Irons phase without orders");
            s.Note("withoutOrdersSeconds", (Time.time - since).ToString("F0"));
            s.Note("withoutOrdersWind", Wind.ToString("F0"));
        }

        // Orders the tack and takes all way off her as the bow comes to the wind.
        private IEnumerator StopInTheWind(int newSide)
        {
            s.Check(Command("SetWindAngle", CommandSource.Harness, newSide * Angle), "the other side ordered");
            yield return s.WaitUntil(() => Phase == "ComingAbout", 70f, "the helm goes over");
            yield return s.WaitUntil(() => Mathf.Abs(Wind) < StopWithin || Phase != "ComingAbout", 65f, "head to wind, or stuck short of it");
            s.Note(newSide > 0 ? "stuckByHerself" : "stuckByHerselfWithout", Phase != "ComingAbout");
            if (Phase != "ComingAbout") yield break;
            rb.velocity = new Vector3(0f, rb.velocity.y, 0f);
            rb.angularVelocity = Vector3.zero;
        }

        private static bool Command(string method, params object[] args)
        {
            Type commands = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.CrewCommands", true);
            MethodInfo m = commands.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).First(x => x.Name == method && x.GetParameters().Length == args.Length);
            return (bool)m.Invoke(null, args);
        }
    }
}
