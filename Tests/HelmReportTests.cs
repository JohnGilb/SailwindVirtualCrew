using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The pilot's report words and the First Officer's destination regions.</summary>
    [TestFixture]
    public class HelmReportTests
    {
        [TestCase(0f, "irons")]
        [TestCase(-9f, "irons")]
        [TestCase(45f, "close")]
        [TestCase(-90f, "beam")]
        [TestCase(130f, "broad")]
        [TestCase(-175f, "run")]
        public void PointOfSail(float angle, string point) =>
            Assert.That(HelmReport.PointOfSail(angle), Is.EqualTo(point));

        [Test]
        public void TackIsTheWindwardSide()
        {
            Assert.That(HelmReport.Tack(40f), Is.EqualTo("starboard"));
            Assert.That(HelmReport.Tack(-40f), Is.EqualTo("port"));
        }

        [TestCase(0.2f, "calm")]
        [TestCase(2f, "light_air")]
        [TestCase(4f, "light")]
        [TestCase(8f, "gentle")]
        [TestCase(12f, "moderate")]
        [TestCase(16f, "fresh")]
        [TestCase(20f, "strong")]
        [TestCase(26.7f, "near_gale")]
        [TestCase(33f, "gale")]
        [TestCase(45f, "storm")]
        public void WindBand(float speed, string band) =>
            Assert.That(HelmReport.WindBand(speed), Is.EqualTo(band));

        [TestCase(0f, "balanced", "slight")]
        [TestCase(-1.4f, "balanced", "slight")]
        [TestCase(3f, "weather", "slight")]
        [TestCase(7f, "weather", "strong")]
        [TestCase(-2f, "lee", "slight")]
        [TestCase(-6f, "lee", "strong")]
        public void HelmBalance(float bearAway, string helm, string strength)
        {
            Assert.That(HelmReport.Balance(bearAway), Is.EqualTo(helm));
            Assert.That(HelmReport.BalanceStrength(bearAway), Is.EqualTo(strength));
        }

        // Steps the tracker in 1/100 hour frames from `from` for `hours`, at one heading and rudder.
        private static double Steer(HelmBalanceTracker t, double from, double hours, float heading, float rudder)
        {
            int steps = (int)System.Math.Round(hours * 100.0);
            for (int i = 1; i <= steps; i++)
                t.Sample(from + i / 100.0, heading, rudder);
            return from + steps / 100.0;
        }

        [Test]
        public void HelmBalanceNeedsASteadyHour()
        {
            var t = new HelmBalanceTracker();
            t.Sample(10.0, 90f, 4f);
            double now = Steer(t, 10.0, 0.9, 90f, 4f);
            Assert.That(t.Ready, Is.False);
            Assert.That(t.Average, Is.Null);
            Steer(t, now, 0.2, 92f, 4f); // within the heading tolerance
            Assert.That(t.Ready, Is.True);
            Assert.That(t.Average, Is.EqualTo(4f).Within(1e-3f));
        }

        [Test]
        public void HelmBalanceAveragesOnlyTheLastHour()
        {
            var t = new HelmBalanceTracker();
            t.Sample(0.0, 180f, -8f);
            double now = Steer(t, 0.0, 1.0, 180f, -8f);
            now = Steer(t, now, 1.0, 180f, 2f);
            Assert.That(t.Average.Value, Is.EqualTo(2f).Within(0.25f));
        }

        [Test]
        public void HelmBalanceStartsOverOnANewCourseOrAGap()
        {
            var t = new HelmBalanceTracker();
            t.Sample(0.0, 10f, 3f);
            double now = Steer(t, 0.0, 1.2, 10f, 3f);
            Assert.That(t.Ready, Is.True);

            now = Steer(t, now, 0.01, 30f, 3f); // turned 20 degrees
            Assert.That(t.Ready, Is.False);
            now = Steer(t, now, 1.1, 30f, 3f);
            Assert.That(t.Ready, Is.True);

            t.Sample(now + HelmBalanceTracker.MaxGapHours + 0.1, 30f, 3f); // the pilot was away
            Assert.That(t.Ready, Is.False);

            t.Sample(now - 1.0, 30f, 3f); // a load sent the clock back
            Assert.That(t.SteadyHours, Is.EqualTo(0.0));
        }

        [Test]
        public void HelmBalanceWrapsThroughNorth()
        {
            var t = new HelmBalanceTracker();
            t.Sample(0.0, 358f, 1f);
            double now = Steer(t, 0.0, 0.6, 358f, 1f);
            Steer(t, now, 0.6, 2f, 1f);
            Assert.That(t.Ready, Is.True);
        }

        [TestCase("lagoon", "emerald", null, ChartRegion.Lagoon)]
        [TestCase("medi", "medi", null, ChartRegion.Aestrin)]
        [TestCase("none", "alankh", null, ChartRegion.Distant)] // Oasis, Mirage Mountain, Saffron Island
        [TestCase("none", "medi", "M", ChartRegion.Distant)]    // Happy Bay, Chronos
        [TestCase(null, "alankh", null, ChartRegion.AlAnkh)]
        [TestCase(null, null, "E", ChartRegion.Emerald)]
        [TestCase(null, null, "M", ChartRegion.Aestrin)]
        [TestCase(null, null, "Lagoon", ChartRegion.Lagoon)]
        [TestCase(null, null, null, ChartRegion.Distant)]
        [TestCase("none", "none", null, ChartRegion.Distant)]
        public void Regions(string localMap, string portRegion, string token, ChartRegion region) =>
            Assert.That(ChartRegions.Classify(localMap, portRegion, token), Is.EqualTo(region));

        [Test]
        public void PresentRegionsKeepTheirOrder()
        {
            var present = ChartRegions.Present(new[] { ChartRegion.Distant, ChartRegion.Lagoon, ChartRegion.AlAnkh, ChartRegion.Lagoon }, r => r);
            Assert.That(present, Is.EqualTo(new[] { ChartRegion.AlAnkh, ChartRegion.Lagoon, ChartRegion.Distant }));
            Assert.That(ChartRegions.Present(Enumerable.Empty<ChartRegion>(), r => r), Is.Empty);
        }
    }
}
