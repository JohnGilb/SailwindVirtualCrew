using System;
using System.Collections.Generic;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class FlotillaPaceTests
    {
        private static PaceFollower F(float behind, float speed, bool following = true) =>
            new PaceFollower { Behind = behind, Speed = speed, Following = following };

        private static float? Once(params PaceFollower[] followers) => new FlotillaPace().Update(followers, 1f);

        [Test]
        public void NobodyIsWaitedForWhileAllKeepTheirPlaces()
        {
            Assert.That(Once(), Is.Null);
            Assert.That(Once(F(20f, 4f), F(-50f, 3f)), Is.Null);
        }

        [Test]
        public void ALaggingFollowerIsGivenHerSpeedLessALittle()
        {
            float? wanted = Once(F(10f, 5f), F(120f, 4f));
            Assert.That(wanted, Is.EqualTo(4f - FlotillaPace.Closing(120f)).Within(1e-4));
            Assert.That(FlotillaPace.Closing(120f), Is.EqualTo(1f).Within(1e-4));
            Assert.That(FlotillaPace.Closing(45f), Is.EqualTo(0.375f).Within(1e-4));
            Assert.That(FlotillaPace.Closing(5000f), Is.EqualTo(FlotillaPace.MostClosing));
        }

        [Test]
        public void TheWaitStartsFarAndEndsNear()
        {
            var pace = new FlotillaPace();
            Assert.That(pace.Update(new[] { F(60f, 4f) }, 1f), Is.Null, "not yet far enough behind to start");
            Assert.That(pace.Update(new[] { F(90f, 4f) }, 1f), Is.Not.Null);
            Assert.That(pace.Update(new[] { F(60f, 4f) }, 1f), Is.Not.Null, "still waited for until she is near");
            Assert.That(pace.Update(new[] { F(30f, 4f) }, 1f), Is.Null);
        }

        [Test]
        public void StuckLostAndBusyShipsAreNotWaitedFor()
        {
            Assert.That(Once(F(300f, 0.4f)), Is.Null, "aground or becalmed");
            Assert.That(Once(F(FlotillaPace.FarBehind + 1f, 4f)), Is.Null, "out of reach");
            Assert.That(Once(F(300f, 4f, following: false)), Is.Null, "docking, lying to");
        }

        [Test]
        public void TheFlagshipNeverCrawls()
        {
            Assert.That(Once(F(500f, 1.2f)), Is.EqualTo(FlotillaPace.LeastSpeed));
        }

        // The flagship makes 5 m/s and answers the pace over half a minute; the follower makes what she wants (the flagship's
        // speed plus her own catching up) up to her best.
        private static void Sail(float followerBest, out float leastFlagship, out float behind, out bool waited)
        {
            var pace = new FlotillaPace();
            float flagship = 5f, follower = followerBest;
            behind = 600f;
            leastFlagship = flagship;
            waited = false;
            for (int t = 0; t < 3600; t++)
            {
                float? wanted = pace.Update(new[] { F(behind, follower) }, 1f);
                waited |= wanted.HasValue && wanted.Value < 5f;
                flagship += (Math.Min(5f, wanted ?? 5f) - flagship) / 30f;
                float wants = flagship + Math.Max(-FollowRules.MostCorrection, Math.Min(FollowRules.MostCorrection, behind / FollowRules.CatchUpSeconds));
                follower += (Math.Min(followerBest, wants) - follower) / 30f;
                behind -= follower - flagship;
                leastFlagship = Math.Min(leastFlagship, flagship);
            }
        }

        [Test]
        public void ASlowerFollowerCatchesUpAndTheFlagshipSailsAtHerPace()
        {
            Sail(4f, out float least, out float behind, out bool waited);
            Assert.That(waited, Is.True);
            Assert.That(Math.Abs(behind), Is.LessThan(FlotillaPace.StartBehind), "she is up with her station");
            Assert.That(least, Is.GreaterThan(4f - FlotillaPace.MostClosing - 0.1f), "never dragged below the follower's pace");
        }

        [Test]
        public void AFollowerWhoCanCatchUpIsNotWaitedFor()
        {
            Sail(6.5f, out float least, out float behind, out bool waited);
            Assert.That(waited, Is.False);
            Assert.That(least, Is.EqualTo(5f).Within(1e-3));
            Assert.That(Math.Abs(behind), Is.LessThan(FlotillaPace.StartBehind));
        }
    }
}
