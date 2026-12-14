using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>Shared bits for the speech scenarios of phase 9.</summary>
    internal static class SpeechKit
    {
        internal static List<Dictionary<string, object>> Spoke(ScenarioContext s, long mark, Func<string, bool> reason) =>
            s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke") && reason((Data(r)["Reason"] as string) ?? "")).ToList();

        internal static Dictionary<string, object> Data(Dictionary<string, object> r) =>
            r.TryGetValue("data", out var d) ? d as Dictionary<string, object> ?? new Dictionary<string, object>() : new Dictionary<string, object>();

        internal static string Describe(Dictionary<string, object> r) => Data(r)["Name"] + ": " + r["text"] + " (" + Data(r)["Reason"] + ")";

        /// <summary>
        /// Runs <paramref name="act"/>, then waits for a line from <paramref name="key"/> (exactly, or a key starting with
        /// it plus "." when <paramref name="family"/>); notes and checks it. Returns the line or null.
        /// </summary>
        internal static IEnumerator Expect(ScenarioContext s, string key, Action act, Action<Dictionary<string, object>> got,
            float timeout = 5f, string by = null, bool family = false)
        {
            TaskKit.Internal("ChatterSystem", "ResetGate");
            long mark = s.TraceMark();
            act();
            Func<string, bool> match = r => r == key || family && r.StartsWith(key + ".");
            float until = Time.unscaledTime + timeout;
            while (Time.unscaledTime < until && Spoke(s, mark, match).Count == 0)
                yield return s.Seconds(0.2f);
            var line = Spoke(s, mark, match).FirstOrDefault();
            s.Check(line != null, "[" + key + "] is said" + (by != null ? " by " + by : ""));
            if (line != null)
            {
                s.Note(key, Describe(line));
                if (by != null) s.Equal(by, Data(line)["Name"] as string, "[" + key + "] speaker");
            }
            got?.Invoke(line);
            // Let them finish, so the next step's speaker is free.
            yield return s.Seconds(1.5f);
        }

        internal static Crewman Role(VirtualCrewManager mgr, ShipRole role) => mgr.Crew.FirstOrDefault(c => c.Role == role);
    }

    /// <summary>
    /// Crew speech, phase 9: each role's own calls through their real hooks (docs/CrewLinesCatalogue.md sections 3–13):
    /// the navigator's fix and blocked sight, the lookout's maybe/land/lost (a legend's own line), the shoal warning and
    /// the collision alarm, the quartermaster's bilge bands, the first officer's shift change with handover, the
    /// supercargo's sell order, the pilot's hand-over and steady, preemption, the steward's nutrition, and a panic
    /// letting only orders through, ending in the crash.
    /// </summary>
    [Scenario("speech.role_calls", "at_sea_crewed", Tags = "chatter", Dirties = true)]
    public sealed class RoleCallsScenario : Scenario
    {
        public override string Description => "Each role's own calls fire from their real hooks and pick lines that fit; a panic lets only orders through.";
        public override float TimeoutSec => 240f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("set up");
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", true);
            TaskKit.Internal("RoleWatch", "ResetForHarness");
            yield return s.WaitUntil(() => (bool)TaskKit.Internal("AnimaleseBank", "IsReady", "light"), 15f, "voice samples loaded");
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            yield return s.Seconds(3f);
            s.Note("roles", mgr.Crew.Select(c => c.Name + " " + c.Role + ": " + (c.CurrentTask?.Label ?? "-")).ToList());
            s.Note("detectors", TaskKit.Internal("RoleWatch", "Describe"));

            // ------------------------------------------------------------ navigator
            s.Step("the navigator");
            var nav = mgr.Navigator;
            s.Require(nav != null, "a navigator aboard");
            yield return SpeechKit.Expect(s, "bark.nav.fix", () =>
                mgr.RecordNavigationResult(new NavigationResult(NavigationMethod.Quadrant, GameState.day, 23f, true, 34.4f, false, 0f)),
                line => { if (line != null) s.Check(((string)line["text"]).Contains("34 degrees north"), "the latitude in words"); }, by: nav.Name);
            yield return SpeechKit.Expect(s, "bark.nav.blocked", () =>
                mgr.RecordNavigationResult(NavigationResult.Failure(NavigationMethod.Quadrant, "the rain")), null, by: nav.Name);

            // ------------------------------------------------------------ lookout
            s.Step("the lookout");
            var lookout = mgr.Lookout;
            var island = IslandDistanceTracker.instance?.islands?.Where(i => i != null)
                .OrderBy(i => (i.GetPosition() - Camera.main.transform.position).sqrMagnitude).FirstOrDefault();
            if (lookout == null || island == null)
                s.Note("lookout", "skipped: " + (lookout == null ? "no lookout on watch" : "no island"));
            else
            {
                mgr.SetLookoutCertainty(island, 0f);
                yield return s.Seconds(1.5f);
                yield return SpeechKit.Expect(s, "bark.lookout.maybe", () => mgr.SetLookoutCertainty(island, 0.5f), null, by: lookout.Name);
                yield return SpeechKit.Expect(s, "bark.lookout.land", () => mgr.SetLookoutCertainty(island, 1.6f), line =>
                {
                    if (line != null && lookout.Id == "legendary-rodrigo-de-triana")
                        s.Check(((string)line["text"]).Contains("Tierra"), "Rodrigo de Triana's own line");
                }, by: lookout.Name);
                yield return SpeechKit.Expect(s, "bark.lookout.lost", () => mgr.SetLookoutCertainty(island, 0.2f), null, by: lookout.Name);
                yield return SpeechKit.Expect(s, "bark.lookout.shoal", () => TaskKit.Internal("RoleWatch", "SimulateGrounding", 50f), null, by: lookout.Name);
                yield return SpeechKit.Expect(s, "bark.lookout.collision", () => TaskKit.Internal("RoleWatch", "SimulateGrounding", 10f), null, by: lookout.Name);
                yield return SpeechKit.Expect(s, "bark.lookout.vessel", () => TaskKit.Internal("RoleWatch", "SimulateVesselAhead", 50f), null, by: lookout.Name);
                yield return SpeechKit.Expect(s, "bark.lookout.vessel_collision", () => TaskKit.Internal("RoleWatch", "SimulateVesselAhead", 10f), null, by: lookout.Name);
            }

            // ------------------------------------------------------------ quartermaster
            s.Step("the quartermaster");
            var qm = SpeechKit.Role(mgr, ShipRole.Quartermaster);
            var damage = TaskKit.CurrentBoatDamage();
            if (qm == null || damage == null)
                s.Note("quartermaster", "skipped: no quartermaster or no bilge");
            else
            {
                damage.waterLevel = 0f;
                yield return s.Seconds(1.5f);
                // Well past the bands: the game's own water simulation settles a level it is given, so a value just over
                // "high" can slip back under it before the once-a-second check sees it.
                yield return SpeechKit.Expect(s, "bark.qm.water_threshold", () => damage.waterLevel = 0.7f, line =>
                {
                    s.Note("bilge after", damage.waterLevel.ToString("0.00"));
                }, by: qm.Name);
                damage.waterLevel = 0f;
                yield return s.Seconds(1.5f);
            }
            s.Note("supplies", TaskKit.Internal("RoleWatch", "SuppliesNow", "water", 0.5));

            // ------------------------------------------------------------ first officer
            s.Step("the first officer");
            var fo = mgr.FirstOfficer;
            if (fo == null)
                s.Note("first officer", "skipped: none aboard");
            else
            {
                yield return SpeechKit.Expect(s, "bark.fo.shift_change", () => H.Call(mgr, "BeginShiftChange", CrewShift.Night), null, by: fo.Name);
                yield return s.Seconds(6f);
                yield return SpeechKit.Expect(s, "bark.fo.standing_order", () => TaskKit.Internal("RoleWatch", "OnStandingOrder", StandingOrderWindState.StbdRun, null), line =>
                {
                    // Only some lines name the condition; when one does, it is the spoken form.
                    string text = line != null ? (string)line["text"] : "";
                    s.Check(!text.Contains("Stbd"), "the condition said in full (" + text + ")");
                }, by: fo.Name);
            }

            // ------------------------------------------------------------ supercargo, pilot, preemption, steward
            s.Step("orders");
            var supercargo = SpeechKit.Role(mgr, ShipRole.Supercargo);
            if (supercargo != null)
                yield return SpeechKit.Expect(s, "bark.cargo.sell_order", () => TaskKit.Internal("RoleWatch", "OnSellOrder", new object[] { null }), null, by: supercargo.Name);

            var pilot = mgr.Pilot;
            if (pilot != null)
            {
                TaskKit.Internal("RoleWatch", "PublishForHarness", new AutopilotOrderChanged { Mode = "heading", Value = 90, Engaged = true });
                yield return SpeechKit.Expect(s, "bark.helm.hand_over", () => TaskKit.Internal("RoleWatch", "PublishForHarness",
                    new AutopilotOrderChanged { Mode = "heading", Value = 90, Engaged = false, Cause = "player_wheel" }), null, by: pilot.Name);
                yield return SpeechKit.Expect(s, "bark.helm.steady", () => TaskKit.Internal("RoleWatch", "PublishForHarness",
                    new AutopilotOrderChanged { Mode = "heading", Value = 90, Engaged = true }), null, by: pilot.Name);
            }

            var busy = mgr.Tasks.Tasks.FirstOrDefault(t => t.Assigned.Count > 0 && !t.IsRest && t.Assigned[0] is Crewman);
            if (busy != null)
            {
                var who = (Crewman)busy.Assigned[0];
                yield return SpeechKit.Expect(s, "preempted", () => TaskKit.Internal("RoleWatch", "PublishForHarness",
                    new TaskFinished { TaskId = busy.Id, Label = busy.Label, Outcome = "Abandoned", Reason = "preempted by Bail (bucket)" }), null, by: who.Name);
            }

            var steward = SpeechKit.Role(mgr, ShipRole.Steward);
            var idle = mgr.Crew.FirstOrDefault(c => (bool)TaskKit.Internal("ChatterSystem", "CanTalk", c));
            if (idle != null)
                yield return SpeechKit.Expect(s, "idle.mutter", () => TaskKit.Internal("RoleWatch", "MutterNow", idle.Id), null, by: idle.Name);
            s.Note("steward", steward != null ? steward.Name : "none");

            // ------------------------------------------------------------ the deck rule
            s.Step("decks");
            s.Note("player on the lowest deck", H.Call(CrewNavigationCoordinatorInstance(), "IsPlayerOnLowestDeck"));

            // ------------------------------------------------------------ panic
            s.Step("a panic");
            mgr.ActivatePanic();
            yield return s.Seconds(1f);
            var someone = mgr.Crew.First(c => c.Id != null);
            string chat = TaskKit.Internal("ChatterSystem", "SayNow", someone.Id, "idle.mutter") as string;
            s.Check(chat != null && chat.StartsWith("panic"), "no idle talk in a panic (" + chat + ")");
            string reaction = TaskKit.Internal("CrewReactions", "FireNow", "react.land_sighted") as string;
            s.Check(reaction != null && reaction.Contains("panic"), "no remarks in a panic (" + reaction + ")");
            string order = TaskKit.Internal("ChatterSystem", "SayNow", someone.Id, "ack") as string;
            s.Check(order != null && order.StartsWith("said"), "orders are still acknowledged (" + order + ")");
            yield return s.Seconds(2f);

            // The panic ends: everyone crashes; somebody who can talk says so.
            long mark = s.TraceMark();
            TaskKit.Internal("ChatterSystem", "ResetGate");
            mgr.Panic.Restore(0.05f);
            yield return s.WaitUntil(() => SpeechKit.Spoke(s, mark, r => r == "status.crash").Count > 0, 10f, "someone says they've crashed");
            s.Note("crash", SpeechKit.Spoke(s, mark, r => r.StartsWith("status.") || r.StartsWith("fail.")).Select(SpeechKit.Describe).ToList());
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", false);
        }

        private static object CrewNavigationCoordinatorInstance() => H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance");
    }

    /// <summary>
    /// Crew speech: the reactions that had no in-game check (docs/CrewLinesCatalogue.md section 14), each fired with
    /// sample facts: every one finds a speaker and a line that fits. Plus a crewman getting tired and exhausted through
    /// the real once-a-second check.
    /// </summary>
    [Scenario("speech.reactions_more", "at_sea_crewed", Tags = "chatter", Dirties = true)]
    public sealed class MoreReactionsScenario : Scenario
    {
        public override string Description => "Each ship-wide reaction finds a speaker and a fitting line; a crewman tiring says so.";
        public override float TimeoutSec => 240f;

        private static readonly string[] Keys =
        {
            "react.crew_hired", "react.crew_fired", "react.moored", "react.anchored", "react.depart", "react.dawn", "react.dusk",
            "react.night_watch", "react.storm_near", "react.storm_clear", "react.becalmed", "react.overpowered",
            "react.player_aboard", "react.voyage_long", "react.supplies_low",
        };

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("set up");
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", true);
            yield return s.WaitUntil(() => (bool)TaskKit.Internal("AnimaleseBank", "IsReady", "light"), 15f, "voice samples loaded");
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            yield return s.Seconds(3f);
            Func<int> free = () => mgr.Crew.Count(x => (bool)TaskKit.Internal("ChatterSystem", "CanTalk", x));
            yield return s.WaitUntil(() => free() >= 1, 30f, "someone free to talk");

            s.Step("ship-wide reactions");
            foreach (var key in Keys)
            {
                yield return s.WaitUntil(() => free() >= 1, 15f, "someone free for " + key);
                string plan = null;
                yield return SpeechKit.Expect(s, key, () => plan = TaskKit.Internal("CrewReactions", "FireNow", key) as string, null, timeout: 4f, family: true);
                if (plan != null && plan.Contains("nobody spoke")) s.Note(key + " plan", plan);
                yield return s.Seconds(3f);
            }

            s.Step("tired, then exhausted");
            var c = mgr.Crew.FirstOrDefault(x => (bool)TaskKit.Internal("ChatterSystem", "CanTalk", x) && !x.IsExhausted);
            s.Require(c != null, "someone to tire out");
            H.Set(c, "CurrentStamina", 300f);
            yield return s.Seconds(2f);
            yield return SpeechKit.Expect(s, "status.tired", () => H.Set(c, "CurrentStamina", 100f), null, by: c.Name);
            yield return s.Seconds(4f);
            yield return SpeechKit.Expect(s, "status.exhausted", () => c.SetStaminaToZero(), null, by: c.Name);
            c.SetStaminaToMax();
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", false);
        }
    }
}
