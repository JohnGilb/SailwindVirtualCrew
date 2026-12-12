using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The galley's arithmetic (docs/Galley.md).</summary>
    [TestFixture]
    public class GalleyRulesTests
    {
        private const float SeaTimescale = 0.008f;
        private const float StoveEfficiency = 0.4f;

        [Test]
        public void AnEmptyKettleIsFilledAndFlavouredToCapacity()
        {
            var plan = GalleyRules.PlanBrew(10f, 0f, 0f, false, waterAvailable: 40f, brewAvailable: 30f);
            Assert.That(plan.Ok, Is.True);
            Assert.That(plan.WaterToAdd, Is.EqualTo(10));
            Assert.That(plan.BrewToAdd, Is.EqualTo(10));
            Assert.That(plan.Brewable, Is.EqualTo(10f));
        }

        [Test]
        public void WaterIsNotAddedBeyondTheTeaThereIs()
        {
            var plan = GalleyRules.PlanBrew(10f, 0f, 0f, false, waterAvailable: 40f, brewAvailable: 4f);
            Assert.That(plan.WaterToAdd, Is.EqualTo(4));
            Assert.That(plan.BrewToAdd, Is.EqualTo(4));
            Assert.That(plan.Ok, Is.True);
        }

        [Test]
        public void APartKettleOfTheSameBrewIsToppedUp()
        {
            var plan = GalleyRules.PlanBrew(10f, 6f, 6f, false, 40f, 30f);
            Assert.That(plan.WaterToAdd, Is.EqualTo(4));
            Assert.That(plan.BrewToAdd, Is.EqualTo(4));

            // Plain water already in it gets tea too.
            plan = GalleyRules.PlanBrew(10f, 5f, 0f, false, 40f, 30f);
            Assert.That(plan.WaterToAdd, Is.EqualTo(5));
            Assert.That(plan.BrewToAdd, Is.EqualTo(10));
        }

        [Test]
        public void AKettleOfAnotherBrewOrTooLittleIsRefused()
        {
            Assert.That(GalleyRules.PlanBrew(10f, 5f, 5f, true, 40f, 30f).Missing, Is.EqualTo("kettle"));
            // Another kind of tea with none left in it is fine.
            Assert.That(GalleyRules.PlanBrew(10f, 0f, 0f, true, 40f, 30f).Ok, Is.True);
            Assert.That(GalleyRules.PlanBrew(10f, 0f, 0f, false, 2f, 30f).Missing, Is.EqualTo("water"));
            Assert.That(GalleyRules.PlanBrew(10f, 0f, 0f, false, 40f, 2f).Missing, Is.EqualTo("brew"));
        }

        [Test]
        public void TheLastOfABrewedKettleIsServedRatherThanBrewingMore()
        {
            // A full serving whenever three are brewed.
            Assert.That(GalleyRules.UnitsToServe(water: 5f, brew: 5f, cooked: 5f), Is.EqualTo(3));
            Assert.That(GalleyRules.UnitsToServe(5f, 5f, 3f), Is.EqualTo(3));
            // What's left after a serving, all brewed: the last of it.
            Assert.That(GalleyRules.UnitsToServe(2f, 2f, 2f), Is.EqualTo(2));
            Assert.That(GalleyRules.UnitsToServe(1f, 1f, 0.995f), Is.EqualTo(1));
            // Weak (more water than tea), but all the tea is brewed: still the last of it.
            Assert.That(GalleyRules.UnitsToServe(4f, 2f, 2f), Is.EqualTo(2));
            // More still brewing: wait for it rather than serving a short mug.
            Assert.That(GalleyRules.UnitsToServe(5f, 5f, 2f), Is.EqualTo(0));
            // Nothing brewed.
            Assert.That(GalleyRules.UnitsToServe(5f, 5f, 0f), Is.EqualTo(0));
            Assert.That(GalleyRules.UnitsToServe(0f, 0f, 0f), Is.EqualTo(0));
        }

        [Test]
        public void OneLogBoilsAColdKettleAtSea()
        {
            // A 200-fuel log (StoveFuel's code default) only just does it: it peaks near 1.1 as it burns out, then cools.
            float atBoil = GalleyRules.SecondsAtBoil(0f, null, 1, StoveEfficiency, SeaTimescale, out float toBoil, 200f);
            Assert.That(toBoil, Is.InRange(200f, 250f), "about 224 s to the boil");
            Assert.That(atBoil, Is.InRange(50f, 100f));
            // The game's firewood (333 fuel) burns as hot for longer: the same time to the boil, then minutes at it.
            atBoil = GalleyRules.SecondsAtBoil(0f, null, 1, StoveEfficiency, SeaTimescale, out toBoil);
            Assert.That(toBoil, Is.InRange(200f, 250f));
            Assert.That(atBoil, Is.GreaterThan(300f));
            Assert.That(GalleyRules.SecondsAtBoil(0f, null, 0, StoveEfficiency, SeaTimescale, out toBoil), Is.EqualTo(0f));
            Assert.That(toBoil, Is.EqualTo(-1f));
        }

        [Test]
        public void TheFireIsSizedToTheBrew()
        {
            Assert.That(GalleyRules.LogsToBrew(0f, null, 2, StoveEfficiency, SeaTimescale, 10f), Is.EqualTo(1));
            // Already boiling with a fresh log in: nothing more.
            Assert.That(GalleyRules.LogsToBrew(1.2f, new[] { 150f }, 1, StoveEfficiency, SeaTimescale, 10f), Is.EqualTo(0));
            // A dying ember under a cold kettle won't do, and there is no room for another log.
            Assert.That(GalleyRules.LogsToBrew(0f, new[] { 5f }, 0, StoveEfficiency, SeaTimescale, 10f), Is.EqualTo(-1));
        }

        [Test]
        public void DrinksDoWhatTheGameSays()
        {
            var coffee = GalleyRules.EffectOf(GalleyRules.Coffee);
            Assert.That(coffee.Hydration, Is.EqualTo(10));
            Assert.That(coffee.Energy, Is.EqualTo(10));
            Assert.That(coffee.Alcohol, Is.EqualTo(0));
            Assert.That(GalleyRules.EffectOf(GalleyRules.WhiteTea).Energy, Is.EqualTo(-4));
            Assert.That(GalleyRules.EffectOf(2).Alcohol, Is.EqualTo(18), "rum");
            Assert.That(GalleyRules.DrinkName(GalleyRules.GreenTea), Is.EqualTo("green tea"));
        }
    }
}
