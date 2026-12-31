using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Island sights: recency weighting, trust bounds and striking (docs/ScrambledSeasCharting.md 5.4).</summary>
    public class IslandSightTests
    {
        private static IslandSight Sight(double hours, float? lat, float? lon, int claimed = 5) => new IslandSight
        {
            Hours = hours, Day = (int)(hours / 24),
            HasLatitude = lat.HasValue, Latitude = lat ?? 0f, HasLongitude = lon.HasValue, Longitude = lon ?? 0f,
            ClaimedIntelligence = claimed,
        };

        [Test]
        public void ASightsOwnBoundOutranksItsClaim()
        {
            var island = new ChartIsland("k");
            var reckoned = Sight(0, 10f, -3f, claimed: 1);
            Assert.That(reckoned.BoundDegrees, Is.EqualTo(5f), "no bound of its own: the claim's");
            reckoned.ErrorDegrees = 0.3f;
            island.Add(reckoned);
            Assert.That(island.TrustDegrees, Is.EqualTo(0.3f).Within(1e-6f));
            island.Add(Sight(24, 10.1f, -3f, claimed: 5));
            Assert.That(island.TrustDegrees, Is.EqualTo((0.25f + 0.65f * 0.3f) / 1.65f).Within(1e-5f));
        }

        [Test]
        public void SixSightsLeaveTheOldestUnderFivePercent()
        {
            var island = new ChartIsland("k");
            for (int i = 0; i < 6; i++) island.Add(Sight(i * 24, 10f + i, -3f));
            var shares = island.Sights.Select(s => IslandSightRules.Share(island.Sights, s, true)).ToList();
            Assert.That(shares[0], Is.EqualTo(0.379).Within(0.001), "newest");
            Assert.That(shares[5], Is.EqualTo(0.044).Within(0.001), "oldest");
            Assert.That(shares.Sum(), Is.EqualTo(1.0).Within(1e-9));
            Assert.That(island.Sights[0].Latitude, Is.EqualTo(15f), "newest first");
        }

        [Test]
        public void AxesRankTheirOwnSights()
        {
            var island = new ChartIsland("k");
            island.Add(Sight(0, 10f, -2f));
            island.Add(Sight(24, 20f, null));   // latitude only: longitude still has one sight, at full weight
            Assert.That(island.Longitude, Is.EqualTo(-2f));
            Assert.That(island.Latitude, Is.EqualTo((20f + 10f * 0.65f) / 1.65f).Within(1e-4f));
            Assert.That(IslandSightRules.Share(island.Sights, island.Sights[0], false), Is.EqualTo(0));
        }

        [Test]
        public void StrikingASightRecomputes()
        {
            var log = new NavigatorLog(() => 0f);
            log.AddIslandSight("k", "Gold Rock", Sight(0, 25.7f, -2.7f));
            log.AddIslandSight("k", "Gold Rock", Sight(24, 28f, -4.2f, claimed: 5));
            Assert.That(log.Islands["k"].SightsDisagree, Is.True, "2.3° apart at ±0.25° claimed");
            Assert.That(log.StrikeSight("k", 0), Is.True);
            Assert.That(log.Islands["k"].Latitude, Is.EqualTo(25.7f));
            Assert.That(log.Islands["k"].SightsDisagree, Is.False);
            Assert.That(log.StrikeSight("k", 3), Is.False);
            Assert.That(log.StrikeSight("k", 0), Is.True);
            Assert.That(log.PlottedIslands(), Is.Empty, "no sights left: not plotted");
        }

        private static ExactPlace Place(string key, float lat, float lon) => new ExactPlace { Key = key, Name = "Fort Aestrin", Latitude = lat, Longitude = lon };

        [Test]
        public void TheWorldMapSupersedesSights()
        {
            var log = new NavigatorLog(() => 0f);
            log.AddIslandSight("k", "Fort", Sight(0, 40.397f, 0.642f));
            Assert.That(log.SetExact(new[] { Place("k", 40.334f, 0.636f) }), Is.True);
            log.AddIslandSight("k", "Fort", Sight(24, 41f, 1f));
            var island = log.Islands["k"];
            Assert.That(island.Latitude, Is.EqualTo(40.334f), "a later sight changes nothing");
            Assert.That(island.Longitude, Is.EqualTo(0.636f));
            Assert.That(island.TrustDegrees, Is.EqualTo(0f));
            Assert.That(island.Sights.Count, Is.EqualTo(2), "still in the log");
            Assert.That(log.SetExact(new[] { Place("k", 40.33401f, 0.636f) }), Is.False, "the origin's rounding is no move");
            Assert.That(log.SetExact(new ExactPlace[0]), Is.True);
            Assert.That(island.Latitude, Is.GreaterThan(40.397f), "back to the sights");
        }

        [Test]
        public void TheWorldMapChartsIslandsNeverVisited()
        {
            var log = new NavigatorLog(() => 0f);
            log.SetExact(new[] { Place("k", 40f, 1f) });
            Assert.That(log.PlottedIslands().Single().Name, Is.EqualTo("Fort Aestrin"));
            log.SetExact(new ExactPlace[0]);
            Assert.That(log.Islands, Is.Empty);
        }

        [Test]
        public void AnInkedIslandMovesToItsExactPlace()
        {
            var map = new NavigatorMapSaveData();
            map.islands.Add(new NavigatorMapDrawnIsland { key = "k", latitude = 40.397f, longitude = 0.642f });
            Assert.That(NavigatorMapRules.Correct(map, "other", 1f, 1f), Is.False);
            Assert.That(NavigatorMapRules.Correct(map, "k", 40.334f, 0.636f), Is.True);
            Assert.That(map.islands[0].latitude, Is.EqualTo(40.334f));
            Assert.That(NavigatorMapRules.Correct(map, "k", 40.334f, 0.636f), Is.False, "there already");
        }

        [Test]
        public void HonestSightsNeverDisagree()
        {
            var rng = new System.Random(3);
            for (int trial = 0; trial < 200; trial++)
            {
                int claimed = 2 + trial % 5;
                float b = NavigationRules.MaxErrorDegrees(claimed);
                var island = new ChartIsland("k");
                for (int i = 0; i < 1 + trial % 7; i++)
                    island.Add(Sight(i, 25f + (float)(rng.NextDouble() * 2 - 1) * b, -3f + (float)(rng.NextDouble() * 2 - 1) * b, claimed));
                Assert.That(island.SightsDisagree, Is.False, "trial " + trial);
                Assert.That(island.TrustDegrees, Is.EqualTo(b).Within(1e-5f));
            }
        }

        [Test]
        public void KeepsTheNewestTwelve()
        {
            var island = new ChartIsland("k");
            for (int i = 0; i < 15; i++) island.Add(Sight(i, i, i));
            Assert.That(island.Sights.Count, Is.EqualTo(IslandSightRules.MaxSights));
            Assert.That(island.Sights.Last().Latitude, Is.EqualTo(3f));
        }

        private static IslandSight By(string method, double hours, float? lat, float? lon, string who = "Eadric", int claimed = 5)
        {
            var s = Sight(hours, lat, lon, claimed);
            s.Method = method;
            s.Navigator = who;
            return s;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ChronometerAndSunCompassTakenTogetherAreOneSight(bool chronometerFirst)
        {
            var island = new ChartIsland("k");
            var chronometer = By("Chronometer", chronometerFirst ? 12.0 : 12.5, null, -5.9f);
            var sun = By("Sun Compass", chronometerFirst ? 12.5 : 12.0, 42.3f, null, claimed: 4);
            island.Add(By("Chronocompass", 11.9, 42f, -6f));
            island.Add(chronometerFirst ? chronometer : sun);
            island.Add(chronometerFirst ? sun : chronometer);
            Assert.That(island.Sights.Count, Is.EqualTo(2), "the chronocompass' own sight stays");
            var s = island.Sights[0];
            Assert.That((s.Method, s.Latitude, s.Longitude, s.Hours, s.Navigator, s.ClaimedIntelligence),
                Is.EqualTo((NavigationRules.PairedLabel, 42.3f, -5.9f, 12.5, "Eadric", 4)));
            Assert.That(island.Latitude, Is.EqualTo((42.3f + 0.65f * 42f) / 1.65f).Within(1e-4f), "weighed as before");

            island.Add(By("Sun Compass", 12.6, 42.4f, null));
            Assert.That(island.Sights.Count, Is.EqualTo(3), "a pair takes no third");
        }

        [Test]
        public void SightsApartOrByOthersOrOfOneAxisStaySeparate()
        {
            var island = new ChartIsland("k");
            island.Add(By("Chronometer", 12, null, -5.9f));
            island.Add(By("Sun Compass", 12.52, 42.3f, null));
            island.Add(By("Sun Compass", 12.1, 42.3f, null, who: "Aldric"));
            island.Add(By("Quadrant", 12.2, 42.3f, null));
            Assert.That(island.Sights.Count, Is.EqualTo(4));
        }

        [Test]
        public void PairsInAnOlderSaveAreJoinedOnLoad()
        {
            var log = new NavigatorLog(() => 0f);
            log.RestoreIsland("k", "Twin Peaks", new[]
            {
                By("Sun Compass", 492.53, 42.337f, null), By("Chronometer", 492.49, null, -5.912f),
                By("Chronocompass", 492.44, 42.337f, -5.912f), By("Dead reckoning", 482.04, 41.98f, -5.981f, "Aldric", 1),
            });
            Assert.That(log.Islands["k"].Sights.Select(s => s.Method),
                Is.EqualTo(new[] { NavigationRules.PairedLabel, "Chronocompass", "Dead reckoning" }));
            Assert.That(log.Islands["k"].Latitude, Is.EqualTo(42.264f).Within(0.001f), "the island doesn't move");
        }

        [Test]
        public void OldSumsLoadAsOneEarlierSight()
        {
            var log = new NavigatorLog(() => 0f);
            log.RestoreIsland("k", "Gold Rock", 22f, 2, -30f, 1);
            var s = log.Islands["k"].Sights.Single();
            Assert.That((s.Latitude, s.Longitude, s.Navigator, s.Hours), Is.EqualTo((11f, -30f, IslandSightRules.EarlierLog, 0.0)));
            log.AddIslandSight("k", "Gold Rock", Sight(48, 12f, -31f));
            Assert.That(log.Islands["k"].Sights[0].Latitude, Is.EqualTo(12f), "new sights go ahead of it");
        }
    }
}
