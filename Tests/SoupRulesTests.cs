using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The galley's soup arithmetic (docs/Galley.md), with foods as the game has them.</summary>
    [TestFixture]
    public class SoupRulesTests
    {
        private const float SeaTimescale = 0.008f;
        private const float StoveEfficiency = 0.4f;

        // From opened crates (dried, so keeping): cooked lamb (50, protein), goat cheese (21), a raw orange (24.4 ready,
        // 1.6 to cook; vitamins). Raw fish, crated (keeping) or fresh caught (spoiling).
        private static readonly SoupIngredient Lamb = new SoupIngredient(1, 50f, 0f, protein: 20f);
        private static readonly SoupIngredient Cheese = new SoupIngredient(2, 21f, 0f);
        private static readonly SoupIngredient Orange = new SoupIngredient(3, 26f, 1.6f, vitamins: 20f);
        private static readonly SoupIngredient RawFish = new SoupIngredient(4, 30f, 23f);
        private static readonly SoupIngredient FreshFish = new SoupIngredient(5, 30f, 23f, spoilRate: 1f / 30f);

        [Test]
        public void AnAllCookedSoupFeedsAQuarterMoreThanEatingTheFood()
        {
            // Eaten, cheese gives 21 x 1.5; in a soup all cooked, a quarter more.
            Assert.That(SoupRules.HungerOf(21f), Is.EqualTo(21f * 1.5f * 1.25f).Within(0.001f));
            Assert.That(SoupRules.HungerOf(21f, cookedShare: 0f), Is.EqualTo(21f * 1.5f).Within(0.001f));
            Assert.That(SoupRules.EnergyFor(SoupRules.HungerOf(21f)), Is.EqualTo(21f).Within(0.001f));
        }

        [Test]
        public void TheSoupFillsTheHungerWithoutOverfilling()
        {
            // Hunger 60 takes 32 energy: the orange (26) comes nearest; cheese with it would make 47.
            var plan = SoupRules.PlanSoup(40f, 10f, 0f, 0f, 0f, 0f, 30f, new[] { Lamb, Cheese, Orange });
            Assert.That(plan.Ok, Is.True, plan.Missing);
            Assert.That(plan.Ingredients, Is.EqualTo(new[] { Orange.Id }));
            Assert.That(plan.GainAfter, Is.LessThanOrEqualTo(60f));
            // Water for the food (26 / 6 = 4.3 -> 5) and a spare unit.
            Assert.That(plan.WaterToAdd, Is.EqualTo(6));

            // Hunger 100 takes 53: the lamb (50) comes nearer than orange and cheese (47).
            plan = SoupRules.PlanSoup(0f, 10f, 0f, 0f, 0f, 0f, 30f, new[] { Lamb, Cheese, Orange });
            Assert.That(plan.Ingredients, Is.EqualTo(new[] { Lamb.Id }));
            Assert.That(plan.GainAfter, Is.LessThanOrEqualTo(100f));
            Assert.That(plan.WaterAfter * SoupRules.EnergyPerWater, Is.GreaterThanOrEqualTo(plan.EnergyAfter));
        }

        [Test]
        public void SpoilingFoodGoesInFirst()
        {
            // Hunger 80 takes 42.7. Fresh fish (30) first, then what comes nearest the rest: nothing (cheese makes 51).
            var plan = SoupRules.PlanSoup(20f, 10f, 0f, 0f, 0f, 0f, 30f, new[] { Cheese, Orange, FreshFish });
            Assert.That(plan.Ingredients, Is.EqualTo(new[] { FreshFish.Id }));
            // Crated (keeping), the fish goes in only as the closest fill: 30, against orange 26 or cheese 21 (two make 47).
            plan = SoupRules.PlanSoup(20f, 10f, 0f, 0f, 0f, 0f, 30f, new[] { Cheese, Orange, RawFish });
            Assert.That(plan.Ingredients, Is.EqualTo(new[] { RawFish.Id }));
        }

        [Test]
        public void RawAndCookedAreAlikeUnlessSpoiling()
        {
            // Hunger 40 takes 21.3: the cheese fits it; the keeping raw fish (30) would overfill.
            var plan = SoupRules.PlanSoup(60f, 10f, 0f, 0f, 0f, 0f, 30f, new[] { RawFish, Cheese });
            Assert.That(plan.Ingredients, Is.EqualTo(new[] { Cheese.Id }));
            // Spoiling, it still doesn't go in past the hunger.
            plan = SoupRules.PlanSoup(60f, 10f, 0f, 0f, 0f, 0f, 30f, new[] { FreshFish, Cheese });
            Assert.That(plan.Ingredients, Is.EqualTo(new[] { Cheese.Id }));
        }

        [Test]
        public void ALowNutrientComesFirstEvenPastTheHunger()
        {
            // Hunger 10 (5.3 energy): nothing fits, but short of vitamins the orange goes in, not the smaller cheese.
            var plan = SoupRules.PlanSoup(90f, 10f, 0f, 0f, 0f, 0f, 30f, new[] { Cheese, Orange, Lamb }, captainVitamins: 10f);
            Assert.That(plan.Ingredients, Is.EqualTo(new[] { Orange.Id }));
            // Short of both: the orange and the lamb, ahead of spoiling fish (a bigger pot, to carry them).
            plan = SoupRules.PlanSoup(50f, 20f, 0f, 0f, 0f, 0f, 30f, new[] { FreshFish, Cheese, Orange, Lamb },
                captainVitamins: 10f, captainProtein: 10f);
            Assert.That(plan.Ingredients, Is.EquivalentTo(new[] { Orange.Id, Lamb.Id }));
            // Vitamins already in the pot will do.
            plan = SoupRules.PlanSoup(90f, 10f, 4f, 10f, 0f, 0f, 30f, new[] { Cheese, Orange }, captainVitamins: 10f, potVitamins: 5f);
            Assert.That(plan.Ingredients, Is.Empty);
        }

        [Test]
        public void TheClosestFillIsFound()
        {
            var items = new[] { new SoupIngredient(1, 20f, 0f), new SoupIngredient(2, 15f, 0f), new SoupIngredient(3, 14f, 0f),
                                new SoupIngredient(4, 12f, 0f) };
            // 30: 15 + 14 = 29 beats 20 alone or 20 + ... (none); greedy biggest-first would stop at 20.
            var fill = SoupRules.ClosestFill(items, 30f);
            Assert.That(fill.Sum(f => f.Energy), Is.EqualTo(29f));
            Assert.That(SoupRules.ClosestFill(items, 5f), Is.Empty);
        }

        [Test]
        public void AtLeastOneItemEvenIfItOverfills()
        {
            // Hunger 10 takes 5 energy: nothing fits, so the smallest (the cheese).
            var plan = SoupRules.PlanSoup(90f, 10f, 0f, 0f, 0f, 0f, 30f, new[] { Lamb, Cheese, Orange });
            Assert.That(plan.Ok, Is.True, plan.Missing);
            Assert.That(plan.Ingredients, Is.EqualTo(new[] { Cheese.Id }));
            // Served, only what the hunger takes goes in the bowl; the rest stays in the pot.
            float share = SoupRules.PortionShare(90f, plan.WaterAfter, plan.EnergyAfter, 0f);
            Assert.That(SoupRules.HungerOf(plan.EnergyAfter * share), Is.EqualTo(10f).Within(0.5f));
        }

        [Test]
        public void SoupAlreadyInThePotIsUsedFirst()
        {
            // 8 water and 40 cooked energy (75 hunger) already: hunger 60 needs nothing more.
            var plan = SoupRules.PlanSoup(40f, 10f, 8f, 40f, 0f, 0f, 30f, new[] { Lamb });
            Assert.That(plan.Ok, Is.True, plan.Missing);
            Assert.That(plan.Ingredients, Is.Empty);
            Assert.That(plan.WaterToAdd, Is.EqualTo(0));
            // With no food aboard, the pot's soup will do.
            Assert.That(SoupRules.PlanSoup(40f, 10f, 8f, 40f, 0f, 0f, 0f, new SoupIngredient[0]).Ok, Is.True);
        }

        [Test]
        public void SpoiledFoodAndPotsAreRefused()
        {
            var spoiled = new SoupIngredient(9, 30f, 0f, spoiled: 0.8f);
            Assert.That(SoupRules.PlanSoup(40f, 10f, 0f, 0f, 0f, 0f, 30f, new[] { spoiled }).Missing, Is.EqualTo("food"));
            Assert.That(SoupRules.PlanSoup(40f, 10f, 5f, 20f, 0f, 0.7f, 30f, new[] { Lamb }).Missing, Is.EqualTo("pot_spoiled"));
        }

        [Test]
        public void NoWaterNoSoup()
        {
            var plan = SoupRules.PlanSoup(40f, 10f, 0f, 0f, 0f, 0f, 1f, new[] { Cheese });
            Assert.That(plan.Missing, Is.EqualTo("water"));
            Assert.That(SoupRules.PlanSoup(40f, 10f, 0f, 0f, 0f, 0f, 30f, new SoupIngredient[0]).Missing, Is.EqualTo("food"));
        }

        [Test]
        public void TheLastFewUnitsAreServedRatherThanLeftInThePot()
        {
            // Hunger 30 takes 30 of the 75 this pot gives: 0.4, leaving 4.8 of 8 water.
            Assert.That(SoupRules.PortionShare(70f, 8f, 40f, 0f), Is.EqualTo(0.4f).Within(0.001f));
            // Less than a sip would be left: all of it.
            Assert.That(SoupRules.PortionShare(70f, 1.5f, 40f, 0f), Is.EqualTo(1f));
        }

        [Test]
        public void ACheeseSoupIsReadyOnOneLog()
        {
            // Cold pot, nothing burning, nothing to cook: just bring it to the boil.
            Assert.That(SoupRules.Ready(0f, 21f, 0f), Is.False);
            Assert.That(SoupRules.LogsToCook(0f, 21f, 0f, null, 4, StoveEfficiency, SeaTimescale), Is.EqualTo(1));
            float seconds = SoupRules.SecondsToReady(0f, 21f, 0f, null, 1, StoveEfficiency, SeaTimescale);
            Assert.That(seconds, Is.GreaterThan(60f).And.LessThan(420f));
        }

        [Test]
        public void RawFoodNeedsABiggerFire()
        {
            int ready = SoupRules.LogsToCook(0f, 21f, 0f, null, 4, StoveEfficiency, SeaTimescale);
            int raw = SoupRules.LogsToCook(0f, 30f, 23f, null, 4, StoveEfficiency, SeaTimescale);
            Assert.That(raw == -1 || raw > ready, Is.True, "raw " + raw + " vs ready " + ready);
            // A hot pot already cooked is ready at once.
            Assert.That(SoupRules.SecondsToReady(1.2f, 21f, 0f, null, 0, StoveEfficiency, SeaTimescale), Is.EqualTo(0f));
        }

        [Test]
        public void StewardPoliciesKeepTheirDefaultsForOldSaves()
        {
            var s = new StewardSettings();
            Assert.That(s.PreferSoup, Is.False);
            Assert.That(s.IsHailed(DiningCategory.Water), Is.False);
            Assert.That(s.IsHailed(DiningCategory.Food), Is.False);
            Assert.That(s.IsHailed(DiningCategory.Stimulants), Is.True);
            Assert.That(s.IsHailed(DiningCategory.Soup), Is.True);

            s.SetHailed(DiningCategory.Water, true);
            s.SetHailed(DiningCategory.Soup, false);
            Assert.That(s.IsHailed(DiningCategory.Water), Is.True);
            Assert.That(s.IsHailed(DiningCategory.Soup), Is.False);

            var restored = new StewardSettings();
            restored.RestorePolicies(StewardSettings.CurrentVersion, true, s.HailMask);
            Assert.That(restored.PreferSoup, Is.True);
            Assert.That(restored.HailMask, Is.EqualTo(s.HailMask));

            restored.RestorePolicies(2, true, 0);
            Assert.That(restored.PreferSoup, Is.False);
            Assert.That(restored.HailMask, Is.EqualTo(StewardSettings.DefaultHailMask));
            Assert.That(SoupRules.Categories.Select(SoupRules.CategoryName).Distinct().Count(), Is.EqualTo(5));
        }
    }
}
