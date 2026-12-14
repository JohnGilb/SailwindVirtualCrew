using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>A port's citizens (docs/Citizens.md): how many, what they do, and what they make of the player.</summary>
    [TestFixture]
    public class CitizenRulesTests
    {
        private static CitizenTown Busy(double hour) => new CitizenTown
        {
            OpenStalls = hour >= 7 && hour < 18 ? 10 : 0, Taverns = 1, FreeSeats = 5, WaitingCrates = 3, FreePartners = 2, Hour = hour,
        };

        [Test]
        public void ABusyTownByDayHasTheMostAndNightThinsThem()
        {
            Assert.That(CitizenRules.Population(14, 18, 60, 12), Is.EqualTo(14));
            Assert.That(CitizenRules.Population(14, 18, 60, 2), Is.InRange(3, 6));
            Assert.That(CitizenRules.Population(14, 1, 60, 12), Is.InRange(4, 7), "a hamlet");
            Assert.That(CitizenRules.Population(14, 18, 6, 12), Is.EqualTo(3), "no more than there is room for");
            Assert.That(CitizenRules.Population(14, 0, 1, 2), Is.EqualTo(1));
            Assert.That(CitizenRules.Population(0, 18, 60, 12), Is.Zero);
            Assert.That(CitizenRules.Population(14, 18, 0, 12), Is.Zero);
        }

        [Test]
        public void DensityScalesTheUsualCrowd()
        {
            Assert.That(CitizenRules.Crowd(1), Is.EqualTo(14));
            Assert.That(CitizenRules.Crowd(5), Is.EqualTo(70));
            Assert.That(CitizenRules.Crowd(0.01), Is.EqualTo(1));
            Assert.That(CitizenRules.Crowd(0), Is.Zero);
            Assert.That(CitizenRules.Population(CitizenRules.Crowd(5), 18, 200, 12), Is.EqualTo(70));
        }

        [Test]
        public void ByTheBollardsFarMorePeopleHaul()
        {
            Assert.That(new[] { 5.0, 20, 32.5, 45, 200 }.Select(CitizenRules.Waterfront), Is.EqualTo(new[] { 1, 1, 0.5, 0, 0 }).Within(1e-9));
            Func<double, CitizenActivity, int> hauls = (waterfront, last) =>
            {
                var town = Busy(12);
                town.Waterfront = waterfront;
                return Enumerable.Range(0, 1000).Count(i => CitizenRules.Choose(i / 1000.0, town, last) == CitizenActivity.Haul);
            };
            Assert.That(hauls(1, CitizenActivity.None), Is.GreaterThan(hauls(0, CitizenActivity.None) * 2.5));
            Assert.That(hauls(1, CitizenActivity.Haul), Is.GreaterThan(400), "one crate after another");
            var none = new CitizenTown { Hour = 12, Waterfront = 1 };
            Assert.That(CitizenRules.Weight(CitizenActivity.Haul, none, CitizenActivity.None), Is.Zero, "no crates to carry");
        }

        [Test]
        public void HalfWalkWithTheirCratesSomeJogAndAFewRun()
        {
            var rolled = Enumerable.Range(0, 100).Select(i => CitizenRules.RollGait(i / 100.0)).GroupBy(g => g).ToDictionary(g => g.Key, g => g.Count());
            Assert.That(rolled[CitizenGait.Walk], Is.EqualTo(50));
            Assert.That(rolled[CitizenGait.Jog], Is.EqualTo(30));
            Assert.That(rolled[CitizenGait.Run], Is.EqualTo(20));
            Assert.That(CitizenRules.HaulPace(CitizenGait.Walk, true), Is.LessThan(CitizenRules.HaulPace(CitizenGait.Jog, true)));
            Assert.That(CitizenRules.HaulPace(CitizenGait.Jog, true), Is.LessThan(CitizenRules.HaulPace(CitizenGait.Run, true)));
        }

        [Test]
        public void FarCitizensAreCulledAndThoseInViewALittleLater()
        {
            Assert.That(CitizenRules.ShouldCull(80, false, 90), Is.False);
            Assert.That(CitizenRules.ShouldCull(95, false, 90), Is.True);
            Assert.That(CitizenRules.ShouldCull(95, true, 90), Is.False);
            Assert.That(CitizenRules.ShouldCull(130, true, 90), Is.True);
        }

        [Test]
        public void NobodyIsSentToWhatIsntThere()
        {
            var empty = new CitizenTown { Hour = 12 };
            for (double roll = 0; roll < 1; roll += 0.05)
                Assert.That(CitizenRules.Choose(roll, empty, CitizenActivity.None), Is.EqualTo(CitizenActivity.Stroll));
        }

        [Test]
        public void EverythingIsDoneByDayAndTheTavernFillsAtNight()
        {
            Func<double, Dictionary<CitizenActivity, int>> tally = hour => Enumerable.Range(0, 1000)
                .Select(i => CitizenRules.Choose(i / 1000.0, Busy(hour), CitizenActivity.None))
                .GroupBy(a => a).ToDictionary(g => g.Key, g => g.Count());
            var day = tally(12);
            var night = tally(22);
            foreach (var a in new[] { CitizenActivity.Stroll, CitizenActivity.Shop, CitizenActivity.Tavern, CitizenActivity.Sit, CitizenActivity.Haul, CitizenActivity.Chat })
                Assert.That(day.ContainsKey(a), a + " by day");
            Assert.That(night.ContainsKey(CitizenActivity.Shop), Is.False);
            Assert.That(night[CitizenActivity.Tavern], Is.GreaterThan(day[CitizenActivity.Tavern] * 2));
        }

        [Test]
        public void TheSameThingTwiceRunningIsLessLikely()
        {
            foreach (CitizenActivity a in new[] { CitizenActivity.Stroll, CitizenActivity.Shop, CitizenActivity.Haul })
                Assert.That(CitizenRules.Weight(a, Busy(12), a), Is.LessThan(CitizenRules.Weight(a, Busy(12), CitizenActivity.None)));
        }

        [Test]
        public void PurseReputationAndShipInWords()
        {
            Assert.That(new[] { 0.0, 500, 5000, 30000, 500000 }.Select(CitizenRules.PurseBand), Is.EqualTo(new[] { "empty", "poor", "modest", "comfortable", "rich" }));
            Assert.That(new[] { 0, 2, 5, 9 }.Select(CitizenRules.ReputationBand), Is.EqualTo(new[] { "stranger", "known", "respected", "famous" }));
            Assert.That(new[] { 780.0, 5000, 15541 }.Select(CitizenRules.ShipSize), Is.EqualTo(new[] { "small", "medium", "large" }));
        }

        // ---------------------------------------------------------------- the shipped lines

        private static LineLibrary Shipped()
        {
            var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Lines", "citizens.txt")))
                dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "Lines/citizens.txt");
            return LineLibrary.Parse(File.ReadAllText(Path.Combine(dir.FullName, "Lines", "citizens.txt")), "citizens.txt");
        }

        [Test]
        public void CitizensLinesLoadAndEveryTalkIsAnswered()
        {
            var lib = Shipped();
            Assert.That(lib.Warnings, Is.Empty, lib.Summary());
            var replies = lib.Section("citizen.talk.reply").Lines;
            var answered = new HashSet<string>(replies.SelectMany(l => l.Conditions).Where(c => c.Key == "answers").Select(c => c.Value));
            var ids = new HashSet<string>(lib.Section("citizen.talk").Lines.Concat(replies).Select(l => l.Id).Where(i => i != null));
            Assert.That(ids.Except(answered), Is.Empty, "said but never answered");
            Assert.That(answered.Except(ids), Is.Empty, "answers to nothing");
        }

        [Test]
        public void SomeoneCanAlwaysRemarkOnTheCaptain()
        {
            var lib = Shipped();
            var picker = new LinePicker(() => lib, new SystemRandom(), new ManualClock());
            foreach (var purse in new[] { "empty", "poor", "modest", "comfortable", "rich" })
                Assert.That(picker.Pick("citizen.player.purse", new LineContext().Set("purse", purse).Set("currency", "lions"), null), Is.Not.Null, purse);
            foreach (var rep in new[] { "stranger", "known", "respected", "famous" })
                Assert.That(picker.Pick("citizen.player.reputation", new LineContext().Set("reputation", rep).Set("port", "Neverdin"), null), Is.Not.Null, rep);
            foreach (var size in new[] { "small", "medium", "large" })
                foreach (int damage in new[] { 0, 15, 30, 80 })
                {
                    var ctx = new LineContext().Set("ship_here", true).Set("ship_size", size).Set("ship_damage", damage).Set("ship_water", 0).Set("crew_size", 3);
                    Assert.That(picker.Pick("citizen.player.ship", ctx, null), Is.Not.Null, size + " at " + damage);
                }
            Assert.That(picker.Pick("citizen.player.ship", new LineContext().Set("ship_here", false).Set("crew_size", 3), null), Is.Null, "no ship here, nothing said of it");
        }
    }
}
