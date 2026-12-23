using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Standing orders and the first officer's schedule as core services (architecture step 6).</summary>
    [TestFixture]
    public class StandingOrderBookTests
    {
        private List<StandingOrderConditionSaveData> _orders;
        private StandingOrderBook _book;

        [SetUp]
        public void SetUp()
        {
            _orders = new List<StandingOrderConditionSaveData>();
            _book = new StandingOrderBook(() => _orders);
        }

        [Test]
        public void WakeCaptainIsKeptWithoutOrdersAndOnlyForHeel()
        {
            _book.SetWakesCaptain(StandingOrderWindState.HeelAbove30, true);
            Assert.That(_book.WakesCaptain(StandingOrderWindState.HeelAbove30), Is.True);
            Assert.That(_book.WakesCaptain(StandingOrderWindState.HeelAbove20), Is.False);
            _book.Save(StandingOrderWindState.HeelAbove30, "main", Halyard(0f));
            _book.Clear(StandingOrderWindState.HeelAbove30, "main");
            Assert.That(_book.WakesCaptain(StandingOrderWindState.HeelAbove30), Is.True, "clearing the sails leaves it");
            _book.SetWakesCaptain(StandingOrderWindState.HeelAbove30, false);
            Assert.That(_orders, Is.Empty, "nothing left to save");

            _book.SetWakesCaptain(StandingOrderWindState.WaterAbove30, true);
            _book.SetWakesCaptain(StandingOrderWindState.PortBeam, true);
            Assert.That(_orders, Is.Empty);
        }

        private static StandingOrderTargets Halyard(float h) => new StandingOrderTargets { HasHalyard = true, Halyard = h };

        [Test]
        public void SavesClampedTargetsAndDropsEmptyConditions()
        {
            _book.Save(StandingOrderWindState.PortBeam, "main", new StandingOrderTargets { HasHalyard = true, Halyard = 1.7f });
            Assert.That(_book.TryGet(StandingOrderWindState.PortBeam, "main", out var t) && t.Halyard == 1f, Is.True);
            Assert.That(_book.TryGet(StandingOrderWindState.PortRun, "main", out _), Is.False);
            _book.Clear(StandingOrderWindState.PortBeam, "main");
            Assert.That(_orders, Is.Empty, "the empty condition goes");
            _book.Save(StandingOrderWindState.None, "main", Halyard(1f));
            Assert.That(_orders, Is.Empty, "no orders for no state");
        }

        [Test]
        public void ClearingASailRemovesItFromEveryState()
        {
            _book.Save(StandingOrderWindState.PortBeam, "main", Halyard(0.5f));
            _book.Save(StandingOrderWindState.StbdRun, "main", Halyard(0.5f));
            _book.Save(StandingOrderWindState.StbdRun, "jib", Halyard(0.2f));
            _book.ClearSail("main");
            Assert.That(_orders.Select(c => c.windState), Is.EqualTo(new[] { StandingOrderWindState.StbdRun }));
            Assert.That(_orders[0].sails.Select(s => s.sailIdentifier), Is.EqualTo(new[] { "jib" }));
        }

        [Test]
        public void AnAddedSailInheritsFromAMatchingMemberOrJustTheHalyard()
        {
            var main = new StandingOrderSail("main", "dual:Lateen", true);
            var jib = new StandingOrderSail("jib", "simple", false);
            var mizzen = new StandingOrderSail("mizzen", "dual:Lateen", true);
            var staysail = new StandingOrderSail("stay", "simple", false);
            _book.Save(StandingOrderWindState.PortBeam, "main", new StandingOrderTargets { HasHalyard = true, Halyard = 0.8f, HasPortSheet = true, PortSheet = 0.3f });
            _book.Save(StandingOrderWindState.PortBeam, "jib", new StandingOrderTargets { HasSimpleSheet = true, SimpleSheet = 0.6f });

            _book.Inherit(mizzen, new[] { main, jib, mizzen });
            Assert.That(_book.TryGet(StandingOrderWindState.PortBeam, "mizzen", out var m) && m.HasPortSheet && m.PortSheet == 0.3f, Is.True, "same rig: everything");

            _book.Inherit(staysail, new[] { main, staysail });
            Assert.That(_book.TryGet(StandingOrderWindState.PortBeam, "stay", out var s), Is.True);
            Assert.That((s.HasHalyard, s.Halyard, s.HasPortSheet), Is.EqualTo((true, 0.8f, false)), "different sheets: the halyard only");
        }

        [Test]
        public void AnAddedSailTakesOnlyWhatAllMatchingMembersShare()
        {
            var bow = new StandingOrderSail("bow", "dual:Jib", true);
            var amidships = new StandingOrderSail("amidships", "dual:Jib", true);
            var lateen = new StandingOrderSail("lateen", "simple", false);
            var front = new StandingOrderSail("front", "dual:Jib", true);
            StandingOrderTargets Sheets(float port, float starboard, float halyard) => new StandingOrderTargets
            {
                HasHalyard = true, Halyard = halyard,
                HasPortSheet = true, PortSheet = port, HasStarboardSheet = true, StarboardSheet = starboard
            };
            // Only one jib is reefed to tack, with the lateen: that is no order for the group, nor for its halyards.
            _book.Save(StandingOrderWindState.StbdPreTack, "amidships", Halyard(0f));
            _book.Save(StandingOrderWindState.StbdPreTack, "lateen", Halyard(0f));
            _book.Save(StandingOrderWindState.PortClose, "bow", Sheets(1f, 0f, 1f));
            _book.Save(StandingOrderWindState.PortClose, "amidships", Sheets(1f, 0f, 1f));
            // Same halyard, and only one sheet of the pair the same.
            _book.Save(StandingOrderWindState.PortBeam, "bow", Sheets(1f, 0.25f, 1f));
            _book.Save(StandingOrderWindState.PortBeam, "amidships", Sheets(1f, 0.5f, 1f));

            _book.Inherit(front, new[] { bow, amidships, lateen });

            Assert.That(_book.TryGet(StandingOrderWindState.StbdPreTack, "front", out _), Is.False, "one jib's own order");
            Assert.That(_book.TryGet(StandingOrderWindState.PortClose, "front", out var close), Is.True);
            Assert.That((close.Halyard, close.PortSheet, close.StarboardSheet), Is.EqualTo((1f, 1f, 0f)), "shared: everything");
            Assert.That(_book.TryGet(StandingOrderWindState.PortBeam, "front", out var beam), Is.True);
            Assert.That((beam.HasHalyard, beam.HasPortSheet, beam.HasStarboardSheet), Is.EqualTo((true, false, false)), "the halyard only");
        }

        [Test]
        public void AnAddedSailKeepsItsOwnOrdersWhereTheGroupSharesNone()
        {
            var main = new StandingOrderSail("main", "simple", false);
            var mizzen = new StandingOrderSail("mizzen", "simple", false);
            _book.Save(StandingOrderWindState.PortBeam, "main", Halyard(0.5f));
            _book.Save(StandingOrderWindState.PortBeam, "mizzen", new StandingOrderTargets { HasHalyard = true, Halyard = 1f, HasSimpleSheet = true, SimpleSheet = 0.4f });

            _book.Inherit(mizzen, new[] { main });

            Assert.That(_book.TryGet(StandingOrderWindState.PortBeam, "mizzen", out var m), Is.True);
            Assert.That((m.Halyard, m.HasSimpleSheet, m.SimpleSheet), Is.EqualTo((0.5f, true, 0.4f)), "the group's halyard, its own sheet");
        }

        [Test]
        public void MirroringSwapsTwoSheetSailsAndReplacesTheStarboardOrders()
        {
            _book.Save(StandingOrderWindState.PortClose, "main", new StandingOrderTargets { HasPortSheet = true, PortSheet = 0.2f, HasStarboardSheet = true, StarboardSheet = 0.9f });
            _book.Save(StandingOrderWindState.PortClose, "jib", new StandingOrderTargets { HasSimpleSheet = true, SimpleSheet = 0.4f });
            _book.Save(StandingOrderWindState.StbdRun, "old", Halyard(1f));
            _book.MirrorPortToStarboard(id => id == "main");

            Assert.That(_book.TryGet(StandingOrderWindState.StbdClose, "main", out var main) && main.PortSheet == 0.9f && main.StarboardSheet == 0.2f, Is.True);
            Assert.That(_book.TryGet(StandingOrderWindState.StbdClose, "jib", out var jib) && jib.SimpleSheet == 0.4f, Is.True);
            Assert.That(_book.TryGet(StandingOrderWindState.StbdRun, "old", out _), Is.False, "no port run orders: starboard run cleared");
        }

        [Test]
        public void APresentSettingSavesAsTheStepTheCrewWereSentTo()
        {
            Assert.That(StandingOrderTargets.FromPresent(0.988f), Is.EqualTo(1f));
            Assert.That(StandingOrderTargets.FromPresent(0.49f), Is.EqualTo(0.5f));
            Assert.That(StandingOrderTargets.FromPresent(0.31f), Is.EqualTo(0.31f), "between steps: as it is");
            Assert.That(StandingOrderTargets.FromPresent(-0.2f), Is.EqualTo(0f));
        }

        [Test]
        public void ADippedYardIsSavedSharedAndMirroredToTheOtherSideOfTheMast()
        {
            var order = new StandingOrderTargets { HasDipSide = true, DipSide = -1 };
            Assert.That(order.HasAny, Is.True);
            _book.Save(StandingOrderWindState.PortClose, "lateen", order);
            Assert.That(_book.TryGet(StandingOrderWindState.PortClose, "lateen", out var saved) && saved.HasDipSide, Is.True);
            Assert.That(saved.DipSide, Is.EqualTo(-1));

            _book.MirrorPortToStarboard(_ => false);
            Assert.That(_book.TryGet(StandingOrderWindState.StbdClose, "lateen", out var mirrored), Is.True);
            Assert.That((mirrored.HasDipSide, mirrored.DipSide), Is.EqualTo((true, 1)));

            Assert.That(saved.SharedWith(mirrored).HasDipSide, Is.False, "different sides");
            Assert.That(saved.Except(order).HasAny, Is.False);
            var added = new StandingOrderTargets();
            added.Add(saved);
            Assert.That((added.HasDipSide, added.DipSide), Is.EqualTo((true, -1)));
        }

        [Test]
        public void NoVesselMeansNoOrders()
        {
            var none = new StandingOrderBook(() => null);
            none.Save(StandingOrderWindState.PortBeam, "main", Halyard(1f));
            Assert.That(none.TryGet(StandingOrderWindState.PortBeam, "main", out _), Is.False);
            Assert.DoesNotThrow(() => none.MirrorPortToStarboard(_ => false));
        }

        [Test]
        public void WindStatesClassifyByApparentAngle()
        {
            Assert.That(StandingOrderStates.Classify(5f), Is.EqualTo(StandingOrderWindState.None));
            Assert.That(StandingOrderStates.Classify(-45f), Is.EqualTo(StandingOrderWindState.PortClose));
            Assert.That(StandingOrderStates.Classify(90f), Is.EqualTo(StandingOrderWindState.StbdBeam));
            Assert.That(StandingOrderStates.Classify(-150f), Is.EqualTo(StandingOrderWindState.PortBroad));
            Assert.That(StandingOrderStates.Classify(170f), Is.EqualTo(StandingOrderWindState.StbdRun));
        }
    }

    [TestFixture]
    public class StandingOrderDirectorTests
    {
        private StandingOrderDirector _d;
        [SetUp] public void SetUp() => _d = new StandingOrderDirector();

        private List<StandingOrderWindState> Wind(float hours, float angle) => _d.Tick(hours, angle, null, null);

        [Test]
        public void IssuesOnSettlingIntoANewStateAndDelaysGoingBack()
        {
            Assert.That(Wind(0f, 90f), Is.EqualTo(new[] { StandingOrderWindState.StbdBeam }), "first state: at once");
            Assert.That(Wind(0.1f, 95f), Is.Empty, "same state");
            Assert.That(Wind(0.2f, 140f), Is.EqualTo(new[] { StandingOrderWindState.StbdBroad }));
            Assert.That(Wind(0.3f, 90f), Is.Empty, "back to the previous state: wait");
            Assert.That(Wind(1.0f, 90f), Is.Empty);
            Assert.That(Wind(1.31f, 90f), Is.EqualTo(new[] { StandingOrderWindState.StbdBeam }), "an hour later");
            Assert.That(Wind(1.4f, 5f), Is.Empty, "dead ahead is no state");
            Assert.That(Wind(1.5f, -45f), Is.EqualTo(new[] { StandingOrderWindState.PortClose }), "a third state: at once");
        }

        [Test]
        public void ReturningToTheIssuedStateCancelsAPendingReturn()
        {
            Wind(0f, 90f);
            Wind(0.1f, 140f);
            Wind(0.2f, 90f);   // pending return to beam
            Wind(0.3f, 140f);  // back on broad: pending cleared
            Assert.That(Wind(0.4f, 90f), Is.Empty, "the delay starts again");
            Assert.That(Wind(1.3f, 90f), Is.Empty);
            Assert.That(Wind(1.41f, 90f), Is.EqualTo(new[] { StandingOrderWindState.StbdBeam }));
        }

        [Test]
        public void TriggersFireAfterThreeReadingsOnceAndRearmBelowTheMargin()
        {
            Assert.That(_d.Tick(0f, null, null, 35f), Is.Empty);
            Assert.That(_d.Tick(0f, null, null, 35f), Is.Empty);
            Assert.That(_d.Tick(0f, null, null, 35f), Is.EqualTo(new[] { StandingOrderWindState.WaterAbove30 }));
            Assert.That(_d.Tick(0f, null, null, 40f), Is.Empty, "fired once");
            _d.Tick(0f, null, null, 27f);   // not below 25: still fired
            Assert.That(Enumerable.Range(0, 3).SelectMany(_ => _d.Tick(0f, null, null, 35f)), Is.Empty);
            _d.Tick(0f, null, null, 24f);   // re-armed
            Assert.That(Enumerable.Range(0, 3).SelectMany(_ => _d.Tick(0f, null, null, 35f)), Is.EqualTo(new[] { StandingOrderWindState.WaterAbove30 }));
        }

        [Test]
        public void AReadingAtOrBelowTheThresholdRestartsTheCount()
        {
            _d.Tick(0f, null, null, 35f);
            _d.Tick(0f, null, null, 35f);
            _d.Tick(0f, null, null, 30f);
            Assert.That(_d.Tick(0f, null, null, 35f), Is.Empty);
        }

        [Test]
        public void SteepHeelSuppressesTheGentlerTrigger()
        {
            var fired = Enumerable.Range(0, 3).SelectMany(_ => _d.Tick(0f, null, 45f, null)).ToList();
            Assert.That(fired, Is.EqualTo(new[] { StandingOrderWindState.HeelAbove40 }), "heel 20 counts as fired with it");
            // The last reading, the one that fired, names what it stood in for.
            Assert.That(_d.Superseded, Is.EqualTo(new[] { StandingOrderWindState.HeelAbove30, StandingOrderWindState.HeelAbove20 }));
            Assert.That(Enumerable.Range(0, 5).SelectMany(_ => _d.Tick(0f, null, 25f, null)), Is.Empty);
        }

        private List<StandingOrderWindState> Heel(float degrees, int readings = 3) =>
            Enumerable.Range(0, readings).SelectMany(_ => _d.Tick(0f, null, degrees, null)).ToList();

        [Test]
        public void HeelTriggersFireInTurnAsSheHeelsFurther()
        {
            Assert.That(Heel(25f), Is.EqualTo(new[] { StandingOrderWindState.HeelAbove20 }));
            Assert.That(_d.Superseded, Is.Empty);
            Assert.That(Heel(35f), Is.EqualTo(new[] { StandingOrderWindState.HeelAbove30 }));
            Assert.That(_d.Superseded, Is.Empty, "heel 20 had fired already");
            Assert.That(Heel(45f), Is.EqualTo(new[] { StandingOrderWindState.HeelAbove40 }));
            Assert.That(Heel(33f), Is.Empty, "heel 40 re-arms, the others stay fired");
            Assert.That(Heel(45f), Is.EqualTo(new[] { StandingOrderWindState.HeelAbove40 }));
            Heel(24f);
            Assert.That(Heel(35f), Is.EqualTo(new[] { StandingOrderWindState.HeelAbove30 }), "heel 30 re-armed below 25");
        }

        [Test]
        public void HeelThirtyStandsInForTwenty()
        {
            Assert.That(Heel(35f), Is.EqualTo(new[] { StandingOrderWindState.HeelAbove30 }));
            Assert.That(_d.Superseded, Is.EqualTo(new[] { StandingOrderWindState.HeelAbove20 }));
            Assert.That(Heel(35f, 1), Is.Empty);
            Assert.That(_d.Superseded, Is.Empty, "only on the reading that fired");
        }

        [Test]
        public void TriggersComeBeforeTheWindAndResetForgets()
        {
            _d.Tick(0f, 90f, null, 35f);
            _d.Tick(0f, 90f, null, 35f);
            Assert.That(_d.Tick(0f, 90f, null, 35f), Is.EqualTo(new[] { StandingOrderWindState.WaterAbove30 }));
            _d.Reset();
            Assert.That(_d.LastIssued, Is.EqualTo(StandingOrderWindState.None));
            Assert.That(_d.Tick(0f, 90f, null, null), Is.EqualTo(new[] { StandingOrderWindState.StbdBeam }));
        }

        private StandingOrderWindState? Deploy(float unroll)
        {
            var issued = _d.TickDeploys(new[] { new KeyValuePair<object, float>("main", unroll) });
            return issued.Count == 0 ? (StandingOrderWindState?)null : issued.Single().Value;
        }

        [Test]
        public void ADeployingSailTakesTheHeadingsOrdersOnce()
        {
            Wind(0f, 90f);
            Assert.That(Deploy(1f), Is.Null, "already set at the first reading");
            Assert.That(Deploy(0f), Is.Null, "reefing");
            Wind(0.1f, 140f);
            Assert.That(Deploy(0.02f), Is.Null, "still reefed");
            Assert.That(Deploy(0.1f), Is.EqualTo(StandingOrderWindState.StbdBroad));
            Assert.That(Deploy(0.6f), Is.Null, "once");
            Deploy(0f);
            Wind(0.2f, 5f);
            Assert.That(Deploy(0.5f), Is.EqualTo(StandingOrderWindState.StbdBroad), "dead ahead: the last heading issued");
            _d.Reset();
            Assert.That(Deploy(0.5f), Is.Null);
        }

        [Test]
        public void ASailDeployedDuringAReturnDelayFollowsTheWindBack()
        {
            Wind(0f, 90f);
            Wind(0.1f, 140f);
            Deploy(0f);
            Wind(0.2f, 90f);   // pending return to beam
            Assert.That(Deploy(0.5f), Is.EqualTo(StandingOrderWindState.StbdBeam), "the heading she is on");
            Wind(0.3f, 140f);  // the other sails still have broad's orders
            Assert.That(Deploy(0.5f), Is.EqualTo(StandingOrderWindState.StbdBroad));
            Assert.That(Deploy(0.5f), Is.Null);

            Deploy(0f);
            Wind(0.4f, 90f);
            Deploy(0.5f);
            Assert.That(Wind(1.5f, 90f), Is.EqualTo(new[] { StandingOrderWindState.StbdBeam }));
            Assert.That(Deploy(0.5f), Is.Null, "issued to every set sail");
        }

        [Test]
        public void OnlyOrdersThatSetTheSailDeployIt()
        {
            Assert.That(new StandingOrderTargets { HasHalyard = true, Halyard = 0.5f }.DeploysSail, Is.True);
            Assert.That(new StandingOrderTargets { HasHalyard = true, Halyard = 0f }.DeploysSail, Is.False);
            Assert.That(new StandingOrderTargets { HasSimpleSheet = true, SimpleSheet = 1f }.DeploysSail, Is.False);
        }
    }

    [TestFixture]
    public class FirstOfficerScheduleTests
    {
        [Test]
        public void TimedOrdersFireWhenTheirHourPasses()
        {
            var s = new FirstOfficerSchedule();
            Assert.That(s.Advance(11.9f, 11.9f, false), Is.Empty, "the first sample is the baseline");
            Assert.That(s.Advance(12.1f, 12.1f, false), Is.EqualTo(new[] { FirstOfficerOrder.NoonReading, FirstOfficerOrder.ChipLogReading }));
            Assert.That(s.Advance(14.5f, 14.5f, false), Is.EqualTo(new[] { FirstOfficerOrder.NavigatorToBed, FirstOfficerOrder.ChipLogReading }));
            Assert.That(s.Advance(23.9f, 23.9f, false), Is.EqualTo(new[] { FirstOfficerOrder.WakeNavigator, FirstOfficerOrder.ChipLogReading }), "20:00");
            Assert.That(s.Advance(0.2f, 24.2f, false), Is.EqualTo(new[] { FirstOfficerOrder.MidnightReading, FirstOfficerOrder.ChipLogReading }));
        }

        [Test]
        public void LongitudeDriftWithTheClockStoppedOrdersNothing()
        {
            var s = new FirstOfficerSchedule();
            s.Advance(9.3349f, 100f, false);
            for (int i = 0; i < 20; i++)
            {
                Assert.That(s.Advance(9.3348f, 100f, false), Is.Empty, "a hair back is not a day going round");
                Assert.That(s.Advance(9.3350f, 100f, false), Is.Empty);
            }
        }

        [Test]
        public void ChipLogReadingEachWholeHour()
        {
            var s = new FirstOfficerSchedule();
            s.Advance(7.2f, 7.2f, false);
            Assert.That(s.Advance(7.9f, 7.9f, false), Is.Empty, "no hour mark passed");
            Assert.That(s.Advance(8.0f, 8.0f, false), Is.EqualTo(new[] { FirstOfficerOrder.ChipLogReading }), "on the hour");
            Assert.That(s.Advance(8.5f, 8.5f, false), Is.Empty);
            Assert.That(s.Advance(10.5f, 10.5f, false), Is.EqualTo(new[] { FirstOfficerOrder.WakeNavigator, FirstOfficerOrder.ChipLogReading }),
                "two hours crossed in one step: one reading");
            Assert.That(s.Advance(23.5f, 23.5f, false).Count(o => o == FirstOfficerOrder.ChipLogReading), Is.EqualTo(1));
            Assert.That(s.Advance(0.5f, 24.5f, false), Does.Contain(FirstOfficerOrder.ChipLogReading), "across midnight");
        }

        [Test]
        public void TrimEveryTwoHoursWhileAllowed()
        {
            var s = new FirstOfficerSchedule(); // local hour held at 07:00: only the trim interval moves
            s.Advance(7f, 8f, true);
            Assert.That(s.Advance(7f, 9.9f, true), Is.Empty);
            Assert.That(s.Advance(7f, 10.05f, true), Does.Contain(FirstOfficerOrder.TrimAllSails));
            Assert.That(s.Advance(7f, 11.5f, false), Is.Empty, "not allowed: the interval restarts");
            Assert.That(s.Advance(7f, 13f, true), Is.Empty);
            Assert.That(s.Advance(7f, 13.6f, true), Does.Contain(FirstOfficerOrder.TrimAllSails));
            s.RestartTrimInterval(14f);
            Assert.That(s.Advance(7f, 15.9f, true), Is.Empty);
        }

        [Test]
        public void ARequestedTrimFiresAtOnceAndOutlastsAHold()
        {
            var s = new FirstOfficerSchedule();
            s.Advance(7f, 8f, false);
            s.RequestTrimNow();
            Assert.That(s.Advance(7f, 8.01f, false), Is.Empty, "held (fast time, sleep): waits");
            Assert.That(s.Advance(7f, 8.02f, true, sailsQuiet: false), Is.Empty, "sail work going on: waits");
            Assert.That(s.Advance(7f, 8.03f, true, sailsQuiet: true), Does.Contain(FirstOfficerOrder.TrimAllSails), "at once, not two hours on");
            Assert.That(s.Advance(7f, 8.04f, true), Is.Empty, "once");
            Assert.That(s.Advance(7f, 10.1f, true), Does.Contain(FirstOfficerOrder.TrimAllSails), "then the usual interval");

            var fresh = new FirstOfficerSchedule();   // loaded with auto-trim on: no earlier tick
            fresh.RequestTrimNow();
            Assert.That(fresh.Advance(7f, 8f, true), Does.Contain(FirstOfficerOrder.TrimAllSails));

            var off = new FirstOfficerSchedule();
            off.RequestTrimNow();
            off.RestartTrimInterval(8f);              // switched off again before it fired
            Assert.That(off.Advance(7f, 8.1f, true), Is.Empty);
        }

        [Test]
        public void TheHeelWatchRunsOutAndCanBeOpenedAgain()
        {
            var w = new HeelWatch();
            Assert.That(w.Tick(1f), Is.False, "closed: nothing to end");
            w.Open(2f);
            Assert.That(w.Tick(1f), Is.False);
            Assert.That(w.SecondsLeft, Is.EqualTo(1f));
            Assert.That(w.Tick(1f), Is.True, "ends once");
            Assert.That(w.IsOpen, Is.False);
            Assert.That(w.Tick(1f), Is.False);
            w.Open(2f);
            Assert.That(w.IsOpen, Is.True, "the next round opens another");

            w.Open(0f);
            Assert.That(w.Tick(1000f), Is.False, "no time limit");
            Assert.That(w.IsOpen, Is.True);
            Assert.That(w.SecondsLeft, Is.Null);
        }

        [Test]
        public void DueTrimWaitsForQuietSails()
        {
            var s = new FirstOfficerSchedule();
            s.Advance(7f, 8f, true, sailsQuiet: true);
            Assert.That(s.Advance(7f, 10.05f, true, sailsQuiet: false), Is.Empty, "due, but sail work is going on");
            Assert.That(s.TrimPending, Is.True);
            Assert.That(s.Advance(7f, 10.5f, true, sailsQuiet: false), Is.Empty);
            Assert.That(s.Advance(7f, 10.6f, true, sailsQuiet: true), Does.Contain(FirstOfficerOrder.TrimAllSails), "fires once quiet");
            Assert.That(s.TrimPending, Is.False);
            Assert.That(s.Advance(7f, 10.7f, true, sailsQuiet: true), Is.Empty, "and only once");
            // The next interval counts from when the trim fell due (10.05), not from when it fired.
            Assert.That(s.Advance(7f, 12.1f, true, sailsQuiet: true), Does.Contain(FirstOfficerOrder.TrimAllSails));
        }

        [Test]
        public void WisdomSetsWhatTheOfficerNotices()
        {
            Assert.That(FirstOfficerSchedule.TrimNoticeThreshold(3), Is.EqualTo(0.04f).Within(1e-6f));
            Assert.That(FirstOfficerSchedule.NoticesTrimError(3, 0.03f), Is.False, "Wisdom 3 misses 3%");
            Assert.That(FirstOfficerSchedule.NoticesTrimError(3, 0.05f), Is.True, "but sees 5%");
            Assert.That(FirstOfficerSchedule.TrimNoticeThreshold(1), Is.EqualTo(0.08f).Within(1e-6f));
            Assert.That(FirstOfficerSchedule.TrimNoticeThreshold(5), Is.EqualTo(0f));
            Assert.That(FirstOfficerSchedule.TrimNoticeThreshold(7), Is.EqualTo(0f), "never negative");
            Assert.That(FirstOfficerSchedule.NoticesTrimError(5, 0.001f), Is.True, "Wisdom 5 sees any error");
        }

        [Test]
        public void OnlyOneTrimEverWaits()
        {
            var s = new FirstOfficerSchedule();
            s.Advance(7f, 8f, true);
            s.Advance(7f, 10.1f, true, sailsQuiet: false);  // due, waiting
            s.Advance(7f, 12.2f, true, sailsQuiet: false);  // due again: skipped, still one waiting
            s.Advance(7f, 14.3f, true, sailsQuiet: false);
            var fired = s.Advance(7f, 14.4f, true, sailsQuiet: true);
            Assert.That(fired.FindAll(o => o == FirstOfficerOrder.TrimAllSails), Has.Count.EqualTo(1));
            Assert.That(s.Advance(7f, 14.5f, true, sailsQuiet: true), Is.Empty);
        }

        [Test]
        public void WaitingTrimDroppedWhenAutoTrimPauses()
        {
            var s = new FirstOfficerSchedule();
            s.Advance(7f, 8f, true);
            s.Advance(7f, 10.1f, true, sailsQuiet: false);
            Assert.That(s.TrimPending, Is.True);
            Assert.That(s.Advance(7f, 10.2f, false, sailsQuiet: true), Is.Empty, "suppressed (sleeping, sped up)");
            Assert.That(s.TrimPending, Is.False);
            Assert.That(s.Advance(7f, 10.3f, true, sailsQuiet: true), Is.Empty, "a pause doesn't fire as soon as it ends");

            s.Advance(7f, 12.4f, true, sailsQuiet: false);
            Assert.That(s.TrimPending, Is.True);
            s.RestartTrimInterval(12.5f);
            Assert.That(s.TrimPending, Is.False, "switching auto-trim off drops it too");
        }

        [Test]
        public void ObservingWithoutAnOfficerKeepsTheClock()
        {
            var s = new FirstOfficerSchedule();
            s.Observe(11f);
            s.Observe(13f);
            Assert.That(s.Advance(13.1f, 13.1f, false), Is.Empty, "noon passed while nobody could order it");
        }
    }
}
