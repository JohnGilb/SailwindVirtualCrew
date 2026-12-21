using System;
using System.Collections.Generic;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class FlotillaPaceTests
    {
        private static PaceFollower F(float behind, float speed, bool following = true, bool spare = false) =>
            new PaceFollower { Behind = behind, Speed = speed, Spare = spare, Following = following };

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
        // speed plus her own catching up) up to her best, answering over half a minute too. With sail to spare her keeper
        // lets her settle anywhere within a band under the speed wanted (RemoteSails.SpeedBand): <paramref name="band"/>
        // short of it here. Her speed reads with the swell in it.
        private static void Sail(float followerBest, out float leastFlagship, out float behind, out bool waited,
            float band = 0f, float swell = 0f, int seconds = 3600, float start = 600f)
        {
            var pace = new FlotillaPace();
            float flagship = 5f, follower = followerBest;
            behind = start;
            leastFlagship = flagship;
            waited = false;
            for (int t = 0; t < seconds; t++)
            {
                float wants = flagship + Math.Max(-FollowRules.MostCorrection, Math.Min(FollowRules.MostCorrection, behind / FollowRules.CatchUpSeconds));
                bool spare = wants < followerBest;
                float read = follower + swell * (float)Math.Sin(t / 7.0);
                float? wanted = pace.Update(new[] { F(behind, read, spare: spare) }, 1f, flagship);
                waited |= wanted.HasValue && wanted.Value < 5f;
                flagship += (Math.Min(5f, wanted ?? 5f) - flagship) / 30f;
                follower += ((spare ? wants - band : followerBest) - follower) / 30f;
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

        [Test]
        public void AFollowerEasingToHerStationIsNotWaitedFor()
        {
            Assert.That(Once(F(100f, 3f, spare: true)), Is.Null, "her sails are eased: she goes as she chooses");
            Assert.That(Once(F(100f, 3f)), Is.Not.Null, "all the sail she can carry");
        }

        [Test]
        public void TheFlagshipSlowsNoFurtherWhileTheGapCloses()
        {
            var pace = new FlotillaPace();
            float behind = 300f;
            float? first = null;
            for (int t = 0; t < 60; t++, behind -= 2f)
            {
                // Gaining 2 m/s, more than asked, yet her speed reads lower and lower (she eases, or the swell).
                float? wanted = pace.Update(new[] { F(behind, 4f - t * 0.03f) }, 1f, 4f);
                first = first ?? wanted;
                Assert.That(wanted, Is.Not.Null);
                Assert.That(wanted.Value, Is.GreaterThanOrEqualTo(first.Value - 0.2f), "at " + t + " s");
            }
        }

        // The slow-down spiral. A follower held up for a while (headed, in a lull) is waited for; then she has sail to spare
        // again, and comes up to her station at the flagship's speed and a little more, her keeper content within its band.
        // Her speed follows the flagship's, so read as her pace it would pull the flagship down, and her with it.
        [Test]
        public void AFollowerComingUpDoesNotDragTheFlagshipDown()
        {
            var pace = new FlotillaPace();
            float flagship = 5f, behind = 300f, follower = 3.5f, least = float.PositiveInfinity, held = 0f;
            for (int t = 0; t < 900; t++)
            {
                bool lull = t < 200;
                // In the lull she makes 3.5 m/s at all her sail; then she sails the flagship's speed and 0.15 m/s more.
                float aim = lull ? 3.5f : flagship + 0.15f;
                follower += (aim - follower) / 30f;
                float? wanted = pace.Update(new[] { F(behind, follower, spare: !lull) }, 1f, flagship);
                flagship += (Math.Min(5f, wanted ?? 5f) - flagship) / 30f;
                behind -= follower - flagship;
                if (t == 199)
                    held = wanted ?? 5f;
                if (!lull)
                    least = Math.Min(least, flagship);
            }
            Assert.That(held, Is.LessThan(5f), "she was waited for in the lull");
            Assert.That(least, Is.GreaterThan(held - 0.2f), "the flagship slows no further once she has sail to spare");
        }
    }
}
