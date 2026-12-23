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
        }

        [Test]
        public void EveryTackOrderIsLabelledAndNoTrigger()
        {
            var states = Enum.GetValues(typeof(StandingOrderWindState)).Cast<StandingOrderWindState>()
                .Where(StandingOrderStates.IsTackOrder).ToList();
            Assert.That(states.Count, Is.EqualTo(4));
            Assert.That(states.Select(StandingOrderStates.Label), Is.Unique.And.No.Member("Ahead"));
            Assert.That(states.Any(StandingOrderStates.IsSpecialTrigger), Is.False);
        }

        [Test]
        public void ATacksLabelsNameTheSameTack()
        {
            // The window's rows: from port, she prepares with the wind on port and ends with it on starboard.
            Assert.That(StandingOrderStates.Label(TackSequence.PreTack(-1)), Is.EqualTo("Before Port-to-Stbd Tack"));
            Assert.That(StandingOrderStates.Label(TackSequence.PostTack(1)), Is.EqualTo("After Port-to-Stbd Tack"));
            Assert.That(StandingOrderStates.Label(TackSequence.PreTack(1)), Is.EqualTo("Before Stbd-to-Port Tack"));
            Assert.That(StandingOrderStates.Label(TackSequence.PostTack(-1)), Is.EqualTo("After Stbd-to-Port Tack"));
        }

        [Test]
        public void MirroringCoversTheTackOrders()
        {
            var orders = new List<StandingOrderConditionSaveData>();
            var book = new StandingOrderBook(() => orders);
            book.Save(StandingOrderWindState.PortPreTack, "jib", new StandingOrderTargets { HasPortSheet = true, PortSheet = 0.2f });
            book.Save(StandingOrderWindState.StbdPostTack, "main", new StandingOrderTargets { HasHalyard = true, Halyard = 0.5f });
            book.MirrorPortToStarboard(id => id == "jib");
            Assert.That(book.TryGet(StandingOrderWindState.StbdPreTack, "jib", out var jib) && jib.HasStarboardSheet && !jib.HasPortSheet, Is.True);
            Assert.That(book.TryGet(StandingOrderWindState.PortPostTack, "main", out var main) && main.Halyard == 0.5f, Is.True, "after the opposite tack");
            Assert.That(book.TryGet(StandingOrderWindState.StbdPostTack, "main", out main) && main.Halyard == 0.5f, Is.True, "the tack copied from is left alone");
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
