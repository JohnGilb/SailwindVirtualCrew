using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Coordinates as the Captain types them into the navigator's log.</summary>
    public class CoordinateTextTests
    {
        [TestCase("31.25", true, 31.25f)]
        [TestCase(" 31,25 ", true, 31.25f)]
        [TestCase("31 15", true, 31.25f)]
        [TestCase("31:15", true, 31.25f)]
        [TestCase("31° 15' N", true, 31.25f)]
        [TestCase("31°15′n", true, 31.25f)]
        [TestCase("31 15 36 N", true, 31.26f)]
        [TestCase("S 4 30", true, -4.5f)]
        [TestCase("4 30 S", true, -4.5f)]
        [TestCase("4° 30' south", true, -4.5f)]
        [TestCase("-4.5", true, -4.5f)]
        [TestCase("12° W", false, -12f)]
        [TestCase("12.5e", false, 12.5f)]
        [TestCase("179 59", false, 179.98334f)]
        [TestCase("0", false, 0f)]
        public void ReadsWhatACaptainWrites(string text, bool latitude, float degrees)
        {
            Assert.That(CoordinateText.TryParse(text, latitude, out float read), Is.True);
            Assert.That(read, Is.EqualTo(degrees).Within(1e-4f));
        }

        [TestCase(null, true)]
        [TestCase("", true)]
        [TestCase("north", true)]
        [TestCase("about 30", true)]
        [TestCase("30 E", true)]
        [TestCase("30 N", false)]
        [TestCase("91", true)]
        [TestCase("181", false)]
        [TestCase("30 60", true)]
        [TestCase("30.5 15", true)]
        [TestCase("-30 S", true)]
        [TestCase("N 30 N", true)]
        [TestCase("30 15 10 5", true)]
        public void LeavesTheRest(string text, bool latitude) => Assert.That(CoordinateText.TryParse(text, latitude, out _), Is.False);

        [Test]
        public void ReadsBackWhatTheLogShows()
        {
            foreach (float value in new[] { 0f, 26.5f, -4.75f, 89.75f })
            {
                Assert.That(CoordinateText.TryParse(NavigationResult.FormatLat(value), true, out float lat), Is.True);
                Assert.That(lat, Is.EqualTo(value).Within(1e-4f));
                Assert.That(CoordinateText.TryParse(NavigationResult.FormatLon(value), false, out float lon), Is.True);
                Assert.That(lon, Is.EqualTo(value).Within(1e-4f));
            }
        }

        [Test]
        public void TheCaptainsEntryIsAFixOfItsOwn()
        {
            var log = new SightSessionLog();
            NavigationResult Entry(float lat) => new NavigationResult(Instruments.CaptainsEntry, 5, 12f, true, lat, false, 0f)
                { TakenBy = "the Captain", TakerClaimedIntelligence = 7, Precision = NavigationRules.CaptainsEntryPrecision };
            log.Add(Entry(20f), 100, "ship", false);
            log.End();
            var second = log.Add(Entry(22f), 100.1, "ship", false);
            Assert.That(second.Result.Latitude, Is.EqualTo(22f).Within(1e-4f), "a correction, not an average");
            Assert.That(second.Result.DialMinutes, Is.EqualTo(1));
            Assert.That(NavigationRules.FixErrorDegrees(second.Result), Is.LessThan(0.02f));
            Assert.That(Instruments.All, Does.Not.Contain(Instruments.CaptainsEntry), "nobody can be ordered to use it");
        }
    }
}
