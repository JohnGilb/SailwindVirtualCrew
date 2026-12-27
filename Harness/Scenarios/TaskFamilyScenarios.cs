using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // Task-family suite: one scenario per crew task family, driven through the same VirtualCrewManager entry points the
    // windows use. Step 0 of the architecture refactor: they record how each family behaves today, so a refactor that
    // changes assignment, completion or release shows up here. Run: node tools/harness/vc-harness.mjs run --tag tasks

    /// <summary>Shared setup for the task-family and edge scenarios.</summary>
    internal static class TaskKit
    {
        private const string ModNamespace = "SailwindVirtualCrew.";

        /// <summary>Call a static method on one of the mod's internal types (the harness can't see them at compile time).</summary>
        public static object Internal(string typeName, string method, params object[] args) =>
            H.CallStatic(ModNamespace + typeName, method, args);

        /// <summary>The boat the mod treats as active (CrewBoatContextResolver), falling back to the game's last boat.</summary>
        public static Transform ActiveTopBoat()
        {
            try
            {
                var t = Internal("CrewBoatContextResolver", "GetActiveTopBoat") as Transform;
                if (t) return t;
            }
            catch (Exception e)
            {
                HarnessPlugin.Log.LogWarning("TaskKit.ActiveTopBoat: " + e.Message);
            }
            return GameState.lastBoat;
        }

        /// <summary>The active boat's BoatDamage, found the way QuartermasterWindow.GetBoatDamage finds it.</summary>
        public static BoatDamage CurrentBoatDamage()
        {
            Transform top = ActiveTopBoat();
            return top ? top.GetComponent<BoatDamage>() : null;
        }

        /// <summary>Screenshot target for the boat the player is on.</summary>
        public static string BoatTarget() =>
            GameState.currentBoat ? H.Path(GameState.currentBoat.gameObject) : "BOAT dhow large (30)";

        public static int FreeCrew(VirtualCrewManager mgr, ShipRole role) =>
            mgr.Crew.Count(c => c.Role == role && mgr.IsCrewAssignable(c));

        /// <summary>Wake the role onto the ad-hoc shift (fixtures carry stale sleep state) and hire until <paramref name="min"/> are free.</summary>
        public static IEnumerator ReadyRole(ScenarioContext s, ShipRole role, int min)
        {
            yield return s.Cmd("crew", new { action = "wake", role = role.ToString(), shift = "AdHoc" });
            yield return s.Seconds(2f); // one manager tick, so a shift rule that re-beds them would show
            int free = FreeCrew(s.Mgr, role);
            s.Note("free" + role, free);
            if (free < min)
            {
                yield return s.Cmd("crew", new { action = "add", role = role.ToString(), count = min - free, shift = "AdHoc" });
                s.Note("added" + role, min - free);
            }
            foreach (Crewman c in s.Mgr.Crew.Where(x => x.Role == role)) c.SetStaminaToMax();
            s.Require(FreeCrew(s.Mgr, role) >= min, "at least " + min + " free, rested " + role + "(s)");
        }

        /// <summary>Like ScenarioContext.WaitUntil but never fails: for cleanup and optional observations.</summary>
        public static IEnumerator WaitQuiet(Func<bool> condition, float timeoutSec, float timeScale = 0f)
        {
            float prev = Time.timeScale;
            if (timeScale > 0f) Time.timeScale = timeScale;
            float end = Time.realtimeSinceStartup + timeoutSec;
            try
            {
                while (!condition() && Time.realtimeSinceStartup < end) yield return null;
            }
            finally
            {
                if (timeScale > 0f) Time.timeScale = prev;
            }
        }

        /// <summary>Game seconds (Time.time) at <paramref name="timeScale"/>, failing after <paramref name="realTimeout"/> real seconds.</summary>
        public static IEnumerator GameSeconds(ScenarioContext s, float seconds, float realTimeout, float timeScale = 3f)
        {
            float until = Time.time + seconds;
            yield return s.WaitUntil(() => Time.time >= until, realTimeout, seconds + " s of game time", timeScale);
        }

        /// <summary>Orbit shot of a crewman's body, only when the body exists (orbit fails on a missing target).</summary>
        public static IEnumerator ShowCrew(ScenarioContext s, Crewman c, string name)
        {
            if (c == null || s.Body(c) == null) yield break;
            yield return s.Orbit(ScenarioContext.BodyName(c), new { name = name, distance = 3f, elevation = 25f, targetOffset = new Vector3(0f, 0.9f, 0f) });
        }

        public static bool IsLanternLit(ShipItemLight light) =>
            // Same test as CrewLanternService.IsLanternLit (internal).
            light && light.amount >= 0.5f && light.health > 0f;

        /// <summary>The port trader nearest <paramref name="from"/>.</summary>
        public static PortDude NearestPortDude(Vector3 from, out float distance)
        {
            PortDude best = null;
            distance = float.MaxValue;
            if (Port.ports == null) return null;
            foreach (Port port in Port.ports)
            {
                if (!port) continue;
                PortDude dude = port.GetDude();
                if (!dude) continue;
                float d = Vector3.Distance(from, dude.transform.position);
                if (d < distance) { distance = d; best = dude; }
            }
            return best;
        }

        /// <summary>
        /// A prefab-directory index for a trade-good crate (Good + ShipItemCrate with a good index), preferring goods
        /// with no reputation requirement. -1 when none.
        /// </summary>
        public static int FindTradeCratePrefab()
        {
            GameObject[] dir = PrefabsDirectory.instance ? PrefabsDirectory.instance.directory : null;
            if (dir == null) return -1;
            int fallback = -1;
            for (int i = 1; i < dir.Length; i++)
            {
                GameObject p = dir[i];
                if (!p || !p.GetComponent<ShipItemCrate>()) continue;
                Good good = p.GetComponent<Good>();
                SaveablePrefab sp = p.GetComponent<SaveablePrefab>();
                if (!good || !sp || PrefabsDirectory.ItemToGoodIndex(sp.prefabIndex) <= 0) continue;
                if (good.requiredRepLevel <= 0) return i;
                if (fallback < 0) fallback = i;
            }
            return fallback;
        }

        /// <summary>The instance of prefab <paramref name="prefabIndex"/> nearest <paramref name="near"/> (a spawnItem result).</summary>
        public static ShipItem FindSpawned(int prefabIndex, Vector3 near, float maxDistance)
        {
            return UnityEngine.Object.FindObjectsOfType<ShipItem>()
                .Where(x => x && x.GetComponent<SaveablePrefab>() && x.GetComponent<SaveablePrefab>().prefabIndex == prefabIndex
                            && Vector3.Distance(x.transform.position, near) <= maxDistance)
                .OrderBy(x => Vector3.Distance(x.transform.position, near))
                .FirstOrDefault();
        }

        /// <summary>Requested spawn position from the last spawnItem result.</summary>
        public static Vector3 SpawnPosition(ScenarioContext s)
        {
            var d = s.Last as Dictionary<string, object>;
            return d != null && d.TryGetValue("position", out object p) && p is Vector3 v ? v : Vector3.zero;
        }
    }

    [Scenario("tasks.trim", "at_sea_crewed", Tags = "tasks,sails")]
    public sealed class TrimScenario : Scenario
    {
        public override string Description => "At sea in a beam wind with the sheet hard in, a Trim order on a sheet-trimmed sail (CrewWindow's Trim button: AddTrimRequest) is taken by a deckhand, who moves the sheet at most 20% to the length the trim solver predicts; the sail then cools down for 30 s. With Breathing Lateens a lateen's trim plans the sheet, yard pitch and sheet ease and hands each move to the board as an order of its own; those are followed to their targets.";
        public override float TimeoutSec => 420f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var frozen = WorldControl.FrozenWind;
            try
            {
                yield return Trim(s);
            }
            finally
            {
                WorldControl.FrozenWind = frozen;
            }
        }

        private static IEnumerator Trim(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("deckhands awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 2);

            s.Step("choose the sail");
            var sails = mgr.AllSails.OfType<SimpleSail>()
                .Where(x => x.getRealSail() != null && x.getHalyardWinch() != null && x.getSheetWinch() != null && x.getSheetWinch().rope != null)
                .ToList();
            s.Note("simpleSails", sails.Select(x => x.getDefaultIdentifier()).ToList());
            s.Require(sails.Count > 0, "the vessel has a sheet-trimmed (SimpleSail) sail with halyard and sheet winches");
            SimpleSail sail = sails.FirstOrDefault(x => x.getDefaultIdentifier().IndexOf("main", StringComparison.OrdinalIgnoreCase) >= 0) ?? sails[0];
            GPButtonRopeWinch sheet = sail.getSheetWinch();
            s.Note("sail", sail.getDefaultIdentifier());

            // The trim reads the sail's force, so the sail has to be up. The fixture has the sails furled.
            s.Step("raise " + sail.getSailName());
            var halyard = new WinchTarget(sail.getHalyardWinch(), 1f);
            var raise = new SailWorkTask(sail, "Halyard raise", halyard);
            mgr.AddWorkRequest(raise);
            if (mgr.SailWorkTasks.Contains(raise))
                yield return s.WaitUntil(() => raise.Status == CrewTaskStatus.Finished || !mgr.SailWorkTasks.Contains(raise), 120f, "sail raised", timeScale: 3f);
            s.Check(halyard.IsAtTarget(), "halyard raised (length " + halyard.Winch.rope.currentLength.ToString("F3") + ")");
            yield return TaskKit.GameSeconds(s, 6f, 20f); // let the sail fill

            // A beam wind and the sheet hard in: out of trim, so the trim has a rope to move.
            s.Step("beam wind, sheet hard in");
            const float hardIn = 0f;
            WorldControl.FrozenWind = Vector3.ProjectOnPlane(TaskKit.ActiveTopBoat().right, Vector3.up).normalized * 8f;
            var spoil = new SailWorkTask(sail, "Sheet", new WinchTarget(sheet, hardIn));
            mgr.AddWorkRequest(spoil);
            if (mgr.SailWorkTasks.Contains(spoil))
                yield return s.WaitUntil(() => spoil.Status == CrewTaskStatus.Finished, 120f, "sheet out of trim", timeScale: 3f);
            s.Near(hardIn, sheet.rope.currentLength, WinchTarget.TargetTolerance, "sheet hard in");
            yield return TaskKit.GameSeconds(s, 6f, 20f);

            s.Step("order a trim");
            float startLength = sheet.rope.currentLength;
            var trim = new TrimTask(sail);
            mgr.AddTrimRequest(trim);
            // With Breathing Lateens the order becomes a LateenTrimTask of its own.
            CrewTask active = (CrewTask)mgr.TrimTasks.FirstOrDefault(r => r.Sail == sail && r.Status != CrewTaskStatus.Finished)
                ?? mgr.LateenTrimTasks.FirstOrDefault(r => r.Sail == sail && r.Status != CrewTaskStatus.Finished);
            s.Require(active != null, "AddTrimRequest queued a trim for " + sail.getDefaultIdentifier()
                                      + (active == null && mgr.HasPendingRequestForWinch(sheet) ? " (another order holds the sheet)" : ""));
            var lateen = active as LateenTrimTask;
            s.Note("trimTask", active.GetType().Name);
            if (lateen == null && !ReferenceEquals(active, trim)) s.Note("trimQueuedElsewhere", "an existing trim for the sail was already queued; following it");

            yield return s.WaitUntil(() => active.Assigned.Count > 0, 30f, "trim assigned", timeScale: 3f);
            var hand = (Crewman)active.Assigned[0];
            s.Note("deckhand", hand.Name);
            s.Check(hand.Role == ShipRole.Deckhand, "trim went to a deckhand (" + hand.Role + ")");
            s.Check(ReferenceEquals(hand.CurrentTask, active) || active.Status == CrewTaskStatus.Finished, "the deckhand's current task is the trim");

            yield return s.WaitUntil(() => active.Status == CrewTaskStatus.Working || active.Status == CrewTaskStatus.Finished,
                60f, "trim positioning finished", timeScale: 3f);
            yield return s.WaitUntil(() => active.Status == CrewTaskStatus.Finished, 240f, "trim complete", timeScale: 3f);

            // Read at once: a lateen's moves go to the board as its trim completes.
            var handedOff = lateen == null ? new List<CrewTask>() : mgr.Tasks.Tasks
                .Where(t => t.Status != CrewTaskStatus.Finished
                            && ((t is SailWorkTask w && w.Sail == sail) || (t is LateenSetTask l && l.Sail == sail)))
                .ToList();
            s.Check(active.Result.HasValue && active.Result.Value.Outcome == CrewTaskOutcome.Completed, "the trim completed");
            s.Check(mgr.TrimCooldownRemaining(sail) > 0f, "the sail is cooling down");
            var again = new TrimTask(sail);
            mgr.AddTrimRequest(again);
            s.Check(!mgr.TrimTasks.Contains(again) && !mgr.LateenTrimTasks.Any(t => t != lateen && t.Sail == sail && t.Status != CrewTaskStatus.Finished),
                "a second trim during the cooldown is refused");

            if (lateen != null)
                yield return FollowLateen(s, sail, lateen.Plan, handedOff);
            else
            {
                s.Step("sheet at the planned length");
                var plan = ((TrimTask)active).Plan;
                s.Require(plan != null, "the trim made a plan");
                s.Note("plan", plan.ToString());
                s.Note("sheetStart", startLength);
                s.Note("sheetFinal", sheet.rope.currentLength);
                if (plan.Valid)
                {
                    s.Check(plan.HasMove, "the plan moves the sheet");
                    s.Check(Mathf.Abs(plan.Target[0] - plan.Current[0]) <= SailTrimSolver.MaxSheetMove + 1e-3f, "the plan moves the sheet at most 20%");
                    s.Check(plan.TargetScore >= plan.CurrentScore - 1e-3f, "the plan is no worse than where the sheet was");
                    s.Near(plan.Target[0], sheet.rope.currentLength, WinchTarget.FinishTolerance * 2f, "sheet length at the planned length");
                }
            }
            yield return s.Seconds(1.5f);
            s.Check(!mgr.Tasks.Tasks.Contains(active), "finished trim pruned from the board");
            s.Check(!ReferenceEquals(hand.CurrentTask, active), "deckhand released");
            s.Check(!mgr.crewWinchInstructions.ContainsKey(sheet), "sheet winch released (no crew winch instruction left)");
            yield return s.Screenshot("trimmed", new { target = TaskKit.BoatTarget(), distance = 45, elevation = 20, azimuth = 210 });

            s.Step("cleanup: reef");
            var reefTarget = new WinchTarget(sail.getHalyardWinch(), 0f);
            var reef = new SailWorkTask(sail, "Halyard reef", reefTarget);
            mgr.AddWorkRequest(reef);
            if (mgr.SailWorkTasks.Contains(reef))
                yield return TaskKit.WaitQuiet(() => reef.Status == CrewTaskStatus.Finished || !mgr.SailWorkTasks.Contains(reef), 120f, 3f);
            s.Note("reefed", reefTarget.IsAtTarget());
        }

        // The orders a Breathing Lateens trim leaves on the board, worked to the settings it planned.
        private static IEnumerator FollowLateen(ScenarioContext s, SimpleSail sail, LateenTrimPlan plan, List<CrewTask> orders)
        {
            s.Step("the lateen's settings as planned");
            s.Require(plan != null && plan.Valid, "the trim made a valid plan (" + plan + ")");
            s.Note("plan", plan.ToString());
            s.Note("handedOff", orders.Select(o => o.Label).ToList());
            int moves = 0;
            for (int i = 0; i < 3; i++)
            {
                if (plan.Moves(i)) moves++;
                s.Check(Mathf.Abs(plan.Target[i] - plan.Current[i]) <= SailTrimSolver.MaxSheetMove + 1e-3f, "the plan moves the " + LateenTrimPlan.DimensionNames[i] + " at most 20%");
            }
            s.Check(plan.IdealScore >= plan.CurrentScore - 1e-3f, "the plan leads to nothing worse than where the sail was");
            s.Check(plan.Moves(LateenTrimPlan.Sheet), "the plan moves the sheet");
            s.Check(orders.Count == moves, "one order for each setting to move (" + orders.Count + " of " + moves + ")");

            yield return s.WaitUntil(() => orders.All(o => o.Status == CrewTaskStatus.Finished), 180f, "the trim's orders worked", timeScale: 3f);
            foreach (var o in orders)
                s.Check(o.Result.HasValue && o.Result.Value.Outcome == CrewTaskOutcome.Completed, o.Label + " completed");

            object trim = TaskKit.Internal("BreathingLateens", "Get", sail.getRealSail());
            var now = new[] { sail.getSheetWinch().rope.currentLength, Convert.ToSingle(H.Get(trim, "YardPitch")), Convert.ToSingle(H.Get(trim, "SheetEase")) };
            s.Note("settings", now);
            for (int i = 0; i < 3; i++)
                if (plan.Moves(i))
                    s.Near(plan.Target[i], now[i], WinchTarget.FinishTolerance * 2f, LateenTrimPlan.DimensionNames[i] + " as planned");
        }
    }

    [Scenario("tasks.winch_asleep", "at_sea_crewed", Tags = "tasks,sails")]
    public sealed class WinchAsleepScenario : Scenario
    {
        public override string Description => "At the speed and step the game runs at while the Captain sleeps (16x, low frame rate), an ordered sheet is eased and hauled to its target and never moves away from it (a winch used to turn past half a turn a frame and go the other way).";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("deckhands awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);
            var sail = mgr.AllSails.OfType<SimpleSail>().FirstOrDefault(x => x.getSheetWinch() != null && x.getSheetWinch().rope != null);
            s.Require(sail != null, "the vessel has a sail with one sheet");
            GPButtonRopeWinch sheet = sail.getSheetWinch();
            s.Note("sail", sail.getDefaultIdentifier());

            float scale = Time.timeScale, step = Time.fixedDeltaTime;
            int vSync = QualitySettings.vSyncCount, rate = Application.targetFrameRate;
            try
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = 20;
                foreach (float target in new[] { 0.1f, 0.6f, 0.1f })
                {
                    s.Step("sheet to " + target.ToString("P0") + " at 16x");
                    var order = new SailWorkTask(sail, "Sheet", new WinchTarget(sheet, target));
                    mgr.AddWorkRequest(order);
                    if (!mgr.SailWorkTasks.Contains(order))
                    {
                        s.Check(Mathf.Abs(sheet.rope.currentLength - target) <= WinchTarget.TargetTolerance, "not queued: already there");
                        continue;
                    }
                    // The strongest hand there is: they turned it furthest past the half turn.
                    yield return s.WaitUntil(() => order.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Working, 60f, "deckhand at the winch", timeScale: 3f);
                    order.Targets[0].MaxPower = 35f;

                    Time.fixedDeltaTime = step * 10f;
                    Time.timeScale = 16f;
                    float error = Mathf.Abs(sheet.rope.currentLength - target), worst = 0f, longest = 0f;
                    float end = Time.realtimeSinceStartup + 15f;
                    while (order.Status != SailwindVirtualCrew.Core.CrewTaskStatus.Finished && Time.realtimeSinceStartup < end)
                    {
                        yield return null;
                        float now = Mathf.Abs(sheet.rope.currentLength - target);
                        worst = Mathf.Max(worst, now - error);
                        longest = Mathf.Max(longest, Time.deltaTime);
                        error = now;
                    }
                    Time.timeScale = scale;
                    Time.fixedDeltaTime = step;

                    s.Note("longestFrameGameSeconds", longest);
                    s.Check(order.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished, "the order finishes while time is sped up");
                    s.Near(target, sheet.rope.currentLength, WinchTarget.FinishTolerance * 2f, "sheet at its target");
                    s.Check(worst <= WinchTarget.TargetTolerance, "the sheet never runs away from its target (worst frame " + worst.ToString("F3") + ")");
                }
            }
            finally
            {
                Time.timeScale = scale;
                Time.fixedDeltaTime = step;
                QualitySettings.vSyncCount = vSync;
                Application.targetFrameRate = rate;
            }
        }
    }

    [Scenario("tasks.bail", "goldrock_dhow_crewed", Tags = "tasks,maintenance")]
    public sealed class BailScenario : Scenario
    {
        public override string Description => "With water in the bilge, a Bail order (the Quartermaster window's Bail Until Empty, a BailTask on the task board) is taken by a deckhand who scoops it down to 5%; a second order cancels cleanly.";
        public override float TimeoutSec => 360f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("deckhands awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);

            BoatDamage bd = TaskKit.CurrentBoatDamage();
            s.Require(bd != null, "the active boat has BoatDamage");
            s.Require(bd.waterUnitsCapacity > 0f, "the boat has a bilge capacity (" + bd.waterUnitsCapacity + ")");
            foreach (var stale in mgr.Tasks.OfType<SailwindVirtualCrew.BailTask>().ToList()) mgr.Tasks.Cancel(stale, "scenario setup");

            float origLevel = bd.waterLevel;
            float origDrain = bd.waterDrainRate;
            s.Note("waterLevelAtStart", origLevel);
            s.Note("waterUnitsCapacity", bd.waterUnitsCapacity);
            try
            {
                // The game drains a sound hull on its own; stop that so only the crew move the water.
                bd.waterDrainRate = 0f;

                // Tool choice as the window makes it: a bucket per bucket aboard, then mugs.
                int buckets = 0;
                try { buckets = ((int[])TaskKit.Internal("LocatorUtils", "findItemCounts", (object)new[] { "bucket" }))[0]; }
                catch (Exception e) { s.Note("bucketCountError", e.Message); }
                int bucketUsers = mgr.Tasks.OfType<SailwindVirtualCrew.BailTask>().Count(b => b.UnitsPerScoop >= 10f);
                float units = bucketUsers < buckets ? 10f : 3f;
                float removal = units / bd.waterUnitsCapacity;
                s.Note("buckets", buckets);
                s.Note("unitsPerScoop", units);

                // About three scoops of water, kept under the quartermaster's two-deckhand threshold.
                float ceiling = Mathf.Max(0.08f, Mathf.Min(0.4f, mgr.MaintenanceBailTwoDeckhandsThresholdPercent / 100f - 0.02f));
                float level = Mathf.Clamp(0.05f + removal * 2.5f, 0.08f, ceiling);
                bd.waterLevel = level;
                s.Note("waterLevelSet", level);

                s.Step("order bailing");
                var req = mgr.Tasks.Submit(new SailwindVirtualCrew.BailTask(bd, units));
                s.Require(mgr.Tasks.Tasks.Contains(req), "bail task on the board");
                yield return s.WaitUntil(() => req.AssignedCrewman != null, 30f, "bail assigned", timeScale: 3f);
                Crewman hand = req.AssignedCrewman;
                s.Note("deckhand", hand.Name);
                s.Check(hand.Role == ShipRole.Deckhand, "bail went to a deckhand (" + hand.Role + ")");
                s.Check(req.Status == CrewTaskStatus.Working || req.Status == CrewTaskStatus.Finished, "bail at work (" + req.Status + ")");
                s.Check(ReferenceEquals(hand.CurrentTask, req) || req.Status == CrewTaskStatus.Finished, "the deckhand's current task is the bail");

                s.Step("first scoop");
                float before = bd.waterLevel;
                yield return s.WaitUntil(() => bd.waterLevel < before - removal * 0.5f || req.Status == CrewTaskStatus.Finished,
                    60f, "a scoop lowers the water", timeScale: 3f);
                s.Note("afterFirstScoop", bd.waterLevel);
                yield return TaskKit.ShowCrew(s, hand, "bailer");

                s.Step("bail to empty");
                yield return s.WaitUntil(() => req.Status == CrewTaskStatus.Finished, 150f, "bailed down to 5%", timeScale: 3f);
                s.Check(bd.waterLevel <= 0.0501f, "water at or under 5% (" + bd.waterLevel.ToString("F3") + ")");
                s.Equal("Completed", req.Result.Value.Outcome.ToString(), "bail result");
                yield return s.Seconds(1.5f); // the board prunes finished tasks on its 1 s tick
                s.Check(!mgr.Tasks.Tasks.Contains(req), "completed bail pruned from the board");
                s.Check(!ReferenceEquals(hand.CurrentTask, req), "deckhand released");
                s.Note("otherBailTasks", mgr.Tasks.OfType<SailwindVirtualCrew.BailTask>().Count());

                s.Step("cancel a second bail mid-task");
                bd.waterLevel = Mathf.Min(ceiling, 0.2f);
                var second = mgr.Tasks.Submit(new SailwindVirtualCrew.BailTask(bd, units));
                yield return s.WaitUntil(() => second.AssignedCrewman != null, 30f, "second bail assigned", timeScale: 3f);
                Crewman hand2 = second.AssignedCrewman;
                mgr.Tasks.Cancel(second, "scenario");
                s.Equal("Cancelled", second.Result.HasValue ? second.Result.Value.Outcome.ToString() : "(none)", "cancelled bail result");
                s.Check(!ReferenceEquals(hand2.CurrentTask, second), "cancelled bail released its deckhand");
                yield return s.Seconds(2f);
                s.Check(!ReferenceEquals(hand2.CurrentTask, second), "still released after a tick");
            }
            finally
            {
                foreach (var b in mgr.Tasks.OfType<SailwindVirtualCrew.BailTask>().ToList()) mgr.Tasks.Cancel(b, "scenario cleanup");
                bd.waterLevel = origLevel;
                bd.waterDrainRate = origDrain;
            }
        }
    }

    // Needs a fixture whose crewed boat has a dirt surface: the large dhow has none (SaveableObject.GetCleanable() is null,
    // which the game treats as "nothing to clean"). The small dhow in the same harbour has one.
    [Scenario("tasks.swab", "goldrock_dhow_crewed", Tags = "needs-fixture,maintenance")]
    public sealed class SwabScenario : Scenario
    {
        public override string Description => "On a dirty deck, a Swab Decks order (a SwabDecksTask on the task board) is taken by a deckhand who cleans it below 1%. The deck's dirt is set to 3% for a short run and restored afterwards.";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("deckhands awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);

            CleanableObject cleanable = SwabDecksTask.GetCurrentShipCleanable();
            s.Require(cleanable != null, "the active boat has a CleanableObject");
            var tex = cleanable.GetCurrentDirtTex() as Texture2D;
            s.Require(tex != null, "the deck's dirt texture is a Texture2D");
            Color[] original = null;
            try { original = tex.GetPixels(); }
            catch (UnityException e) { s.Note("dirtTextureError", e.Message); }
            s.Require(original != null && original.Length > 0, "the dirt texture is readable");
            s.Note("dirtinessAtStart", SwabDecksTask.GetDirtiness(cleanable));
            foreach (var stale in mgr.Tasks.OfType<SwabDecksTask>().ToList()) mgr.Tasks.Cancel(stale, "scenario setup");

            try
            {
                // Each five-second cycle takes 1% off; 3% keeps the run short whatever the save's deck looked like.
                SetDirtiness(tex, original, 0.03f);
                float dirt = SwabDecksTask.GetDirtiness(cleanable);
                s.Near(0.03f, dirt, 0.006f, "deck dirt set for a short swab");

                s.Step("order swabbing");
                var req = mgr.Tasks.Submit(new SwabDecksTask(cleanable));
                s.Require(mgr.Tasks.Tasks.Contains(req), "swab task on the board (capacity " + mgr.SwabDecksRequestCapacity + ")");
                yield return s.WaitUntil(() => req.AssignedCrewman != null, 30f, "swab assigned", timeScale: 3f);
                Crewman hand = req.AssignedCrewman;
                s.Note("deckhand", hand.Name);
                s.Check(hand.Role == ShipRole.Deckhand, "swab went to a deckhand (" + hand.Role + ")");
                s.Check(ReferenceEquals(hand.CurrentTask, req) || req.Status == CrewTaskStatus.Finished, "the deckhand's current task is the swab");
                yield return TaskKit.GameSeconds(s, 6f, 20f);
                yield return TaskKit.ShowCrew(s, hand, "swabber");

                s.Step("swab until clean");
                yield return s.WaitUntil(() => req.Status == CrewTaskStatus.Finished, 150f, "deck swabbed below 1%", timeScale: 3f);
                float after = SwabDecksTask.GetDirtiness(cleanable);
                s.Note("dirtinessAfter", after);
                s.Check(after < 0.01f, "deck under 1% dirt (" + after.ToString("F4") + ")");
                s.Equal("Completed", req.Result.Value.Outcome.ToString(), "swab result");
                s.Check(!ReferenceEquals(hand.CurrentTask, req), "deckhand released");
            }
            finally
            {
                foreach (var r in mgr.Tasks.OfType<SwabDecksTask>().ToList()) mgr.Tasks.Cancel(r, "scenario cleanup");
                tex.SetPixels(original);
                tex.Apply();
            }
        }

        /// <summary>Scale the dirt (pixel alpha) so its mean is <paramref name="target"/>.</summary>
        private static void SetDirtiness(Texture2D tex, Color[] original, float target)
        {
            var px = (Color[])original.Clone();
            float total = 0f;
            for (int i = 0; i < px.Length; i++) total += px[i].a;
            float mean = total / px.Length;
            if (mean > 0.0005f)
            {
                float factor = target / mean;
                for (int i = 0; i < px.Length; i++) px[i].a = Mathf.Clamp01(px[i].a * factor);
            }
            else
            {
                for (int i = 0; i < px.Length; i++) px[i].a = target;
            }
            tex.SetPixels(px);
            tex.Apply();
        }
    }

    [Scenario("tasks.lanterns", "at_sea_crewed", Tags = "tasks,maintenance")]
    public sealed class LanternScenario : Scenario
    {
        public override string Description => "Light Lanterns then Extinguish Lanterns (the lanterns.light / lanterns.extinguish commands: one board task per lantern) are each carried out by deckhands and leave every lantern in the ordered state. Quartermaster lantern automation is paused for the run.";
        public override float TimeoutSec => 360f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("deckhands awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 2);

            bool prevAuto = mgr.MaintenanceLanternAutoEnabled;
            mgr.SetMaintenanceLanternAutoEnabled(false);
            try
            {
                s.Step("lanterns aboard");
                var lanterns = ((IEnumerable)TaskKit.Internal("CrewLanternService", "FindCurrentVesselLanterns")).Cast<ShipItemLight>().ToList();
                s.Note("lanterns", lanterns.Select(l => l.name + (TaskKit.IsLanternLit(l) ? " lit" : " unlit") + " health=" + l.health.ToString("F1")).ToList());
                s.Require(lanterns.Count > 0, "the vessel has serviceable lanterns");

                // An empty lantern can't be lit (LanternTask.IsDone); refuel the empty ones as a player would.
                int refuelled = 0;
                foreach (ShipItemLight l in lanterns.Where(x => x.health <= 0f))
                {
                    float initial = Convert.ToSingle(H.Get(l, "initialHealth"));
                    if (initial > 0f) { l.health = initial; refuelled++; }
                }
                s.Note("refuelled", refuelled);
                foreach (var stale in mgr.Tasks.OfType<SailwindVirtualCrew.LanternTask>().ToList()) mgr.Tasks.Cancel(stale, "scenario setup");

                // Light then extinguish, unless everything is already lit (then the reverse, ending where it started).
                bool[] order = lanterns.All(TaskKit.IsLanternLit) ? new[] { false, true } : new[] { true, false };
                foreach (bool light in order)
                {
                    string label = light ? "light" : "extinguish";
                    s.Step(label + " lanterns");
                    bool ok = (bool)TaskKit.Internal("CrewCommands", "Lanterns", CommandSource.Harness, light);
                    var reqs = mgr.Tasks.OfType<SailwindVirtualCrew.LanternTask>().ToList();
                    s.Note(label + "Queued", reqs.Count);
                    s.Require(ok && reqs.Count > 0, label + " tasks queued");

                    yield return s.WaitUntil(() => reqs.All(r => r.Status == CrewTaskStatus.Finished), 150f, "all " + label + " tasks finished", timeScale: 3f);
                    foreach (var r in reqs)
                    {
                        s.Check(r.Result.HasValue && r.Result.Value.Outcome == CrewTaskOutcome.Completed, label + " " + r.LanternName + " completed (" + r.Result + ")");
                        s.Check(r.Assigned.Count > 0, label + " " + r.LanternName + " was carried out by a crewman (not finished unassigned)");
                        s.Check(r.Lantern && TaskKit.IsLanternLit(r.Lantern) == light, r.LanternName + " is " + (light ? "lit" : "out"));
                        s.Check(r.AssignedCrewman == null || !ReferenceEquals(r.AssignedCrewman.CurrentTask, r), r.LanternName + ": crewman released");
                    }
                    yield return s.WaitUntil(() => !mgr.Tasks.Tasks.Any(r => reqs.Contains(r)), 5f, "finished lantern tasks pruned from the board");
                    s.Note(label + "By", reqs.Where(r => r.AssignedCrewman != null).Select(r => r.LanternName + ": " + r.AssignedCrewman.Name).ToList());
                    if (light)
                        yield return s.Screenshot("lit", new { target = TaskKit.BoatTarget(), distance = 30, elevation = 25, azimuth = 150 });
                }
            }
            finally
            {
                foreach (var r in mgr.Tasks.OfType<SailwindVirtualCrew.LanternTask>().ToList()) mgr.Tasks.Cancel(r, "scenario cleanup");
                mgr.SetMaintenanceLanternAutoEnabled(prevAuto);
            }
        }
    }

    [Scenario("tasks.lantern_refill", "at_sea_crewed", Tags = "tasks,maintenance,board")]
    public sealed class LanternRefillScenario : Scenario
    {
        public override string Description => "A lantern almost out of fuel: the refill scan puts a LanternRefillTask on the board, a quartermaster (in the same assignment pass as the deckhands) fetches fuel, carries it over and loads it. A second refill cancelled while the fuel is in hand puts the fuel back where it came from.";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("quartermaster awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Quartermaster, 1);

            bool prevAuto = mgr.MaintenanceLanternAutoEnabled, prevRefill = mgr.MaintenanceLanternRefillEnabled;
            mgr.SetMaintenanceLanternAutoEnabled(false);
            mgr.SetMaintenanceLanternRefillEnabled(false); // only the scans this scenario forces
            var drained = new Dictionary<ShipItemLight, float>();
            try
            {
                var lanterns = ((IEnumerable)TaskKit.Internal("CrewLanternService", "FindCurrentVesselLanterns")).Cast<ShipItemLight>().ToList();
                var withFuel = lanterns.Where(l => TaskKit.Internal("CrewLanternService", "FindFuelFor", l, null) != null).ToList();
                s.Note("lanterns", lanterns.Count);
                s.Note("lanternsWithFuelAboard", withFuel.Count);
                s.Require(withFuel.Count > 0, "a lantern with matching fuel aboard");

                foreach (var t in mgr.Tasks.OfType<SailwindVirtualCrew.LanternRefillTask>().ToList()) mgr.Tasks.Cancel(t, "scenario setup");
                ShipItemLight lantern = withFuel[0];
                float initial = Convert.ToSingle(H.Get(lantern, "initialHealth"));
                drained[lantern] = lantern.health;

                s.Step("refill");
                lantern.health = initial * 0.05f;
                int queued = (int)TaskKit.Internal("CrewCommands", "ScanLanternRefills", CommandSource.Harness);
                s.Note("queued", queued);
                var task = mgr.Tasks.OfType<SailwindVirtualCrew.LanternRefillTask>().FirstOrDefault(t => t.Lantern == lantern);
                s.Require(task != null, "a refill task for " + lantern.name);
                var fuel = task.Fuel;
                s.Note("fuel", fuel ? fuel.name : null);
                yield return s.WaitUntil(() => task.Status == CrewTaskStatus.Finished, 120f, "refill finished", timeScale: 3f);
                s.Note("result", task.Result?.ToString());
                s.Check(task.Result.HasValue && task.Result.Value.Outcome == CrewTaskOutcome.Completed, "refill completed");
                s.Check(task.Assigned.Count == 1 && ((Crewman)task.Assigned[0]).Role == ShipRole.Quartermaster, "done by a quartermaster");
                s.Check(lantern.health > initial * 0.15f, "the lantern has fuel (" + lantern.health.ToString("F1") + " of " + initial.ToString("F1") + ")");
                s.Check(!ReferenceEquals(((Crewman)task.Assigned[0]).CurrentTask, task), "quartermaster released");

                s.Step("cancel with the fuel in hand");
                var second = withFuel.FirstOrDefault(l => TaskKit.Internal("CrewLanternService", "FindFuelFor", l, null) != null);
                if (second == null)
                {
                    s.Note("cancelCase", "skipped: no more fuel aboard");
                    yield break;
                }
                if (!drained.ContainsKey(second)) drained[second] = second.health;
                second.health = Convert.ToSingle(H.Get(second, "initialHealth")) * 0.05f;
                TaskKit.Internal("CrewCommands", "ScanLanternRefills", CommandSource.Harness);
                var carry = mgr.Tasks.OfType<SailwindVirtualCrew.LanternRefillTask>().FirstOrDefault(t => t.Lantern == second);
                s.Require(carry != null, "a second refill task");
                var carriedFuel = carry.Fuel;
                var crate = TaskKit.Internal("CrewLanternService", "FindContainingCrate", carriedFuel) as CrateInventory;
                Vector3 fuelLocal = TaskKit.ActiveTopBoat().InverseTransformPoint(carriedFuel.transform.position);
                s.Note("fuelOrigin", crate ? "crate " + crate.name : "deck");
                yield return s.WaitUntil(() => carry.StatusText == "carrying fuel" || carry.Status == CrewTaskStatus.Finished, 90f, "fuel picked up");
                s.Require(carry.Status != CrewTaskStatus.Finished, "still carrying when cancelled (" + carry.Result + ")");
                // Load happens on the next one-second tick after arriving, so cancel at once.
                CrewCommandsCancel(carry);
                yield return s.WaitUntil(() => carry.Status == CrewTaskStatus.Finished, 10f, "cancelled refill finished");
                s.Check(carry.Result.HasValue && carry.Result.Value.Outcome == CrewTaskOutcome.Cancelled, "cancelled (" + carry.Result + ")");
                if (crate)
                    s.Check(crate.containedItems != null && crate.containedItems.Contains(carriedFuel), "the fuel is back in its crate");
                else
                    s.Check(Vector3.Distance(TaskKit.ActiveTopBoat().InverseTransformPoint(carriedFuel.transform.position), fuelLocal) < 0.5f, "the fuel is back where it was");
            }
            finally
            {
                foreach (var t in mgr.Tasks.OfType<SailwindVirtualCrew.LanternRefillTask>().ToList()) mgr.Tasks.Cancel(t, "scenario cleanup");
                foreach (var kv in drained) if (kv.Key) kv.Key.health = Math.Max(kv.Key.health, kv.Value);
                mgr.SetMaintenanceLanternAutoEnabled(prevAuto);
                mgr.SetMaintenanceLanternRefillEnabled(prevRefill);
            }
        }

        private static void CrewCommandsCancel(CrewTask task) =>
            TaskKit.Internal("CrewCommands", "CancelTask", CommandSource.Harness, task);
    }

    [Scenario("tasks.mooring", "goldrock_dhow_moored", Tags = "tasks,mooring")]
    public sealed class MooringScenario : Scenario
    {
        public override string Description => "Docked at Gold Rock: the CrewWindow mooring button for a moored side (the mooring.cast_off / mooring.tie commands: one board task per line) has deckhands cast off that side's lines, and pressing it again ties them back on.";
        public override float TimeoutSec => 480f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("deckhands awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 2);
            foreach (var stale in mgr.MooringTasks.ToList()) mgr.Tasks.Cancel(stale, "scenario setup");
            yield return s.Seconds(1f);

            s.Step("a moored side");
            bool port = mgr.CanAddUnmooringRequest(MooringSide.Port);
            bool starboard = mgr.CanAddUnmooringRequest(MooringSide.Starboard);
            s.Note("mooredPort", port);
            s.Note("mooredStarboard", starboard);
            s.Require(port || starboard, "a side with moored lines (the fixture docks the dhow at Gold Rock)");
            MooringSide side = port ? MooringSide.Port : MooringSide.Starboard;
            s.Note("side", side.ToString());

            foreach (MooringRequestKind kind in new[] { MooringRequestKind.Unmoor, MooringRequestKind.Moor })
            {
                string label = kind == MooringRequestKind.Unmoor ? "unmoor" : "moor";
                s.Step(label + " " + side);
                bool accepted = (bool)TaskKit.Internal("CrewCommands", "Moor", CommandSource.Harness, side);
                s.Check(accepted, label + " command accepted");
                var reqs = mgr.MooringTasks.Where(r => r.Side == side).ToList();
                s.Note(label + "Queued", reqs.Select(r => r.CommandName).ToList());
                s.Require(reqs.Count > 0, label + " requests queued for " + side);
                s.Check(reqs.All(r => r.Kind == kind), "the button chose " + label + " (" + string.Join(", ", reqs.Select(r => r.Kind.ToString()).ToArray()) + ")");

                yield return s.WaitUntil(() => reqs.All(r => r.AssignedCrewman != null || r.Status == CrewTaskStatus.Finished), 60f, label + " requests assigned", timeScale: 3f);
                s.Note(label + "By", reqs.Where(r => r.AssignedCrewman != null).Select(r => r.AssignedCrewman.Name).Distinct().ToList());
                yield return s.WaitUntil(() => reqs.All(r => r.Status == CrewTaskStatus.Finished), 200f, "all " + label + " requests complete", timeScale: 3f);

                foreach (var r in reqs)
                {
                    s.Check(r.Result.HasValue && r.Result.Value.Outcome == CrewTaskOutcome.Completed, r.CommandName + " completed (" + r.Result + ")");
                    bool moored = r.TargetRope && r.TargetRope.IsMoored();
                    s.Check(r.AssignedCrewman != null, r.CommandName + " was carried out by a crewman");
                    s.Check(moored == (kind == MooringRequestKind.Moor), r.CommandName + ": rope " + (moored ? "moored" : "free"));
                    s.Check(r.AssignedCrewman == null || !ReferenceEquals(r.AssignedCrewman.CurrentTask, r), r.CommandName + ": crewman released");
                }
                yield return s.Seconds(1.5f); // the manager prunes finished requests on its 1 s tick
                s.Check(!mgr.Tasks.Tasks.Any(r => reqs.Contains(r)), "finished mooring tasks pruned from the board");
                if (kind == MooringRequestKind.Unmoor)
                {
                    yield return s.Screenshot("unmoored", new { target = TaskKit.BoatTarget(), distance = 35, elevation = 35, azimuth = 120 });
                    yield return TaskKit.GameSeconds(s, 3f, 10f);
                    s.Require(mgr.CanAddMooringRequest(side), "the " + side + " lines can be moored again (dock cleats in reach)");
                }
            }
            yield return s.Screenshot("moored", new { target = TaskKit.BoatTarget(), distance = 35, elevation = 35, azimuth = 120 });
        }
    }

    [Scenario("tasks.steward_company", "goldrock_dhow_crewed", Tags = "tasks,steward,board", Dirties = true)]
    public sealed class StewardCompanyScenario : Scenario
    {
        public override string Description => "Philosophy (steward.philosophy) starts at once with the freshest steward (TaskBoard.AssignNow), speeds time up while they talk, survives the game's menu (normal speed on return, then fast again; an interruption behind the menu leaves it paused) and restores it when cancelled; then, with the player under 5% energy, the steward tuck-in task carries the player to a bed. Leaves the player in bed (Dirties).";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("a free steward");
            Crewman steward = null;
            yield return s.ReadyCrew(ShipRole.Steward, c => steward = c);
            s.Require(GameState.currentBoat != null, "player aboard");
            bool prevTuck = mgr.StewardTuckInEnabled;
            float prevSleep = PlayerNeeds.sleep;
            float normalScale = Time.timeScale;
            try
            {
                mgr.SetStewardTuckInEnabled(false);

                s.Step("philosophy");
                bool ok = (bool)TaskKit.Internal("CrewCommands", "StewardPhilosophy", CommandSource.Harness);
                var talk = mgr.ActiveStewardPhilosophyTask;
                s.Require(ok && talk != null, "steward.philosophy accepted");
                s.Check(talk.Status != CrewTaskStatus.Open, "started at once, not queued (" + talk.Status + ")");
                s.Check(ReferenceEquals(talk.AssignedCrewman, steward) || talk.AssignedCrewman?.Role == ShipRole.Steward, "a steward took it");
                yield return s.WaitUntil(() => talk.Status == CrewTaskStatus.Working || talk.Status == CrewTaskStatus.Finished, 60f, "steward sat down to talk");
                s.Require(talk.Status == CrewTaskStatus.Working, "talking (" + talk.Result + ")");
                s.Check((bool)TaskKit.Internal("PlayerWaitingState", "IsOwner", talk), "time passes while they talk (PlayerWaitingState owned by the task)");
                float talkScale = Time.timeScale;
                s.Note("timeScaleWhileTalking", talkScale);

                s.Step("menu opened and closed while talking");
                var menu = UnityEngine.Object.FindObjectOfType<StartMenu>();
                s.Require(menu != null, "StartMenu found");
                float talkStep = Time.fixedDeltaTime;
                H.Call(menu, "GameToSettings");
                try
                {
                    s.Near(0f, Time.timeScale, 0.001f, "menu pauses the game");
                    yield return new WaitForSecondsRealtime(1f);
                }
                finally { H.Call(menu, "SettingsToGame"); }
                s.Near(normalScale, Time.timeScale, 0.01f, "the menu gives back normal speed, not the wait's");
                s.Check(Time.fixedDeltaTime < talkStep * 0.5f, "normal physics step after the menu (" + Time.fixedDeltaTime + ")");
                float tilt = 0f;
                yield return s.WaitUntil(() =>
                {
                    tilt = Mathf.Max(tilt, Vector3.Angle(Vector3.up, GameState.currentBoat.up));
                    return Mathf.Approximately(Time.timeScale, talkScale);
                }, 10f, "the talk speeds time up again");
                float watchUntil = Time.realtimeSinceStartup + 4f;
                while (Time.realtimeSinceStartup < watchUntil)
                {
                    tilt = Mathf.Max(tilt, Vector3.Angle(Vector3.up, GameState.currentBoat.up));
                    yield return null;
                }
                s.Check(tilt < 45f, "the boat stays upright after the menu (max tilt " + tilt.ToString("0") + " deg)");

                s.Step("wait interrupted behind the menu");
                H.Call(menu, "GameToSettings");
                try
                {
                    TaskKit.Internal("PlayerWaitingState", "Interrupt", "scenario");
                    s.Near(0f, Time.timeScale, 0.001f, "still paused after the interruption");
                    yield return new WaitForSecondsRealtime(0.5f);
                }
                finally { H.Call(menu, "SettingsToGame"); }
                yield return new WaitForSecondsRealtime(3f);
                s.Near(normalScale, Time.timeScale, 0.01f, "normal speed after the menu closes");
                s.Check(Time.fixedDeltaTime < talkStep * 0.5f, "normal physics step after the interruption");
                yield return s.WaitUntil(() => talk.Status == CrewTaskStatus.Finished, 10f, "the talk ended with the wait");

                s.Step("philosophy again, cancelled");
                ok = (bool)TaskKit.Internal("CrewCommands", "StewardPhilosophy", CommandSource.Harness);
                talk = mgr.ActiveStewardPhilosophyTask;
                s.Require(ok && talk != null, "steward.philosophy accepted again");
                yield return s.WaitUntil(() => talk.Status == CrewTaskStatus.Working || talk.Status == CrewTaskStatus.Finished, 60f, "steward talking again");
                s.Require(talk.Status == CrewTaskStatus.Working, "talking again (" + talk.Result + ")");
                TaskKit.Internal("CrewCommands", "CancelTask", CommandSource.Harness, talk);
                s.Check(talk.Status == CrewTaskStatus.Finished && talk.Result.Value.Outcome == CrewTaskOutcome.Cancelled, "cancelled (" + talk.Result + ")");
                s.Check(!(bool)TaskKit.Internal("PlayerWaitingState", "IsOwner", talk), "waiting ended");
                s.Near(normalScale, Time.timeScale, 0.01f, "time scale restored");
                yield return s.Seconds(1.5f);

                s.Step("tuck-in");
                mgr.SetStewardTuckInEnabled(true);
                PlayerNeeds.sleep = 2f;
                StewardTuckInTask tuck = null;
                yield return TaskKit.WaitQuiet(() => (tuck = mgr.ActiveStewardTuckInTask) != null, 20f);
                if (tuck == null)
                {
                    s.Note("tuckInSkipped", "no tuck-in within 20 s: no free bed aboard?");
                    yield break;
                }
                s.Note("bed", tuck.Bed ? tuck.Bed.name : null);
                s.Check(tuck.AssignedCrewman != null && tuck.AssignedCrewman.Role == ShipRole.Steward, "a steward took the tuck-in");
                yield return s.WaitUntil(() => tuck.IsCarrying || tuck.Status == CrewTaskStatus.Finished, 90f, "the steward picked the player up");
                s.Check(tuck.IsCarrying, "carrying the player (" + tuck.Result + ")");
                yield return s.WaitUntil(() => tuck.Status == CrewTaskStatus.Finished, 120f, "tuck-in finished");
                s.Check(tuck.Result.HasValue && tuck.Result.Value.Outcome == CrewTaskOutcome.Completed, "tuck-in completed (" + tuck.Result + ")");
                yield return s.Seconds(2f);
                s.Check(GameState.inBed || GameState.sleeping, "the player is in bed");
            }
            finally
            {
                mgr.CancelBoardTasks<StewardPhilosophyTask>("scenario cleanup");
                mgr.CancelBoardTasks<StewardTuckInTask>("scenario cleanup");
                mgr.SetStewardTuckInEnabled(prevTuck);
                PlayerNeeds.sleep = Mathf.Max(PlayerNeeds.sleep, prevSleep);
            }
        }
    }

    [Scenario("tasks.steward_cold_pillow", "goldrock_dhow_crewed", Tags = "tasks,steward", Dirties = true)]
    public sealed class StewardColdPillowScenario : Scenario
    {
        public override string Description => "With Cold Pillow on, the player sleeps in a moored ship's bed past the game's 4.5 hour limit and wakes by themselves at full energy. Bumps from loose items are slept through; the ship's own hull and other solid things are not taken for items.";
        public override float TimeoutSec => 420f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            var steward = mgr.Settings.Steward;
            s.Step("a free steward");
            yield return s.ReadyCrew(ShipRole.Steward, c => { });
            bool prevTuck = mgr.StewardTuckInEnabled, prevRouse = steward.RouseEnabled, prevPillow = steward.ColdPillowEnabled;
            float prevSleep = PlayerNeeds.sleep;
            try
            {
                s.Step("to bed");
                mgr.SetStewardRouseEnabled(false);
                steward.ColdPillowEnabled = true;
                mgr.SetStewardTuckInEnabled(true);
                PlayerNeeds.sleep = 2f;
                yield return s.WaitUntil(() => GameState.inBed, 220f, "the steward put the player to bed");
                yield return s.WaitUntil(() => GameState.sleeping && GameState.eyesFullyClosed, 40f, "asleep");
                PlayerNeeds.sleep = 40f;
                PlayerNeeds.sleepDebt = PlayerNeeds.water = PlayerNeeds.food = PlayerNeeds.foodDebt = 100f;
                PlayerNeeds.protein = PlayerNeeds.vitamins = 100f;

                s.Step("bumps from items");
                var item = UnityEngine.Object.FindObjectsOfType<ItemRigidbody>().Select(i => i.GetComponent<Collider>()).FirstOrDefault(c => c);
                s.Require(item != null, "an item with a collider");
                s.Check((bool)TaskKit.Internal("ColdPillowBumpPatches", "SleptThrough", item), "an item's bump is slept through");
                var hull = GameState.currentBoat.parent.GetComponentsInChildren<Collider>().FirstOrDefault(c => !c.isTrigger && !(bool)TaskKit.Internal("ColdPillowBumpPatches", "IsLooseItem", c));
                s.Check(hull && !(bool)TaskKit.Internal("ColdPillowBumpPatches", "SleptThrough", hull), "a ship's hull is not");
                steward.ColdPillowEnabled = false;
                s.Check(!(bool)TaskKit.Internal("ColdPillowBumpPatches", "SleptThrough", item), "nor an item's with Cold Pillow off");
                steward.ColdPillowEnabled = true;

                s.Step("sleeps until rested");
                float slept = 0f;
                yield return s.WaitUntil(() =>
                {
                    if (GameState.sleeping) slept += Time.deltaTime * Sun.sun.timescale;
                    return !GameState.sleeping;
                }, 120f, "the player woke");
                s.Note("sleptHours", slept);
                s.Check(slept > 5f, "past the game's limit (" + slept + " h)");
                s.Check(PlayerNeeds.sleep > 99f, "fully rested (" + PlayerNeeds.sleep + ")");
            }
            finally
            {
                mgr.CancelBoardTasks<StewardTuckInTask>("scenario cleanup");
                mgr.SetStewardTuckInEnabled(prevTuck);
                mgr.SetStewardRouseEnabled(prevRouse);
                steward.ColdPillowEnabled = prevPillow;
                PlayerNeeds.sleep = Mathf.Max(PlayerNeeds.sleep, prevSleep);
            }
        }
    }

    [Scenario("tasks.steward_rouse", "goldrock_dhow_crewed", Tags = "tasks,steward,board", Dirties = true)]
    public sealed class StewardRouseScenario : Scenario
    {
        public override string Description => "The steward tucks the exhausted player in; with Rouse set to 06:00 and the night run to 05:45 local, the steward comes as the hour passes, wakes the player, stands them up and walks them back to where they were picked up, close to the hour although a moored ship's sleep skips time. They are not tucked in again at once.";
        public override float TimeoutSec => 420f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            var steward = mgr.Settings.Steward;
            s.Step("a free steward");
            yield return s.ReadyCrew(ShipRole.Steward, c => { });
            s.Require(GameState.currentBoat != null, "player aboard");
            var boat = GameState.currentBoat;
            bool prevTuck = mgr.StewardTuckInEnabled, prevRouse = steward.RouseEnabled;
            float prevHour = steward.RouseHour, prevSleep = PlayerNeeds.sleep;
            try
            {
                s.Step("tuck-in");
                mgr.SetStewardRouseEnabled(false);
                Vector3 before = boat.InverseTransformPoint(Refs.observerMirror.transform.position);
                mgr.SetStewardTuckInEnabled(true);
                PlayerNeeds.sleep = 2f;
                yield return s.WaitUntil(() => GameState.inBed, 220f, "the steward put the player to bed");
                float carried = Vector3.Distance(before, boat.InverseTransformPoint(GameState.inBed.position));
                s.Note("bedDistance", carried);
                yield return s.WaitUntil(() => GameState.sleeping && GameState.eyesFullyClosed, 40f, "asleep");

                s.Step("the hour comes");
                yield return s.Cmd("time", new { hour = 5.75f, rate = 1f });
                steward.SetRouseHour(6f);
                mgr.SetStewardRouseEnabled(true);
                yield return s.WaitUntil(() => mgr.ActiveStewardRouseTask != null, 60f, "a steward set off to rouse the player");
                var rouse = mgr.ActiveStewardRouseTask;
                s.Check(Sun.sun.localTime >= 6f, "not before the hour (" + Sun.sun.localTime + ")");
                yield return s.WaitUntil(() => rouse.PlayerIsUp || rouse.Status == CrewTaskStatus.Finished, 60f, "the player was got up");
                s.Check(!GameState.inBed && !GameState.sleeping, "out of bed and awake");
                s.Check(GameState.currentBoat == boat, "still aboard");
                s.Check(Sun.sun.localTime >= 6f && Sun.sun.localTime < 6.75f, "near the hour (" + Sun.sun.localTime + ")");
                s.Near(1f, Time.timeScale, 0.01f, "normal speed");

                s.Step("walked back");
                yield return s.WaitUntil(() => rouse.IsEscorting || rouse.Status == CrewTaskStatus.Finished, 20f, "the steward walks the player back");
                yield return s.WaitUntil(() => rouse.Status == CrewTaskStatus.Finished, 90f, "rouse finished");
                s.Check(rouse.Result.HasValue && rouse.Result.Value.Outcome == CrewTaskOutcome.Completed, "completed (" + rouse.Result + ")");
                yield return s.Seconds(2f);
                float off = Vector3.Distance(before, boat.InverseTransformPoint(Refs.observerMirror.transform.position));
                s.Check(off < 0.75f, "back where they were (" + off.ToString("0.00") + " m off)");
                s.Check(Refs.charController.enabled, "the player has control");

                s.Step("not tucked in again");
                PlayerNeeds.sleep = 2f;
                yield return s.Seconds(5f);
                s.Check(mgr.ActiveStewardTuckInTask == null, "left on their feet, tired as they are");
            }
            finally
            {
                mgr.CancelBoardTasks<StewardRouseTask>("scenario cleanup");
                mgr.CancelBoardTasks<StewardTuckInTask>("scenario cleanup");
                mgr.SetStewardTuckInEnabled(prevTuck);
                mgr.SetStewardRouseEnabled(prevRouse);
                steward.SetRouseHour(prevHour);
                PlayerNeeds.sleep = Mathf.Max(PlayerNeeds.sleep, prevSleep);
            }
        }
    }

    [Scenario("tasks.steward", "goldrock_dhow_crewed", Tags = "tasks,steward")]
    public sealed class StewardScenario : Scenario
    {
        public override string Description => "With the player thirsty (then hungry) below the steward's limits, the steward fetches water (then food) from aboard and the player's need rises. Tuck-in is paused and needs are restored afterwards.";
        public override float TimeoutSec => 360f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("a free steward");
            Crewman steward = null;
            yield return s.ReadyCrew(ShipRole.Steward, c => steward = c);
            s.Note("steward", steward.Name);
            s.Require(GameState.currentBoat != null, "player aboard (the steward only serves an embarked player)");
            s.Require(PlayerNeeds.instance != null, "PlayerNeeds present");
            mgr.CancelBoardTasks<StewardWaterTask>("scenario setup");
            mgr.CancelBoardTasks<StewardFoodTask>("scenario setup");

            bool prevTuck = mgr.StewardTuckInEnabled;
            float prevWater = PlayerNeeds.water, prevFood = PlayerNeeds.food;
            s.Note("thirstLimit", mgr.StewardThirstLimitPercent);
            s.Note("hungerLimit", mgr.StewardHungerLimitPercent);
            bool waterServed = false, foodServed = false;
            try
            {
                mgr.SetStewardTuckInEnabled(false);
                float thirsty = Mathf.Max(1f, mgr.StewardThirstLimitPercent * 0.5f);
                float hungry = Mathf.Max(1f, mgr.StewardHungerLimitPercent * 0.5f);
                float sated = Mathf.Min(100f, Mathf.Max(mgr.StewardThirstLimitPercent, mgr.StewardHungerLimitPercent) + 20f);

                s.Step("thirsty: water");
                PlayerNeeds.food = Mathf.Max(prevFood, sated);
                PlayerNeeds.water = thirsty;
                StewardWaterTask water = null;
                yield return TaskKit.WaitQuiet(() => (water = mgr.StewardWaterTasks.FirstOrDefault()) != null, 15f);
                if (water != null)
                    yield return s.WaitUntil(() => water.AssignedCrewman != null || water.Status == CrewTaskStatus.Finished, 10f, "water task assigned");
                if (water == null)
                    s.Note("waterSkipped", "no water request within 15 s: no full water barrel aboard?");
                else
                {
                    s.Note("waterSource", water.SourceName);
                    s.Check(water.AssignedCrewman != null && water.AssignedCrewman.Role == ShipRole.Steward, "water request went to a steward");
                    Crewman server = water.AssignedCrewman;
                    float before = PlayerNeeds.water;
                    yield return s.WaitUntil(() => water.Status == CrewTaskStatus.Finished, 120f, "water served", timeScale: 3f);
                    s.Check(water.Result.HasValue && water.Result.Value.Outcome == CrewTaskOutcome.Completed, "water task completed (" + water.Result + ")");
                    s.Note("waterBefore", before);
                    s.Note("waterAfter", PlayerNeeds.water);
                    waterServed = s.Check(PlayerNeeds.water > before, "the player drank (water " + before.ToString("F1") + " -> " + PlayerNeeds.water.ToString("F1") + ")");
                    yield return s.Seconds(1.5f);
                    s.Check(!mgr.Tasks.Tasks.Contains(water), "finished water task pruned from the board");
                    s.Check(server == null || !ReferenceEquals(server.CurrentTask, water), "steward released after water");
                }

                s.Step("hungry: food");
                PlayerNeeds.water = Mathf.Max(PlayerNeeds.water, sated);
                PlayerNeeds.food = hungry;
                StewardFoodTask food = null;
                yield return TaskKit.WaitQuiet(() => (food = mgr.StewardFoodTasks.FirstOrDefault()) != null, 15f);
                if (food != null)
                    yield return s.WaitUntil(() => food.AssignedCrewman != null || food.Status == CrewTaskStatus.Finished, 10f, "food task assigned");
                if (food == null)
                    s.Note("foodSkipped", "no food request within 15 s: no edible food aboard?");
                else
                {
                    s.Note("foodSource", food.SourceName);
                    s.Check(food.AssignedCrewman != null && food.AssignedCrewman.Role == ShipRole.Steward, "food request went to a steward");
                    Crewman server = food.AssignedCrewman;
                    float before = PlayerNeeds.food;
                    yield return s.WaitUntil(() => food.Status == CrewTaskStatus.Finished, 120f, "food served", timeScale: 3f);
                    s.Check(food.Result.HasValue && food.Result.Value.Outcome == CrewTaskOutcome.Completed, "food task completed (" + food.Result + ")");
                    s.Note("foodBefore", before);
                    s.Note("foodAfter", PlayerNeeds.food);
                    foodServed = s.Check(PlayerNeeds.food > before, "the player ate (food " + before.ToString("F1") + " -> " + PlayerNeeds.food.ToString("F1") + ")");
                    yield return s.Seconds(1.5f);
                    s.Check(!mgr.Tasks.Tasks.Contains(food), "finished food task pruned from the board");
                    s.Check(server == null || !ReferenceEquals(server.CurrentTask, food), "steward released after food");
                }

                s.Require(water != null || food != null, "the steward started a water or food request (needs a water barrel or food aboard)");
                yield return TaskKit.ShowCrew(s, steward, "steward");
            }
            finally
            {
                mgr.CancelBoardTasks<StewardWaterTask>("scenario cleanup");
                mgr.CancelBoardTasks<StewardFoodTask>("scenario cleanup");
                PlayerNeeds.water = prevWater;
                PlayerNeeds.food = prevFood;
                mgr.SetStewardTuckInEnabled(prevTuck);
            }
            s.Note("served", (waterServed ? "water " : "") + (foodServed ? "food" : ""));
        }
    }

    [Scenario("tasks.navigator_fix", "at_sea_crewed", Tags = "tasks,navigation")]
    public sealed class NavigatorFixScenario : Scenario
    {
        public override string Description => "At sea, a navigation reading (NavigatorWindow: TryAddNavigateRequest, a NavigateTask on the board) is taken by the navigator, produces a new result line, starts the tool's cooldown and, for a chronocompass, records a fix near the true position.";
        public override float TimeoutSec => 200f;

        private static readonly Instrument[] Preference =
            { Instruments.Chronocompass, Instruments.Quadrant, Instruments.SunCompass, Instruments.Chronometer };

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("navigator awake");
            yield return s.Cmd("crew", new { action = "wake", role = "Navigator", shift = "AdHoc" });
            yield return s.Seconds(2f);
            if (mgr.Navigator == null)
            {
                yield return s.Cmd("crew", new { action = "add", role = "Navigator", shift = "AdHoc" });
                s.Note("addedNavigator", true);
            }
            Crewman nav = mgr.Navigator;
            // The first officer may already have ordered a reading (noon, midnight): clear it first.
            s.Note("navigatorBusyWith", nav?.CurrentTask?.ToString());
            mgr.CancelBoardTasks<NavigateTask>("scenario setup");
            yield return TaskKit.WaitQuiet(() => nav == null || mgr.IsCrewAssignable(nav), 5f);
            s.Require(nav != null && mgr.IsCrewAssignable(nav), "the navigator (" + (nav != null ? nav.Name : "none") + ") is free and rested");
            s.Note("navigator", nav.Name + " INT " + nav.Intelligence);

            s.Step("choose a tool");
            var tools = Preference.ToDictionary(m => m, m => mgr.HasNavigationTool(m) + (mgr.IsNavigationToolOnCooldown(m) ? " (cooldown)" : ""));
            s.Note("tools", tools.ToDictionary(kv => kv.Key.ToString(), kv => (object)kv.Value));
            Instrument[] usable = Preference.Where(m => mgr.HasNavigationTool(m) && !mgr.IsNavigationToolOnCooldown(m)).ToArray();
            s.Require(usable.Length > 0, "a navigation tool aboard and off cooldown (chronocompass, quadrant, sun compass or chronometer)");
            Instrument instrument = usable[0];
            bool inWindow = mgr.IsInstrumentInTimeWindow(instrument);
            s.Note("method", instrument.ToString());
            s.Note("inTimeWindow", inWindow);

            s.Step("take a reading with the " + instrument);
            string lastBefore = mgr.RecentNavigationResults.Count > 0 ? mgr.RecentNavigationResults[0] : null;
            // Out of its window the window's override path is the only way to queue it; in window, the normal path.
            bool queued = mgr.TryAddNavigateRequest(instrument, out string reason, requireTimeWindow: inWindow);
            s.Require(queued, "TryAddNavigateRequest(" + instrument + ") queued (" + reason + ")");
            var req = mgr.NavigateTasks.LastOrDefault();
            s.Require(req != null && req.Instrument == instrument, "the navigate task is on the board");

            yield return s.WaitUntil(() => req.Navigator != null || req.Status == CrewTaskStatus.Finished, 20f, "navigator assigned", timeScale: 3f);
            s.Check(req.Navigator == nav, "the reading went to the ship's navigator");
            s.Check(ReferenceEquals(nav.CurrentTask, req) || req.Status == CrewTaskStatus.Finished, "the navigator's current task is the reading");
            yield return TaskKit.ShowCrew(s, nav, "navigator");
            yield return s.WaitUntil(() => req.Status == CrewTaskStatus.Finished, 60f, "reading complete", timeScale: 3f);

            s.Step("result");
            string latest = mgr.RecentNavigationResults.Count > 0 ? mgr.RecentNavigationResults[0] : null;
            s.Note("result", latest);
            s.Check(latest != null && !ReferenceEquals(latest, lastBefore), "a new navigation result was recorded");
            s.Check(latest != null && latest.IndexOf("missed its time window", StringComparison.OrdinalIgnoreCase) < 0, "the reading was taken, not skipped");
            s.Check(mgr.IsNavigationToolOnCooldown(instrument), instrument + " is on cooldown after the reading");
            s.Check(req.Result.HasValue && req.Result.Value.Outcome == CrewTaskOutcome.Completed, "reading completed (" + req.Result + ")");
            yield return s.Seconds(1.5f);
            s.Check(!mgr.Tasks.Tasks.Contains(req), "finished reading pruned from the board");
            s.Check(!ReferenceEquals(nav.CurrentTask, req), "navigator released");

            if (instrument == Instruments.Chronocompass && GameState.currentBoat && FloatingOriginManager.instance)
            {
                Vector3 truth = FloatingOriginManager.instance.GetGlobeCoords(GameState.currentBoat);
                bool hasFix = mgr.TryGetLastNavigatorFix(out float lat, out float lon);
                int intel = nav.Intelligence;
                float maxErr = SailwindVirtualCrew.Core.NavigationRules.MaxErrorDegrees(intel);
                s.Note("fix", hasFix ? lat.ToString("F3") + ", " + lon.ToString("F3") : "none");
                s.Note("truth", truth.z.ToString("F3") + ", " + truth.x.ToString("F3"));
                if (s.Check(hasFix, "a chronocompass reading leaves a full fix (TryGetLastNavigatorFix)"))
                {
                    // The boat drifts a little during the reading; allow a small margin on top of the navigator's error.
                    s.Near(truth.z, lat, maxErr + 0.05f, "fix latitude within the navigator's error");
                    s.Near(truth.x, lon, maxErr + 0.05f, "fix longitude within the navigator's error");
                }
            }
        }
    }
}
