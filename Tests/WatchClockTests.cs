using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The watch schedule as a core service (architecture step 6).</summary>
    [TestFixture]
    public class WatchClockTests
    {
        [Test]
        public void NothingFiresOnTheFirstSample()
        {
            var clock = new WatchClock();
            Assert.That(clock.Advance(6.5f), Is.Empty);
        }

        [Test]
        public void TheMorningChangeAndTheNightWatchTurningIn()
        {
            var clock = new WatchClock();
            clock.Advance(5.99f);
            Assert.That(clock.Advance(6.0f), Is.EqualTo(new[] { WatchEvent.DayWatchBegins }), "06:00 itself counts");
            Assert.That(clock.Advance(6.05f), Is.Empty);
            Assert.That(clock.Advance(6.1f), Is.EqualTo(new[] { WatchEvent.NightWatchToBed }), "five minutes later");
            Assert.That(clock.Advance(6.1f), Is.Empty, "a repeated sample passes nothing");
        }

        [Test]
        public void ABigStepPassesEverythingInOrder()
        {
            var clock = new WatchClock();
            clock.Advance(5f);
            Assert.That(clock.Advance(19f), Is.EqualTo(new[]
            {
                WatchEvent.DayWatchBegins, WatchEvent.NightWatchToBed, WatchEvent.NightWatchBegins, WatchEvent.DayWatchToBed,
            }));
        }

        [Test]
        public void MidnightWrapsAndResetForgets()
        {
            var clock = new WatchClock();
            clock.Advance(23.9f);
            Assert.That(clock.Advance(24.1f), Is.Empty, "past midnight, nothing scheduled");
            clock.Advance(17.5f + 24f);
            Assert.That(clock.Advance(18.2f), Is.EqualTo(new[] { WatchEvent.NightWatchBegins, WatchEvent.DayWatchToBed }));
            clock.Reset();
            Assert.That(clock.Advance(6.2f), Is.Empty);
        }

        [Test]
        public void LongitudeDriftWithTheClockStoppedPassesNothing()
        {
            // A report: clock stopped at 09:20, anchored ship swinging; every westward wobble woke both watches and sent them back to bed.
            var clock = new WatchClock();
            clock.Advance(9.3349f);
            for (int i = 0; i < 50; i++)
            {
                Assert.That(clock.Advance(9.3348f), Is.Empty, "a hair back");
                Assert.That(clock.Advance(9.3350f), Is.Empty, "and forward again");
            }
            Assert.That(WatchClock.CrossedHour(9.3349f, 9.3348f, 6f), Is.False);
            Assert.That(WatchClock.CrossedHour(9.3349f, 9.3348f, 0f), Is.False);
        }

        [Test]
        public void WobblingAcrossAWatchHourFiresItOnce()
        {
            var clock = new WatchClock();
            clock.Advance(17.999f);
            Assert.That(clock.Advance(18.001f), Is.EqualTo(new[] { WatchEvent.NightWatchBegins }));
            Assert.That(clock.Advance(17.999f), Is.Empty, "drifting back");
            Assert.That(clock.Advance(18.001f), Is.Empty, "forward over 18:00 again does not change the watch twice");
            Assert.That(clock.Advance(18.1f), Is.EqualTo(new[] { WatchEvent.DayWatchToBed }));
        }

        [Test]
        public void ABigJumpBackStillCountsAsGoingRound()
        {
            Assert.That(WatchClock.IsSmallBackwardStep(10f, 9.5f), Is.True);
            Assert.That(WatchClock.IsSmallBackwardStep(10f, 8f), Is.False);
            Assert.That(WatchClock.IsSmallBackwardStep(0.2f, 23.8f), Is.True, "back across midnight");
            Assert.That(WatchClock.IsSmallBackwardStep(23.8f, 0.2f), Is.False, "forward across midnight");
            Assert.That(WatchClock.CrossedHour(10f, 8f, 18f), Is.True, "two hours back: taken as round the clock");
        }

        [Test]
        public void HourArithmetic()
        {
            Assert.That(WatchClock.CrossedHour(23.5f, 0.5f, 0f), Is.True, "midnight between samples");
            Assert.That(WatchClock.CrossedHour(23.5f, 0.5f, 12f), Is.False);
            Assert.That(WatchClock.CrossedHour(10f, 14f, 12f), Is.True);
            Assert.That(WatchClock.CrossedHour(12f, 14f, 12f), Is.False, "the previous sample itself does not count");
            Assert.That(WatchClock.NormalizeHour(-1f), Is.EqualTo(23f));
            Assert.That(WatchClock.NormalizeHour(49f), Is.EqualTo(1f));
            Assert.That(WatchClock.ShiftAt(6f), Is.EqualTo(WatchShift.Day));
            Assert.That(WatchClock.ShiftAt(17.99f), Is.EqualTo(WatchShift.Day));
            Assert.That(WatchClock.ShiftAt(18f), Is.EqualTo(WatchShift.Night));
            Assert.That(WatchClock.ShiftAt(3f), Is.EqualTo(WatchShift.Night));
        }
    }
}
