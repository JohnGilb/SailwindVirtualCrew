using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    // Step M1: named team places, optional crew, and stages that wait (docs/CrewApi.md, Teams and moving guns).
    [TestFixture]
    public class TeamPlacesTests
    {
        private static readonly string[] Gun = { "captain", "loader", "sponger", "tackle" };
        private static readonly bool[] GunOptional = { false, false, true, true };

        [Test]
        public void CheckRefusesAnOptionalLeadAndDuplicates()
        {
            Assert.That(TeamPlaces.Check(Gun, GunOptional), Is.Null);
            Assert.That(TeamPlaces.Check(Gun, new[] { true, false, false, false }), Does.Contain("lead"));
            Assert.That(TeamPlaces.Check(new[] { "a", "a" }, null), Does.Contain("twice"));
            Assert.That(TeamPlaces.Check(new[] { "a", "" }, null), Does.Contain("no name"));
            Assert.That(TeamPlaces.Check(new string[0], null), Is.Not.Null);
            Assert.That(TeamPlaces.Check(Gun, new[] { false }), Does.Contain("one optional flag"));
        }

        [Test]
        public void RequiredPlacesAreTakenFirstThenOptionalInOrder()
        {
            var two = TeamPlaces.Fill(Gun, GunOptional, 2);
            Assert.That(two.PlaceOf(0), Is.EqualTo(0));
            Assert.That(two.PlaceOf(1), Is.EqualTo(1));
            Assert.That(two.IsCovered(2) && two.IsCovered(3));

            var three = TeamPlaces.Fill(Gun, GunOptional, 3);
            Assert.That(three.CrewAt(2), Is.EqualTo(2), "the first optional place is filled first");
            Assert.That(three.IsCovered(3));
        }

        [Test]
        public void RequiredPlacesAfterAnOptionalOneStillComeFirst()
        {
            var places = TeamPlaces.Fill(new[] { "lead", "spare", "loader" }, new[] { false, true, false }, 2);
            Assert.That(places.CrewAt(2), Is.EqualTo(1), "the loader is required, so the second man goes there");
            Assert.That(places.IsCovered(1));
        }

        [Test]
        public void TheLeadCoversAnEmptyPlace()
        {
            var alone = TeamPlaces.Fill(Gun, GunOptional, 1);
            Assert.That(alone.DoerOf(alone.IndexOf("sponger")), Is.EqualTo(0));
            Assert.That(alone.DoerOf(alone.IndexOf("loader")), Is.EqualTo(0), "short of a required man, the lead covers him too");
            var full = TeamPlaces.Fill(Gun, GunOptional, 4);
            Assert.That(full.DoerOf(full.IndexOf("tackle")), Is.EqualTo(3));
            Assert.That(full.IndexOf("nobody"), Is.EqualTo(-1));
        }

        [Test]
        public void MoreCrewThanPlacesShareThemInTurn()
        {
            var places = TeamPlaces.Fill(new[] { "0", "1" }, null, 3);
            Assert.That(Enumerable.Range(0, 3).Select(places.PlaceOf), Is.EqualTo(new[] { 0, 1, 0 }));
            Assert.That(places.CrewAt(0), Is.EqualTo(0), "the first man at a place is the one who does its stages");
        }

        [Test]
        public void StageWaitEndsWhenTheConditionHolds()
        {
            var wait = new StageWait(5);
            Assert.That(wait.Tick(1, false), Is.EqualTo(StageWaitResult.Wait));
            Assert.That(wait.Progress, Is.EqualTo(0.2).Within(1e-9));
            Assert.That(wait.Tick(1, true), Is.EqualTo(StageWaitResult.Done));
        }

        [Test]
        public void StageWaitTimesOutButTheConditionWinsATie()
        {
            var wait = new StageWait(2);
            Assert.That(wait.Tick(1, false), Is.EqualTo(StageWaitResult.Wait));
            Assert.That(wait.Tick(1, false), Is.EqualTo(StageWaitResult.TimedOut));
            var tie = new StageWait(1);
            Assert.That(tie.Tick(1, true), Is.EqualTo(StageWaitResult.Done));
        }

        [Test]
        public void StageWaitWithoutTimeoutWaitsForever()
        {
            var wait = new StageWait(null);
            for (int i = 0; i < 1000; i++)
                Assert.That(wait.Tick(10, false), Is.EqualTo(StageWaitResult.Wait));
            Assert.That(wait.Progress, Is.Null);
        }
    }

    // Step M7: smoke and fog for the lookout.
    [TestFixture]
    public class SightFactorsTests
    {
        [Test]
        public void FactorsAreClampedAndMultiply()
        {
            Assert.That(SightFactors.Combine(new float[0]), Is.EqualTo(1f));
            Assert.That(SightFactors.Combine(new[] { 0.5f, 0.5f }), Is.EqualTo(0.25f));
            Assert.That(SightFactors.Combine(new[] { 2f, -1f }), Is.EqualTo(0f));
            Assert.That(SightFactors.Combine(new[] { float.NaN, 0.8f }), Is.EqualTo(0.8f).Within(1e-6), "a bad number counts as clear air");
        }

        [Test]
        public void ThickerAirNeedsALargerAngle()
        {
            Assert.That(SightFactors.Threshold(0.1f, 1f), Is.EqualTo(0.1f));
            Assert.That(SightFactors.Threshold(0.1f, 0.5f), Is.EqualTo(0.2f).Within(1e-6));
            Assert.That(SightFactors.Threshold(0.1f, 0f), Is.EqualTo(float.MaxValue), "nothing is seen through it");
        }
    }

    // Step M6: spots on deck kept from the crew.
    [TestFixture]
    public class DeckReservationTests
    {
        [Test]
        public void ASpotCoversItsCircleOnItsOwnDeck()
        {
            var set = new DeckReservationSet();
            long id = set.Add("dw", 1, 0, 2, 0.8);
            Assert.That(set.IsReserved(1.5, 0.2, 2.3), Is.True);
            Assert.That(set.IsReserved(2.5, 0, 2), Is.False);
            Assert.That(set.IsReserved(2.5, 0, 2, margin: 1), Is.True, "with room to spare");
            Assert.That(set.IsReserved(1, 2.5, 2), Is.False, "another deck");
            Assert.That(set.Remove(id), Is.True);
            Assert.That(set.IsReserved(1, 0, 2), Is.False);
        }

        [Test]
        public void OwnersTakeTheirSpotsAway()
        {
            var set = new DeckReservationSet();
            set.Add("dw", 0, 0, 0, 1);
            set.Add("dw", 5, 0, 0, 1);
            set.Add("other", 9, 0, 0, 1);
            Assert.That(set.RemoveAll("dw"), Is.EqualTo(2));
            Assert.That(set.Count, Is.EqualTo(1));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => set.Add("dw", 0, 0, 0, 0));
            Assert.Throws<System.ArgumentException>(() => set.Add("", 0, 0, 0, 1));
        }
    }

    // Step M3/M4: turning the head or body toward a point, within a limit.
    [TestFixture]
    public class TurnTowardTests
    {
        [Test]
        public void YawIsSignedClockwiseFromAboveAndClamped()
        {
            Assert.That(TurnToward.Yaw(0, 1, 1, 1, 90), Is.EqualTo(45f).Within(1e-3));     // ahead-right: +
            Assert.That(TurnToward.Yaw(0, 1, -1, 1, 90), Is.EqualTo(-45f).Within(1e-3));
            Assert.That(TurnToward.Yaw(0, 1, 0, -1, 75), Is.EqualTo(75f).Within(1e-3).Or.EqualTo(-75f).Within(1e-3));   // behind: the limit
            Assert.That(TurnToward.Yaw(1, 0, 0, 1, 180), Is.EqualTo(-90f).Within(1e-3));    // facing +x, the point at +z is to his left
            Assert.That(TurnToward.Yaw(0, 1, 0, 0, 90), Is.EqualTo(0f));                     // straight above
        }

        [Test]
        public void YawWrapsTheShortWayRound()
        {
            // Facing just left of behind, a point just right of behind is a small turn, not nearly a full circle.
            float fx = (float)System.Math.Sin(-170 * System.Math.PI / 180), fz = (float)System.Math.Cos(-170 * System.Math.PI / 180);
            float tx = (float)System.Math.Sin(170 * System.Math.PI / 180), tz = (float)System.Math.Cos(170 * System.Math.PI / 180);
            Assert.That(TurnToward.Yaw(fx, fz, tx, tz, 180), Is.EqualTo(-20f).Within(1e-3));
        }

        [Test]
        public void EaseStepsAtTheRateAndStopsOnTheTarget()
        {
            Assert.That(TurnToward.Ease(0, 60, 240, 0.1f), Is.EqualTo(24f).Within(1e-4));
            Assert.That(TurnToward.Ease(50, 60, 240, 0.1f), Is.EqualTo(60f));
            Assert.That(TurnToward.Ease(0, -60, 240, 0.1f), Is.EqualTo(-24f).Within(1e-4));
            Assert.That(TurnToward.Ease(10, 60, 240, -1f), Is.EqualTo(10f));
        }

        [Test]
        public void OnAimIsWithinTheToleranceCone()
        {
            Assert.That(TurnToward.OnAim(0, 0, 1, 0, 0.05f, 1, 5), Is.True);     // about 2.9 degrees off
            Assert.That(TurnToward.OnAim(0, 0, 1, 0, 0.2f, 1, 5), Is.False);     // about 11 degrees off
            Assert.That(TurnToward.OnAim(0, 0, 0, 0, 0, 1, 5), Is.False);        // no aim yet
        }
    }
}

