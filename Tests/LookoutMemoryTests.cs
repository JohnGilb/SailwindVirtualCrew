using System.Collections.Generic;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The lookout's island memory as a core service (architecture step 6).</summary>
    [TestFixture]
    public class LookoutMemoryTests
    {
        private float _hours;
        private LookoutMemory _memory;

        [SetUp]
        public void SetUp()
        {
            _hours = 100f;
            _memory = new LookoutMemory(() => _hours);
        }

        [Test]
        public void NamesNeedAnIdentifiedIslandAndGoOnlyWhenCertaintyFades()
        {
            _memory.SetCertainty("gold rock", 0.5f);
            _memory.RememberName("gold rock", "Gold Rock");
            Assert.That(_memory.TryGetName("gold rock", out _), Is.False, "not identified yet");
            _memory.SetCertainty("gold rock", 1.2f);
            _memory.RememberName("gold rock", "Gold Rock");
            Assert.That(_memory.TryGetName("gold rock", out string name) && name == "Gold Rock", Is.True);
            _memory.SetCertainty("gold rock", 0.1f);
            Assert.That(_memory.TryGetName("gold rock", out name) && name == "Gold Rock", Is.True, "kept below 1");
            _memory.SetCertainty("gold rock", 2f);
            Assert.That(_memory.TryGetName("gold rock", out name) && name == "Gold Rock", Is.True, "still named when sure again");
            _memory.SetCertainty("gold rock", 0f);
            Assert.That(_memory.TryGetName("gold rock", out _), Is.False, "forgotten once faded to nothing");
            _memory.SetCertainty("gold rock", 1.5f);
            Assert.That(_memory.TryGetName("gold rock", out _), Is.False, "a faded name does not come back");
            _memory.SetCertainty("x", 5f);
            Assert.That(_memory.Certainty("x"), Is.EqualTo(2f), "capped at 2");
            _memory.SetCertainty("x", 0f);
            Assert.That(_memory.CertaintySnapshot().ContainsKey("x"), Is.False, "zero is forgotten");
        }

        [Test]
        public void CertaintyFadesAnHourAnHourOnlyWithNobodyOnWatch()
        {
            _memory.SetCertainty("a", 1.5f);
            _memory.RememberName("a", "A");
            _memory.Fade(false); // baseline
            _hours += 0.25f;
            _memory.Fade(true);
            Assert.That(_memory.Certainty("a"), Is.EqualTo(1.5f), "someone on watch: no fading, but the time is spent");
            _hours += 0.75f;
            _memory.Fade(false);
            Assert.That(_memory.Certainty("a"), Is.EqualTo(0.75f).Within(1e-5));
            Assert.That(_memory.NamesSnapshot().ContainsKey("a"), Is.True, "the name stays while some certainty does");
            _hours += 1f;
            _memory.Fade(false);
            Assert.That(_memory.CertaintySnapshot(), Is.Empty);
            Assert.That(_memory.NamesSnapshot(), Is.Empty, "the name went with the last of the certainty");
        }

        [Test]
        public void CloseLargeLandIsIdentifiedFarFaster()
        {
            // At the edge of sight (or below it) the base Dexterity / 3 applies.
            Assert.That(LookoutMemory.CertaintyGainPerHour(3f, 0.7f, 0.7f), Is.EqualTo(1f).Within(1e-5));
            Assert.That(LookoutMemory.CertaintyGainPerHour(3f, 0.5f, 0.7f), Is.EqualTo(1f).Within(1e-5));
            Assert.That(LookoutMemory.CertaintyGainPerHour(3f, -1f, 0.7f), Is.EqualTo(1f).Within(1e-5));
            // Twice the threshold: four times as fast.
            Assert.That(LookoutMemory.CertaintyGainPerHour(3f, 1.4f, 0.7f), Is.EqualTo(4f).Within(1e-4));
            // The Academy from 167 m (9.7 deg, threshold 0.7, Dexterity 1): about 190x, about 2 s of real time.
            float gain = LookoutMemory.CertaintyGainPerHour(1f, 9.67f, 0.7f);
            Assert.That(gain, Is.EqualTo(9.67f / 0.7f * (9.67f / 0.7f) / 3f).Within(1e-2));
            Assert.That(125f / gain, Is.LessThan(3f), "seconds per unit of certainty at 125 s a game hour");
            // Capped at 200x.
            Assert.That(LookoutMemory.CertaintyGainPerHour(3f, 30f, 0.7f), Is.EqualTo(LookoutMemory.MaxAngleBoost).Within(1e-3));
            // A zero threshold (very wise lookout) does not divide by zero.
            Assert.That(LookoutMemory.CertaintyGainPerHour(3f, 1f, 0f), Is.EqualTo(LookoutMemory.MaxAngleBoost).Within(1e-3));
        }

        [Test]
        public void IgnoresExpireByGameHours()
        {
            _memory.Ignore("b", 2f);
            Assert.That(_memory.IgnoreRemainingHours("b"), Is.EqualTo(2f));
            Assert.That(_memory.HasIgnored(), Is.True);
            _hours += 2.5f;
            Assert.That(_memory.IgnoreRemainingHours("b"), Is.EqualTo(0f));
            Assert.That(_memory.HasIgnored(), Is.False);
            _memory.Ignore("c", 0f);
            Assert.That(_memory.HasIgnored(), Is.False, "a zero-length ignore is no ignore");
        }

        [Test]
        public void RestoresFromASaveKeepingOnlyWhatStillHolds()
        {
            _memory.RestoreCertainties(new Dictionary<string, float> { { "a", 1.5f }, { "b", 0.4f }, { "c", -1f }, { "", 1f } });
            _memory.RestoreNames(new Dictionary<string, string> { { "a", "A" }, { "b", "B" }, { "z", "Z" } });
            _memory.RestoreIgnores(new Dictionary<string, float> { { "a", _hours + 1f }, { "b", _hours - 1f } });
            Assert.That(_memory.CertaintySnapshot().Keys, Is.EquivalentTo(new[] { "a", "b" }));
            Assert.That(_memory.NamesSnapshot(), Is.EqualTo(new Dictionary<string, string> { { "a", "A" }, { "b", "B" } }),
                "names kept for islands still remembered at all");
            Assert.That(_memory.IgnoredSnapshot().Keys, Is.EquivalentTo(new[] { "a" }), "expired ignores dropped");
            _memory.RestoreCertainties(new Dictionary<string, float> { { "a", 0.5f } });
            Assert.That(_memory.NamesSnapshot(), Is.EqualTo(new Dictionary<string, string> { { "a", "A" } }),
                "restoring a lower certainty keeps the name; an island left out of the save loses it");
        }

        [Test]
        public void HandoverCoversOnlyLandIdentifiedThen()
        {
            Assert.That(new LandAtHandover(_memory).Includes("a"), Is.False, "nothing in sight: the first landfall rings");
            _memory.SetCertainty("a", 1f);
            _memory.SetCertainty("glimpsed", 0.9f);
            _memory.SetCertainty("ignored", 2f);
            _memory.Ignore("ignored", 1f);
            var land = new LandAtHandover(_memory);
            _memory.SetCertainty("new", 2f);
            Assert.That(land.Includes("a"), Is.True);
            Assert.That(land.Includes("glimpsed"), Is.False, "the last watch never rang for it");
            Assert.That(land.Includes("ignored"), Is.False);
            Assert.That(land.Includes("new"), Is.False, "sighted after the handover");
        }

        [Test]
        public void HandoverLandCountsUntilItFadesFromMemory()
        {
            _memory.SetCertainty("a", 1f);
            var land = new LandAtHandover(_memory);
            _memory.SetCertainty("a", 0.5f);
            land.DropFaded();
            Assert.That(land.Includes("a"), Is.True, "a wave in the way for a moment");
            _memory.SetCertainty("a", 0f);
            land.DropFaded();
            _memory.SetCertainty("a", 1f);
            Assert.That(land.Includes("a"), Is.False, "lost and raised again: a landfall");
        }
    }
}
