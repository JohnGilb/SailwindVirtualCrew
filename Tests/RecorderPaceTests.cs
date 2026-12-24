using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The report recorders keep pace with game time when it is sped up.</summary>
    [TestFixture]
    public class RecorderPaceTests
    {
        private static int Records(float timeScale, float every, float realSeconds, int fps = 64)
        {
            var pace = new RecorderPace();
            int records = 0;
            for (int i = 0; i < realSeconds * fps; i++)
                if (pace.Due(1f / fps, timeScale, every))
                    records++;
            return records;
        }

        [Test]
        public void NormalSpeedKeepsTheRealInterval() => Assert.That(Records(1f, 0.5f, 10f), Is.EqualTo(20));

        [Test]
        public void SleepRecordsTheSameStretchOfGameTime()
        {
            Assert.That(Records(16f, 0.5f, 10f), Is.EqualTo(320));
            Assert.That(Records(8f, 1f, 10f), Is.EqualTo(80));
        }

        [Test]
        public void PauseAndSlowMotionKeepTheRealInterval()
        {
            Assert.That(Records(0f, 0.5f, 10f), Is.EqualTo(20));
            Assert.That(Records(0.25f, 0.5f, 10f), Is.EqualTo(20));
        }

        [Test]
        public void NeverMoreThanOneAFrame() => Assert.That(Records(100f, 0.5f, 10f), Is.EqualTo(640));
    }
}
