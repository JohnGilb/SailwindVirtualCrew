using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Crew speech, phase 3: which section a job barks from, and when a sailor may speak.</summary>
    [TestFixture]
    public class ChatterRulesTests
    {
        // ------------------------------------------------------------------ bark keys

        [TestCase("Drop Anchor", 0f, 1f, "bark.anchor.drop")]
        [TestCase("Raise Anchor", 1f, 0f, "bark.anchor.raise")]
        [TestCase("Anchor", 0.2f, 0.9f, "bark.anchor.drop")]
        [TestCase("Anchor", 0.9f, 0.2f, "bark.anchor.raise")]
        public void AnchorWork(string command, float start, float target, string key)
        {
            Assert.That(BarkKeys.SailWork(false, command, start, target), Is.EqualTo(key));
        }

        [TestCase("Halyard raise", 0f, 1f, "bark.sail.raise")]
        [TestCase("Halyard reef", 1f, 0f, "bark.sail.reef")]
        [TestCase("Halyard 50%", 0.2f, 0.5f, "bark.sail.raise")]
        [TestCase("Halyard 50%", 0.9f, 0.5f, "bark.sail.reef")]
        [TestCase("Halyard raise", 1f, 0.3f, "bark.sail.raise")]   // the words win over the direction
        public void HalyardWork(string command, float start, float target, string key)
        {
            Assert.That(BarkKeys.SailWork(true, command, start, target), Is.EqualTo(key));
        }

        [TestCase("Sheet 30%", 0.8f, 0.3f, "bark.sail.haul")]
        [TestCase("Sheet 80%", 0.3f, 0.8f, "bark.sail.ease")]
        [TestCase("Port Sheet ease", 0.8f, 0.3f, "bark.sail.ease")]
        [TestCase("Starboard Sheet haul", 0.3f, 0.8f, "bark.sail.haul")]
        [TestCase("Standing Order Square Sheet", 0.6f, 0.4f, "bark.sail.haul")]
        [TestCase("Main sheet", 0.3f, 0.8f, "bark.sail.ease")]          // "main" doesn't count as "in"
        public void SheetWork(string command, float start, float target, string key)
        {
            Assert.That(BarkKeys.SailWork(true, command, start, target), Is.EqualTo(key));
        }

        [TestCase("crate of rum(Clone)", "crate of rum")]
        [TestCase("lantern_hanging (3)", "lantern hanging")]
        [TestCase("Main  Port_Sheet", "Main Port Sheet")]
        [TestCase("Fore (top)", "Fore (top)")]
        [TestCase("(Clone)", null)]
        [TestCase("  ", null)]
        [TestCase(null, null)]
        public void SpokenNames(string raw, string spoken)
        {
            Assert.That(BarkKeys.SpokenName(raw), Is.EqualTo(spoken));
        }

        // ------------------------------------------------------------------ gate

        private double _now;
        [Test]
        public void ReadyOnceTheLineIsOverAndTheGapHasPassed()
        {
            var gate = Gate();
            Assert.That(gate.ReadyIn("a"), Is.EqualTo(0));
            gate.Spoke("a", 3);
            Assert.That(gate.ReadyIn("a"), Is.EqualTo(8), "the gap");
            gate.Spoke("a", 12);
            _now += 2;
            Assert.That(gate.ReadyIn("a"), Is.EqualTo(10), "the line");
            _now += 11;
            Assert.That(gate.ReadyIn("a"), Is.EqualTo(0));
        }

        private ChatterGate Gate() => new ChatterGate(() => _now) { SpeakerGapSeconds = 8, MaxSpeakers = 2 };

        [SetUp]
        public void Reset() => _now = 100;

        [Test]
        public void ASailorWaitsBetweenLines()
        {
            var g = Gate();
            Assert.That(g.Blocked("ada"), Is.Null);
            g.Spoke("ada", 2);
            Assert.That(g.Blocked("ada"), Does.StartWith("spoke"));
            Assert.That(g.Blocked("brann"), Is.Null, "others aren't held up by Ada");
            _now += 8.1;
            Assert.That(g.Blocked("ada"), Is.Null);
        }

        [Test]
        public void OnlySoManySpeakAtOnce()
        {
            var g = Gate();
            g.Spoke("ada", 3);
            g.Spoke("brann", 3);
            Assert.That(g.Speaking, Is.EqualTo(2));
            Assert.That(g.Blocked("tove"), Does.Contain("already speaking"));
            _now += 3.1;
            Assert.That(g.Speaking, Is.EqualTo(0));
            Assert.That(g.Blocked("tove"), Is.Null);
        }

        [Test]
        public void AFamilyCooldownHoldsForEveryone()
        {
            var g = Gate();
            g.Spoke("ada", 1, "bark.trim.jib");
            _now += 20;
            Assert.That(g.Blocked("brann", "bark.trim.jib", 300), Does.Contain("bark.trim.jib"));
            Assert.That(g.Blocked("brann", "bark.trim.square", 300), Is.Null, "another family is free");
            Assert.That(g.Blocked("brann", "bark.trim.jib", 0), Is.Null, "no cooldown for the player's own orders");
            _now += 300;
            Assert.That(g.Blocked("brann", "bark.trim.jib", 300), Is.Null);
        }

        [TestCase(0.5, 1, 1.0, 0.35)]
        [TestCase(0.5, 5, 1.0, 0.55)]
        [TestCase(0.5, 3, 2.0, 0.9)]
        [TestCase(0.8, 5, 2.0, 1.0)]
        [TestCase(0.5, 3, 0.0, 0.0)]
        public void ChanceScalesWithChattinessAndCharisma(double section, int charisma, double chattiness, double expected)
        {
            var g = Gate();
            g.Chattiness = chattiness;
            Assert.That(g.Chance(section, charisma), Is.EqualTo(expected).Within(1e-9));
        }
    }
}