namespace SailwindVirtualCrew.Tests
{
    using SailwindVirtualCrew.Api;

    // Step M4: an aiming man turns, presents, holds and fires, or gives up.
    [TestFixture]
    public class AimTrackerTests
    {
        private static AimResult? Run(AimTracker aim, double seconds, float? target, double dt = 0.02)
        {
            AimResult? r = null;
            for (double t = 0; t < seconds - 1e-9 && !r.HasValue; t += dt)
                r = aim.Tick(dt, target);
            return r;
        }

        [Test]
        public void HeTurnsAtTheRateThenHoldsAndIsOnAim()
        {
            var aim = new AimTracker(holdSeconds: 0.6, giveUpSeconds: 10, toleranceDegrees: 3, arcDegrees: 60);
            Assert.That(Run(aim, 0.2, 45f), Is.Null);
            Assert.That(aim.Yaw, Is.EqualTo(30f).Within(1f));        // 150°/s for 0.2 s
            Assert.That(aim.OnAim, Is.False);
            var r = Run(aim, 5, 45f);
            Assert.That(r, Is.EqualTo(AimResult.OnAim));
            // On target at 0.3 s, but the hold only counts once presented (0.5 s): done at about 1.1 s.
            Assert.That(aim.Elapsed, Is.EqualTo(1.1).Within(0.05));
        }

