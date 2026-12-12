using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class SuppliesPlannerTests
    {
        private static FoodOffer Food(float energy, float protein, float vitamins, double price, int available = int.MaxValue) =>
            new FoodOffer(new Nutrition(energy, protein, vitamins), price, available);

        private static readonly Nutrition Nothing = new Nutrition();

        private static double Cost(IList<FoodOffer> offers, int[] counts) => offers.Select((o, i) => o.Price * counts[i]).Sum();

        private static bool Meets(IList<FoodOffer> offers, int[] counts, Nutrition aboard, int days) =>
            aboard.Energy + offers.Select((o, i) => o.Each.Energy * counts[i]).Sum() >= 48f * days - 0.01f
            && aboard.Protein + offers.Select((o, i) => o.Each.Protein * counts[i]).Sum() >= 4.8f * days - 0.01f
            && aboard.Vitamins + offers.Select((o, i) => o.Each.Vitamins * counts[i]).Sum() >= 4.8f * days - 0.01f;

        [Test]
        public void MixesAreAsCheapAsABruteForceSearchFinds()
        {
            var random = new Random(7);
            for (int round = 0; round < 60; round++)
            {
                var offers = Enumerable.Range(0, 3).Select(_ => Food(8 + random.Next(30), random.Next(8), random.Next(8), 1 + random.Next(20))).ToList();
                var aboard = new Nutrition(random.Next(40), random.Next(5), random.Next(5));
                int days = 1 + random.Next(4), slots = 4 + random.Next(16);
                double best = double.MaxValue;
                for (int a = 0; a <= slots; a++)
                    for (int b = 0; a + b <= slots; b++)
                        for (int c = 0; a + b + c <= slots; c++)
                        {
                            var counts = new[] { a, b, c };
                            if (Meets(offers, counts, aboard, days))
                                best = Math.Min(best, Cost(offers, counts));
                        }
                var plan = SuppliesPlanner.Plan(offers, aboard, days, slots);
                if (best < double.MaxValue)
                {
                    Assert.That(plan.Days, Is.EqualTo(days), "round " + round);
                    Assert.That(Meets(offers, plan.Counts, aboard, days), "round " + round);
                    Assert.That(Cost(offers, plan.Counts), Is.EqualTo(best).Within(0.001), "round " + round);
                }
                Assert.That(plan.Pieces, Is.LessThanOrEqualTo(slots));
            }
        }

        [Test]
        public void FewSlotsMeanDenserFood()
        {
            var offers = new[] { Food(10, 1, 1, 1), Food(40, 4, 4, 10) };
            Assert.That(SuppliesPlanner.Plan(offers, Nothing, 5, 100).Counts, Is.EqualTo(new[] { 24, 0 }));
            var tight = SuppliesPlanner.Plan(offers, Nothing, 5, 12);
            Assert.That(tight.Days, Is.EqualTo(5));
            Assert.That(tight.Pieces, Is.LessThanOrEqualTo(12));
            Assert.That(tight.Counts[1], Is.GreaterThan(0));
        }

        [Test]
        public void WhenNothingFitsItBuysForTheMostDaysThatDo()
        {
            var plan = SuppliesPlanner.Plan(new[] { Food(48, 4.8f, 4.8f, 10) }, Nothing, 30, 14);
            Assert.That(plan.Days, Is.EqualTo(14));
            Assert.That(plan.Pieces, Is.EqualTo(14));
            Assert.That(SuppliesPlanner.Plan(new[] { Food(48, 4.8f, 4.8f, 10) }, Nothing, 30, 0).Pieces, Is.Zero);
        }

        [Test]
        public void FoodAboardCounts()
        {
            var offers = new[] { Food(48, 4.8f, 4.8f, 10) };
            Assert.That(SuppliesPlanner.Plan(offers, new Nutrition(480, 48, 48), 10, 50).Pieces, Is.Zero);
            Assert.That(SuppliesPlanner.Plan(offers, new Nutrition(480, 48, 24), 10, 50).Pieces, Is.EqualTo(5), "only vitamins are short");
        }

        [Test]
        public void ANutrientNotForSaleIsReportedAndTheRestBought()
        {
            var plan = SuppliesPlanner.Plan(new[] { Food(48, 4.8f, 0, 10) }, Nothing, 10, 50);
            Assert.That(plan.ShortOfVitamins);
            Assert.That(plan.ShortOfProtein, Is.False);
            Assert.That(plan.Days, Is.EqualTo(10));
            Assert.That(plan.Pieces, Is.EqualTo(10));
        }

        [Test]
        public void ScarceFruitDoesNotHoldBackTheRest()
        {
            var plan = SuppliesPlanner.Plan(new[] { Food(48, 4.8f, 0, 10), Food(10, 0, 4.8f, 3, available: 4) }, Nothing, 10, 50);
            Assert.That(plan.ShortOfVitamins);
            Assert.That(plan.Days, Is.EqualTo(10));
            Assert.That(plan.Counts[1], Is.EqualTo(4));
            Assert.That(plan.Counts[0], Is.EqualTo(10));
        }

        [Test]
        public void NoFoodForSaleIsSaid()
        {
            Assert.That(SuppliesPlanner.Plan(new FoodOffer[0], new Nutrition(96, 0, 0), 10, 50).NoFood);
            Assert.That(SuppliesPlanner.Plan(new FoodOffer[0], new Nutrition(960, 96, 96), 10, 50).NoFood, Is.False, "none needed");
        }

        [Test]
        public void AHundredDaysFromABigMarketIsQuick()
        {
            var random = new Random(3);
            var offers = Enumerable.Range(0, 25).Select(_ => Food(8 + random.Next(40), random.Next(9), random.Next(9), 5 + random.Next(60))).ToList();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var plan = SuppliesPlanner.Plan(offers, Nothing, 100, 240);
            Assert.That(plan.Pieces, Is.GreaterThan(0));
            Assert.That(timer.ElapsedMilliseconds, Is.LessThan(1000));
            TestContext.WriteLine(timer.ElapsedMilliseconds + " ms, " + plan.Pieces + " pieces for " + plan.Days + " days");
        }

        // ------------------------------------------------------------------ prices

        [Test]
        public void OnlyEmptyBarrelsTakeStockAndRaiseThePrice()
        {
            double cost = SuppliesPrices.Barrels(new[] { 1.0, 0.5, 1.0, 0.0, 0.25 }, k => 100 + 10 * k, 10, out var filled, out int whole);
            Assert.That(cost, Is.EqualTo(100 + 110 + 50 + 25));
            Assert.That(whole, Is.EqualTo(2));
            Assert.That(filled, Is.EqualTo(new[] { true, true, true, false, true }));
        }

        [Test]
        public void AnotherEmptyBarrelWaitsWhenThePortRunsOut()
        {
            SuppliesPrices.Barrels(new[] { 1.0, 1.0, 0.5 }, k => 100, 1, out var filled, out int whole);
            Assert.That(whole, Is.EqualTo(1));
            Assert.That(filled, Is.EqualTo(new[] { true, false, true }));
        }

        [Test]
        public void LoosePiecesPayTheirPartOfACrate()
        {
            Assert.That(SuppliesPrices.Pieces(30, 12, k => 120 + 12 * k, out int whole), Is.EqualTo(120 + 132 + 60));
            Assert.That(whole, Is.EqualTo(2));
            Assert.That(SuppliesPrices.Pieces(5, 12, k => 120, out whole), Is.EqualTo(50));
            Assert.That(whole, Is.Zero);
        }

        [Test]
        public void TheBillIsRoundedOnce()
        {
            Assert.That(SuppliesPrices.InCoin(0, 0.22), Is.Zero);
            Assert.That(SuppliesPrices.InCoin(1, 0.006), Is.EqualTo(1));
            Assert.That(SuppliesPrices.InCoin(1000, 0.22), Is.EqualTo(220));
        }

        // ------------------------------------------------------------------ words

        [Test]
        public void TheQuoteSaysWhatItCostsAndWhatCantBeHad()
        {
            var none = new List<string>();
            Assert.That(SuppliesWords.Quote(412, 900, "lions", true, true, new[] { "No lamp oil for sale here." }),
                Is.EqualTo("Resupply will run us 412 lions, Captain. No lamp oil for sale here."));
            Assert.That(SuppliesWords.Quote(412, 300, "lions", true, true, none), Is.EqualTo("Resupply is 412 lions, Captain, and we've only 300."));
            Assert.That(SuppliesWords.Quote(0, 300, "lions", false, false, none), Is.EqualTo("We want for nothing, Captain."));
            Assert.That(SuppliesWords.Quote(0, 300, "lions", false, true, none), Is.EqualTo("I can't get us anything here, Captain."));
            Assert.That(SuppliesWords.Any(new[] { "rum", "oil", "candles" }), Is.EqualTo("rum, oil or candles"));
        }

        [Test]
        public void AResupplyMadeWithoutAskingSaysWhatItCostOrWhyNot()
        {
            var remarks = new[] { "No lamp oil for sale here." };
            Assert.That(SuppliesWords.Report(412, 0, "lions", true, true, remarks), Is.EqualTo("Supplies came to 412 lions. No lamp oil for sale here."));
            Assert.That(SuppliesWords.Report(412, 300, "lions", true, false, new string[0]),
                Is.EqualTo("Supplies would be 412 lions and we've only 300, so I bought nothing."));
            Assert.That(SuppliesWords.Report(0, 300, "lions", false, false, remarks), Is.EqualTo("I couldn't get us anything here. No lamp oil for sale here."));
        }

        [Test]
        public void AnAutomaticResupplyWaitsFortyEightHoursAtThatPortAcrossMidnightAndASave()
        {
            int day = 10;
            float hour = 23.5f;
            System.Func<int> clock = () => SuppliesRules.ClockMinutes(day, hour);
            var cooldowns = new DayCooldowns(clock);
            cooldowns.Start("Gold Rock City", SuppliesRules.ResupplyCooldownMinutes);
            Assert.That(cooldowns.IsReady("Gold Rock City"), Is.False);
            Assert.That(cooldowns.IsReady("Dragon Cliffs"));

            day = 12;
            hour = 23.4f;
            var loaded = new DayCooldowns(clock);
            loaded.Restore(cooldowns.Snapshot());
            Assert.That(loaded.IsReady("Gold Rock City"), Is.False, "six minutes short");
            hour = 23.5f;
            Assert.That(loaded.IsReady("Gold Rock City"));
            loaded.Restore(null);
            Assert.That(loaded.IsReady("Gold Rock City"), "an older save has none running");
        }

        // ------------------------------------------------------------------ policies

        [Test]
        public void PoliciesSurviveTheSaveAndOlderSavesGetTheDefaults()
        {
            var set = new QuartermasterSettings();
            set.Set(SupplyAmount.Food, 50);
            set.Set(SupplyAmount.Firewood, 0);
            set.Set(SupplyAmount.Hooks, 100);
            set.SetKept(SupplyFill.Alcohol, true);
            set.SetKept(SupplyFill.Water, false);
            set.Automatic = true;
            var data = new VirtualCrewSaveData
            {
                quartermasterSettingsVersion = QuartermasterSettings.CurrentVersion,
                quartermasterKeptMask = set.KeptMask,
                quartermasterFoodDays = set.Amount(SupplyAmount.Food),
                quartermasterFirewood = set.Amount(SupplyAmount.Firewood),
                quartermasterHooks = set.Amount(SupplyAmount.Hooks),
                quartermasterAutomatic = set.Automatic,
                quartermasterResupplyNextAllowedMinute = new Dictionary<string, int> { { "Gold Rock City", 14400 } },
            };
            var loaded = ModSaveIO.FromJson(ModSaveIO.ToJson(data));
            var restored = new QuartermasterSettings();
            Restore(restored, loaded);
            Assert.That(restored.Amount(SupplyAmount.Food), Is.EqualTo(50));
            Assert.That(restored.Amount(SupplyAmount.Firewood), Is.Zero);
            Assert.That(restored.Amount(SupplyAmount.Hooks), Is.EqualTo(100));
            Assert.That(restored.IsKept(SupplyFill.Alcohol));
            Assert.That(restored.IsKept(SupplyFill.Water), Is.False);
            Assert.That(restored.IsKept(SupplyFill.Light));
            Assert.That(restored.Automatic);
            Assert.That(loaded.quartermasterResupplyNextAllowedMinute["Gold Rock City"], Is.EqualTo(14400));

            Restore(restored, new VirtualCrewSaveData());
            Assert.That(restored.Amount(SupplyAmount.Food), Is.EqualTo(10));
            Assert.That(restored.Amount(SupplyAmount.Firewood), Is.EqualTo(20));
            Assert.That(restored.Amount(SupplyAmount.Hooks), Is.EqualTo(10));
            Assert.That(restored.IsKept(SupplyFill.Alcohol), Is.False);
            Assert.That(restored.Automatic, Is.False);
            Assert.That(restored.IsKept(SupplyFill.Water));
        }

        private static void Restore(QuartermasterSettings settings, VirtualCrewSaveData data) => settings.Restore(data.quartermasterSettingsVersion,
            data.quartermasterKeptMask, data.quartermasterFoodDays, data.quartermasterFirewood, data.quartermasterHooks, data.quartermasterAutomatic);

        [Test]
        public void AnAmountNotOfferedGoesToTheNearestThatIs()
        {
            var set = new QuartermasterSettings();
            set.Set(SupplyAmount.Food, 27);
            Assert.That(set.Amount(SupplyAmount.Food), Is.EqualTo(30));
            set.Set(SupplyAmount.Food, -5);
            Assert.That(set.Amount(SupplyAmount.Food), Is.Zero);
            set.Set(SupplyAmount.Firewood, 5000);
            Assert.That(set.Amount(SupplyAmount.Firewood), Is.EqualTo(100));
        }
    }
}
