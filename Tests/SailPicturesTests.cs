using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The sail pictures in the windows: a square sail's positions and the angles they are drawn at.</summary>
    [TestFixture]
    public class SailPicturesTests
    {
        [Test]
        public void NineStepsRunFromPortToStarboard()
        {
            Assert.That(SailPictures.SquareSteps(true).Select(s => s.Label), Is.EqualTo(new[]
                { "Full Port", "3/4 Port", "1/2 Port", "1/4 Port", "Ahead", "1/4 Stbd", "1/2 Stbd", "3/4 Stbd", "Full Stbd" }));
        }

        [Test]
        public void FiveStepsKeepTheOldOrders()
        {
            var steps = SailPictures.SquareSteps(false);
            Assert.That(steps.Select(s => s.Label), Is.EqualTo(new[] { "Full Port", "1/2 Port", "Ahead", "1/2 Stbd", "Full Stbd" }));
            Assert.That(steps.Select(s => s.Port), Is.EqualTo(new[] { 0f, 0.25f, 0.5f, 0.75f, 1f }));
            Assert.That(steps.Select(s => s.Starboard), Is.EqualTo(new[] { 1f, 0.75f, 0.5f, 0.25f, 0f }));
        }

        [TestCase(-89f, 89f, true)]
        [TestCase(-50f, 89f, true)]
        [TestCase(-46f, 46f, true)]
        [TestCase(-30f, 60f, true)]
        [TestCase(-45f, 45f, false)]
        [TestCase(-25f, 25f, false)]
        public void ShortSwingsGetFiveSteps(float min, float max, bool nine) =>
            Assert.That(SailPictures.NineSteps(min, max), Is.EqualTo(nine));

        [Test]
        public void AnglesFollowTheSailsOwnSwing()
        {
            var angles = SailPictures.SquareSteps(false).Select(s => SailPictures.SquareAngle(s.Port, s.Starboard, -40f, 40f));
            Assert.That(angles, Is.EqualTo(new[] { -40f, -20f, 0f, 20f, 40f }).Within(0.001f));
            // Sheets at half hold a lopsided yard in the middle of its swing, not square to the hull.
            Assert.That(SailPictures.SquareAngle(0.5f, 0.5f, -50f, 89f), Is.EqualTo(19.5f).Within(0.001f));
        }

        [TestCase(-50f, 89f, new[] { -50f, -25f, 0f, 44.5f, 89f })]
        [TestCase(-89f, 50f, new[] { -89f, -44.5f, 0f, 25f, 50f })]
        [TestCase(-89f, 89f, new[] { -89f, -44.5f, 0f, 44.5f, 89f })]
        [TestCase(0f, 80f, new[] { 0f, 0f, 0f, 40f, 80f })]
        [TestCase(10f, 80f, new[] { 10f, 10f, 10f, 45f, 80f })] // cannot reach square: as near as it gets
        public void AheadIsSquareToTheHull(float min, float max, float[] expected) =>
            Assert.That(SailPictures.SquareSteps(false).Select(s => SailPictures.StepAngle(s, min, max)), Is.EqualTo(expected).Within(0.001f));

        [TestCase(-50f, 89f)]
        [TestCase(-89f, 89f)]
        public void SheetLengthsReadBackAsTheirPosition(float min, float max)
        {
            foreach (var step in SailPictures.SquareSteps(true))
            {
                float port = SailPictures.PortLength(step.Port, min, max), starboard = SailPictures.StarboardLength(step.Starboard, min, max);
                Assert.That(port + starboard, Is.EqualTo(1f).Within(0.0001f), "opposed");
                Assert.That(SailPictures.PortPosition(port, min, max), Is.EqualTo(step.Port).Within(0.0001f));
                Assert.That(SailPictures.StarboardPosition(starboard, min, max), Is.EqualTo(step.Starboard).Within(0.0001f));
            }
        }

        [Test]
        public void EveryStepIsNamedFromItsSheets()
        {
            foreach (var step in SailPictures.SquareSteps(true))
                Assert.That(SailPictures.SquareLabel(step.Port, step.Starboard), Is.EqualTo(step.Label));
            Assert.That(SailPictures.SquareLabel(1f, 1f), Is.Null);
        }

        [Test]
        public void ARowSplitsWhenItsPicturesNoLongerFit()
        {
            Assert.That(SailPictures.OneLine(9, 374f, 4f), Is.True);
            Assert.That(SailPictures.OneLine(9, 373f, 4f), Is.False);
            Assert.That(SailPictures.OneLine(8, 332f, 4f), Is.True);
        }
    }
}
