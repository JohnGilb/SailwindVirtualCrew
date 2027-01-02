using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The phases of a tack with Pre-Tack and Post-Tack orders (docs/TackStandingOrders.md).</summary>
    [TestFixture]
    public class TackSequenceTests
    {
        private const float CloseHauled = 33.75f;
        private TackSequence _s;

        [SetUp]
        public void SetUp()
        {
            _s = new TackSequence();
            _s.Begin(1, 0);   // wind from port to starboard
        }

        private TackStep Tick(double now, float? angle, bool done = true) => _s.Tick(now, angle, done, CloseHauled);

        /// <summary>Holds an angle from one time to another and returns the steps called for.</summary>
        private List<TackStep> Hold(double from, double to, float angle, bool done = true)
        {
            var steps = new List<TackStep>();
            for (double t = from; t <= to && _s.Active; t += 0.25)
                steps.Add(Tick(t, angle, done));
            return steps.Where(x => x != TackStep.None).ToList();
        }

        private void ToSettling()
        {
            Assert.That(Tick(0, -35f), Is.EqualTo(TackStep.HelmOver));
            Tick(10, 6f);
            Assert.That(Tick(11, 6f), Is.EqualTo(TackStep.ThroughTheWind));
        }

        [Test]
        public void WaitsForTheSailsThenPutsTheHelmOver()
        {
            Assert.That(Tick(1, -35f, done: false), Is.EqualTo(TackStep.None));
            Assert.That(_s.Phase, Is.EqualTo(TackPhase.Preparing));
            Assert.That(Tick(20, -35f), Is.EqualTo(TackStep.HelmOver));
            Assert.That(_s.Phase, Is.EqualTo(TackPhase.ComingAbout));
        }

        [Test]
        public void DoesNotWaitForeverForTheSails()
        {
            Assert.That(Tick(59.9, -35f, done: false), Is.EqualTo(TackStep.None));
            Assert.That(Tick(60, -35f, done: false), Is.EqualTo(TackStep.HelmOver));
        }

        [Test]
        public void AtASetSpotTheCallerPutsTheHelmOver()
        {
            _s.Begin(1, 0, helmWaits: false);
            Assert.That(Tick(100, -35f), Is.EqualTo(TackStep.None), "ready long since, but not there yet");
            Assert.That(_s.Phase, Is.EqualTo(TackPhase.Preparing));
            _s.HelmOver(101);
            Assert.That(_s.Phase, Is.EqualTo(TackPhase.ComingAbout));
            Assert.That(Tick(160, -35f, done: false), Is.EqualTo(TackStep.None));
            Assert.That(Tick(161, -35f, done: false), Is.EqualTo(TackStep.Failed), "its minute counts from the helm going over");
        }

        [Test]
        public void ThroughTheWindOnlyOnceTheAngleHolds()
        {
            Tick(0, -35f);
            Assert.That(Tick(5, 6f), Is.EqualTo(TackStep.None), "just there");
            Assert.That(Tick(5.5, 3f), Is.EqualTo(TackStep.None), "yawed back");
            Assert.That(Tick(6, 6f), Is.EqualTo(TackStep.None), "the second starts again");
            Assert.That(Tick(7, 6f), Is.EqualTo(TackStep.ThroughTheWind));
        }

        [Test]
        public void DoneOncePastCloseHauledOrAfterThirtySeconds()
        {
            ToSettling();
            Assert.That(Hold(12, 20, 20f), Is.Empty);
            Assert.That(Hold(20.25, 25, 31f), Is.EqualTo(new[] { TackStep.Completed }), "the margin: the pilot steers just 33.75");
            Assert.That(_s.Active, Is.False);

            _s.Begin(1, 0);
            ToSettling();
            Assert.That(Tick(40.9, 20f), Is.EqualTo(TackStep.None));
            Assert.That(Tick(41, 20f), Is.EqualTo(TackStep.Completed));
            Assert.That(_s.CanBegin(41), Is.True);
        }

        [Test]
        public void AFailedTackWaitsBeforeTheNextUnlessTheCaptainOrders()
        {
            Tick(0, -35f);
            Assert.That(Tick(59, -2f), Is.EqualTo(TackStep.None));
            Assert.That(Tick(60, -2f), Is.EqualTo(TackStep.Failed));
            Assert.That(_s.Active, Is.False);
            Assert.That(_s.CanBegin(179), Is.False);
            Assert.That(_s.CanBegin(180), Is.True);
            _s.AllowRetry();
            Assert.That(_s.CanBegin(61), Is.True);
        }

        [Test]
        public void FallingBackAfterGoingThroughIsAFailure()
        {
            ToSettling();
            Assert.That(Hold(12, 45, -20f), Is.EqualTo(new[] { TackStep.Failed }));
            Assert.That(_s.CanBegin(60), Is.False);
        }

        [Test]
        public void NoWindReadingStillRunsOutOfTime()
        {
            Tick(0, null);
            Assert.That(Tick(30, null), Is.EqualTo(TackStep.None));
            Assert.That(Tick(60, null), Is.EqualTo(TackStep.Failed));
        }

        // ------------------------------------------------------------------ in irons

        private TackStep Sail(double now, float angle, float speed, bool canBack = true) => _s.Tick(now, angle, true, CloseHauled, speed, canBack);

        /// <summary>Holds an angle and speed, and returns the steps called for with their times.</summary>
        private List<(double At, TackStep Step)> Drift(double from, double to, Func<double, float> angle, Func<double, float> speed, bool canBack = true)
        {
            var steps = new List<(double, TackStep)>();
            for (double t = from; t <= to && _s.Active; t += 0.25)
            {
                var step = Sail(t, angle(t), speed(t), canBack);
                if (step != TackStep.None) steps.Add((t, step));
            }
            return steps;
        }

        private void ToIrons()
        {
            Sail(0, -35f, 2f);
            Assert.That(Drift(1, 6, _ => -8f, _ => 0.2f), Is.EqualTo(new[] { (6.0, TackStep.InIrons) }));
            Assert.That(_s.Phase, Is.EqualTo(TackPhase.InIrons));
        }

        [Test]
        public void StuckShortOfTheWindSheIsInIrons() => ToIrons();

        [Test]
        public void StuckJustPastTheWindSheIsInIronsToo()
        {
            ToSettling();
            Assert.That(Drift(12, 20, _ => 12f, _ => 0.3f), Is.EqualTo(new[] { (17.0, TackStep.InIrons) }));
        }

        [Test]
        public void ASlowTackStillTurningIsLeftAlone()
        {
            Sail(0, -35f, 2f);
            Assert.That(Drift(1, 25, t => -24f + (float)t, _ => 0.3f), Is.Empty, "a degree a second");
        }

        [Test]
        public void GatheringWayPastTheWindIsNotIrons()
        {
            ToSettling();
            Assert.That(Drift(12, 24, _ => 20f, t => (float)(t - 12) * 0.05f), Is.Empty);
        }

        [Test]
        public void WithoutOrdersOrRoomToGoAsternItFailsAsBefore()
        {
            Sail(0, -35f, 2f);
            Assert.That(Drift(1, 70, _ => -8f, _ => 0f, canBack: false), Is.EqualTo(new[] { (60.0, TackStep.Failed) }));
        }

        [Test]
        public void SheMustReachCloseHauledToBeOutOfIrons()
        {
            ToIrons();
            Assert.That(Drift(7, 60, _ => 20f, _ => -0.5f), Is.Empty, "through the wind isn't enough");
            Assert.That(Drift(60.25, 62, _ => 32f, _ => -0.5f), Is.EqualTo(new[] { (61.25, TackStep.ThroughTheWind) }));
            Assert.That(_s.Phase, Is.EqualTo(TackPhase.Settling));
        }

        [Test]
        public void SheTriesItOnceATack()
        {
            ToIrons();
            Drift(7, 9, _ => 32f, _ => -0.5f);
            Assert.That(Drift(9.25, 60, _ => 10f, _ => 0f).Select(x => x.Step), Is.EqualTo(new[] { TackStep.Completed }));
            _s.Begin(1, 100);
            Sail(100, -35f, 2f);
            Assert.That(Drift(101, 107, _ => -8f, _ => 0f).Single().Step, Is.EqualTo(TackStep.InIrons), "the next tack has its own");
        }

        [Test]
        public void IronsRunsOutOfTime()
        {
            ToIrons();
            Assert.That(Drift(7, 200, _ => -8f, _ => -0.2f), Is.EqualTo(new[] { (126.0, TackStep.Failed) }));
            Assert.That(_s.CanBegin(130), Is.False);
        }

        [Test]
        public void SailingOffOnTheOldTackEndsIt()
        {
            ToIrons();
            Assert.That(Drift(7, 20, _ => -45f, _ => -0.5f), Is.Empty, "still going astern");
            Assert.That(Sail(21, -45f, 1f), Is.EqualTo(TackStep.Failed));
        }

        [Test]
        public void PortTackMirrorsTheAngles()
        {
            _s.End();
            _s.Begin(-1, 0);
            Assert.That(_s.NewSide, Is.EqualTo(-1));
            Tick(0, 35f);
            Assert.That(Hold(5, 7, 20f), Is.Empty, "still on the old side");
            Assert.That(Hold(8, 10, -6f), Is.EqualTo(new[] { TackStep.ThroughTheWind }));
            Assert.That(Hold(11, 13, -40f), Is.EqualTo(new[] { TackStep.Completed }));
        }

        [Test]
        public void RecognisesATackTheShortWayOnly()
        {
            Assert.That(TackSequence.IsTack(-40f, 40f), Is.True);
            Assert.That(TackSequence.IsTack(90f, -60f), Is.True);
            Assert.That(TackSequence.IsTack(-120f, 100f), Is.False, "the short way is a gybe");
            Assert.That(TackSequence.IsTack(-40f, -90f), Is.False, "bearing away");
            Assert.That(TackSequence.IsTack(-40f, 5f), Is.False, "into the wind");
            Assert.That(TackSequence.IsTack(-5f, 40f), Is.False, "head to wind already");
        }

        [Test]
        public void TheClosingOrdersAreForTheWindSheIsOn()
        {
            Assert.That(TackSequence.ClosingState(40f, 1), Is.EqualTo(StandingOrderWindState.StbdClose));
            Assert.That(TackSequence.ClosingState(-80f, 1), Is.EqualTo(StandingOrderWindState.PortBeam));
            Assert.That(TackSequence.ClosingState(3f, -1), Is.EqualTo(StandingOrderWindState.PortClose), "dead ahead: the side given");
            Assert.That(TackSequence.ClosingState(null, 1), Is.EqualTo(StandingOrderWindState.StbdClose));
        }
    }

    [TestFixture]
    public class TackOrderTests
    {
        [Test]
        public void NewStatesKeepTheOldSavedNumbers()
        {
            Assert.That((int)StandingOrderWindState.WaterAbove30, Is.EqualTo(11));
            Assert.That((int)StandingOrderWindState.PortPreTack, Is.EqualTo(12));
            Assert.That((int)StandingOrderWindState.StbdPostTack, Is.EqualTo(15));
            Assert.That((int)StandingOrderWindState.HeelAbove30, Is.EqualTo(16));
            Assert.That((int)StandingOrderWindState.PortInIrons, Is.EqualTo(17));
            Assert.That((int)StandingOrderWindState.StbdInIrons, Is.EqualTo(18));
        }

        [Test]
        public void EveryTackOrderIsLabelledAndNoTrigger()
        {
            var states = Enum.GetValues(typeof(StandingOrderWindState)).Cast<StandingOrderWindState>()
                .Where(StandingOrderStates.IsTackOrder).ToList();
            Assert.That(states.Count, Is.EqualTo(6));
            Assert.That(states.Select(StandingOrderStates.Label), Is.Unique.And.No.Member("Ahead"));
            Assert.That(states.Any(StandingOrderStates.IsSpecialTrigger), Is.False);
        }

        [Test]
        public void ATacksLabelsNameTheSameTack()
        {
            // The window's rows: from port, she prepares with the wind on port and ends with it on starboard.
            Assert.That(StandingOrderStates.Label(TackSequence.PreTack(-1)), Is.EqualTo("Before Port-to-Stbd Tack"));
            Assert.That(StandingOrderStates.Label(TackSequence.PostTack(1)), Is.EqualTo("After Port-to-Stbd Tack"));
            Assert.That(StandingOrderStates.Label(TackSequence.Irons(-1)), Is.EqualTo("In Irons, Port-to-Stbd Tack"));
            Assert.That(StandingOrderStates.Label(TackSequence.Irons(1)), Is.EqualTo("In Irons, Stbd-to-Port Tack"));
            Assert.That(StandingOrderStates.Label(TackSequence.PreTack(1)), Is.EqualTo("Before Stbd-to-Port Tack"));
            Assert.That(StandingOrderStates.Label(TackSequence.PostTack(-1)), Is.EqualTo("After Stbd-to-Port Tack"));
        }

        [Test]
        public void MirroringCoversTheTackOrders()
        {
            var orders = new List<StandingOrderConditionSaveData>();
            var book = new StandingOrderBook(() => orders);
            const string all = StandingOrderBook.AllSailsId;
            var jib = new StandingOrderSail("jib", "dual:Jib");
            book.Set(StandingOrderWindState.PortPreTack, all, new StandingOrderTargets { HasPortSheet = true, PortSheet = 0.2f }, "dual:Jib");
            book.Set(StandingOrderWindState.StbdPostTack, all, new StandingOrderTargets { HasHalyard = true, Halyard = 0.5f });
            book.Set(StandingOrderWindState.PortInIrons, all, new StandingOrderTargets { HasPortSheet = true, PortSheet = 0f }, "dual:Jib");
            book.MirrorPortToStarboard();
            Assert.That(book.TryGet(StandingOrderWindState.StbdInIrons, jib, out var backed) && backed.HasStarboardSheet && !backed.HasPortSheet, Is.True);
            Assert.That(book.TryGet(StandingOrderWindState.StbdPreTack, jib, out var pre) && pre.HasStarboardSheet && !pre.HasPortSheet, Is.True);
            Assert.That(book.TryGet(StandingOrderWindState.PortPostTack, jib, out var post) && post.Halyard == 0.5f, Is.True, "after the opposite tack");
            Assert.That(book.TryGet(StandingOrderWindState.StbdPostTack, jib, out post) && post.Halyard == 0.5f, Is.True, "the tack copied from is left alone");
        }

        [Test]
        public void SettingsTakenByAnEmergencyAreLeftOut()
        {
            var order = new StandingOrderTargets { HasHalyard = true, Halyard = 1f, HasSimpleSheet = true, SimpleSheet = 0.3f };
            var taken = new StandingOrderTargets();
            taken.Add(new StandingOrderTargets { HasHalyard = true, Halyard = 0f });
            var left = order.Except(taken);
            Assert.That((left.HasHalyard, left.HasSimpleSheet), Is.EqualTo((false, true)));
            Assert.That(left.DeploysSail, Is.False, "a reefed sail is passed over again");
            Assert.That(order.HasHalyard, Is.True, "a copy");
            Assert.That(order.Except(null).HasHalyard, Is.True);
        }

        [Test]
        public void OnlyTriggersFireWhileTheWindIsHeld()
        {
            var d = new StandingOrderDirector();
            d.Tick(0f, -40f, null, null);
            Assert.That(d.Tick(0f, 40f, 45f, null, holdWind: true), Is.Empty);
            d.Tick(0f, 40f, 45f, null, holdWind: true);
            Assert.That(d.Tick(0f, 40f, 45f, null, holdWind: true), Is.EqualTo(new[] { StandingOrderWindState.HeelAbove40 }));
            Assert.That(d.LastIssued, Is.EqualTo(StandingOrderWindState.PortClose));
        }

        [Test]
        public void SettlingForgetsTheReturnDelay()
        {
            var d = new StandingOrderDirector();
            d.Tick(0f, -40f, null, null);
            d.Settle(StandingOrderWindState.StbdClose);
            Assert.That(d.LastIssued, Is.EqualTo(StandingOrderWindState.StbdClose));
            Assert.That(d.Tick(0.01f, 40f, null, null), Is.Empty, "the caller has issued them");
            Assert.That(d.Tick(0.02f, -40f, null, null), Is.EqualTo(new[] { StandingOrderWindState.PortClose }), "straight back: no delay");
        }

        [Test]
        public void WindChangesWithSailStruckAreNotMadeUpForAtTheQuay()
        {
            var d = new StandingOrderDirector();
            d.Tick(0f, -40f, null, null);
            foreach (float angle in new[] { -80f, -130f })
            {
                Assert.That(d.Tick(0.01f, angle, null, null, holdWind: true), Is.Empty);
                d.Settle(StandingOrderStates.Classify(angle));
            }
            Assert.That(d.Tick(0.02f, -130f, null, null), Is.Empty, "tied up: no sail set again");
        }
    }
}
