using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Speech balloons on screen: centred above the head, sliding apart where they would overlap, on screen.</summary>
    [TestFixture]
    public class BalloonLayoutTests
    {
        private const float W = 1920, H = 1080;

        [Test]
        public void ALoneBalloonSitsCentredAboveTheHead()
        {
            var spot = BalloonLayout.Solve(new[] { new BalloonItem(800, 500, 200, 60) }, W, H)[0];
            Assert.That(spot.X, Is.EqualTo(800));
            Assert.That(spot.Y, Is.EqualTo(500 + BalloonLayout.TailGap));
        }

        [Test]
        public void SideBySideBalloonsSlideApartEvenlyAndKeepTheirOrder()
        {
            var items = new[] { new BalloonItem(900, 500, 240, 60), new BalloonItem(1000, 510, 240, 60) };
            var spots = BalloonLayout.Solve(items, W, H);
            Assert.That(BalloonLayout.Overlap(spots[0], items[0], spots[1], items[1]), Is.False);
            Assert.That(spots[0].X, Is.LessThan(spots[1].X), "the left speaker's balloon stays on the left");
            Assert.That(spots[0].X + spots[1].X, Is.EqualTo(1900).Within(1f), "both slide by the same amount");
            Assert.That(spots[0].Y, Is.EqualTo(500 + BalloonLayout.TailGap), "sideways, not up");
        }

        [Test]
        public void StackedBalloonsMoveTheHigherOneUp()
        {
            // One speaker almost straight above the other (a lookout up the mast): wide balloons, little height.
            var items = new[] { new BalloonItem(960, 400, 500, 50), new BalloonItem(970, 430, 500, 50) };
            var spots = BalloonLayout.Solve(items, W, H);
            Assert.That(BalloonLayout.Overlap(spots[0], items[0], spots[1], items[1]), Is.False);
            Assert.That(spots[0].Y, Is.EqualTo(400 + BalloonLayout.TailGap), "the lower one stays put");
            Assert.That(spots[1].Y, Is.GreaterThan(spots[0].Y + 50), "the higher one goes above it");
        }

        [Test]
        public void AtTheTopOfTheScreenTheySlideSidewaysInstead()
        {
            // Heads near the top: no room to move up, so the stacked case falls back to sliding apart.
            var items = new[] { new BalloonItem(1559, 973, 272, 54), new BalloonItem(1710, 975, 251, 54) };
            var spots = BalloonLayout.Solve(items, W, H);
            Assert.That(BalloonLayout.Overlap(spots[0], items[0], spots[1], items[1]), Is.False);
            Assert.That(spots[0].X, Is.LessThan(spots[1].X));
        }

        [Test]
        public void ACrowdAllFitsWithoutOverlapping()
        {
            var items = Enumerable.Range(0, 6).Select(i => new BalloonItem(900 + i * 25, 520 + (i % 2) * 10, 220, 70)).ToArray();
            var spots = BalloonLayout.Solve(items, W, H);
            for (int i = 0; i < items.Length; i++)
                for (int j = i + 1; j < items.Length; j++)
                    Assert.That(BalloonLayout.Overlap(spots[i], items[i], spots[j], items[j]), Is.False, i + " and " + j);
        }

        [Test]
        public void BalloonsStayOnScreen()
        {
            var items = new[] { new BalloonItem(10, 1070, 300, 80), new BalloonItem(-500, 200, 300, 80) };
            var spots = BalloonLayout.Solve(items, W, H);
            foreach (var (s, i) in spots.Zip(items, (s, i) => (s, i)))
            {
                Assert.That(s.X - i.Width / 2, Is.GreaterThanOrEqualTo(0));
                Assert.That(s.X + i.Width / 2, Is.LessThanOrEqualTo(W));
                Assert.That(s.Y, Is.GreaterThanOrEqualTo(0));
                Assert.That(s.Y + i.Height, Is.LessThanOrEqualTo(H));
            }
        }

        [Test]
        public void TheTailLeavesTheEdgeFacingTheHead()
        {
            BalloonLayout.TailBase(200, 60, 100, -26, 18, out float x, out float y, out int edge);
            Assert.That((x, y, edge), Is.EqualTo((100f, 0f, 0)), "head below: bottom edge, under the head");
            BalloonLayout.TailBase(200, 60, 500, -26, 18, out x, out y, out edge);
            Assert.That((x, edge), Is.EqualTo((182f, 0)), "head far to the side: bottom edge, clear of the corner");
            BalloonLayout.TailBase(200, 60, 100, 90, 18, out x, out y, out edge);
            Assert.That((y, edge), Is.EqualTo((60f, 1)), "pushed under the head (top of the screen): top edge");
            BalloonLayout.TailBase(200, 60, -40, 30, 18, out x, out y, out edge);
            Assert.That((x, edge), Is.EqualTo((0f, 2)), "head beside it: the side");
        }
    }
}
