using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Crew speech, phase 7: the detectors' pure parts (compass words, turns, latches, the sale session).</summary>
    [TestFixture]
    public class ShipDetectorTests
    {
        [TestCase(0, "north")]
        [TestCase(11, "north")]
        [TestCase(12, "north-northeast")]
        [TestCase(337.5, "north-northwest")]
        [TestCase(-90, "west")]
        [TestCase(359, "north")]
        [TestCase(200, "south-southwest")]
        public void SixteenPoints(double degrees, string name) => Assert.That(CompassWords.Point16(degrees), Is.EqualTo(name));

        [TestCase(0, "north")]
        [TestCase(30, "northeast")]
        [TestCase(200, "south")]
        [TestCase(300, "northwest")]
        public void EightPoints(double degrees, string name) => Assert.That(CompassWords.Point8(degrees), Is.EqualTo(name));

        [TestCase(10, 350, -20)]
        [TestCase(350, 10, 20)]
        [TestCase(0, 180, 180)]
        [TestCase(90, 45, -45)]
        public void DeltaIsTheShortWay(double from, double to, double delta) => Assert.That(CompassWords.Delta(from, to), Is.EqualTo(delta).Within(1e-9));

        [TestCase(5.6, "half a point")]
        [TestCase(11.25, "a point")]
        [TestCase(-17, "a point and a half")]
        [TestCase(22.5, "two points")]
        [TestCase(28.2, "two and a half points")]
        [TestCase(1, "a hair")]
        public void TurnsInPoints(double degrees, string words) =>
            Assert.That(CompassWords.DescribePoints(CompassWords.Points(degrees)), Is.EqualTo(words));

        [Test]
        public void SmallTurnsInPointsLargeOnesByHeading()
        {
            Assert.That(HelmTurns.Key(90, 91), Is.Null, "too small to mention");
            Assert.That(HelmTurns.Key(90, 101), Is.EqualTo(HelmTurns.SmallKey));
            Assert.That(HelmTurns.Key(90, 112), Is.EqualTo(HelmTurns.SmallKey), "two points is still small");
            Assert.That(HelmTurns.Key(90, 120), Is.EqualTo(HelmTurns.LargeKey));
            Assert.That(HelmTurns.Key(10, 300), Is.EqualTo(HelmTurns.LargeKey));

            var facts = HelmTurns.Facts(90, 112, null);
            Assert.That(facts.Get("points"), Is.EqualTo("two points"));
            Assert.That(facts.Get("turn"), Is.EqualTo("starboard"));
            Assert.That(facts.Get("heading"), Is.EqualTo("east-southeast"));
            Assert.That(HelmTurns.Facts(90, 60, null).Get("turn"), Is.EqualTo("port"));
        }

        [Test]
        public void TackingAndGybing()
        {
            Assert.That(HelmTurns.Cross(0, 60, windFrom: 30), Is.EqualTo("tack"), "bow through the wind");
            Assert.That(HelmTurns.Cross(60, 0, windFrom: 30), Is.EqualTo("tack"), "and back");
            Assert.That(HelmTurns.Cross(0, 210, windFrom: 180), Is.EqualTo("gybe"), "stern through the wind");
            Assert.That(HelmTurns.Cross(80, 100, windFrom: 270), Is.EqualTo("gybe"));
            Assert.That(HelmTurns.Cross(90, 120, windFrom: 0), Is.Null, "wind stays on one side");
            Assert.That(HelmTurns.Facts(0, 60, 30).Get("cross"), Is.EqualTo("tack"));
            Assert.That(HelmTurns.Facts(90, 120, 0).Has("cross"), Is.False);
        }

        [Test]
        public void ALatchWaitsBeforeSwitching()
        {
            var latch = new HeldLatch(onHoldSeconds: 10, offHoldSeconds: 5);
            Assert.That(latch.Update(true, 0), Is.EqualTo(0));
            Assert.That(latch.Update(true, 9), Is.EqualTo(0));
            Assert.That(latch.Update(true, 10), Is.EqualTo(1));
            Assert.That(latch.On && latch.OnSince == 10);
            Assert.That(latch.Update(true, 20), Is.EqualTo(0), "no repeated edge");
            Assert.That(latch.Update(false, 21), Is.EqualTo(0));
            Assert.That(latch.Update(true, 22), Is.EqualTo(0), "a blip back resets the off wait");
            Assert.That(latch.Update(false, 23), Is.EqualTo(0));
            Assert.That(latch.Update(false, 28), Is.EqualTo(-1));
            Assert.That(latch.On, Is.False);

            var flicker = new HeldLatch(10);
            for (int t = 0; t < 30; t += 2)
                Assert.That(flicker.Update(t % 4 == 0, t), Is.EqualTo(0), "never held long enough");
        }

        private static readonly Dictionary<string, int> Shares = new Dictionary<string, int> { { "ama", 1 }, { "brann", 5 } };

        [Test]
        public void ASaleSessionAddsUpAndTimesOut()
        {
            var session = new SaleSession();
            Assert.That(session.Add("Gold Rock", "Gold Rock", 30, 0, Shares, 0), Is.False, "sold where bought: no session");
            Assert.That(session.IsOpen, Is.False);

            Assert.That(session.Add("Gold Rock", "Neverdin", 120, 0, Shares, 10), Is.True);
            Assert.That(session.Add("Gold Rock", "Neverdin", 40, 0, Shares, 100), Is.True);
            Assert.That(session.Add("Neverdin", "Neverdin", -15, 0, Shares, 200), Is.True, "once open, every sale there counts");
            Assert.That(session.TimedOut(200 + SaleSession.TimeoutSeconds - 1), Is.False, "each sale restarts the timer");
            Assert.That(session.TimedOut(200 + SaleSession.TimeoutSeconds), Is.True);

            var s = session.Close();
            Assert.That(session.IsOpen, Is.False);
            Assert.That(s.Port, Is.EqualTo("Neverdin"));
            Assert.That(s.Profit, Is.EqualTo(145));
            Assert.That(s.Sales, Is.EqualTo(3));
            Assert.That(s.Payouts["ama"], Is.EqualTo(2 + 1), "1% of 120 and of 40, rounded up; nothing from a loss");
            Assert.That(s.Payouts["brann"], Is.EqualTo(6 + 2));
            Assert.That(s.ProfitBand, Is.EqualTo("good"));
            Assert.That(s.PayoutBand("brann"), Is.EqualTo("small"));
            Assert.That(s.PayoutBand("nobody"), Is.EqualTo("none"));
            Assert.That(session.Close(), Is.Null);
        }

        [Test]
        public void AnUnknownPurchasePortOpensASessionAndOtherPortsDontJoin()
        {
            var session = new SaleSession();
            Assert.That(session.Add(null, "Neverdin", 10, 1, Shares, 0), Is.True, "old saves: no port recorded");
            Assert.That(session.Add("Gold Rock", "Fort Aestrin", 10, 1, Shares, 1), Is.False, "another port");
            Assert.That(session.Add("Gold Rock", "Neverdin", 10, 2, Shares, 1), Is.False, "another currency");
            Assert.That(session.Current.Sales, Is.EqualTo(1));
        }

        [TestCase(-5, "loss")]
        [TestCase(0, "none")]
        [TestCase(49, "small")]
        [TestCase(50, "good")]
        [TestCase(300, "great")]
        public void ProfitBands(int profit, string band) => Assert.That(SaleSession.Band(profit, 50, 300), Is.EqualTo(band));

        [Test]
        public void VoyageMilestonesCrossOnce()
        {
            Assert.That(VoyageMilestones.Crossed(6.9, 7.0), Is.EqualTo(7));
            Assert.That(VoyageMilestones.Crossed(7.0, 8.0), Is.EqualTo(0));
            Assert.That(VoyageMilestones.Crossed(13, 31), Is.EqualTo(30), "the biggest crossed");
            Assert.That(VoyageMilestones.Days.Select(d => VoyageMilestones.Crossed(d - 0.1, d)), Is.EqualTo(VoyageMilestones.Days));
        }
    }
}
