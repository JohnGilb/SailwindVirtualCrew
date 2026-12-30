using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class SettleTimerTests
    {
        [Test]
        public void ABurstIsDueOnceAfterItEnds()
        {
            var t = new SettleTimer(1f, 10f);
            Assert.That(t.Due(100f), Is.False, "nothing changed");
            t.Changed(100f);
            t.Changed(100.8f);
            Assert.That(t.Due(101.5f), Is.False, "still settling");
            Assert.That(t.Due(101.9f), Is.True);
            t.Clear();
            Assert.That(t.Due(200f), Is.False, "acted on");
        }

        [Test]
        public void ChangesWithoutEndCantPutItOffForGood()
        {
            var t = new SettleTimer(1f, 10f);
            for (float now = 0f; now < 10f; now += 0.5f)
            {
                t.Changed(now);
                Assert.That(t.Due(now), Is.False);
            }
            t.Changed(10f);
            Assert.That(t.Due(10f), Is.True);
        }
    }
}