        [Test]
        public void OutsideTheArcHeGivesUp()
        {
            var aim = new AimTracker(0.5, 3, 3, 30);
            Assert.That(Run(aim, 10, 80f), Is.EqualTo(AimResult.GaveUp));
            Assert.That(aim.Yaw, Is.EqualTo(30f));
            Assert.That(aim.Elapsed, Is.EqualTo(3).Within(0.03));
        }

        [Test]
        public void LosingTheTargetResetsTheHoldAndEndsLost()
        {
            var aim = new AimTracker(1.0, 3, 3, 60);
            Run(aim, 1.2, 0f);                    // presented and holding 0.7 s
            Assert.That(aim.OnAim, Is.True);
            Assert.That(Run(aim, 0.1, null), Is.Null);
            Assert.That(aim.OnAim, Is.False);
            Assert.That(Run(aim, 0.6, 0f), Is.Null);   // the hold starts again
            Assert.That(Run(aim, 5, null), Is.EqualTo(AimResult.Lost));
        }

        [Test]
        public void AFastTargetIsHarderToHold()
        {
            var aim = new AimTracker(0.6, 4, 2, 90);
            AimResult? r = null;
            float target = -60f;
            for (int i = 0; i < 500 && !r.HasValue; i++)
            {
                target += 200f * 0.01f;            // crossing at 200°/s, faster than he turns
                r = aim.Tick(0.01, target);
            }
            Assert.That(r, Is.EqualTo(AimResult.GaveUp));
        }
    }
}
