using System;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The roster's rules as a core service (architecture step 6).</summary>
    [TestFixture]
    public class CrewRosterTests
    {
        private CrewRoster _roster;

        [SetUp]
        public void SetUp() => _roster = new CrewRoster(new Random(5));

        private Crewman Add(ShipRole role, int charisma = 3, int constitution = 3)
        {
            var c = new Crewman("C" + _roster.All.Count, role, 3, 3, constitution, 3, 3, charisma, 3, 3, 3, 3, 3, 3);
            _roster.Add(c);
            return c;
        }

        [Test]
        public void CrewLeftOffTheVesselStayOnTheRosterButNotAboard()
        {
            var a = Add(ShipRole.Deckhand);
            var b = Add(ShipRole.ChiefOfficer);
            var left = _roster.SetAboardFilter(c => c != b);
            Assert.That(left, Is.EqualTo(new[] { b }), "the officer leaves the vessel");
            Assert.That(_roster.All, Is.EqualTo(new[] { a, b }), "both still on the roster");
            Assert.That(_roster.Members, Is.EqualTo(new[] { a }));
            Assert.That(_roster.IsAvailable(b), Is.False, "off the vessel, so not available");
            Assert.That(_roster.HasFirstOfficer, Is.True, "watches keep their officer while they are off the vessel");

            var c2 = Add(ShipRole.Deckhand);
            Assert.That(_roster.Members, Is.EqualTo(new[] { a, c2 }), "a new hire comes aboard in hiring order");

            Assert.That(_roster.SetAboardFilter(null), Is.Empty, "nobody leaves when everyone comes back");
            Assert.That(_roster.Members, Is.EqualTo(new[] { a, b, c2 }), "back in hiring order");

            _roster.Remove(b);
            Assert.That(_roster.All, Is.EqualTo(new[] { a, c2 }));
            Assert.That(_roster.Members, Is.EqualTo(new[] { a, c2 }));
        }

        [Test]
        public void FrozenCrewDoNotTire()
        {
            var a = Add(ShipRole.Deckhand);
            var b = Add(ShipRole.Deckhand);
            _roster.SetAboardFilter(c => c == a);
            float before = b.CurrentStamina;
            _roster.Drain(60f, false);
            Assert.That(b.CurrentStamina, Is.EqualTo(before), "crew off the vessel are frozen");
            Assert.That(a.CurrentStamina, Is.LessThan(before));
        }

        [Test]
        public void AvailabilityNeedsTheCrewmanAboardAwakeAndFree()
        {
            var a = Add(ShipRole.Deckhand);
            var stranger = new Crewman("X", ShipRole.Deckhand, new Random(1));
            Assert.That(_roster.IsAvailable(a) && _roster.IsAssignable(a), Is.True);
            Assert.That(_roster.IsAvailable(stranger), Is.False, "not aboard");
            a.SetStaminaToZero();
            Assert.That(_roster.IsAvailable(a), Is.False, "exhausted");
            a.SetStaminaToMax();
            a.AdrenalineCrash = true;
            Assert.That(_roster.IsAvailable(a), Is.False, "adrenaline crash");
        }

        [Test]
        public void FreshestIsByShareOfEnergy()
        {
            var tough = Add(ShipRole.Pilot, constitution: 5);
            var frail = Add(ShipRole.Pilot, constitution: 1);
            tough.DrainStamina(600f);   // 600 of 1200 left: 50%
            frail.DrainStamina(300f);   // 420 of 720 left: 58%
            Assert.That(_roster.Freshest(ShipRole.Pilot), Is.SameAs(frail));
            Assert.That(_roster.Freshest(ShipRole.Pilot, c => c == tough), Is.SameAs(tough));
            Assert.That(_roster.Freshest(ShipRole.Navigator), Is.Null);
        }

        [Test]
        public void AtMostTwoFirstOfficersAndTheWeakestSetsTheModifier()
        {
            var deckhand = Add(ShipRole.Deckhand);
            Assert.That(_roster.FirstOfficerStatModifier(deckhand), Is.EqualTo(0), "no officer");
            var strong = Add(ShipRole.ChiefOfficer, charisma: 5);
            Assert.That(_roster.FirstOfficerStatModifier(deckhand), Is.EqualTo(2));
            Assert.That(_roster.FirstOfficerStatModifier(strong), Is.EqualTo(0), "not on themselves");
            var weak = Add(ShipRole.ChiefOfficer, charisma: 1);
            Assert.That(_roster.FirstOfficerStatModifier(deckhand), Is.EqualTo(-2));
            weak.SetStaminaToZero();
            Assert.That(_roster.FirstOfficerStatModifier(deckhand), Is.EqualTo(2), "only available officers count");
            Assert.That(_roster.CanJoin(ShipRole.ChiefOfficer, out string reason), Is.False);
            Assert.That(reason, Does.Contain("two First Officers"));
            Assert.That(_roster.CanJoin(ShipRole.Deckhand, out _), Is.True);
        }

        [Test]
        public void WatchesNeedAFirstOfficer()
        {
            var a = Add(ShipRole.Deckhand);
            Assert.That(_roster.SetShift(a, CrewShift.Day), Is.False);
            Assert.That(a.Shift, Is.EqualTo(CrewShift.AdHoc));
            Add(ShipRole.ChiefOfficer);
            Assert.That(_roster.SetShift(a, CrewShift.Night), Is.True);
            a.SetShiftSleepPending(true);
            _roster.ResetShiftsToAdHoc();
            Assert.That((a.Shift, a.ShiftSleepPending), Is.EqualTo((CrewShift.AdHoc, false)));
        }

        [Test]
        public void OffWatchCrewTurnInWhenTiredAndStopWaitingWhenRested()
        {
            Add(ShipRole.ChiefOfficer);
            var night = Add(ShipRole.Deckhand);
            var day = Add(ShipRole.Deckhand);
            _roster.SetShift(night, CrewShift.Night);
            _roster.SetShift(day, CrewShift.Day);
            night.DrainStamina(300f);   // 660 of 960: below 80%
            day.DrainStamina(300f);
            Assert.That(_roster.UpdateShiftSleep(10f), Is.EqualTo(new[] { night }), "at 10:00 the night watch is off");
            Assert.That(day.ShiftSleepPending, Is.False);
            night.SetStaminaToMax();
            Assert.That(_roster.UpdateShiftSleep(10f), Is.Empty);
            Assert.That(night.ShiftSleepPending, Is.False);
        }

        [Test]
        public void EndingAWatchStandsEveryoneDownAndSendsTheTiredToBed()
        {
            Add(ShipRole.ChiefOfficer);
            var tired = Add(ShipRole.Deckhand);
            var fresh = Add(ShipRole.Deckhand);
            _roster.SetShift(tired, CrewShift.Day);
            _roster.SetShift(fresh, CrewShift.Day);
            tired.DrainStamina(500f);
            fresh.SetShiftSleepPending(true);
            var stoodDown = new System.Collections.Generic.List<Crewman>();
            Assert.That(_roster.EndWatch(CrewShift.Day, stoodDown.Add), Is.EqualTo(new[] { tired }));
            Assert.That(stoodDown, Is.EquivalentTo(new[] { tired, fresh }));
            Assert.That((tired.ShiftSleepPending, fresh.ShiftSleepPending), Is.EqualTo((true, false)));
        }

        [Test]
        public void DrainSparesTheRestingAndDoublesForWorkersWhenAsked()
        {
            var idle = Add(ShipRole.Deckhand);
            var working = Add(ShipRole.Deckhand);
            working.CurrentTask = new TestTask();
            _roster.Drain(10f, workingDrainsDouble: true);
            Assert.That(idle.CurrentStamina, Is.EqualTo(950f));
            Assert.That(working.CurrentStamina, Is.EqualTo(940f));
            _roster.Drain(10f, workingDrainsDouble: false);
            Assert.That(working.CurrentStamina, Is.EqualTo(930f));
        }

        [Test]
        public void RecruitsAndNames()
        {
            var r = _roster.NewRecruit(next => ShipRole.Lookout);
            Assert.That(CrewRoster.NamePool, Has.Member(r.Name));
            Assert.That(r.Role, Is.EqualTo(ShipRole.Lookout));
            Assert.That(CrewRoster.IsFemaleName("FO Mathilda"), Is.True);
            Assert.That(CrewRoster.IsFemaleName("Gareth"), Is.False);
            Assert.That(CrewRoster.IsRestedForWatch(null), Is.False);
        }

        // ------------------------------------------------------------------ who navigates

        private Crewman Navigator(int claimedInt, CrewShift shift = CrewShift.AdHoc, int trueInt = 3)
        {
            var c = new Crewman("N" + _roster.All.Count, ShipRole.Navigator, 3, 3, 3, trueInt, 3, 3, 3, 3, 3, claimedInt, 3, 3, shift: shift);
            _roster.Add(c);
            return c;
        }

        private static void Sleep(Crewman c) => c.CurrentTask = new RestTask();

        private const float Noon = 12f, Midnight = 0f;

        [Test]
        public void ALoneNavigatorNavigatesAsleepOrNot()
        {
            Assert.That(_roster.ChooseNavigator(Noon), Is.Null, "nobody to choose");
            var only = Navigator(2, CrewShift.Night);
            Sleep(only);
            Assert.That(_roster.ChooseNavigator(Noon), Is.SameAs(only), "off watch and asleep, but the only one");
        }

        [Test]
        public void AdHocNavigatorsTheAwakeOneClaimingMoreIntelligence()
        {
            var a = Navigator(3, trueInt: 5);
            var b = Navigator(4, trueInt: 2);
            Assert.That(_roster.ChooseNavigator(Noon), Is.SameAs(b), "the claim counts, not the true stat");
            Sleep(b);
            Assert.That(_roster.ChooseNavigator(Noon), Is.SameAs(a), "the awake one");
            Sleep(a);
            Assert.That(_roster.ChooseNavigator(Noon), Is.SameAs(b), "both asleep: the better claim");
        }

        [Test]
        public void ExhaustionLowersTheClaim()
        {
            var a = Navigator(3);
            var b = Navigator(5);
            b.SetStaminaToZero();
            Assert.That(b.ClaimedIntelligence, Is.EqualTo(1));
            Assert.That(_roster.ChooseNavigator(Noon), Is.SameAs(a));
        }

        [Test]
        public void ATieKeepsTheCurrentNavigator()
        {
            var a = Navigator(4);
            var b = Navigator(4);
            Assert.That(_roster.ChooseNavigator(Noon), Is.SameAs(a), "first hired");
            Assert.That(_roster.ChooseNavigator(Noon, b), Is.SameAs(b), "the one already navigating");
        }

        [Test]
        public void WithShiftsTheNavigatorOnWatchAwakeOrNot()
        {
            var day = Navigator(2, CrewShift.Day);
            var night = Navigator(5, CrewShift.Night);
            Sleep(day);
            Assert.That(_roster.ChooseNavigator(Noon), Is.SameAs(day), "on watch, though asleep and the weaker claim");
            Assert.That(_roster.ChooseNavigator(Midnight), Is.SameAs(night));
        }

        [Test]
        public void SeveralOnTheWatchTheAwakeOneClaimingMoreIntelligence()
        {
            var dayA = Navigator(3, CrewShift.Day);
            var dayB = Navigator(4, CrewShift.Day);
            var adHoc = Navigator(5);
            var night = Navigator(6, CrewShift.Night);
            Assert.That(_roster.ChooseNavigator(Noon), Is.SameAs(adHoc), "ad hoc is always on watch");
            Sleep(adHoc);
            Assert.That(_roster.ChooseNavigator(Noon), Is.SameAs(dayB), "of the awake on watch, the better claim");
            Sleep(dayB);
            Assert.That(_roster.ChooseNavigator(Noon), Is.SameAs(dayA));
            Assert.That(_roster.ChooseNavigator(Midnight), Is.SameAs(night), "the night watch, never the day's");
        }

        [Test]
        public void NobodyOnWatchFallsBackToEveryNavigator()
        {
            var a = Navigator(3, CrewShift.Day);
            var b = Navigator(4, CrewShift.Day);
            Assert.That(_roster.ChooseNavigator(Midnight), Is.SameAs(b));
        }

        private sealed class RestTask : CrewTask
        {
            public override string Label => "rest";
            public override bool IsRest => true;
            public override bool CanBeDoneBy(ICrewMember member) => true;
            protected override void OnBegin() { }
        }

        private sealed class TestTask : CrewTask
        {
            public override string Label => "test";
            public override bool CanBeDoneBy(ICrewMember member) => true;
            protected override void OnBegin() { }
        }
    }
}
