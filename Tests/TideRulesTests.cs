using System;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The tide in the navigator's report (docs/NavigatorMaps.md 2.1).</summary>
    [TestFixture]
    public class TideRulesTests
    {
        /// <summary>The moon's angle <paramref name="hours"/> after high water, with two high tides a day.</summary>
        private static double After(double hours) => hours * Math.PI / 6.0;

        [TestCase(0, TideState.High)]
        [TestCase(0.9, TideState.High)]
        [TestCase(1.1, TideState.Falling)]
        [TestCase(3, TideState.Falling)]
        [TestCase(4.9, TideState.Falling)]
        [TestCase(5.1, TideState.Low)]
        [TestCase(6.9, TideState.Low)]
        [TestCase(7.1, TideState.Rising)]
        [TestCase(10.9, TideState.Rising)]
        [TestCase(11.1, TideState.High)]
        [TestCase(-3, TideState.Rising)]
        [TestCase(27, TideState.Falling)]
        public void ATideIsHighOrLowWithinAnHourOfTheTurn(double hoursAfterHigh, TideState expected)
        {
            Assert.That(TideRules.State(After(hoursAfterHigh), 0, 0, 1.8f), Is.EqualTo(expected));
        }

        private static TideForecast Tide(double hoursAfterHigh) => new TideForecast
        {
            LunarAngle = After(hoursAfterHigh), LunarRate = Math.PI / 6, SolarRate = Math.PI / 6, Magnitude = 2f, Offset = 0.5f,
        };

        [Test]
        public void TheForecastKnowsTheLowestWaterToCome()
        {
            Assert.That(Tide(0).At(0), Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(Tide(0).At(6), Is.EqualTo(-1.5f).Within(0.001f));
            Assert.That(Tide(0).Lowest(3), Is.EqualTo(-0.5f).Within(0.001f), "falling: at the end");
            Assert.That(Tide(6).Lowest(3), Is.EqualTo(-1.5f).Within(0.001f), "rising: now");
            Assert.That(Tide(5).Lowest(3), Is.EqualTo(-1.5f).Within(0.01f), "low water on the way");
            Assert.That(Tide(0).HoursUntilBelow(-0.5f), Is.EqualTo(3).Within(0.11));
            Assert.That(Tide(3.5).HoursUntilBelow(-0.5f), Is.EqualTo(0));
            Assert.That(Tide(0).HoursUntilBelow(-1.6f), Is.Null);
        }

        [Test]
        public void TheForecastKnowsWhenTheWaterStaysHighEnough()
        {
            // From low water: over the middle, -0.5 m, from hour 3 to hour 9.
            Assert.That(Tide(6).HoursUntilAbove(-0.5f, 0), Is.EqualTo(3).Within(0.11));
            Assert.That(Tide(6).HoursUntilAbove(-0.5f, 5.5), Is.EqualTo(3).Within(0.11));
            Assert.That(Tide(6).HoursUntilAbove(-0.5f, 6.5), Is.Null, "never for so long");
            Assert.That(Tide(6).HoursUntilAbove(0.6f, 0), Is.Null, "never so high");
            Assert.That(Tide(0).HoursUntilAbove(-0.5f, 2), Is.EqualTo(0), "now, and long enough");
            Assert.That(Tide(0).HoursUntilAbove(-0.5f, 4), Is.EqualTo(9).Within(0.11), "it is high now, but falls too soon: the next tide");
            Assert.That(Tide(6).HighestFor(0), Is.EqualTo(0.5f).Within(0.01f));
            Assert.That(Tide(6).HighestFor(6), Is.EqualTo(-0.5f).Within(0.06f));
            Assert.That(Tide(2).HoursUntilAbove(Tide(2).HighestFor(4) - 0.03f, 4), Is.Not.Null);
        }

        [Test]
        public void TheSeaPlannedForIsTheLowestUntilItIsDone()
        {
            Assert.That(TideForecast.SeaUntil(Tide(0), -1.5f, 0.5f, 3), Is.EqualTo(-0.5f).Within(0.001f), "falling");
            Assert.That(TideForecast.SeaUntil(Tide(6), -1.5f, -1.4f, 3), Is.EqualTo(-1.5f).Within(0.001f), "rising");
            Assert.That(TideForecast.SeaUntil(Tide(0), -1.5f, 0.3f, 0), Is.EqualTo(0.3f), "as it stands, whatever the forecast says");
            Assert.That(TideForecast.SeaUntil(null, -1.5f, 0.5f, 1), Is.EqualTo(-1.5f), "no forecast: low water");
        }

        [TestCase(0.3, ExpectedResult = "in less than an hour")]
        [TestCase(1.2, ExpectedResult = "in about an hour")]
        [TestCase(3.6, ExpectedResult = "in about 4 hours")]
        public string TheWaitAsItIsTold(double hours) => SailwindVirtualCrew.Core.Docking.TideWait.In(hours);

        [Test]
        public void NoTideWorthTheNameIsNone()
        {
            Assert.That(TideRules.State(0, 0, 0, 0f), Is.EqualTo(TideState.None));
            Assert.That(TideRules.State(0, 0, 0, 0.05f), Is.EqualTo(TideState.None));
        }

        /// <summary>Whatever the moon's phase, the state agrees with the water itself: rising, falling, or near a turn.</summary>
        [TestCase(0.0)]
        [TestCase(0.4)]
        public void TheStateFollowsTheWater(double sun)
        {
            for (double phase = 0; phase < 2 * Math.PI; phase += 0.1)
            {
                Func<double, double> water = h => Math.Cos(After(h) - phase) + sun * Math.Cos(After(h));
                double top = Math.Sqrt(1 + sun * sun + 2 * sun * Math.Cos(phase));
                for (double h = 0; h < 12; h += 0.1)
                {
                    var state = TideRules.State(After(h) - phase, After(h), sun, 1.8f);
                    string at = "phase " + phase + " hour " + h;
                    if (state == TideState.High) Assert.That(water(h) / top, Is.GreaterThan(0.86), at);
                    else if (state == TideState.Low) Assert.That(water(h) / top, Is.LessThan(-0.86), at);
                    else Assert.That(water(h + 0.001) > water(h), Is.EqualTo(state == TideState.Rising), at);
                }
            }
        }
    }
}
