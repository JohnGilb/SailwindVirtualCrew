using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>Standing orders for single sails, each through a group of its own.</summary>
    internal static class OrderKit
    {
        private const string Prefix = "Scenario: ";

        private static SailGroup GroupOf(VirtualCrewManager mgr, ICommonSailActions sail)
        {
            string name = Prefix + sail.getDefaultIdentifier();
            var group = mgr.SailGroups.FirstOrDefault(g => g.Name == name) ?? mgr.CreateSailGroup(name);
            mgr.AddSailToGroup(group, sail);
            return group;
        }

        internal static void Save(VirtualCrewManager mgr, StandingOrderWindState state, ICommonSailActions sail, StandingOrderTargets targets) =>
            mgr.StandingOrders.Set(state, GroupOf(mgr, sail).Id, targets, StandingOrderSails.Of(sail).SheetKind);

        internal static void Clear(VirtualCrewManager mgr, StandingOrderWindState state, ICommonSailActions sail) =>
            mgr.ClearStandingOrdersForGroup(state, GroupOf(mgr, sail));

        internal static void ClearAll(VirtualCrewManager mgr)
        {
            foreach (var group in mgr.SailGroups)
                mgr.StandingOrders.ClearGroup(group.Id);
        }
    }

    /// <summary>
    /// Standing orders and favorites belong to sail groups: a sail put in a group takes both at once, one taken out takes
    /// neither, and a sail another mod has replaced (a new identifier) needs only to be put in the group again.
    /// </summary>
    [Scenario("orders.sail_groups", "at_sea_crewed", Tags = "sails,crew", Dirties = true)]
    public sealed class SailGroupOrdersScenario : Scenario
    {
        public override string Description => "Standing orders and favorites follow a sail group's members: added, removed, and replaced by another mod.";
        public override float TimeoutSec => 240f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            var runtime = H.Get("SailwindVirtualCrew.CrewRuntime.Current");
            const StandingOrderWindState state = StandingOrderWindState.PortBeam;

            s.Step("two sails reefed, one of them in a group with orders and a favorite");
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            mgr.SetFirstOfficerAutoTrimEnabled(false);
            mgr.SetFirstOfficerStandingOrdersEnabled(false);
            OrderKit.ClearAll(mgr);
            var sails = mgr.AllSails.Where(x => x.getRealSail() != null && x.getHalyardWinch()?.rope != null).Take(2).ToList();
            s.Require(sails.Count == 2, "two sails with halyards");
            ICommonSailActions first = sails[0], second = sails[1];
            foreach (var sail in sails) SailPlanDiagnostics.SetHoist(sail, 0f);
            yield return s.WaitUntil(() => sails.All(x => x.getRealSail().currentUnroll < 0.05f), 60f, "both are reefed");
            var group = mgr.CreateSailGroup("Scenario group");
            mgr.AddSailToGroup(group, first);
            mgr.SetStandingOrderHalyard(state, group, 0.5f);
            var favorite = mgr.CreateFavoriteAction("Scenario favorite");
            mgr.SetFavoriteActionHalyard(favorite, group, 0.25f);

            s.Step("an order saved by sail, as up to 0.4.8, becomes the group's");
            var old = new StandingOrderConditionSaveData { windState = StandingOrderWindState.PortRun };
            old.sails.Add(new StandingOrderSailSaveData { sailIdentifier = first.getDefaultIdentifier(), hasHalyard = true, halyard = 0.75f });
            mgr.AllVesselsData[mgr.CurrentVesselKey].standingOrders.Add(old);
            s.Check(mgr.TryGetStandingOrderTargets(StandingOrderWindState.PortRun, first, out var kept) && kept.HasHalyard && kept.Halyard == 0.75f, "the sail keeps it");
            s.Check(!mgr.TryGetStandingOrderTargets(StandingOrderWindState.PortRun, second, out _), "no other sail gets it");
            s.Check(old.sails.Count == 0 && mgr.StandingOrders.TryGetGroup(StandingOrderWindState.PortRun, group.Id, out _, out _), "and it is the group's now");

            s.Step("a sail added to the group is under its standing orders");
            s.Check(!mgr.TryGetStandingOrderTargets(state, second, out _), "no orders for it before");
            mgr.AddSailToGroup(group, second);
            Issue(mgr, state);
            yield return s.WaitUntil(() => sails.All(x => Mathf.Abs(x.getRealSail().currentUnroll - 0.5f) < 0.06f), 90f, "the crew set both half");

            s.Step("a mod replaces it: the group has lost it, and putting it back is all it takes");
            var real = second.getRealSail();
            string lost = second.getDefaultIdentifier();
            string name = real.sailName;
            real.sailName = name + " II";
            try
            {
                int scans = (int)H.Get(runtime, "VesselScanCount");
                H.Call(runtime, "RequestVesselScan");
                yield return s.WaitUntil(() => (int)H.Get(runtime, "VesselScanCount") > scans, 20f, "the ship is scanned");
                group = mgr.SailGroups.First(g => g.Id == group.Id);
                second = mgr.AllSails.First(x => x.getRealSail() == real);
                s.Check(second.getDefaultIdentifier() != lost, "it has a new identifier");
                s.Check(group.MissingMembers(mgr.AllSails).SequenceEqual(new[] { lost }), "the old one is listed as missing");
                s.Check(!mgr.TryGetStandingOrderTargets(state, second, out _), "the group's orders don't reach it");
                mgr.AddSailToGroup(group, second);
                mgr.RemoveSailFromGroup(group, lost);
                s.Check(!group.MissingMembers(mgr.AllSails).Any(), "nothing is missing now");
                mgr.InvokeFavoriteAction(favorite);
                yield return s.WaitUntil(() => mgr.AllSails.Where(group.Contains).Count(x => Mathf.Abs(x.getRealSail().currentUnroll - 0.25f) < 0.06f) == 2, 90f, "the favorite sets both a quarter");
                yield return s.WaitUntil(() => !mgr.AllSails.Where(group.Contains).Any(mgr.HasPendingRequestForSail), 30f, "the Captain's order, which outranks theirs, is done");
                Issue(mgr, state);
                yield return s.WaitUntil(() => Mathf.Abs(real.currentUnroll - 0.5f) < 0.06f, 90f, "and the standing orders set it half again");

                s.Step("taken out, it has no orders; the group keeps them");
                mgr.RemoveSailFromGroup(group, second);
                s.Check(!mgr.TryGetStandingOrderTargets(state, second, out _), "none for it");
                s.Check(mgr.StandingOrders.TryGetGroup(state, group.Id, out var shared, out _) && shared.hasHalyard, "the group's are still there");
            }
            finally
            {
                real.sailName = name;
                mgr.RemoveFavoriteAction(favorite);
                mgr.DeleteSailGroup(mgr.SailGroups.First(g => g.Id == group.Id));
                H.Call(runtime, "RequestVesselScan");
            }
        }

        private static void Issue(VirtualCrewManager mgr, StandingOrderWindState state) =>
            AccessTools.Method(typeof(VirtualCrewManager), "IssueStandingOrdersForWindState").Invoke(mgr, new object[] { state });
    }
}
