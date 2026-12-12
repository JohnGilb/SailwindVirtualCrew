using System.Collections.Generic;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class SuppliesRulesTests
    {
        [Test]
        public void AFullBarrelLastsSixAndAQuarterDays() =>
            Assert.That(SuppliesRules.WaterDays(60f), Is.EqualTo(6.25f).Within(0.001f));

        [Test]
        public void FortyEightEnergyFeedsTheCaptainForADay() =>
            Assert.That(SuppliesRules.FoodDays(48f * SuppliesRules.FoodPerEnergy), Is.EqualTo(1f).Within(0.001f));

        [TestCase(0f, 0f, 5f, TestName = "raw")]
        [TestCase(0.875f, 0f, 12.5f, TestName = "half cooked")]
        [TestCase(1.01f, 0f, 20f, TestName = "cooked")]
        [TestCase(1.625f, 0f, 10f, TestName = "burning")]
        [TestCase(2f, 0f, 0f, TestName = "charcoal")]
        [TestCase(1f, 0.9f, 20f, TestName = "going off")]
        [TestCase(1f, 0.91f, 0f, TestName = "rotten")]
        public void FoodCountsForWhatItGivesEatenAsItIs(float cooked, float spoiled, float expected) =>
            Assert.That(SuppliesRules.EnergyAsEaten(20f, 0.25f, cooked, spoiled), Is.EqualTo(expected).Within(0.001f));

        [Test]
        public void TheMaintenanceWindowsPlaceGoesToTheQuartermasters()
        {
            var saved = new Dictionary<string, float[]> { { "MaintenanceWindow", new[] { 5f, 6f } }, { "CrewWindow", new[] { 1f, 2f } } };
            var current = WindowKeys.Current(saved);
            Assert.That(current.Keys, Is.EquivalentTo(new[] { "QuartermasterWindow", "CrewWindow" }));
            Assert.That(current["QuartermasterWindow"], Is.EqualTo(new[] { 5f, 6f }));
            Assert.That(saved, Contains.Key("MaintenanceWindow"), "the save itself is left as it was");
        }

        [Test]
        public void AValueUnderTheNewKeyWinsAndNoLayoutStaysNone()
        {
            var both = new Dictionary<string, bool> { { "MaintenanceWindow", true }, { "QuartermasterWindow", false } };
            Assert.That(WindowKeys.Current(both), Is.EqualTo(new Dictionary<string, bool> { { "QuartermasterWindow", false } }));
            Assert.That(WindowKeys.Current<bool>(null), Is.Null);
        }
    }
}
