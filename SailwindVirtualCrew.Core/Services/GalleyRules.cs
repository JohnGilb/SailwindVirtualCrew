using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>What the steward will put in the kettle for one brew (<see cref="GalleyRules.PlanBrew"/>).</summary>
    public struct BrewPlan
    {
        /// <summary>Null when the brew can be made; else what is short: "kettle", "water" or "brew".</summary>
        public string Missing;
        /// <summary>Whole units of water to draw into the kettle.</summary>
        public int WaterToAdd;
        /// <summary>Whole units of tea or coffee to add.</summary>
        public int BrewToAdd;
        /// <summary>The kettle's water once filled.</summary>
        public float WaterAfter;
        /// <summary>The kettle's tea or coffee once added.</summary>
        public float BrewAfter;

        public bool Ok => Missing == null;
        /// <summary>Units that will brew: the game brews no more than the water or the tea.</summary>
        public float Brewable => Math.Min(WaterAfter, BrewAfter);
    }

    /// <summary>What a unit of a drink does for the Captain (the game's <c>ShipItemBottle.Drink</c>).</summary>
    public struct DrinkEffect
    {
        public int Hydration;
        /// <summary>Added to the Captain's sleep (rest): coffee +10, white tea -4.</summary>
        public int Energy;
        public int Alcohol;
    }

    /// <summary>
    /// The galley's arithmetic, mirroring Sailwind 0.41.1 (docs/Galley.md): how much water and tea go in a kettle, how
    /// big a fire must be to bring a vessel to the boil and keep it there long enough to brew, and what a drink does.
    /// </summary>
    public static class GalleyRules
    {
        // ---------------------------------------------------------------- the game's liquids (LiquidType)
        public const int Water = 1;
        public const int Coffee = 10;
        public const int BlackTea = 11;
        public const int GreenTea = 12;
        public const int WhiteTea = 13;

        public static readonly int[] Brews = { Coffee, BlackTea, GreenTea, WhiteTea };

        // ---------------------------------------------------------------- serving
        /// <summary>Units the steward brings the Captain in a mug.</summary>
        public const int ServeUnits = 3;
        /// <summary>
        /// What can be poured from a kettle of the ordered brew right now: a full serving once that much is brewed;
        /// else, when everything in the kettle is brewed and no more is to come, the last of it (1 or 2 units); else
        /// 0, and it must be topped up and brewed first.
        /// </summary>
        public static int UnitsToServe(float water, float brew, float cooked, int serveUnits = ServeUnits)
        {
            const float slack = 0.01f;
            int brewed = (int)Math.Floor(Math.Min(cooked, water) + slack);
            if (brewed >= serveUnits)
                return serveUnits;
            if (brewed >= 1 && cooked >= Math.Min(brew, water) - slack)
                return brewed;
            return 0;
        }

        /// <summary>A served mug not taken in this long goes back in the kettle.</summary>
        public const float OfferSeconds = 60f;
        /// <summary>The steward calls again once, this long into the offer.</summary>
        public const float OfferReminderSeconds = 20f;
        /// <summary>Firewood runs a brew may need after the first, when the fire dies before it has brewed.</summary>
        public const int MaxRefuels = 3;
        /// <summary>A brew still not ready this long after the kettle went on is given up.</summary>
        public const float MaxHeatingSeconds = 900f;

        // ---------------------------------------------------------------- the game's heat model
        /// <summary>Heat at which a kettle boils and brews (CookableFoodKettle, ShipItemKettle.BrewTea).</summary>
        public const float BoilHeat = 1f;
        public const float MaxVesselHeat = 2f;
        /// <summary>
        /// Fuel in one piece of firewood when nothing better is known: StoveFuel.initialFuel defaults to 200 in code, but
        /// the game's firewood prefab sets 333. Callers pass the fuel of the logs they will use.
        /// </summary>
        public const float FuelPerLog = 333f;
        /// <summary>Fuel burnt per second per unit of Sun.timescale (StoveFuel.Update).</summary>
        public const float BurnPerTimescale = 100f;
        /// <summary>Kettle and pot heat gained per unit of stove heat (CookableFoodKettle/Soup.Cook).</summary>
        public const float VesselHeatPerStoveHeat = 0.033f * 0.66f;
        /// <summary>Heat a kettle or pot loses each real second (CookableFood*.Update: 50 × 5e-5).</summary>
        public const float HeatDecayPerSecond = 50f * 5e-5f;
        /// <summary>Kettle brewing rate, units per real second (ShipItemKettle.brewSpeed).</summary>
        public const float BrewUnitsPerSecond = 1f;
        /// <summary>Extra time at the boil the fire must give beyond the brewing itself.</summary>
        public const float BoilMarginSeconds = 15f;
        private const float SimulationStep = 1f;
        private const float SimulationLimit = 4f * 3600f;

        public static bool IsBrew(int liquid) => liquid >= Coffee && liquid <= WhiteTea;

        /// <summary>Rum, wine, coconut wine, mead, honey beer, rice beer and cider (LiquidType 2-8).</summary>
        public static bool IsAlcohol(int liquid) => liquid >= 2 && liquid <= 8;

        /// <summary>Units of an alcohol the steward pours: a tot of rum, a little more of the weaker drinks.</summary>
        public static int AlcoholUnits(int liquid) => liquid == 2 ? 1 : 2;

        public static string DrinkName(int liquid)
        {
            switch (liquid)
            {
                case Water: return "water";
                case 2: return "rum";
                case 3: return "wine";
                case 4: return "coconut wine";
                case 5: return "mead";
                case 6: return "honey beer";
                case 7: return "rice beer";
                case 8: return "cider";
                case Coffee: return "coffee";
                case BlackTea: return "black tea";
                case GreenTea: return "green tea";
                case WhiteTea: return "white tea";
                default: return "drink";
            }
        }

        /// <summary>The game's Liquids.GetLiquidHydration / GetLiquidEnergy / GetLiquidAlcohol for one unit.</summary>
        public static DrinkEffect EffectOf(int liquid)
        {
            int hydration;
            if (liquid == 9) hydration = -10;
            else if (liquid >= 11 || liquid == 10 || liquid == 1) hydration = 10;
            else if (liquid >= 6) hydration = 8;
            else if (liquid == 2) hydration = 4;
            else hydration = 6;

            int energy = liquid == Coffee ? 10 : liquid == BlackTea ? 4 : liquid == GreenTea ? 6 : liquid == WhiteTea ? -4 : 0;
            int alcohol = liquid == 9 || hydration == 0 ? 0 : (10 - hydration) * 3;
            return new DrinkEffect { Hydration = hydration, Energy = energy, Alcohol = alcohol };
        }

        /// <summary>
        /// What goes in the kettle: water up to its capacity, no more than there is tea to flavour it, and one unit of
        /// tea per unit of water. A kettle already holding another brew is refused (adding a new kind would throw the
        /// old away). The brew must yield at least <paramref name="serveUnits"/>.
        /// </summary>
        /// <param name="kettleOtherBrew">The kettle holds tea of another kind (its tea amount above 0).</param>
        public static BrewPlan PlanBrew(float kettleCapacity, float kettleWater, float kettleBrew, bool kettleOtherBrew,
                                        float waterAvailable, float brewAvailable, int serveUnits = ServeUnits)
        {
            var plan = new BrewPlan();
            if (kettleOtherBrew && kettleBrew > 0f)
            {
                plan.Missing = "kettle";
                return plan;
            }
            if (kettleOtherBrew)
                kettleBrew = 0f;

            // ShipItemKettle.FillWater takes whole units only, up to the room left.
            int room = Math.Max(0, (int)Math.Floor(kettleCapacity - kettleWater));
            int brewUnits = Math.Max(0, (int)Math.Floor(brewAvailable));
            int flavourable = Math.Max(0, (int)Math.Floor(kettleBrew + brewUnits - kettleWater));
            plan.WaterToAdd = Math.Min(room, Math.Min(Math.Max(0, (int)Math.Floor(waterAvailable)), flavourable));
            plan.WaterAfter = kettleWater + plan.WaterToAdd;

            int brewRoom = Math.Max(0, (int)Math.Floor(kettleCapacity - kettleBrew));
            int brewNeeded = Math.Max(0, (int)Math.Ceiling(plan.WaterAfter - kettleBrew));
            plan.BrewToAdd = Math.Min(brewNeeded, Math.Min(brewUnits, brewRoom));
            plan.BrewAfter = kettleBrew + plan.BrewToAdd;

            if (plan.Brewable < serveUnits)
                plan.Missing = kettleWater + Math.Floor(waterAvailable) < serveUnits ? "water" : "brew";
            return plan;
        }

        /// <summary>
        /// Simulates a vessel on a stove: <paramref name="heat"/> now, <paramref name="burningFuel"/> the fuel left in
        /// each log already burning, plus <paramref name="newLogs"/> fresh ones. Returns how many seconds it spends at or
        /// above the boil, and when it first gets there (-1: never).
        /// </summary>
        public static float SecondsAtBoil(float heat, IList<float> burningFuel, int newLogs, float cookEfficiency,
                                          float timescale, out float secondsToBoil, float fuelPerNewLog = FuelPerLog)
        {
            secondsToBoil = -1f;
            var fuel = new List<float>();
            if (burningFuel != null)
                foreach (var f in burningFuel)
                    if (f > 0f) fuel.Add(f);
            for (int i = 0; i < newLogs; i++)
                fuel.Add(fuelPerNewLog);

            float burn = Math.Max(0f, BurnPerTimescale * timescale) * SimulationStep;
            float atBoil = 0f;
            for (float t = 0f; t < SimulationLimit; t += SimulationStep)
            {
                float burnt = 0f;
                for (int i = 0; i < fuel.Count; i++)
                {
                    float b = Math.Min(burn, fuel[i]);
                    fuel[i] -= b;
                    burnt += b;
                }
                heat = Math.Min(MaxVesselHeat, heat + burnt * cookEfficiency * VesselHeatPerStoveHeat);
                heat = Math.Max(0f, heat - HeatDecayPerSecond * SimulationStep);
                if (heat >= BoilHeat)
                {
                    if (secondsToBoil < 0f) secondsToBoil = t + SimulationStep;
                    atBoil += SimulationStep;
                }
                else if (burnt <= 0f)
                    break; // cooling with nothing burning: it will never boil again
            }
            return atBoil;
        }

        /// <summary>
        /// The fewest fresh logs (0 if the fire already burning will do) that keep the vessel at the boil long enough to
        /// brew <paramref name="brewUnits"/>, with room for no more than <paramref name="freeFuelSpaces"/>. -1: not
        /// even a full stove will.
        /// </summary>
        public static int LogsToBrew(float heat, IList<float> burningFuel, int freeFuelSpaces, float cookEfficiency,
                                     float timescale, float brewUnits, float fuelPerNewLog = FuelPerLog)
        {
            float needed = brewUnits / BrewUnitsPerSecond + BoilMarginSeconds;
            for (int logs = 0; logs <= Math.Max(0, freeFuelSpaces); logs++)
            {
                if (SecondsAtBoil(heat, burningFuel, logs, cookEfficiency, timescale, out _, fuelPerNewLog) >= needed)
                    return logs;
            }
            return -1;
        }
    }
}
