using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The galley service (docs/Galley.md): takes orders (brew coffee or tea, cook a soup, pour a drink, and serve the
    /// Captain), surveys what is aboard for them, and runs the jobs, one of each kind at a time, ticking them once a
    /// second. Orders end when the Captain leaves the vessel; a save interrupts only the step in hand.
    /// </summary>
    internal static class Galley
    {
        private const string Phase = "Galley";

        private static readonly List<GalleyJob> _jobs = new List<GalleyJob>();
        private static float _nextTick;

        /// <summary>The first job under way (for the Steward window), or null.</summary>
        internal static GalleyJob Active => _jobs.Count > 0 ? _jobs[0] : null;
        internal static IEnumerable<GalleyJob> Jobs => _jobs;
        internal static string LastOutcome { get; private set; }

        internal static bool Busy<T>() where T : GalleyJob => _jobs.OfType<T>().Any();

        /// <summary>
        /// <paramref name="crewman"/> is seeing a job through (a soup cooking, a brew heating): not sent to bed by the
        /// watch or by exhaustion until it's done or given up. The Captain can still order them to bed.
        /// </summary>
        internal static bool KeepsOnDuty(Crewman crewman) =>
            crewman != null && _jobs.Any(j => !j.IsFinished && j.KeepsCook && j.Cook == crewman);

        /// <summary>Is this kind offered with a hail (the steward's Dining Style)?</summary>
        internal static bool Hailed(DiningCategory category) =>
            VirtualCrewManager.Instance?.Settings.Steward.IsHailed(category) ?? true;

        /// <summary>Each frame (CrewRuntime): the jobs' once-a-second tick.</summary>
        internal static void Tick()
        {
            if (_jobs.Count == 0 || Time.unscaledTime < _nextTick)
                return;
            _nextTick = Time.unscaledTime + 1f;

            var context = CrewBoatContextResolver.Resolve();
            if (context == null || !context.PlayerEmbarked)
            {
                Cancel("the Captain is not aboard");
                return;
            }

            foreach (var job in _jobs.ToList())
            {
                // A job ended outside its tick (served, then interrupted by a save) is not ticked again: it would find its
                // task cancelled and report a failure.
                if (!job.IsFinished)
                    job.Tick();
                job.NoteCook();
                if (job.IsFinished)
                {
                    LastOutcome = job.Name + ": " + job.Outcome;
                    CrewDebugLog.Info(Phase, LastOutcome);
                    _jobs.Remove(job);
                }
            }
        }

        // ---------------------------------------------------------------- brews

        /// <summary>
        /// Can the steward brew <paramref name="liquid"/> now? Null if so; else what's missing ("busy", "ashore",
        /// "steward", "kettle", "kettle_other", "stove", "water", "brew", "firewood", "mug").
        /// </summary>
        internal static string Survey(int liquid) => Survey(liquid, out _);

        internal static string Survey(int liquid, out BrewSetup setup)
        {
            setup = null;
            if (!GalleyRules.IsBrew(liquid))
                return "brew";
            if (Busy<BrewJob>())
                return "busy";
            string why = CanServe();
            return why ?? BrewSetup.Survey(liquid, out setup);
        }

        /// <summary>Orders a brew of <paramref name="liquid"/>, served to the Captain. Null if under way; else what's missing.</summary>
        internal static string StartBrew(int liquid, CommandSource source)
        {
            string missing = Survey(liquid, out var setup);
            if (missing != null)
            {
                CrewDebugLog.Debug(Phase, "brew " + GalleyRules.DrinkName(liquid) + " refused: " + missing);
                return missing;
            }
            CrewDebugLog.Info(Phase, "brewing " + GalleyRules.DrinkName(liquid) + ": " + setup);
            Start(new BrewJob(setup, source));
            return null;
        }

        // ---------------------------------------------------------------- soup

        /// <summary>Can the steward make a soup now? Null if so; else what's missing (as for brews, and "pot", "food").</summary>
        internal static string SurveySoup() => SurveySoup(out _);

        internal static string SurveySoup(out SoupSetup setup)
        {
            setup = null;
            if (Busy<SoupJob>())
                return "busy";
            string why = CanServe();
            return why ?? SoupSetup.Survey(out setup);
        }

        /// <summary>Orders a soup, sized to the Captain's hunger now, served to them. Null if under way; else what's missing.</summary>
        internal static string StartSoup(CommandSource source)
        {
            string missing = SurveySoup(out var setup);
            if (missing != null)
            {
                CrewDebugLog.Debug(Phase, "soup refused: " + missing);
                return missing;
            }
            CrewDebugLog.Info(Phase, "soup: " + setup);
            Start(new SoupJob(setup, source));
            return null;
        }

        // ---------------------------------------------------------------- drinks from a bottle

        /// <summary>The alcohols aboard (LiquidType indices), most plentiful first.</summary>
        internal static List<int> AlcoholsAboard() =>
            GalleyInventory.Bottles(GalleyRules.IsAlcohol)
                .GroupBy(b => Mathf.RoundToInt(b.amount))
                .OrderByDescending(g => g.Sum(b => b.health))
                .Select(g => g.Key)
                .ToList();

        /// <summary>Can the steward pour <paramref name="liquid"/> (an alcohol)? Null if so; else what's missing.</summary>
        internal static string SurveyDrink(int liquid)
        {
            if (!GalleyRules.IsAlcohol(liquid))
                return "brew";
            if (Busy<DrinkJob>())
                return "busy";
            string why = CanServe();
            if (why != null)
                return why;
            return GalleyInventory.Bottles(l => l == liquid).Count == 0 ? "brew" : null;
        }

        /// <summary>Whole units of <paramref name="liquid"/> aboard, in every bottle and barrel of it.</summary>
        internal static int UnitsAboard(int liquid) => (int)GalleyInventory.Units(GalleyInventory.Bottles(l => l == liquid));

        /// <summary>
        /// With NANDTweaks' Drunken Sleep on: how much longer <paramref name="liquid"/> could keep the Captain asleep than
        /// going to bed without it, each length (game hours) with the units it takes, as the Captain is now
        /// (DrunkenSleepRules). Empty without it.
        /// </summary>
        internal static List<KeyValuePair<int, int>> OblivionLengths(int liquid)
        {
            if (!NandTweaksDrunkenSleep.On || !GalleyRules.IsAlcohol(liquid))
                return new List<KeyValuePair<int, int>>();
            return DrunkenSleepRules.Reachable(PlayerNeeds.sleep, PlayerNeeds.sleepDebt, PlayerNeeds.alcohol,
                GalleyRules.EffectOf(liquid).Alcohol, UnitsAboard(liquid));
        }

        /// <summary>
        /// Pour <paramref name="liquid"/>: a tot, or with <paramref name="hours"/> enough to keep the Captain asleep that
        /// much longer (Drunken Sleep), drawn from as many bottles as it takes into one cup. Null if started; else what's missing.
        /// </summary>
        internal static string StartDrink(int liquid, CommandSource source, int hours = 0)
        {
            string missing = SurveyDrink(liquid);
            if (missing != null)
                return missing;
            int units = GalleyRules.AlcoholUnits(liquid);
            if (hours > 0)
            {
                if (!NandTweaksDrunkenSleep.On)
                    return "drunken_sleep";
                units = DrunkenSleepRules.UnitsFor(hours, PlayerNeeds.sleep, PlayerNeeds.sleepDebt, PlayerNeeds.alcohol,
                    GalleyRules.EffectOf(liquid).Alcohol, UnitsAboard(liquid));
                if (units < 1)
                    return "oblivion";
            }
            // The emptiest first, so open bottles are finished off rather than all drained evenly.
            var draws = new List<KeyValuePair<ShipItemBottle, int>>();
            int left = units;
            foreach (var b in GalleyInventory.Bottles(l => l == liquid).OrderBy(b => b.health))
            {
                int take = Mathf.Min(left, Mathf.FloorToInt(b.health));
                if (take < 1)
                    continue;
                draws.Add(new KeyValuePair<ShipItemBottle, int>(b, take));
                left -= take;
                if (left <= 0)
                    break;
            }
            if (draws.Count == 0)
                return "brew";
            var mug = GalleyInventory.Nearest(GalleyInventory.Mugs(), GalleyInventory.Where(draws[0].Key));
            CrewDebugLog.Info(Phase, "pouring " + units + " " + GalleyRules.DrinkName(liquid)
                + (hours > 0 ? " for " + hours + " hours more sleep (sleep " + PlayerNeeds.sleep.ToString("0") + ", debt "
                    + PlayerNeeds.sleepDebt.ToString("0") + ", alcohol " + PlayerNeeds.alcohol.ToString("0") + ")" : "")
                + " from " + string.Join(", ", draws.Select(d => "'" + d.Key.name + "' x" + d.Value).ToArray()));
            Start(new DrinkJob(liquid, draws, mug, source, hours));
            return null;
        }

        // ---------------------------------------------------------------- the steward's own rounds (Dining Style)

        /// <summary>
        /// The Captain is thirsty and water is hailed: the steward brings a cupful to be taken with a click (else the
        /// manager's StewardWaterTask sets it before them). False if one is already on the way.
        /// </summary>
        internal static bool OfferWater(ShipItemBottle barrel, float captainWater)
        {
            if (Pending("water") || !barrel)
                return false;
            int units = Mathf.Clamp(Mathf.FloorToInt((100f - captainWater) / GalleyRules.EffectOf(GalleyRules.Water).Hydration), 1,
                GalleyRules.ServeUnits);
            var steps = new List<GalleyStep> { new DrawStep(barrel, units), new ServeStep(hail: true), new ReturnMugStep() };
            return SubmitRound(new GalleyTask("Bring water (" + barrel.name + ")", GalleyRules.Water, steps, null,
                new object[] { barrel }, kind: "water"));
        }

        /// <summary>The Captain is hungry and single items are hailed: the steward brings one to be taken with a click.</summary>
        internal static bool OfferFood(ShipItem food)
        {
            if (Pending("food") || !food)
                return false;
            var steps = new List<GalleyStep>
            {
                new PickUpStep(food, FoodPortion.FoodName(food)),
                new HoldOutFoodStep(),
                new ServeStep(hail: true),
                new ReturnCarriedStep(),
            };
            return SubmitRound(new GalleyTask("Bring food (" + food.name + ")", 0, steps, null, new object[] { food }, kind: "food")
            {
                Dish = FoodPortion.FoodName(food),
            });
        }

        /// <summary>Some galley work (a soup's food, a round's item) has its eye on this item.</summary>
        internal static bool IsClaimed(ShipItem item) =>
            item && (VirtualCrewManager.Instance?.Tasks?.OfType<GalleyTask>()
                .Any(t => t.Status != CrewTaskStatus.Finished && t.ClaimedItems.Contains(item)) ?? false);

        /// <summary>A galley round of this kind ("water", "food") is on the board.</summary>
        internal static bool Pending(string kind) =>
            VirtualCrewManager.Instance?.Tasks?.OfType<GalleyTask>().Any(t => t.Kind == kind && t.Status != CrewTaskStatus.Finished) ?? false;

        private static bool SubmitRound(GalleyTask task)
        {
            var board = VirtualCrewManager.Instance?.Tasks;
            if (board == null)
                return false;
            board.Submit(task, CommandSource.Crew("steward"));
            return true;
        }

        // ---------------------------------------------------------------- rotten food

        /// <summary>Rotten food the steward can reach: ours, aboard, loose or in an opened crate, and no one's work.</summary>
        internal static IEnumerable<ShipItemFood> RottenFood() =>
            Object.FindObjectsOfType<ShipItemFood>()
                .Where(f => GalleyInventory.IsFree(f) && f.health > 0f && VirtualCrewManager.IsRotten(f)
                            && (GalleyInventory.IsInCrate(f) ? GalleyInventory.TryGetOpenCrate(f, out _) : GalleyInventory.IsAboard(f))
                            && StoredGoods.Pieces(f) > 0 && Api.CrewStores.MayUse(f, Api.StoreUse.Eat) && !SoupSetup.Claimed(f));

        /// <summary>The daily round: all the rotten food goes overboard. <paramref name="done"/> is called once there's none left to do.</summary>
        internal static void StartRottenRound(System.Action done)
        {
            if (!Busy<RottenFoodJob>())
                Start(new RottenFoodJob(done));
        }

        // ---------------------------------------------------------------- jobs

        internal static string CanServe()
        {
            var context = CrewBoatContextResolver.Resolve();
            if (context == null || !context.PlayerEmbarked)
                return "ashore";
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null || mgr.Tasks == null || mgr.FreshestCrewman(ShipRole.Steward) == null)
                return "steward";
            return null;
        }

        private static void Start(GalleyJob job)
        {
            _jobs.Add(job);
            _nextTick = 0f;
            job.Start();
        }

        /// <summary>
        /// The game is saving: the steward's step in hand ends (what they carry goes back where it was, a poured drink
        /// back where it came from) and each order picks up again from the galley as it is.
        /// </summary>
        internal static void SuspendForSave()
        {
            foreach (var job in _jobs)
                job.Interrupt("the game is saving");
            _nextTick = 0f;
        }

        internal static void Cancel(string reason)
        {
            foreach (var job in _jobs.ToList())
            {
                job.Cancel(reason);
                LastOutcome = job.Name + ": " + job.Outcome;
                CrewDebugLog.Info(Phase, LastOutcome);
            }
            _jobs.Clear();
        }

        internal static void Shutdown()
        {
            Cancel("shutting down");
            LastOutcome = null;
        }

        /// <summary>Harness: what the galley is doing.</summary>
        internal static string State() =>
            _jobs.Count == 0 ? "idle" + (LastOutcome != null ? " (last: " + LastOutcome + ")" : "")
                : string.Join("; ", _jobs.Select(j => j.Describe()).ToArray());
    }

    /// <summary>
    /// One galley order from start to finish. It issues <see cref="GalleyTask"/>s for the parts that need hands and
    /// waits between them (on the stove), so the steward is free for other work meanwhile.
    /// </summary>
    internal abstract class GalleyJob
    {
        protected const string Phase = "Galley";

        internal abstract string Name { get; }
        internal bool IsFinished => Outcome != null;
        /// <summary>Set when the job ends: "served", "declined", "failed: ...", "cancelled: ...".</summary>
        internal string Outcome { get; private set; }
        protected GalleyTask Current { get; private set; }
        /// <summary>
        /// The steward on the job: the first to take one of its tasks. Each later task goes straight to them, and while
        /// the job runs they stay on duty, however tired or whatever the watch (<see cref="Galley.KeepsOnDuty"/>).
        /// </summary>
        internal Crewman Cook { get; private set; }
        /// <summary>Leaving it half done would spoil it, so the steward isn't sent to bed meanwhile.</summary>
        internal virtual bool KeepsCook => true;

        /// <summary>Notes who took the job's task (once a second).</summary>
        internal void NoteCook()
        {
            var c = Current?.AssignedCrewman;
            if (c != null && Cook != c)
            {
                Cook = c;
                CrewDebugLog.Debug(Phase, Name + ": " + c.Name + " is on it until it's done");
            }
        }

        internal abstract void Start();
        internal abstract void Tick();
        internal abstract string Describe();

        internal void Cancel(string reason)
        {
            CancelCurrent(reason);
            Finish("cancelled: " + reason);
        }

        /// <summary>Stops the work in hand; the job carries on from the world as it is (default: it ends).</summary>
        internal virtual void Interrupt(string reason) => Cancel(reason);

        protected void CancelCurrent(string reason)
        {
            if (Current != null && Current.Status != CrewTaskStatus.Finished)
                Current.Board?.Cancel(Current, reason);
        }

        /// <summary>
        /// Interrupted after the Captain was served (walking the mug home, say): the job is done, so it ends rather than
        /// resuming, which would serve the Captain again. True if so.
        /// </summary>
        protected bool FinishIfServed(string reason)
        {
            if (Current == null || !Current.Served)
                return false;
            CancelCurrent(reason);
            Finish("served");
            CrewDebugLog.Debug(Phase, Name + ": interrupted after serving (" + reason + "); done");
            return true;
        }

        /// <summary>Forgets the current task (it was cancelled on purpose and must not count as a failure).</summary>
        protected void ForgetCurrent() => Current = null;

        protected void Finish(string outcome)
        {
            if (Outcome == null)
                Outcome = outcome;
        }

        protected bool Submit(GalleyTask task, CommandSource source)
        {
            var board = VirtualCrewManager.Instance?.Tasks;
            if (board == null)
                return false;
            Current = board.Submit(task, source);
            // The same steward sees it through (the board's own pass skips anyone exhausted).
            if (Cook != null && VirtualCrewManager.Instance.Crew.Contains(Cook) && board.AssignNow(Current, Cook))
                CrewDebugLog.Debug(Phase, Name + ": '" + task.Label + "' to " + Cook.Name);
            return true;
        }

        /// <summary>The current task has finished.</summary>
        protected bool CurrentDone => Current == null || Current.Status == CrewTaskStatus.Finished;
        protected bool CurrentCompleted => Current != null && Current.Result?.Outcome == CrewTaskOutcome.Completed;
        protected string CurrentReason => Current?.Result?.Reason ?? Current?.Result?.Outcome.ToString() ?? "no task";

        /// <summary>The steward on the job (or the freshest) tells the Captain why it stopped.</summary>
        protected void SayFailed(int liquid, string reason) => SayFailed(GalleyRules.DrinkName(liquid), reason);

        protected void SayFailed(string drink, string reason)
        {
            var steward = Current?.AssignedCrewman ?? VirtualCrewManager.Instance?.FreshestCrewman(ShipRole.Steward);
            if (steward == null)
                return;
            var ctx = CrewChats.Situation().Set("drink", drink).Set("reason", reason ?? "");
            ChatterSystem.TrySay(steward, "steward.brew.failed", ctx, 1.0, null, 0, force: true, loud: true);
        }
    }

    /// <summary>Everything a brew will use, chosen from what's aboard (<see cref="Survey"/>).</summary>
    internal sealed class BrewSetup
    {
        internal int Liquid;
        internal ShipItemKettle Kettle;
        internal ShipItemStove Stove;
        internal BrewPlan Plan;
        internal readonly List<KeyValuePair<ShipItemBottle, int>> Water = new List<KeyValuePair<ShipItemBottle, int>>();
        internal readonly List<KeyValuePair<ShipItemTea, int>> Brew = new List<KeyValuePair<ShipItemTea, int>>();
        internal readonly List<ShipItemStoveFuel> Wood = new List<ShipItemStoveFuel>();
        internal ShipItemBottle Mug;
        /// <summary>The kettle already holds enough of this brew, brewed: straight to serving.</summary>
        internal bool ReadyToServe;
        /// <summary>Ready to serve: the units to pour (fewer than a full serving when it's the last of the kettle).</summary>
        internal int ServeUnits = GalleyRules.ServeUnits;

        public override string ToString() =>
            "kettle '" + (Kettle ? Kettle.name : "-") + "', stove '" + (Stove ? Stove.name : "-") + "', water +" + Plan.WaterToAdd
            + ", " + GalleyRules.DrinkName(Liquid) + " +" + Plan.BrewToAdd + ", logs " + Wood.Count
            + (ReadyToServe ? ", ready to serve " + ServeUnits : "");

        internal static string Survey(int liquid, out BrewSetup setup)
        {
            setup = new BrewSetup { Liquid = liquid };
            var mugs = GalleyInventory.Mugs();
            if (mugs.Count == 0)
                return "mug";

            // Kettle: one holding this brew first, then an empty one; one holding another brew won't do.
            var kettles = GalleyInventory.Kettles();
            if (kettles.Count == 0)
                return "kettle";
            var kettle = kettles
                .Where(k => !HoldsOther(k, liquid))
                .OrderByDescending(k => (int)k.currentTeaType == liquid ? k.currentCookedTeaAmount + k.currentTeaAmount : -1f)
                .FirstOrDefault();
            if (!kettle)
                return "kettle_other";
            setup.Kettle = kettle;
            var cookable = kettle.GetComponent<CookableFood>();
            var on = GalleyStove.StoveOf(cookable);
            setup.Mug = GalleyInventory.Nearest(mugs, kettle.transform.position);

            bool sameBrew = (int)kettle.currentTeaType == liquid;
            int serve = sameBrew
                ? GalleyRules.UnitsToServe(kettle.currentWater, kettle.currentTeaAmount, kettle.currentCookedTeaAmount)
                : 0;
            if (serve > 0)
            {
                // A full mug, or the last of the kettle rather than brewing more.
                setup.ReadyToServe = true;
                setup.ServeUnits = serve;
                setup.Stove = on;
                return null;
            }

            // Stove: the one it sits on, else the nearest with room (not a smoker).
            var stoves = GalleyInventory.Stoves(smokers: false);
            var stove = on && !GalleyStove.IsSmoker(on) ? on
                : GalleyInventory.Nearest(stoves.Where(s => GalleyStove.FreeSlot(s) != null), kettle.transform.position);
            if (!stove)
                return stoves.Count == 0 ? "stove" : "stove_full";
            setup.Stove = stove;

            var water = GalleyInventory.WaterSources();
            var brew = GalleyInventory.BrewSources(liquid);
            // Another kind with none left in it counts as plain water (HoldsOther ruled out the rest).
            setup.Plan = GalleyRules.PlanBrew(kettle.GetCapacity(), kettle.currentWater, sameBrew ? kettle.currentTeaAmount : 0f,
                false, GalleyInventory.Units(water), GalleyInventory.Units(brew));
            if (!setup.Plan.Ok)
                return setup.Plan.Missing == "kettle" ? "kettle_other" : setup.Plan.Missing;

            Allocate(water, setup.Plan.WaterToAdd, kettle.transform.position, b => Mathf.FloorToInt(b.health), setup.Water);
            Allocate(brew, setup.Plan.BrewToAdd, kettle.transform.position, t => Mathf.FloorToInt(t.amount), setup.Brew);

            // The fire: what is burning, the kettle's heat once cold water is in, and the brewing still to do.
            float heat = cookable && on == stove ? cookable.GetCurrentHeat() : 0f;
            heat *= 1f - setup.Plan.WaterToAdd / Mathf.Max(1f, kettle.GetCapacity());
            float cooked = sameBrew ? kettle.currentCookedTeaAmount : 0f;
            int free = Mathf.Max(0, GalleyStove.MaxLogs(stove) - GalleyStove.Logs(stove));
            int logs = GalleyStove.LogsToBrew(stove, heat, Mathf.Max(0f, setup.Plan.Brewable - cooked));
            if (logs < 0)
                logs = free; // even a full fire may not do: as much as it takes, and the job feeds it again if need be
            if (logs > 0)
            {
                var wood = GalleyInventory.Firewood();
                if (wood.Count < logs)
                    return "firewood";
                setup.Wood.AddRange(wood.OrderBy(w => (GalleyInventory.Where(w) - stove.transform.position).sqrMagnitude).Take(logs));
            }
            return null;
        }

        private static bool HoldsOther(ShipItemKettle kettle, int liquid) =>
            (int)kettle.currentTeaType != liquid && kettle.currentTeaAmount > 0f;

        // The emptiest sources first, so they are finished off one by one; of equals, the nearest.
        internal static void Allocate<T>(List<T> sources, int units, Vector3 near, System.Func<T, int> available, List<KeyValuePair<T, int>> into)
            where T : ShipItem
        {
            foreach (var source in sources.OrderBy(available).ThenBy(s => (s.transform.position - near).sqrMagnitude))
            {
                if (units <= 0)
                    break;
                int take = Mathf.Min(units, available(source));
                if (take <= 0)
                    continue;
                into.Add(new KeyValuePair<T, int>(source, take));
                units -= take;
            }
        }
    }

    /// <summary>
    /// Brew coffee or tea and serve the Captain a mugful (docs/Galley.md): prepare (kettle filled and on the stove, the
    /// fire fed), heat (feeding the fire again if it dies), serve.
    /// </summary>
    internal sealed class BrewJob : GalleyJob
    {
        private enum Stage { Preparing, Heating, Refuelling, Serving }

        private readonly BrewSetup _setup;
        private readonly CommandSource _source;
        private Stage _stage;
        private int _refuels;
        private float _heatingSince;
        private bool _resume;
        private int _serveUnits = GalleyRules.ServeUnits;

        internal BrewJob(BrewSetup setup, CommandSource source)
        {
            _setup = setup;
            _source = source;
        }

        internal int Liquid => _setup.Liquid;
        internal string DrinkName => GalleyRules.DrinkName(_setup.Liquid);
        internal override string Name => "brew " + DrinkName;

        internal override string Describe()
        {
            var kettle = _setup.Kettle;
            string state = kettle
                ? " kettle water " + kettle.currentWater.ToString("0.#") + ", " + DrinkName + " " + kettle.currentTeaAmount.ToString("0.#")
                  + ", brewed " + kettle.currentCookedTeaAmount.ToString("0.#") + ", heat "
                  + (kettle.GetComponent<CookableFood>()?.GetCurrentHeat() ?? 0f).ToString("0.00")
                : " no kettle";
            return Name + ": " + _stage + (Current != null ? " [" + Current + " " + Current.Status + "]" : "") + ";" + state;
        }

        internal override void Start() => Start(_setup);

        private void Start(BrewSetup setup)
        {
            if (setup.ReadyToServe)
            {
                _serveUnits = setup.ServeUnits;
                BeginServing();
                return;
            }

            var steps = new List<GalleyStep>();
            // The kettle needs a trip unless it already sits on that stove with nothing to add (a resumed order).
            var on = GalleyStove.StoveOf(setup.Kettle ? setup.Kettle.GetComponent<CookableFood>() : null);
            if (setup.Plan.WaterToAdd > 0 || setup.Plan.BrewToAdd > 0 || on != setup.Stove)
            {
                steps.Add(new PickUpStep(setup.Kettle, "kettle"));
                foreach (var water in setup.Water)
                    steps.Add(new FillWaterStep(water.Key, water.Value));
                foreach (var brew in setup.Brew)
                    steps.Add(new AddBrewStep(brew.Key, brew.Value));
                steps.Add(new SetOnStoveStep(setup.Stove));
            }
            AddFireSteps(steps, setup.Wood, setup.Stove);

            if (steps.Count == 0)
            {
                // On the stove, the fire enough: wait for it.
                _stage = Stage.Heating;
                _heatingSince = Time.time;
                return;
            }

            _stage = Stage.Preparing;
            if (!Submit(new GalleyTask("Brew " + DrinkName, Liquid, steps, "bark.steward.brew", new object[] { setup.Kettle }), _source))
                Finish("failed: no task board");
        }

        internal override void Interrupt(string reason)
        {
            if (FinishIfServed(reason))
                return;
            CancelCurrent(reason);
            ForgetCurrent();
            _resume = true;
            CrewDebugLog.Debug(Phase, Name + ": interrupted at " + _stage + " (" + reason + "); resuming");
        }

        // After an interruption: plan again from the kettle and stove as they are now.
        private void Resume()
        {
            _resume = false;
            if (_stage == Stage.Serving)
            {
                BeginServing();
                return;
            }
            if (_stage == Stage.Heating)
                return; // nothing was in hand

            string missing = BrewSetup.Survey(Liquid, out var setup);
            if (missing != null)
            {
                Fail("after the save, " + StewardOrderDialog.MissingText(missing));
                return;
            }
            _setup.Kettle = setup.Kettle;
            _setup.Stove = setup.Stove;
            _setup.Mug = setup.Mug;
            Start(setup);
        }

        internal override void Tick()
        {
            if (_resume)
            {
                Resume();
                return;
            }
            switch (_stage)
            {
                case Stage.Preparing:
                    if (!CurrentDone)
                        return;
                    if (!CurrentCompleted)
                    {
                        Fail("the kettle could not be set on: " + CurrentReason);
                        return;
                    }
                    _stage = Stage.Heating;
                    _heatingSince = Time.time;
                    return;

                case Stage.Refuelling:
                    if (!CurrentDone)
                    {
                        CheckKettle();
                        return;
                    }
                    if (!CurrentCompleted)
                    {
                        Fail("the fire could not be fed: " + CurrentReason);
                        return;
                    }
                    _stage = Stage.Heating;
                    return;

                case Stage.Heating:
                    TickHeating();
                    return;

                case Stage.Serving:
                    if (!CurrentDone)
                        return;
                    if (!CurrentCompleted)
                        Fail("the " + DrinkName + " could not be served: " + CurrentReason);
                    else
                        Finish(Current.Served ? "served" : "declined");
                    return;
            }
        }

        private void TickHeating()
        {
            if (!CheckKettle())
                return;
            var kettle = _setup.Kettle;
            var cookable = kettle.GetComponent<CookableFood>();
            float brewable = Mathf.Min(kettle.currentTeaAmount, kettle.currentWater);
            if (kettle.currentCookedTeaAmount >= GalleyRules.ServeUnits && kettle.currentCookedTeaAmount >= brewable - 0.01f)
            {
                _serveUnits = GalleyRules.ServeUnits;
                BeginServing();
                return;
            }
            if (Time.time >= _heatingSince + GalleyRules.MaxHeatingSeconds)
            {
                Fail("it never came to the boil");
                return;
            }

            var stove = GalleyStove.StoveOf(cookable);
            int logs = GalleyStove.LogsToBrew(stove, cookable, Mathf.Max(0f, brewable - kettle.currentCookedTeaAmount));
            bool burning = GalleyStove.BurningFuel(stove).Count > 0;
            if (logs == 0 || (logs < 0 && burning))
                return; // the fire will do (or does all it can): wait

            int free = Mathf.Max(0, GalleyStove.MaxLogs(stove) - GalleyStove.Logs(stove));
            logs = logs < 0 ? free : logs;
            if (logs <= 0)
                return;
            if (_refuels >= GalleyRules.MaxRefuels)
            {
                Fail("the fire keeps dying");
                return;
            }
            var wood = GalleyInventory.Firewood()
                .OrderBy(w => (GalleyInventory.Where(w) - stove.transform.position).sqrMagnitude).Take(logs).ToList();
            if (wood.Count == 0)
            {
                if (!burning)
                    Fail("we're out of firewood");
                return;
            }
            _refuels++;
            var steps = new List<GalleyStep>();
            AddFireSteps(steps, wood, stove);
            _stage = Stage.Refuelling;
            CrewDebugLog.Debug(Phase, Name + ": feeding the fire again (" + wood.Count + " logs, run " + _refuels + ")");
            Submit(new GalleyTask("Stoke the fire (" + DrinkName + ")", Liquid, steps, "bark.steward.stoke"), CommandSource.Crew("steward"));
        }

        // The kettle must still be ours, on a stove.
        private bool CheckKettle()
        {
            var kettle = _setup.Kettle;
            if (!kettle || kettle.held != null)
            {
                Fail("the kettle was taken");
                return false;
            }
            if (!GalleyStove.StoveOf(kettle.GetComponent<CookableFood>()))
            {
                Fail("the kettle was taken off the stove");
                return false;
            }
            return true;
        }

        private void BeginServing()
        {
            var kettle = _setup.Kettle;
            var mug = _setup.Mug && GalleyInventory.IsFree(_setup.Mug)
                ? _setup.Mug
                : GalleyInventory.Nearest(GalleyInventory.Mugs(), kettle ? kettle.transform.position : Vector3.zero);
            if (!mug)
            {
                Fail("there's no mug");
                return;
            }
            var steps = new List<GalleyStep>
            {
                new FetchMugStep(mug),
                new PourStep(kettle, _serveUnits),
                new ServeStep(hail: Galley.Hailed(DiningCategory.Stimulants), last: _serveUnits < GalleyRules.ServeUnits),
                new ReturnMugStep(),
            };
            _stage = Stage.Serving;
            Submit(new GalleyTask("Serve " + DrinkName, Liquid, steps, null, new object[] { mug }), _source);
        }

        internal static void AddFireSteps(List<GalleyStep> steps, IEnumerable<ShipItemStoveFuel> wood, ShipItemStove stove)
        {
            foreach (var log in wood)
            {
                steps.Add(new PickUpStep(log, "firewood"));
                steps.Add(new FeedFireStep(stove));
            }
        }

        private void Fail(string reason)
        {
            Finish("failed: " + reason);
            SayFailed(Liquid, reason);
        }
    }
}
