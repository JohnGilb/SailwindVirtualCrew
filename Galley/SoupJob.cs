using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>Everything a soup will use, chosen from what's aboard (<see cref="Survey"/>).</summary>
    internal sealed class SoupSetup
    {
        internal ShipItemSoup Pot;
        internal ShipItemStove Stove;
        internal SoupPlan Plan;
        internal readonly List<KeyValuePair<ShipItemBottle, int>> Water = new List<KeyValuePair<ShipItemBottle, int>>();
        internal readonly List<ShipItemFood> Food = new List<ShipItemFood>();
        internal readonly List<ShipItemStoveFuel> Wood = new List<ShipItemStoveFuel>();
        /// <summary>The pot already holds enough soup, hot and cooked: straight to serving.</summary>
        internal bool ReadyToServe;
        /// <summary>The pot's soup has gone off: the steward empties it first, and the soup is planned as in an empty pot.</summary>
        internal bool EmptyFirst;

        public override string ToString() =>
            "pot '" + (Pot ? Pot.name : "-") + "', stove '" + (Stove ? Stove.name : "-") + "', water +" + (Plan?.WaterToAdd ?? 0)
            + ", food [" + string.Join(", ", Food.Select(f => f ? f.name : "-").ToArray()) + "], logs " + Wood.Count
            + (Plan != null ? ", pot then gives " + Plan.GainAfter.ToString("0") + " hunger" : "")
            + (ReadyToServe ? ", ready to serve" : "") + (EmptyFirst ? ", emptying the spoiled soup first" : "");

        internal static string Survey(out SoupSetup setup)
        {
            setup = new SoupSetup();
            var pots = GalleyInventory.Pots();
            if (pots.Count == 0)
                return "pot";
            // A pot of good soup first (the most in it), then an empty one; failing those, one gone off, emptied first.
            var pot = pots
                .Where(p => !Spoiled(p))
                .OrderByDescending(p => p.currentWater > 0f ? p.currentEnergy + p.currentUncookedEnergy + 1f : 0f)
                .FirstOrDefault();
            if (!pot)
            {
                pot = pots.Where(p => p.held == null).OrderByDescending(p => p.GetCapacity()).FirstOrDefault();
                if (!pot)
                    return "pot_spoiled";
                setup.EmptyFirst = true;
            }
            setup.Pot = pot;
            var cookable = pot.GetComponent<CookableFood>();
            var on = GalleyStove.StoveOf(cookable);
            float heat = cookable ? cookable.GetCurrentHeat() : 0f;
            // Emptied first, it's planned as an empty pot.
            bool empty = setup.EmptyFirst;
            float energy = empty ? 0f : pot.currentEnergy + pot.currentUncookedEnergy;

            // Stove: the one it sits on, else the nearest with room (not a smoker).
            var stoves = GalleyInventory.Stoves(smokers: false);
            var stove = on && !GalleyStove.IsSmoker(on) ? on
                : GalleyInventory.Nearest(stoves.Where(s => GalleyStove.FreeSlot(s) != null), pot.transform.position);
            if (!stove)
                return stoves.Count == 0 ? "stove" : "stove_full";
            setup.Stove = stove;

            var foods = GalleyInventory.Foods().Where(f => !Claimed(f)).ToList();
            var ingredients = foods.Select((f, i) =>
            {
                Vector2 e = f.GetActualAndPotentialEnergy();
                var state = f.GetComponent<FoodState>();
                return new SoupIngredient(i, e.x + e.y, e.y, state ? state.spoiled : 0f, SpoilRate(state),
                    VirtualCrewManager.GetFoodVitaminsPerBite(f), VirtualCrewManager.GetFoodProteinPerBite(f));
            }).ToList();
            var water = GalleyInventory.WaterSources();
            setup.Plan = SoupRules.PlanSoup(PlayerNeeds.food, pot.GetCapacity(), empty ? 0f : pot.currentWater, energy,
                empty ? 0f : pot.currentUncookedEnergy, empty ? 0f : SpoiledShare(pot), GalleyInventory.Units(water), ingredients,
                PlayerNeeds.vitamins, PlayerNeeds.protein, empty ? 0f : pot.currentVitamins, empty ? 0f : pot.currentProtein);
            if (!setup.Plan.Ok)
                return setup.Plan.Missing;

            setup.Food.AddRange(setup.Plan.Ingredients.Select(i => foods[i]));
            BrewSetup.Allocate(water, setup.Plan.WaterToAdd, pot.transform.position, b => Mathf.FloorToInt(b.health), setup.Water);

            if (!empty && setup.Food.Count == 0 && setup.Plan.WaterToAdd == 0 && SoupRules.Ready(heat, energy, pot.currentUncookedEnergy))
            {
                setup.ReadyToServe = true;
                return null;
            }

            // The fire: what is burning, the pot's heat if it's already there, and the cooking still to do.
            if (on != stove)
                heat = 0f;
            int free = Mathf.Max(0, GalleyStove.MaxLogs(stove) - GalleyStove.Logs(stove));
            int logs = LogsToCook(stove, heat, setup.Plan.EnergyAfter, setup.Plan.UncookedAfter);
            if (logs < 0)
                logs = free; // even a full fire may not do: as much as it takes, and the job feeds it again
            if (logs > 0)
            {
                var wood = GalleyInventory.Firewood();
                if (wood.Count < logs)
                    return "firewood";
                setup.Wood.AddRange(wood.OrderBy(w => (GalleyInventory.Where(w) - stove.transform.position).sqrMagnitude).Take(logs));
            }
            return null;
        }

        internal static int LogsToCook(ShipItemStove stove, float heat, float energy, float uncooked)
        {
            if (!stove)
                return -1;
            int free = Mathf.Max(0, GalleyStove.MaxLogs(stove) - GalleyStove.Logs(stove));
            float timescale = Sun.sun != null ? Sun.sun.timescale : 0.008f;
            return SoupRules.LogsToCook(heat, energy, uncooked, GalleyStove.BurningFuel(stove), free, GalleyStove.Efficiency(stove),
                timescale, GalleyStove.FreshLogFuel());
        }

        /// <summary>How fast it is spoiling (FoodState.Update, cold): 0 once dried (opened crates dry it) or smoked.</summary>
        internal static float SpoilRate(FoodState state) =>
            !state || state.spoilDuration <= 0f ? 0f
            : Mathf.Max(0f, (1f - state.dried) * (1f - state.smoked)) / state.spoilDuration;

        internal static float SpoiledShare(ShipItemSoup pot)
        {
            float total = pot.currentEnergy + pot.currentUncookedEnergy;
            return total > 0f ? pot.currentSpoiled / total : 0f;
        }

        private static bool Spoiled(ShipItemSoup pot) =>
            pot.currentWater > 0f && pot.currentEnergy + pot.currentUncookedEnergy > 0f && SpoiledShare(pot) > SoupRules.MaxSpoiled;

        // Food another task already has its eye on.
        internal static bool Claimed(ShipItemFood food)
        {
            var board = VirtualCrewManager.Instance?.Tasks;
            return board != null && board.Tasks.Any(t => t.Status != CrewTaskStatus.Finished
                && ((t is StewardFoodTask f && f.Food == food) || (t.Claims?.Contains(food) ?? false)));
        }
    }

    /// <summary>
    /// Cook a soup and serve the Captain a bowlful (docs/Galley.md): prepare (water in the pot, the pot on the stove,
    /// the fire fed, the food carried to the pot), cook (feeding the fire again if it dies) until it is hot and cooked,
    /// then ladle what the Captain's hunger takes into a copy of the pot and bring it. The rest stays in the pot.
    /// </summary>
    internal sealed class SoupJob : GalleyJob
    {
        private enum Stage { Preparing, Cooking, Refuelling, Serving }

        private const float MinCookingSeconds = 900f;
        private const float MaxCookingSeconds = 3600f;

        private SoupSetup _setup;
        private readonly CommandSource _source;
        private Stage _stage;
        private int _refuels;
        private float _cookingSince;
        private float _cookingLimit = MinCookingSeconds;
        private bool _resume;

        internal SoupJob(SoupSetup setup, CommandSource source)
        {
            _setup = setup;
            _source = source;
        }

        internal override string Name => "soup";

        internal override string Describe()
        {
            var pot = _setup.Pot;
            string state = pot
                ? " pot water " + pot.currentWater.ToString("0.#") + ", energy " + (pot.currentEnergy + pot.currentUncookedEnergy).ToString("0.#")
                  + " (" + pot.currentUncookedEnergy.ToString("0.#") + " to cook), heat "
                  + (pot.GetComponent<CookableFood>()?.GetCurrentHeat() ?? 0f).ToString("0.00")
                : " no pot";
            return Name + ": " + _stage + (Current != null ? " [" + Current + " " + Current.Status + "]" : "") + ";" + state;
        }

        internal override void Start() => Start(_setup);

        private void Start(SoupSetup setup)
        {
            if (setup.ReadyToServe)
            {
                BeginServing();
                return;
            }

            var steps = new List<GalleyStep>();
            var on = GalleyStove.StoveOf(setup.Pot ? setup.Pot.GetComponent<CookableFood>() : null);
            // The pot goes to the water and then the stove, unless it already sits there with all the water it needs.
            if (setup.Plan.WaterToAdd > 0 || on != setup.Stove || setup.EmptyFirst)
            {
                steps.Add(new PickUpStep(setup.Pot, "pot"));
                // Gone off: tipped out first.
                if (setup.EmptyFirst)
                    steps.Add(new EmptyPotStep());
                foreach (var water in setup.Water)
                    steps.Add(new FillWaterStep(water.Key, water.Value));
                steps.Add(new SetOnStoveStep(setup.Stove));
            }
            BrewJob.AddFireSteps(steps, setup.Wood, setup.Stove);
            // The food is carried to the pot, one item at a time.
            foreach (var food in setup.Food)
            {
                steps.Add(new PickUpStep(food, FoodPortion.FoodName(food)));
                steps.Add(new AddFoodToPotStep(setup.Pot));
            }

            StartCooking(setup);
            if (steps.Count == 0)
                return;

            _stage = Stage.Preparing;
            var claims = new List<object> { setup.Pot };
            claims.AddRange(setup.Food.Cast<object>());
            if (!Submit(new GalleyTask("Cook a soup", 0, steps, "bark.steward.soup", claims) { Dish = "soup" }, _source))
                Finish("failed: no task board");
        }

        // How long the cooking may take: what the fire needs, with room to spare.
        private void StartCooking(SoupSetup setup)
        {
            _stage = Stage.Cooking;
            _cookingSince = Time.time;
            float timescale = Sun.sun != null ? Sun.sun.timescale : 0.008f;
            float expected = SoupRules.SecondsToReady(0f, setup.Plan?.EnergyAfter ?? 1f, setup.Plan?.UncookedAfter ?? 0f, null,
                Mathf.Max(1, GalleyStove.MaxLogs(setup.Stove)), GalleyStove.Efficiency(setup.Stove), timescale);
            _cookingLimit = Mathf.Clamp(expected < 0f ? MaxCookingSeconds : expected * 1.5f + 180f, MinCookingSeconds, MaxCookingSeconds);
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

        // After an interruption: plan again from the pot and stove as they are now.
        private void Resume()
        {
            _resume = false;
            if (_stage == Stage.Serving)
            {
                BeginServing();
                return;
            }
            if (_stage == Stage.Cooking)
                return; // nothing was in hand

            string missing = SoupSetup.Survey(out var setup);
            if (missing != null)
            {
                Fail("after the save, " + StewardOrderDialog.MissingText(missing));
                return;
            }
            _setup = setup;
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
                        Fail("the soup could not be put on: " + CurrentReason);
                        return;
                    }
                    _stage = Stage.Cooking;
                    return;

                case Stage.Refuelling:
                    if (!CurrentDone)
                    {
                        CheckPot();
                        return;
                    }
                    if (!CurrentCompleted)
                    {
                        Fail("the fire could not be fed: " + CurrentReason);
                        return;
                    }
                    _stage = Stage.Cooking;
                    return;

                case Stage.Cooking:
                    TickCooking();
                    return;

                case Stage.Serving:
                    if (!CurrentDone)
                        return;
                    if (!CurrentCompleted)
                        Fail("the soup could not be served: " + CurrentReason);
                    else
                        Finish(Current.Served ? "served" : "declined");
                    return;
            }
        }

        private void TickCooking()
        {
            if (!CheckPot())
                return;
            var pot = _setup.Pot;
            var cookable = pot.GetComponent<CookableFood>();
            float heat = cookable ? cookable.GetCurrentHeat() : 0f;
            float energy = pot.currentEnergy + pot.currentUncookedEnergy;
            if (SoupRules.Ready(heat, energy, pot.currentUncookedEnergy))
            {
                BeginServing();
                return;
            }
            if (Time.time >= _cookingSince + _cookingLimit)
            {
                Fail("it never cooked through");
                return;
            }

            var stove = GalleyStove.StoveOf(cookable);
            int logs = SoupSetup.LogsToCook(stove, heat, energy, pot.currentUncookedEnergy);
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
            BrewJob.AddFireSteps(steps, wood, stove);
            _stage = Stage.Refuelling;
            CrewDebugLog.Debug(Phase, Name + ": feeding the fire again (" + wood.Count + " logs, run " + _refuels + ")");
            Submit(new GalleyTask("Stoke the fire (soup)", 0, steps, "bark.steward.stoke") { Dish = "soup" }, CommandSource.Crew("steward"));
        }

        // The pot must still be ours, on a stove.
        private bool CheckPot()
        {
            var pot = _setup.Pot;
            if (!pot || pot.held != null)
            {
                Fail("the pot was taken");
                return false;
            }
            if (!GalleyStove.StoveOf(pot.GetComponent<CookableFood>()) && !_setup.ReadyToServe)
            {
                Fail("the pot was taken off the stove");
                return false;
            }
            return true;
        }

        private void BeginServing()
        {
            var pot = _setup.Pot;
            if (!pot)
            {
                Fail("the pot is gone");
                return;
            }
            var steps = new List<GalleyStep>
            {
                // The share is worked out as it's ladled, from how hungry the Captain is by then.
                new LadleStep(pot, p => SoupRules.PortionShare(PlayerNeeds.food, p.currentWater, p.currentEnergy,
                    p.currentUncookedEnergy)),
                new ServeStep(hail: Galley.Hailed(DiningCategory.Soup)),
                new ReturnMugStep(),
            };
            _stage = Stage.Serving;
            Submit(new GalleyTask("Serve soup", 0, steps, null, new object[] { pot }) { Dish = "soup" }, _source);
        }

        private void Fail(string reason)
        {
            Finish("failed: " + reason);
            SayFailed("soup", reason);
        }
    }

    /// <summary>Pour the Captain a drink from a bottle or barrel aboard (rum, wine...) and serve it.</summary>
    internal sealed class DrinkJob : GalleyJob
    {
        private readonly int _liquid;
        // The bottles it's drawn from and how much from each: a tot from one, or a measured oblivion from several.
        private readonly List<KeyValuePair<ShipItemBottle, int>> _draws;
        private readonly ShipItemBottle _mug;
        private readonly CommandSource _source;
        private readonly int _hours;
        private bool _resume;

        internal DrinkJob(int liquid, List<KeyValuePair<ShipItemBottle, int>> draws, ShipItemBottle mug, CommandSource source, int hours = 0)
        {
            _liquid = liquid;
            _draws = draws;
            _mug = mug;
            _source = source;
            _hours = hours;
        }

        internal override string Name => "pour " + GalleyRules.DrinkName(_liquid)
            + (_hours > 0 ? " (" + _draws.Sum(d => d.Value) + " units, " + _hours + " hours more sleep)" : "");

        internal override string Describe() =>
            Name + (Current != null ? ": [" + Current + " " + Current.Status + "]" : "");

        internal override void Start()
        {
            var draws = _draws.Where(d => d.Key).ToList();
            if (draws.Count == 0)
            {
                Finish("failed: the bottle is gone");
                return;
            }
            var steps = new List<GalleyStep>();
            var claims = new List<object>(draws.Select(d => (object)d.Key));
            if (_mug)
            {
                steps.Add(new FetchMugStep(_mug));
                claims.Add(_mug);
            }
            foreach (var draw in draws)
                steps.Add(new DrawStep(draw.Key, draw.Value));
            steps.Add(new ServeStep(hail: Galley.Hailed(DiningCategory.Alcohol)));
            steps.Add(new ReturnMugStep());
            if (!Submit(new GalleyTask("Pour " + GalleyRules.DrinkName(_liquid), _liquid, steps, null, claims) { OblivionHours = _hours }, _source))
                Finish("failed: no task board");
        }

        internal override void Interrupt(string reason)
        {
            if (FinishIfServed(reason))
                return;
            CancelCurrent(reason);
            ForgetCurrent();
            _resume = true;
        }

        internal override void Tick()
        {
            if (_resume)
            {
                _resume = false;
                Start();
                return;
            }
            if (!CurrentDone)
                return;
            if (!CurrentCompleted)
            {
                Finish("failed: " + CurrentReason);
                SayFailed(_liquid, CurrentReason);
            }
            else
                Finish(Current.Served ? "served" : "declined");
        }
    }
}
