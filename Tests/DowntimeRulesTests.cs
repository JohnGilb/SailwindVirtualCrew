using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The idle roll: activities by weight, retries without one that can't start, the deck fallback's odds (docs/DowntimeApi.md).</summary>
    [TestFixture]
    public class DowntimeRulesTests
    {
        private static KeyValuePair<string, double> O(string id, double w) => new KeyValuePair<string, double>(id, w);

        [Test]
        public void PickWeightedSplitsTheRangeByWeight()
        {
            var w = new double[] { 75, 25 };
            Assert.That(DowntimeRules.PickWeighted(w, 0.0), Is.EqualTo(0));
            Assert.That(DowntimeRules.PickWeighted(w, 0.7499), Is.EqualTo(0));
            Assert.That(DowntimeRules.PickWeighted(w, 0.75), Is.EqualTo(1));
            Assert.That(DowntimeRules.PickWeighted(w, 0.9999), Is.EqualTo(1));
            Assert.That(DowntimeRules.PickWeighted(w, 1.0), Is.EqualTo(1), "u clamped below 1");
        }

        [Test]
        public void PickWeightedSkipsZeroWeightsAndReportsNone()
        {
            Assert.That(DowntimeRules.PickWeighted(new double[] { 0, 10, 0 }, 0.99), Is.EqualTo(1));
            Assert.That(DowntimeRules.PickWeighted(new double[] { 0, -3 }, 0.5), Is.EqualTo(-1));
            Assert.That(DowntimeRules.PickWeighted(new double[0], 0.5), Is.EqualTo(-1));
        }

        [Test]
        public void RelaxAndJoinSplitAsTheOldTable()
        {
            // Browse can't start without places, so it isn't among the options: Relax 75, Join 25, as before.
            var options = new[] { O(DowntimeRules.Relax, DowntimeRules.RelaxWeight), O(DowntimeRules.Join, DowntimeRules.JoinWeight) };
            var counts = Tally(options, 20000, id => true);
            Assert.That(counts[DowntimeRules.Relax] / 20000.0, Is.EqualTo(0.75).Within(0.015));
            Assert.That(counts[DowntimeRules.Join] / 20000.0, Is.EqualTo(0.25).Within(0.015));
        }

        [Test]
        public void BrowseTakesItsShareWhenItCanStart()
        {
            var options = new[]
            {
                O(DowntimeRules.Relax, DowntimeRules.RelaxWeight), O(DowntimeRules.Join, DowntimeRules.JoinWeight),
                O(DowntimeRules.Browse, DowntimeRules.BrowseWeight),
            };
            var counts = Tally(options, 23000, id => true);
            Assert.That(counts[DowntimeRules.Browse] / 23000.0, Is.EqualTo(15.0 / 115.0).Within(0.015));
        }

        [Test]
        public void AFailedActivityDropsOutAndTheRollIsMadeAgain()
        {
            var options = new[] { O(DowntimeRules.Relax, 75), O(DowntimeRules.Join, 25) };
            var tried = new List<string>();
            // Join drawn first (0.9), can't start (nobody reachable): Relax is drawn from what is left.
            var draws = new Queue<double>(new[] { 0.9, 0.9 });
            string started = DowntimeRules.Roll(options, () => draws.Dequeue(), id => { tried.Add(id); return id != DowntimeRules.Join; });
            Assert.That(started, Is.EqualTo(DowntimeRules.Relax));
            Assert.That(tried, Is.EqualTo(new[] { DowntimeRules.Join, DowntimeRules.Relax }));
        }

        [Test]
        public void NothingStartsWhenEveryOptionFails()
        {
            var options = new[] { O("a", 1), O("b", 1) };
            Assert.That(DowntimeRules.Roll(options, () => 0.3, id => false), Is.Null);
            Assert.That(DowntimeRules.Roll(new KeyValuePair<string, double>[0], () => 0.3, id => true), Is.Null);
        }

        [Test]
        public void DeckPostureKeepsTheOldOdds()
        {
            // Stand 25, sit 40, lie 10 of 75.
            Assert.That(DowntimeRules.PickDeckPosture(0.0), Is.EqualTo(DowntimeRules.DeckPosture.Stand));
            Assert.That(DowntimeRules.PickDeckPosture(24.9 / 75), Is.EqualTo(DowntimeRules.DeckPosture.Stand));
            Assert.That(DowntimeRules.PickDeckPosture(25.1 / 75), Is.EqualTo(DowntimeRules.DeckPosture.Sit));
            Assert.That(DowntimeRules.PickDeckPosture(64.9 / 75), Is.EqualTo(DowntimeRules.DeckPosture.Sit));
            Assert.That(DowntimeRules.PickDeckPosture(65.1 / 75), Is.EqualTo(DowntimeRules.DeckPosture.Lie));
        }

        [Test]
        public void WanderRadiusStepsThroughTheRosterValues()
        {
            float r = DowntimeRules.NoLimit;
            var seen = new List<string>();
            for (int i = 0; i < 6; i++)
            {
                seen.Add(DowntimeRules.WanderLabel(r));
                r = DowntimeRules.NextWanderRadius(r);
            }
            Assert.That(seen, Is.EqualTo(new[] { "No Limit", "0 m", "2 m", "5 m", "10 m", "No Limit" }));
        }

        [Test]
        public void SavedRadiiAreNormalized()
        {
            Assert.That(DowntimeRules.Normalize(-1f), Is.EqualTo(DowntimeRules.NoLimit));
            Assert.That(DowntimeRules.Normalize(-0.01f), Is.EqualTo(DowntimeRules.NoLimit));
            Assert.That(DowntimeRules.Normalize(float.NaN), Is.EqualTo(DowntimeRules.NoLimit));
            Assert.That(DowntimeRules.Normalize(4.6f), Is.EqualTo(5f));
            Assert.That(DowntimeRules.Normalize(0.4f), Is.EqualTo(0f));
            Assert.That(DowntimeRules.Normalize(99f), Is.EqualTo(10f));
        }

        [Test]
        public void ZeroMetresStillAllowsTheRestSpotItself()
        {
            Assert.That(DowntimeRules.WithinRadius(0f, 0.4f), Is.True);
            Assert.That(DowntimeRules.WithinRadius(0f, 0.6f), Is.False);
            Assert.That(DowntimeRules.MayWalk(0f), Is.False);
            Assert.That(DowntimeRules.LightWanderRadius(0f), Is.EqualTo(0f));
        }

        [Test]
        public void RadiusCapsDestinationsAndPathsWithSlack()
        {
            Assert.That(DowntimeRules.WithinRadius(5f, 5f), Is.True);
            Assert.That(DowntimeRules.WithinRadius(5f, 5.1f), Is.False);
            Assert.That(DowntimeRules.PathWithinRadius(5f, 5.4f), Is.True, "a doorway's corner just outside");
            Assert.That(DowntimeRules.PathWithinRadius(5f, 5.6f), Is.False);
            Assert.That(DowntimeRules.WithinRadius(DowntimeRules.NoLimit, 500f), Is.True);
            Assert.That(DowntimeRules.PathWithinRadius(DowntimeRules.NoLimit, 500f), Is.True);
        }

        [Test]
        public void LightWanderStepsShrinkUnderSmallRadii()
        {
            Assert.That(DowntimeRules.LightWanderRadius(DowntimeRules.NoLimit), Is.EqualTo(1f));
            Assert.That(DowntimeRules.LightWanderRadius(10f), Is.EqualTo(1f));
            Assert.That(DowntimeRules.LightWanderRadius(2f), Is.EqualTo(1f));
            Assert.That(DowntimeRules.LightWanderRadius(0.8f), Is.EqualTo(0.8f).Within(1e-6));
        }

        private static Dictionary<string, int> Tally(IReadOnlyList<KeyValuePair<string, double>> options, int rolls, Func<string, bool> tryStart)
        {
            var random = new Random(1234);
            var counts = options.ToDictionary(o => o.Key, o => 0);
            for (int i = 0; i < rolls; i++)
                counts[DowntimeRules.Roll(options, random.NextDouble, tryStart)]++;
            return counts;
        }
    }
}
