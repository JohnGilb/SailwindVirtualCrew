using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>First officers seeing through bluster over shared watches (BlusterScrutiny).</summary>
    [TestFixture]
    public class BlusterScrutinyTests
    {
        private CrewRoster _roster;

        [SetUp]
        public void SetUp() => _roster = new CrewRoster(new Random(5));

        // A deckhand who claims Str 5 / Dex 2 with a true Str 2 / Dex 3 (3 bluster up, 1 down); other stats honest.
        private Crewman Blusterer(CrewShift shift = CrewShift.Day)
        {
            var c = new Crewman("D" + _roster.All.Count, ShipRole.Deckhand, 2, 3, 3, 3, 3, 3, 5, 2, 3, 3, 3, 3);
            _roster.Add(c);
            c.SetShift(shift);
            return c;
        }

        private Crewman Officer(int wisdom, CrewShift shift = CrewShift.Day, int refresh = 0)
        {
            var c = new Crewman("FO" + _roster.All.Count, ShipRole.ChiefOfficer, 3, 3, 3, 3, Math.Min(5, wisdom), 3, 3, 3, 3, 3, 3, 3);
            _roster.Add(c);
            c.SetShift(shift);
            if (refresh > 0)
                c.SetRefreshment(refresh, 1e9);
            return c;
        }

        // Everyone starts a day on their current watch (as at a day's end).
        private void StartDay()
        {
            foreach (var c in _roster.All)
                c.WatchDay.Begin(c.Shift);
        }

        private List<Crewman> Days(int days, Func<Crewman, bool> ashore = null)
        {
            var removed = new List<Crewman>();
            for (int i = 0; i < days; i++)
            {
                BlusterScrutiny.Observe(_roster, ashore);
                removed.AddRange(BlusterScrutiny.EndDay(_roster));
            }
            return removed;
        }

        [TestCase(1, 0, 0)]
        [TestCase(2, 0, 0)]
        [TestCase(3, 1, 2)]
        [TestCase(4, 2, 2)]
        [TestCase(5, 3, 2)]
        [TestCase(6, 3, 3)]
        [TestCase(7, 3, 14)]
        public void WisdomSetsTheCapAndTheRate(int wisdom, int cap, int perDay)
        {
            Assert.That(BlusterScrutiny.RemovalCap(wisdom), Is.EqualTo(cap));
            Assert.That(BlusterScrutiny.ProgressPerDay(wisdom), Is.EqualTo(perDay));
        }

        [TestCase(5, 2, 0, 5)]
        [TestCase(5, 2, 1, 4)]
        [TestCase(5, 2, 2, 3)]
        [TestCase(5, 2, 3, 2)]
        [TestCase(4, 3, 1, 3)]
        [TestCase(4, 3, 2, 3)]
        [TestCase(2, 3, 1, 3)]
        [TestCase(3, 3, 2, 3)]
        public void EstimateMovesTowardTheTruth(int advertised, int trueValue, int removed, int estimate)
        {
            Assert.That(BlusterScrutiny.Estimate(advertised, trueValue, removed), Is.EqualTo(estimate));
        }

        [Test]
        public void TwentyOneSharedDaysAtWisdomThreeRemoveOne()
        {
            var deckhand = Blusterer();
            Officer(3);
            StartDay();
            Assert.That(Days(20), Is.Empty);
            Assert.That(deckhand.BlusterRemoved, Is.EqualTo(0));
            Assert.That(Days(1), Is.EqualTo(new[] { deckhand }));
            Assert.That(deckhand.BlusterRemoved, Is.EqualTo(1));
            Assert.That(deckhand.AdvertisedStatLine(), Is.EqualTo("Str: 5 (Est: 4)    Dex: 2 (Est: 3)"));
        }

        [TestCase(1)]
        [TestCase(2)]
        public void LowWisdomDoesNothing(int wisdom)
        {
            var deckhand = Blusterer();
            Officer(wisdom);
            StartDay();
            Days(60);
            Assert.That(deckhand.BlusterRemoved, Is.EqualTo(0));
            Assert.That(deckhand.ScrutinyProgress(1), Is.EqualTo(0));
        }

        [Test]
        public void RemovalDoesNotStack()
        {
            var deckhand = Blusterer();
            Officer(3);
            StartDay();
            Days(63);
            Assert.That(deckhand.BlusterRemoved, Is.EqualTo(1), "a second Wisdom 3 stint removes nothing more");
            Assert.That(deckhand.ScrutinyProgress(2), Is.EqualTo(0));
        }

        [Test]
        public void ProgressCombinesBetweenOfficers()
        {
            var deckhand = Blusterer();
            var strong = Officer(5);
            StartDay();
            Days(10);
            Assert.That(deckhand.ScrutinyProgress(3), Is.EqualTo(20), "a Wisdom 5 officer works on all three levels");

            _roster.Remove(strong);
            Officer(3);
            StartDay();
            Days(11);
            Assert.That(deckhand.BlusterRemoved, Is.EqualTo(1), "the weaker officer finishes level 1 sooner for it");
            Assert.That(deckhand.ScrutinyProgress(2), Is.EqualTo(20), "but adds nothing to level 2");
        }

        [Test]
        public void WisdomSevenFromShoreLeaveFinishesInThreeDays()
        {
            var deckhand = Blusterer();
            Officer(5, refresh: 2);
            StartDay();
            Days(2);
            Assert.That(deckhand.BlusterRemoved, Is.EqualTo(0));
            Days(1);
            Assert.That(deckhand.BlusterRemoved, Is.EqualTo(3));
            Assert.That(deckhand.AdvertisedStatLine(), Is.EqualTo("Str: 5 (True: 2)    Dex: 2 (True: 3)"));
        }

        [Test]
        public void TwoOfficersOnTheWatchDoNotAddUp()
        {
            var deckhand = Blusterer();
            Officer(3);
            Officer(4);
            StartDay();
            Days(1);
            Assert.That(deckhand.ScrutinyProgress(1), Is.EqualTo(2), "the better officer's day, not both");
            Assert.That(deckhand.ScrutinyProgress(2), Is.EqualTo(2));
        }

        [Test]
        public void OnlyAMatchingDayOrNightWatchCounts()
        {
            var adHoc = Blusterer(CrewShift.AdHoc);
            var night = Blusterer(CrewShift.Night);
            var day = Blusterer(CrewShift.Day);
            Officer(5, CrewShift.Day);
            StartDay();
            Days(1);
            Assert.That(adHoc.ScrutinyProgress(1), Is.EqualTo(0), "ad-hoc makes no progress");
            Assert.That(night.ScrutinyProgress(1), Is.EqualTo(0), "a different watch");
            Assert.That(day.ScrutinyProgress(1), Is.EqualTo(2));
        }

        [Test]
        public void AnAdHocOfficerChecksNobody()
        {
            var deckhand = Blusterer();
            var officer = Officer(5, CrewShift.Day);
            _roster.SetShift(officer, CrewShift.AdHoc);
            StartDay();
            Days(1);
            Assert.That(deckhand.ScrutinyProgress(1), Is.EqualTo(0));
        }

        [Test]
        public void ChangingWatchDuringTheDayLosesIt()
        {
            var deckhand = Blusterer(CrewShift.Night);
            Officer(5, CrewShift.Day);
            StartDay();
            _roster.SetShift(deckhand, CrewShift.Day);
            Days(1);
            Assert.That(deckhand.ScrutinyProgress(1), Is.EqualTo(0), "began the day on the night watch");
            Days(1);
            Assert.That(deckhand.ScrutinyProgress(1), Is.EqualTo(2), "the next whole day counts");
        }

        [Test]
        public void AnOfficerWhoChangesWatchDuringTheDayCountsForNothing()
        {
            var deckhand = Blusterer(CrewShift.Day);
            var officer = Officer(5, CrewShift.Night);
            StartDay();
            _roster.SetShift(officer, CrewShift.Day);
            Days(1);
            Assert.That(deckhand.ScrutinyProgress(1), Is.EqualTo(0));
        }

        [Test]
        public void TheOfficerMustBeAvailableSometimeOnTheWatch()
        {
            var deckhand = Blusterer();
            var officer = Officer(5);
            officer.SetStaminaToZero();
            StartDay();
            Days(1);
            Assert.That(deckhand.ScrutinyProgress(1), Is.EqualTo(0), "exhausted all day");

            BlusterScrutiny.Observe(_roster, null);     // exhausted, unseen
            officer.SetStaminaToMax();
            BlusterScrutiny.Observe(_roster, null);     // up and on watch for a while
            officer.SetStaminaToZero();
            BlusterScrutiny.EndDay(_roster);
            Assert.That(deckhand.ScrutinyProgress(1), Is.EqualTo(2), "the Wisdom seen while available counts");
        }

        [Test]
        public void ShoreLeaveOrLeavingTheVesselSpoilsTheDay()
        {
            var deckhand = Blusterer();
            var officer = Officer(5);
            StartDay();
            Days(1, c => c == deckhand);
            Assert.That(deckhand.ScrutinyProgress(1), Is.EqualTo(0), "the crewman ashore");
            Days(1, c => c == officer);
            Assert.That(deckhand.ScrutinyProgress(1), Is.EqualTo(0), "the officer ashore");

            BlusterScrutiny.Observe(_roster, null);
            _roster.SetAboardFilter(c => c != deckhand);
            BlusterScrutiny.Observe(_roster, null);
            _roster.SetAboardFilter(null);
            BlusterScrutiny.EndDay(_roster);
            Assert.That(deckhand.ScrutinyProgress(1), Is.EqualTo(0), "off the vessel for part of the day");

            Days(1);
            Assert.That(deckhand.ScrutinyProgress(1), Is.EqualTo(2), "a whole day aboard counts again");
        }

        [Test]
        public void OfficersCheckEachOtherButNotThemselves()
        {
            var a = new Crewman("A", ShipRole.ChiefOfficer, 3, 3, 3, 3, 5, 3, 3, 3, 3, 3, 5, 3);
            var b = new Crewman("B", ShipRole.ChiefOfficer, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3);
            _roster.Add(a);
            _roster.SetShift(a, CrewShift.Day);
            StartDay();
            Days(1);
            Assert.That(a.ScrutinyProgress(1), Is.EqualTo(0), "not themselves");

            _roster.Add(b);
            _roster.SetShift(b, CrewShift.Day);
            StartDay();
            Days(1);
            Assert.That(a.ScrutinyProgress(1), Is.EqualTo(2), "checked by the Wisdom 3 officer");
            Assert.That(b.ScrutinyProgress(1), Is.EqualTo(2), "checked by the Wisdom 5 officer");
            Assert.That(b.ScrutinyProgress(3), Is.EqualTo(2));
        }

        [Test]
        public void TheNavigatorIsJudgedByWhatIsKnown()
        {
            // True Intelligence 2, claimed 5.
            var nav = new Crewman("N", ShipRole.Navigator, 3, 3, 3, 2, 3, 3, 3, 3, 3, 5, 3, 3);
            Assert.That(nav.ClaimedIntelligence, Is.EqualTo(5));
            BlusterScrutiny.Credit(nav, 4, 21);
            Assert.That(nav.BlusterRemoved, Is.EqualTo(2));
            Assert.That(nav.ClaimedIntelligence, Is.EqualTo(3));
            Assert.That(nav.AdvertisedStat("I"), Is.EqualTo(5), "what they say of themselves is unchanged");
        }

        [Test]
        public void ScrutinyAndTheDayRoundTripThroughSaveData()
        {
            var deckhand = Blusterer();
            var officer = Officer(4);
            StartDay();
            Days(21);
            BlusterScrutiny.Observe(_roster, null);

            var back = ModSaveTests.ToCrewman(ModSaveTests.RoundTrip(deckhand.ToSaveData()));
            Assert.That(back.BlusterRemoved, Is.EqualTo(2));
            Assert.That(back.ScrutinyProgress(2), Is.EqualTo(42));
            Assert.That(back.ScrutinyProgress(3), Is.EqualTo(0));
            Assert.That(back.WatchDay.StartShift, Is.EqualTo(CrewShift.Day));
            Assert.That(back.WatchDay.Officers[officer.Id], Is.EqualTo(4));
            Assert.That(back.AdvertisedStatLine(), Is.EqualTo(deckhand.AdvertisedStatLine()));
        }

        [Test]
        public void DeveloperTextShowsProgressAndTheDay()
        {
            var deckhand = Blusterer();
            Officer(5);
            StartDay();
            Days(10);
            BlusterScrutiny.Observe(_roster, null);
            Assert.That(BlusterScrutiny.ProgressText(deckhand), Is.EqualTo(
                "Bluster removed: 0/3   L1 20/42 (47%)   L2 20/42 (47%)   L3 20/42 (47%)\nToday: Day watch, best officer Wis 5"));

            BlusterScrutiny.Observe(_roster, c => c == deckhand);
            Assert.That(BlusterScrutiny.ProgressText(deckhand), Does.EndWith("Today: spoiled (off the vessel or ashore)"));

            deckhand.WatchDay.Begin(CrewShift.Day);
            deckhand.SetShift(CrewShift.Night);
            Assert.That(BlusterScrutiny.ProgressText(deckhand), Does.EndWith("Today: not counting (began on Day, now Night)"));
        }

        [Test]
        public void OldSavesStartTheDayOnTheirWatch()
        {
            var d = new CrewmanSaveData { name = "Old Tom", role = ShipRole.Deckhand, shift = CrewShift.Night, strength = 3, dexterity = 3, constitution = 3, intelligence = 3, wisdom = 3, charisma = 3 };
            var c = ModSaveTests.ToCrewman(d);
            Assert.That(c.BlusterRemoved, Is.EqualTo(0));
            Assert.That(c.WatchDay.StartShift, Is.EqualTo(CrewShift.Night));
        }
    }
}
