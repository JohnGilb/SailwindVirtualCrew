using NUnit.Framework;
using SailwindVirtualCrew.Core;
using Change = SailwindVirtualCrew.Core.SleepWindow.Change;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The sleep recorder runs for a sleep and a moment after it, and at no other time.</summary>
    [TestFixture]
    public class SleepWindowTests
    {
        [Test]
        public void StaysShutWhileAwake()
        {
            var window = new SleepWindow();
            for (int i = 0; i < 100; i++)
                Assert.That(window.Step(false, i), Is.EqualTo(Change.None));
            Assert.That(window.Open, Is.False);
        }

        [Test]
        public void RunsFromFallingAsleepToTheTailAfterWaking()
        {
            var window = new SleepWindow();
            Assert.That(window.Step(true, 10f), Is.EqualTo(Change.Opened));
            Assert.That(window.Step(true, 900f), Is.EqualTo(Change.None));
            Assert.That(window.Step(false, 1000f), Is.EqualTo(Change.Woke));
            Assert.That(window.Step(false, 1000f + SleepWindow.Tail - 0.1f), Is.EqualTo(Change.None));
            Assert.That(window.Open, Is.True);
            Assert.That(window.Step(false, 1000f + SleepWindow.Tail), Is.EqualTo(Change.Closed));
            Assert.That(window.Open, Is.False);
        }

        [Test]
        public void ASecondSleepOpensAgain()
        {
            var window = new SleepWindow();
            window.Step(true, 0f);
            window.Step(false, 1f);
            window.Step(false, 100f);
            Assert.That(window.Step(true, 101f), Is.EqualTo(Change.Opened));
        }

        [Test]
        public void ClosingForgetsTheSleep()
        {
            var window = new SleepWindow();
            window.Step(true, 0f);
            window.Close();
            Assert.That(window.Step(false, 1f), Is.EqualTo(Change.None));
            Assert.That(window.Open, Is.False);
        }
    }
}
