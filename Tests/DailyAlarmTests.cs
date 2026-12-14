using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The steward's Rouse hour.</summary>
    [TestFixture]
    public class DailyAlarmTests
    {
        [Test]
        public void GoesOffOnceAsTheHourPasses()
        {
            var alarm = new DailyAlarm();
            Assert.That(alarm.Advance(6.1f, 6f), Is.False, "the first sample only sets it");
            Assert.That(alarm.Advance(23f, 6f), Is.False);
            Assert.That(alarm.Advance(5.95f, 6f), Is.False);
            Assert.That(alarm.Advance(6.02f, 6f), Is.True);
            Assert.That(alarm.Advance(6.1f, 6f), Is.False);
        }

        [Test]
        public void MidnightIsAnHourLikeAnyOther()
        {
            var alarm = new DailyAlarm();
            alarm.Advance(23.95f, 0f);
            Assert.That(alarm.Advance(0.02f, 0f), Is.True);
        }

        [Test]
        public void DriftingBackOverTheHourDoesNotRepeatIt()
        {
            var alarm = new DailyAlarm();
            alarm.Advance(5.99f, 6f);
            Assert.That(alarm.Advance(6.01f, 6f), Is.True);
            Assert.That(alarm.Advance(5.98f, 6f), Is.False, "longitude drift");
            Assert.That(alarm.Advance(6.005f, 6f), Is.False);
        }

        [Test]
        public void ResetForgetsTheLastSample()
        {
            var alarm = new DailyAlarm();
            alarm.Advance(5f, 6f);
            alarm.Reset();
            Assert.That(alarm.Advance(7f, 6f), Is.False);
        }
    }
}
