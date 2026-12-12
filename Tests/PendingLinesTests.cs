using System.Collections.Generic;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Important lines waiting for the crew to be free to talk (PendingLines).</summary>
    [TestFixture]
    public class PendingLinesTests
    {
        private readonly List<string> _dropped = new List<string>();

        private void Drop(string key, string why) => _dropped.Add(key + ": " + why);

        [SetUp]
        public void Reset() => _dropped.Clear();

        [Test]
        public void WaitsWhileTheCrewMayNotTalkThenSaysIt()
        {
            var q = new PendingLines();
            int said = 0;
            q.Add("storm", () => true, () => { said++; return true; }, nowHours: 10);

            Assert.That(q.Tick(10.5, 100, mayTalk: false, dropped: Drop), Is.Empty);
            Assert.That(said, Is.EqualTo(0));
            Assert.That(q.Contains("storm"));

            Assert.That(q.Tick(11.0, 200, mayTalk: true, dropped: Drop), Is.EqualTo(new[] { "storm" }));
            Assert.That(said, Is.EqualTo(1));
            Assert.That(q.Count, Is.EqualTo(0));
            Assert.That(_dropped, Is.Empty);
        }

        [Test]
        public void DroppedOnceNoLongerTrue()
        {
            var q = new PendingLines();
            bool visible = true;
            q.Add("storm", () => visible, () => true, nowHours: 0);
            q.Tick(0.1, 1, mayTalk: false, dropped: Drop);
            visible = false;
            // Even with the crew free now: the moment passed.
            Assert.That(q.Tick(0.2, 2, mayTalk: true, dropped: Drop), Is.Empty);
            Assert.That(q.Count, Is.EqualTo(0));
            Assert.That(_dropped, Has.Count.EqualTo(1).And.One.StartsWith("storm: no longer true"));
        }

        [Test]
        public void DroppedPastItsDeadline()
        {
            var q = new PendingLines();
            q.Add("storm", null, () => true, nowHours: 5, holdHours: 2);
            q.Tick(7.0, 1, mayTalk: false, dropped: Drop);
            Assert.That(q.Contains("storm"), "still within its two hours");
            Assert.That(q.Tick(7.01, 2, mayTalk: true, dropped: Drop), Is.Empty);
            Assert.That(_dropped, Has.One.StartsWith("storm: waited"));
        }

        [Test]
        public void NobodySpokeRetriesAfterTheInterval()
        {
            var q = new PendingLines { RetrySeconds = 10 };
            int tries = 0;
            bool free = false;
            q.Add("storm", null, () => { tries++; return free; }, nowHours: 0);

            q.Tick(0, 100, true, Drop);
            Assert.That(tries, Is.EqualTo(1));
            q.Tick(0, 105, true, Drop);
            Assert.That(tries, Is.EqualTo(1), "not again before the interval");
            free = true;
            Assert.That(q.Tick(0, 110, true, Drop), Is.EqualTo(new[] { "storm" }));
            Assert.That(tries, Is.EqualTo(2));
        }

        [Test]
        public void QueuingAgainReplacesTheOldOne()
        {
            var q = new PendingLines();
            var said = new List<string>();
            q.Add("storm", null, () => { said.Add("old"); return true; }, nowHours: 0, holdHours: 0.1);
            q.Add("storm", null, () => { said.Add("new"); return true; }, nowHours: 1, holdHours: 2);
            Assert.That(q.Count, Is.EqualTo(1));
            q.Tick(2, 0, true, Drop);
            Assert.That(said, Is.EqualTo(new[] { "new" }), "the new deadline holds, and only the new line is said");
        }

        [Test]
        public void SaidInTheOrderQueued()
        {
            var q = new PendingLines();
            var said = new List<string>();
            q.Add("b", null, () => { said.Add("b"); return true; }, 0);
            q.Add("a", null, () => { said.Add("a"); return true; }, 0);
            q.Tick(0, 0, true, Drop);
            Assert.That(said, Is.EqualTo(new[] { "b", "a" }));
        }

        [Test]
        public void RemoveCancels()
        {
            var q = new PendingLines();
            q.Add("storm", null, () => true, 0);
            Assert.That(q.Remove("storm"));
            Assert.That(q.Tick(0, 0, true, Drop), Is.Empty);
            Assert.That(q.Describe(0), Is.EqualTo("none"));
        }
    }
}
