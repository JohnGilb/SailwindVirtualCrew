using System.IO;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Orders closer to the wind than the Pilot's Wind Response policy.</summary>
    [TestFixture]
    public class CloseWindOrderTests
    {
        [Test]
        public void ThePilotPutsUpWithItForTwoGameHours()
        {
            var order = new CloseWindOrder();
            Assert.That(order.TakeLapse(100), Is.False, "nothing ordered");
            order.Begin(100);
            Assert.That(order.TakeLapse(101.99), Is.False);
            Assert.That(order.Standing, Is.True);
            Assert.That(order.TakeLapse(102), Is.True);
            Assert.That((order.Standing, order.TakeLapse(103)), Is.EqualTo((false, false)), "only once");
        }

        [Test]
        public void ANewOrderStartsTheTimeAgainAndASaveKeepsIt()
        {
            var order = new CloseWindOrder();
            order.Begin(100);
            order.Begin(101);
            Assert.That(order.TakeLapse(102.5), Is.False);
            var loaded = new CloseWindOrder();
            loaded.Restore(order.Until ?? 0);
            Assert.That((loaded.TakeLapse(102.9), loaded.TakeLapse(103)), Is.EqualTo((false, true)));
            loaded.Restore(0);
            Assert.That(loaded.Standing, Is.False, "older saves");
        }

        [TestCase(-50, -27.5, 2)]
        [TestCase(-50, 27.5, 2)]
        [TestCase(30, 30, 0)]
        [TestCase(20, 31.25, -1)]
        public void PointsCloserIsMeasuredOffTheWindOnEitherSide(double from, double to, double points) =>
            Assert.That(CloseWindOrder.PointsCloser(from, to), Is.EqualTo(points));

        [Test]
        public void ThePilotAlwaysHasALine()
        {
            var lib = new LineLibrary();
            string root = TestContext.CurrentContext.TestDirectory;
            while (!Directory.Exists(Path.Combine(root, "Lines"))) root = Path.GetDirectoryName(root);
            lib.LoadFolder(Path.Combine(root, "Lines"));
            foreach (string key in new[] { "bark.helm.close", "bark.helm.close_about", "bark.helm.fall_off" })
                foreach (string closer in new[] { "yes", "no" })
                    foreach (string how in new[] { "tack", "wear" })
                        for (int seed = 0; seed < 12; seed++)
                        {
                            var facts = new LineContext().Set("points", "two points").Set("heading", "north").Set("closer", closer).Set("how", how);
                            var line = new LinePicker(lib, new SystemRandom(seed), new ManualClock()).Pick(key, facts);
                            Assert.That(line, Is.Not.Null, key);
                            Assert.That(line.Text, Does.Not.Contain("{"));
                            if (key == "bark.helm.close" && closer == "no") Assert.That(line.Text, Does.Not.Contain("two points"));
                        }
        }
    }
}
