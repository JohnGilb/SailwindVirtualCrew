using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The steward's and quartermaster's rules as core services (architecture step 6).</summary>
    [TestFixture]
    public class ShipkeepingRulesTests
    {
        private static FoodOption<string> F(string name, float energy, float protein = 0f, float vitamins = 0f) =>
            new FoodOption<string>(name, energy, protein, vitamins);

        private static readonly FoodOption<string>[] Pantry =
        {
            F("bread", 30f),
            F("fish", 20f, protein: 15f),
            F("orange", 10f, vitamins: 25f),
            F("cheese", 40f, protein: 60f),
        };

        private static string Choose(float protein, float vitamins, params FoodOption<string>[] options)
        {
            Assert.That(StewardRules.TryChooseFood(options.Length > 0 ? options : Pantry, protein, vitamins, out string food), Is.True);
            return food;
        }

        [Test]
        public void FoodForWhatThePlayerLacksElseTheMostEnergyThatDoesNotOverfill()
        {
            Assert.That(Choose(50f, 10f), Is.EqualTo("orange"), "short of vitamins");
            Assert.That(Choose(10f, 50f), Is.EqualTo("cheese"), "short of protein: the most energy with protein");
            Assert.That(Choose(50f, 50f), Is.EqualTo("bread"), "cheese would overfill protein");
            Assert.That(Choose(30f, 50f), Is.EqualTo("cheese"), "cheese fits");
            Assert.That(Choose(95f, 95f, F("fish", 20f, protein: 15f), F("orange", 10f, vitamins: 25f)), Is.EqualTo("fish"),
                "nothing fits: anything with protein");
            Assert.That(StewardRules.TryChooseFood(Enumerable.Empty<FoodOption<string>>(), 50f, 50f, out string none), Is.False);
            Assert.That(none, Is.Null);
        }

        [Test]
        public void RottenFoodIsNeverBrought()
        {
            // As in play: protein nearly full, a rotten orange (its protein and vitamins gone) and good dates.
            var rotten = new FoodOption<string>("orange", 26f, 0f, 0f, 1.73f);
            Assert.That(Choose(99f, 95f, rotten, F("dates", 9f)), Is.EqualTo("dates"));
            Assert.That(StewardRules.TryChooseFood(new[] { rotten }, 50f, 50f, out string none), Is.False, "hungry is better");
            Assert.That(none, Is.Null);

            // Going off, but not yet what the game calls rotten: still food, even for a nutrient.
            var turning = new FoodOption<string>("orange", 26f, 0f, 8f, SuppliesRules.RottenAbove);
            Assert.That(Choose(50f, 10f, turning, F("dates", 9f)), Is.EqualTo("orange"));
        }

        [Test]
        public void NeedsAndTuckIn()
        {
            var s = new StewardSettings();
            Assert.That(StewardRules.NeedsWater(49f, s) && !StewardRules.NeedsWater(50f, s), Is.True);
            Assert.That(StewardRules.NeedsFood(10f, s), Is.True);
            Assert.That(StewardRules.ShouldTuckIn(s, 2f, 10f, -1f, true), Is.False, "off by default");
            s.TuckInEnabled = true;
            Assert.That(StewardRules.ShouldTuckIn(s, 2f, 10f, -1f, true), Is.True);
            Assert.That(StewardRules.ShouldTuckIn(s, 6f, 10f, -1f, true), Is.False, "not tired enough");
            Assert.That(StewardRules.ShouldTuckIn(s, 2f, 10f, 10.1f, true), Is.False, "just got up");
            Assert.That(StewardRules.ShouldTuckIn(s, 2f, 10f, -1f, false), Is.False, "cannot be carried");
        }

        [Test]
        public void BailersByWaterLevel()
        {
            var m = new MaintenanceSettings(); // 15, 35, 66
            Assert.That(MaintenanceRules.BailersWanted(0.04f, 4, 0, m, out _), Is.EqualTo(0), "below the 5% a bail stops at");
            Assert.That(MaintenanceRules.BailersWanted(0.10f, 4, 0, m, out _), Is.EqualTo(0));
            Assert.That(MaintenanceRules.BailersWanted(0.20f, 4, 0, m, out _), Is.EqualTo(1));
            Assert.That(MaintenanceRules.BailersWanted(0.40f, 4, 0, m, out _), Is.EqualTo(2));
            Assert.That(MaintenanceRules.BailersWanted(0.40f, 1, 0, m, out _), Is.EqualTo(1), "two wanted, one aboard");
            Assert.That(MaintenanceRules.BailersWanted(0.70f, 4, 0, m, out bool wake), Is.EqualTo(4));
            Assert.That(wake, Is.True, "all hands: sleeping deckhands are woken");
            Assert.That(MaintenanceRules.BailersWanted(0.70f, 0, 0, m, out _), Is.EqualTo(0));
            m.SetBailOneDeckhand(2f);
            Assert.That(MaintenanceRules.BailersWanted(0.04f, 4, 0, m, out _), Is.EqualTo(0), "thresholds under 5% act as 5%");
            Assert.That(MaintenanceRules.BailersWanted(0.051f, 4, 0, m, out _), Is.EqualTo(1));
        }

        [Test]
        public void PumpsBailBelowWhatHandsCan()
        {
            var m = new MaintenanceSettings(); // 15, 35, 66
            Assert.That(MaintenanceRules.BailersWanted(0.04f, 4, 1, m, out _), Is.EqualTo(0), "under the threshold");
            m.SetBailOneDeckhand(1f);
            Assert.That(MaintenanceRules.BailersWanted(0.01f, 4, 1, m, out _), Is.EqualTo(1));
            Assert.That(MaintenanceRules.BailersWanted(0.01f, 4, 0, m, out _), Is.EqualTo(0), "no pump");
            Assert.That(MaintenanceRules.BailersWanted(0.01f, 0, 1, m, out _), Is.EqualTo(0), "nobody to pump");
            m.SetBailAllDeckhands(1f);
            Assert.That(MaintenanceRules.BailersWanted(0.04f, 4, 1, m, out bool wake), Is.EqualTo(1), "one pump, one deckhand");
            Assert.That(wake, Is.False);
            Assert.That(MaintenanceRules.BailersWanted(0.04f, 4, 2, m, out _), Is.EqualTo(2));
            m.SetBailAllDeckhands(0f);
            Assert.That(MaintenanceRules.BailersWanted(0.005f, 4, 1, m, out _), Is.EqualTo(0), "thresholds under 1% act as 1%");
        }

        [Test]
        public void PumpStopsDryOrShortlyAfterNearlyDry()
        {
            float clock = 0f;
            Assert.That(MaintenanceRules.PumpDone(0.02f, 10f, ref clock), Is.False);
            Assert.That(clock, Is.EqualTo(0f), "the clock waits for nearly dry");
            Assert.That(MaintenanceRules.PumpDone(0f, 0.1f, ref clock), Is.True, "dry");
            Assert.That(MaintenanceRules.PumpDone(0.001f, 2f, ref clock), Is.False);
            Assert.That(MaintenanceRules.PumpDone(0.002f, 1f, ref clock), Is.False, "a leak doesn't reset the clock");
            Assert.That(MaintenanceRules.PumpDone(0.001f, 1f, ref clock), Is.True);
        }

        [Test]
        public void ScoopsLanternsAndRefills()
        {
            Assert.That(MaintenanceRules.ScoopUnits(2, 1), Is.EqualTo(MaintenanceRules.BucketUnits));
            Assert.That(MaintenanceRules.ScoopUnits(2, 2), Is.EqualTo(MaintenanceRules.MugUnits));
            var m = new MaintenanceSettings(); // 18:00 to 06:00
            Assert.That(MaintenanceRules.LanternsWanted(22f, m) && !MaintenanceRules.LanternsWanted(12f, m), Is.True);
            Assert.That(MaintenanceRules.IsRefillScanDue(-1f, 5f), Is.True);
            Assert.That(MaintenanceRules.IsRefillScanDue(5f, 5.5f), Is.False);
            Assert.That(MaintenanceRules.IsRefillScanDue(5f, 6f), Is.True);
            Assert.That(MaintenanceRules.WaterBarrelsPerRefill(-2), Is.EqualTo(0));
            Assert.That(MaintenanceRules.WaterBarrelsPerRefill(4), Is.EqualTo(4));
        }

        [Test]
        public void UncaulkedDamageIsTheDamageOakumHasNotCovered()
        {
            // The fixture's small dhow: 33.7% damage, 26.8 units of oakum in a 120-unit bilge.
            Assert.That(MaintenanceRules.UncaulkedDamage(0.337f, 26.8f, 120f), Is.EqualTo(0.1137f).Within(1e-3));
            Assert.That(MaintenanceRules.OakumNeeded(0.337f, 26.8f, 120f), Is.EqualTo(13.64f).Within(1e-2));
            Assert.That(MaintenanceRules.UncaulkedDamage(0.2f, 50f, 120f), Is.EqualTo(0f), "over-caulked counts as caulked");
            Assert.That(MaintenanceRules.UncaulkedDamage(0.5f, 0f, 0f), Is.EqualTo(0f), "no bilge, nothing to caulk");
        }

        [Test]
        public void TheQuartermasterCaulksFromTheThresholdWhenEnabled()
        {
            var m = new MaintenanceSettings();
            Assert.That(m.CaulkEnabled, Is.True);
            Assert.That(m.CaulkStartDamagePercent, Is.EqualTo(15f));
            Assert.That(MaintenanceRules.CaulkWanted(0.14f, 0f, 500f, m), Is.False);
            Assert.That(MaintenanceRules.CaulkWanted(0.15f, 0f, 500f, m), Is.True);
            Assert.That(MaintenanceRules.CaulkWanted(0.40f, 150f, 500f, m), Is.False, "10% uncaulked of 40% damage");
            Assert.That(MaintenanceRules.CaulkWanted(0.40f, 0f, 0f, m), Is.False, "no bilge");
            m.SetCaulkStartDamage(0f);
            Assert.That(MaintenanceRules.CaulkWanted(0.01f, 0f, 500f, m), Is.True);
            Assert.That(MaintenanceRules.CaulkWanted(0.01f, 5f, 500f, m), Is.False, "already caulked");
            m.CaulkEnabled = false;
            Assert.That(MaintenanceRules.CaulkWanted(0.9f, 0f, 500f, m), Is.False);
        }

        [Test]
        public void ACaulkingStepIsOnePercentOfAnOakumCappedByWhatIsLeftAndWhatTheHullTakes()
        {
            Assert.That(MaintenanceRules.OakumStepUnits(0.3f, 0f, 650f, 200f, 200f), Is.EqualTo(2f));
            Assert.That(MaintenanceRules.OakumStepUnits(0.3f, 0f, 650f, 0.5f, 200f), Is.EqualTo(0.5f), "the last of the oakum");
            Assert.That(MaintenanceRules.OakumStepUnits(0.3f, 194f, 650f, 200f, 200f), Is.EqualTo(1f).Within(1e-3), "the hull's last seam");
            Assert.That(MaintenanceRules.OakumStepUnits(0.3f, 195f, 650f, 200f, 200f), Is.EqualTo(0f), "caulked");
            Assert.That(MaintenanceRules.OakumStepUnits(0.3f, 0f, 650f, 0.005f, 200f), Is.EqualTo(0f), "too little to use");
        }
    }
}
