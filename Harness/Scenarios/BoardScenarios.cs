using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // The task board in the game (architecture step 4).

    /// <summary>
    /// A task written outside the mod, the way another mod would: keeps one deckhand busy standing by until it is
    /// cancelled or abandoned.
    /// </summary>
    internal sealed class StandByTask : CrewTask
    {
        private readonly int _priority;
        public StandByTask(int priority) { _priority = priority; }
        public override string Label => "Stand by (harness)";
        public override int Priority => _priority;
        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && c.Role == ShipRole.Deckhand;
        protected override void OnBegin() => StartWorking();
    }

    [Scenario("tasks.skulling", "at_sea_crewed", Tags = "tasks,board,movement")]
    public sealed class SkullingScenario : Scenario
    {
        public override string Description => "Skulling Ahead puts one board task on the board for a team of deckhands picked by the order (TaskBoard.AssignNow), who walk to their stations and row; a bail order does not preempt them (not preemptible); Stop keeps them waiting at the stations, a second Stop dismisses them and frees every rower. Rowers with animated bodies hold an oar throughout: stroking while they row, blade up while they hold, gone once dismissed.";
        public override float TimeoutSec => 200f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            yield return s.Cmd("crew", new { action = "wake", role = "Deckhand", shift = "AdHoc" });
            yield return s.Seconds(2f);
            mgr.CancelBoardTasks<SkullingTask>("scenario setup");
            int oars = ((System.Collections.ICollection)TaskKit.Internal("LocatorUtils", "FindOarsOnCurrentVessel")).Count;
            s.Note("oars", oars);
            s.Require(oars > 0, "the vessel has oars");

            s.Step("skull ahead");
            bool ok = mgr.StartSkulling(SkullingCommand.Ahead, out string reason);
            s.Note("reason", reason);
            var row = mgr.ActiveSkullingTask;
            s.Require(ok && row != null, "skulling started (" + reason + ")");
            var rowers = row.Crew.ToList();
            s.Note("rowers", rowers.Select(c => c.Name).ToList());
            s.Check(rowers.Count > 0 && rowers.Count <= oars, "a team of 1.." + oars + " rowers");
            s.Check(rowers.All(c => ReferenceEquals(c.CurrentTask, row)), "every rower is on the task");
            yield return s.WaitUntil(() => row.Status == CrewTaskStatus.Working || row.Status == CrewTaskStatus.Finished, 60f, "rowers at their stations", timeScale: 3f);
            s.Require(row.Status == CrewTaskStatus.Working, "rowing (" + row.Result + ")");
            yield return TaskKit.WaitQuiet(() => row.IsForceBurstActive, 5f);
            s.Check(row.IsForceBurstActive || row.IsReady, "the oars are pulling");

            s.Step("rowers hold oars");
            var bodied = rowers.Where(c => HasBody(c)).ToList();
            s.Note("rowersWithBodies", bodied.Count);
            yield return s.Seconds(1.5f);
            s.Check(bodied.All(c => Oar(c, row) != null), "every rower with an animated body holds an oar");
            s.Check(bodied.All(c => Oar(c, row) == null || BladeUp(Oar(c, row)) < 0f), "blades down while rowing");
            yield return s.Screenshot("rowing");

            s.Step("bailing does not take a rower");
            BoatDamage bd = TaskKit.CurrentBoatDamage();
            float origLevel = bd ? bd.waterLevel : 0f;
            SailwindVirtualCrew.BailTask bail = null;
            if (bd && mgr.Crew.Count(c => c.Role == ShipRole.Deckhand && mgr.IsCrewAssignable(c)) == 0)
            {
                bd.waterLevel = 0.1f;
                bail = board(mgr).Submit(new SailwindVirtualCrew.BailTask(bd, 3f));
                yield return s.Seconds(3f);
                s.Check(row.Status == CrewTaskStatus.Working, "skulling still running with a bail waiting");
                board(mgr).Cancel(bail, "scenario cleanup");
                bd.waterLevel = origLevel;
            }
            else s.Note("bailCheck", "skipped: a deckhand is still free, so nothing would be preempted");

            s.Step("stop, then dismiss");
            mgr.StartSkulling(SkullingCommand.Stop, out _);
            s.Check(row.IsWaiting && row.Status != CrewTaskStatus.Finished, "first Stop: waiting at the stations");
            yield return s.Seconds(1.5f);
            s.Check(bodied.All(c => Oar(c, row) != null && BladeUp(Oar(c, row)) > 0.9f), "holding: every oar upright, blade up");
            yield return s.Screenshot("holding");
            mgr.StartSkulling(SkullingCommand.Stop, out _);
            s.Check(row.Status == CrewTaskStatus.Finished, "second Stop: dismissed (" + row.Result + ")");
            s.Check(mgr.ActiveSkullingTask == null, "no skulling task left");
            s.Check(rowers.All(c => !ReferenceEquals(c.CurrentTask, row)), "every rower released");
            s.Check(bodied.All(c => Oar(c, row) == null), "the oars are put away");

            s.Step("dismiss while rowing");
            ok = mgr.StartSkulling(SkullingCommand.Ahead, out reason);
            var again = mgr.ActiveSkullingTask;
            s.Require(ok && again != null, "skulling started again (" + reason + ")");
            mgr.DismissSkulling();
            s.Check(again.Status == CrewTaskStatus.Finished && mgr.ActiveSkullingTask == null, "Dismiss ends it at once, without a Stop first");
        }


        private const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;

        private static bool HasBody(Crewman crewman)
        {
            object nav = H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance");
            return nav != null && nav.GetType().GetMethod("TryGetCrewBody", Any).Invoke(nav, new object[] { crewman }) != null;
        }

        /// <summary>The oar a crewman holds for the task, or null.</summary>
        private static Transform Oar(Crewman crewman, object task)
        {
            object nav = H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance");
            if (nav == null || !(bool)nav.GetType().GetMethod("IsHoldingTemporaryItem", Any).Invoke(nav, new object[] { crewman, task }))
                return null;
            var actors = (System.Collections.IDictionary)nav.GetType().GetField("_actorsByCrew", Any).GetValue(nav);
            object actor = actors[crewman];
            object prop = actor.GetType().GetField("_heldProp", Any).GetValue(actor);
            return (bool)prop.GetType().GetProperty("IsOar", Any).GetValue(prop, null)
                ? (Transform)prop.GetType().GetProperty("Transform", Any).GetValue(prop, null)
                : null;
        }

        // The blade is at the oar's bottom: 1 when it points straight up, negative when it points down.
        private static float BladeUp(Transform oar) => -oar.up.y;

        private static TaskBoard board(VirtualCrewManager mgr) => mgr.Tasks;
    }

    [Scenario("tasks.sail_storage", "goldrock_dhow_moored", Tags = "tasks,sails,board")]
    public sealed class SailStorageScenario : Scenario
    {
        public override string Description => "A furled staysail is stored in the locker by a deckhand at its halyard (a SailStorageTask that claims the winch), then restored from the locker; a second order for the same sail is refused while one is pending.";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);

            s.Step("a storable staysail");
            var storable = mgr.AllSails.Where(x => !(x is StowedSail) && (bool)TaskKit.Internal("SailStorageService", "CanStore", x)).ToList();
            var staysails = mgr.AllSails.Where(x => !(x is StowedSail) && (bool)TaskKit.Internal("SailStorageService", "IsAttachedStaysail", x)).ToList();
            s.Note("staysails", staysails.Select(x => x.getSailName()).ToList());
            s.Note("storable", storable.Select(x => x.getSailName()).ToList());
            s.Require(storable.Count > 0, "a furled staysail on a staysail-only mast");
            var sail = storable[0];
            string id = sail.getDefaultIdentifier();

            s.Step("store it");
            mgr.AddSailStorageRequest(new SailStorageTask(sail));
            var store = mgr.SailStorageTasks.FirstOrDefault(t => t.SailIdentifier == id);
            s.Require(store != null, "a store task on the board");
            int before = mgr.SailStorageTasks.Count();
            mgr.AddSailStorageRequest(new SailStorageTask(sail));
            s.Equal(before, mgr.SailStorageTasks.Count(), "a second order for the same sail is refused");
            s.Check(store.Claims.Contains(store.HalyardWinch), "the task claims the halyard winch");
            yield return s.WaitUntil(() => store.Status == CrewTaskStatus.Finished, 150f, "sail stored", timeScale: 4f);
            s.Check(store.Result.HasValue && store.Result.Value.Outcome == CrewTaskOutcome.Completed, "stored (" + store.Result + ")");
            s.Check(store.Assigned.Count == 1 && ((Crewman)store.Assigned[0]).Role == ShipRole.Deckhand, "done by a deckhand");
            yield return s.Seconds(2f); // the vessel rescan
            var stowed = mgr.AllSails.OfType<StowedSail>().Select(x => x.Data).FirstOrDefault(x => x.sailIdentifier == id);
            s.Check(stowed != null, "the sail is in the locker");
            if (stowed == null) yield break;

            s.Step("restore it");
            mgr.AddSailStorageRequest(new SailStorageTask(stowed));
            var restore = mgr.SailStorageTasks.FirstOrDefault(t => t.SailIdentifier == id);
            s.Require(restore != null, "a restore task on the board");
            yield return s.WaitUntil(() => restore.Status == CrewTaskStatus.Finished, 150f, "sail restored", timeScale: 4f);
            s.Check(restore.Result.HasValue && restore.Result.Value.Outcome == CrewTaskOutcome.Completed, "restored (" + restore.Result + ")");
            yield return s.Seconds(2f);
            s.Check(!mgr.AllSails.OfType<StowedSail>().Any(x => x.Data.sailIdentifier == id), "the locker no longer holds it");
        }
    }

    [Scenario("tasks.trim_dual_sheet", "at_sea_crewed", Tags = "tasks,sails,board")]
    public class DualSheetTrimScenario : Scenario
    {
        /// <summary>The vessel has a square sail: fail rather than skip it.</summary>
        protected virtual bool NeedsSquare => false;

        public override string Description => "Auto-trim on a set two-sheet sail: a jib is trimmed by one deckhand (both sheets claimed, the crew instructions cleared at the end); a square sail by a team of two, each at the sheet nearer them. Skips a kind the vessel lacks.";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 2);
            var duals = mgr.AllSails.OfType<DualSheetSail>().Where(d => d.getRealSail() != null).ToList();
            s.Note("dualSheetSails", duals.Select(d => d.getSailName() + " " + d.getSubtype() + " unroll=" + d.getRealSail().currentUnroll.ToString("F2")).ToList());

            // Set any furled ones first (a halyard order), and furl them again at the end.
            var raised = new List<DualSheetSail>();
            var raises = new List<SailWorkTask>();
            foreach (var d in duals.Where(d => d.getRealSail().currentUnroll < 0.05f && d.getHalyardWinch() != null))
            {
                var order = new SailWorkTask(d, "Halyard raise", new WinchTarget(d.getHalyardWinch(), 1f));
                mgr.AddWorkRequest(order);
                if (mgr.SailWorkTasks.Contains(order)) { raises.Add(order); raised.Add(d); }
            }
            if (raises.Count > 0)
            {
                s.Step("set " + raises.Count + " furled sail(s)");
                yield return s.WaitUntil(() => raises.All(o => o.Status == CrewTaskStatus.Finished), 240f, "sails set", timeScale: 3f);
                yield return s.Seconds(2f);
            }
            var jib = duals.FirstOrDefault(d => d.getSubtype() == DualSheetSail.DualSheetSailSubtype.Jib && d.getRealSail().currentUnroll >= 0.05f);
            var square = duals.FirstOrDefault(d => d.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square && d.getRealSail().currentUnroll >= 0.05f);
            s.Require(jib != null || square != null, "a set jib or square sail aboard");
            s.Require(square != null || !NeedsSquare, "a set square sail aboard");

            if (jib != null)
            {
                s.Step("jib trim: " + jib.getSailName());
                mgr.AddJibTrimRequest(new JibTrimTask(jib));
                var task = mgr.JibTrimTasks.FirstOrDefault(t => t.Sail == jib);
                s.Require(task != null, "a jib trim on the board");
                s.Check(task.Claims.Count() == 2, "it claims both sheets");
                yield return s.WaitUntil(() => task.Status == CrewTaskStatus.Finished, 240f, "jib trimmed", timeScale: 3f);
                s.Check(task.Result.HasValue && task.Result.Value.Outcome == CrewTaskOutcome.Completed, "jib trim completed (" + task.Result + ")");
                s.Check(!mgr.crewWinchInstructions.ContainsKey(jib.getPortSheetWinch()) && !mgr.crewWinchInstructions.ContainsKey(jib.getStarboardSheetWinch()),
                    "no crew instruction left on either sheet");
            }
            else s.Note("jibSkipped", "no set jib");

            if (square != null)
            {
                s.Step("square trim: " + square.getSailName());
                mgr.AddSquareTrimRequest(new SquareTrimTask(square));
                var task = mgr.SquareTrimTasks.FirstOrDefault(t => t.Sail == square);
                s.Require(task != null, "a square trim on the board");
                yield return s.WaitUntil(() => task.Assigned.Count == 2 || task.Status == CrewTaskStatus.Finished, 30f, "two deckhands on it", timeScale: 3f);
                s.Equal(2, task.Assigned.Count, "a team of two");
                yield return s.WaitUntil(() => task.Status == CrewTaskStatus.Finished, 240f, "square sail trimmed", timeScale: 3f);
                s.Check(task.Result.HasValue && task.Result.Value.Outcome == CrewTaskOutcome.Completed, "square trim completed (" + task.Result + ")");
                s.Check(!mgr.crewWinchInstructions.ContainsKey(square.getPortSheetWinch()) && !mgr.crewWinchInstructions.ContainsKey(square.getStarboardSheetWinch()),
                    "no crew instruction left on either sheet");

                // Both sheets hauled past each other cannot be done: the order must still end (player report 2026-12-15).
                s.Step("order both square sheets to 30%");
                var crossed = new SailWorkTask(square, "Square Sheet 30%/30%",
                    new WinchTarget(square.getPortSheetWinch(), 0.3f), new WinchTarget(square.getStarboardSheetWinch(), 0.3f)) { RequiresTwoDeckhands = true };
                mgr.AddWorkRequest(crossed);
                s.Require(mgr.SailWorkTasks.Contains(crossed), "the sheet order on the board");
                yield return s.WaitUntil(() => crossed.Status == CrewTaskStatus.Finished, 120f, "the order ends with the sheets taut", timeScale: 3f);

                // From taut sheets, a trim must pick lengths they can reach, and finish.
                s.Step("trim again from taut sheets");
                var again = new SquareTrimTask(square);
                mgr.Tasks.Submit(again, CommandSource.System());
                yield return s.WaitUntil(() => again.Status == CrewTaskStatus.Finished, 120f, "square sail trimmed from taut sheets", timeScale: 3f);
                if (again.Plan != null && again.Plan.HasMove)
                    s.Check(again.Plan.Target[0] + again.Plan.Target[1] > 0.99f, "the plan does not cross the sheets (" + again.Plan + ")");
            }
            else s.Note("squareSkipped", "no set square sail");

            foreach (var d in raised)
                mgr.AddWorkRequest(new SailWorkTask(d, "Halyard reef", new WinchTarget(d.getHalyardWinch(), 0f)));
            yield return TaskKit.WaitQuiet(() => !mgr.SailWorkTasks.Any(), 120f, 3f);
        }
    }

    /// <summary>The same on the brig, which carries square sails (the dhow has none).</summary>
    [Scenario("tasks.trim_dual_sheet_brig", "at_sea_brig", Tags = "tasks,sails,board,brig")]
    public sealed class DualSheetTrimBrigScenario : DualSheetTrimScenario
    {
        protected override bool NeedsSquare => true;
    }

    [Scenario("tasks.board_preemption", "at_sea_crewed", Tags = "quick,tasks,maintenance,board")]
    public sealed class BoardPreemption : Scenario
    {
        public override string Description => "Every free deckhand is kept busy by a low-priority task from outside the mod; a Bail order then preempts one of them (Abandoned, preempted by Bail), gets that deckhand and bails. The trace shows the whole exchange.";
        public override float TimeoutSec => 240f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            var board = mgr.Tasks;
            s.Require(board != null, "the task board exists");
            yield return s.Cmd("crew", new { action = "wake", role = "Deckhand", shift = "AdHoc" });
            yield return s.Seconds(2f);

            BoatDamage bd = TaskKit.CurrentBoatDamage();
            s.Require(bd != null && bd.waterUnitsCapacity > 0f, "the boat has a bilge");
            float origLevel = bd.waterLevel, origDrain = bd.waterDrainRate;
            var standBys = new List<StandByTask>();
            long mark = s.TraceMark();
            try
            {
                bd.waterDrainRate = 0f;
                bd.waterLevel = 0.04f; // below the bail threshold: no automatic bailing yet

                s.Step("keep every free deckhand busy with outside work");
                int free = mgr.Crew.Count(c => c.Role == ShipRole.Deckhand && mgr.IsCrewAssignable(c) && !c.IsOccupied);
                s.Note("freeDeckhands", free);
                s.Require(free > 0, "at least one free deckhand");
                for (int i = 0; i < free; i++)
                    standBys.Add(board.Submit(new StandByTask(priority: 5), CommandSource.Mod("harness")));
                yield return s.WaitUntil(() => standBys.All(t => t.Status == CrewTaskStatus.Working), 10f, "every stand-by task has its deckhand", timeScale: 3f);
                s.Check(mgr.Crew.Where(c => c.Role == ShipRole.Deckhand && mgr.IsCrewAssignable(c)).All(c => c.IsOccupied), "no deckhand is free");

                s.Step("order bailing");
                // Enough to bail (done at 5%), but under the quartermaster's own threshold so only this order bails.
                float autoThreshold = mgr.MaintenanceBailOneDeckhandThresholdPercent / 100f;
                bd.waterLevel = Mathf.Clamp(autoThreshold - 0.01f, 0.06f, 0.12f);
                s.Note("waterLevel", bd.waterLevel);
                s.Note("quartermasterThreshold", autoThreshold);
                SailwindVirtualCrew.BailTask bail;
                bool ok = (bool)typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.CrewCommands", true)
                    .GetMethod("Bail", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(null, new object[] { CommandSource.Harness, bd });
                s.Require(ok, "maintenance.bail accepted");
                bail = board.OfType<SailwindVirtualCrew.BailTask>().Last();
                yield return s.WaitUntil(() => bail.AssignedCrewman != null, 20f, "bail assigned", timeScale: 3f);

                var preempted = standBys.Where(t => t.Result.HasValue && t.Result.Value.Outcome == CrewTaskOutcome.Abandoned).ToList();
                s.Equal(1, preempted.Count, "exactly one stand-by task was preempted");
                if (preempted.Count == 1)
                {
                    s.Equal("preempted by Bail (" + bail.ToolName + ")", preempted[0].Result.Value.Reason, "abandon reason");
                    s.Check(preempted[0].Assigned.Any(m => ReferenceEquals(m, bail.AssignedCrewman)), "the bail went to the deckhand freed by preemption");
                }
                s.Check(standBys.Count(t => t.Status == CrewTaskStatus.Working) == standBys.Count - 1, "the other stand-by tasks kept their deckhands");

                s.Step("trace");
                var trace = s.TraceSince(mark);
                s.Note("trace", trace.Where(r => ((string)r["type"]).StartsWith("Task") || (string)r["type"] == "CommandIssued")
                    .Select(r => r["type"] + ": " + r["text"]).Take(40).ToList());
                s.Check(trace.Any(r => (string)r["type"] == "TaskFinished" && ((string)r["text"]).Contains("Abandoned (preempted by Bail")), "TaskFinished(Abandoned, preempted) in the trace");
                s.Check(trace.Any(r => (string)r["type"] == "TaskCreated" && ((string)r["text"]).Contains("Bail") && ((string)r["text"]).Contains("Harness")), "the bail's issuer is recorded");
            }
            finally
            {
                foreach (var t in standBys) board.Cancel(t, "scenario cleanup");
                foreach (var b in board.OfType<SailwindVirtualCrew.BailTask>().ToList()) board.Cancel(b, "scenario cleanup");
                bd.waterLevel = origLevel;
                bd.waterDrainRate = origDrain;
            }
        }
    }
}
