using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Land without a port: Terra Incognita's island types, names the Captain gives, and landings in the log.</summary>
    [TestFixture]
    public class IslandLandingTests
    {
        [TestCase("terra incognita VolcanicBay (route) #29", "Volcanic Bay")]
        [TestCase("terra incognita Atoll (scatter:archipelago0@(-45617,-45033)) #1", "Atoll")]
        [TestCase("Terra Incognita KarstTowers #3", "Karst Towers")]
        [TestCase("island 5 A (clear mind)", null)]
        [TestCase("", null)]
        [TestCase(null, null)]
        public void TerraIncognitaTypesReadAsNames(string working, string type)
        {
            Assert.That(IslandNames.TerraIncognitaType(working), Is.EqualTo(type));
            Assert.That(IslandNames.IsTerraIncognita(working), Is.EqualTo(type != null));
        }

        [TestCase("  Gannet   Atoll ", "Gannet Atoll")]
        [TestCase("Isla\tde\nla Luna", "Isla de la Luna")]
        [TestCase("Nyrö's Rest", "Nyrö's Rest")]
        [TestCase("   ", null)]
        [TestCase("\u0001\u0002", null, TestName = "GivenNamesAreCleaned(control characters)")]
        [TestCase(null, null)]
        public void GivenNamesAreCleaned(string typed, string kept)
        {
            Assert.That(IslandNames.CleanGivenName(typed), Is.EqualTo(kept));
        }

        [Test]
        public void GivenNamesAreCutWithoutSplittingACharacter()
        {
            // 41 characters, the last pair a surrogate pair (an emoji) that must not be cut in half.
            string typed = new string('a', IslandNames.MaxGivenNameLength - 1) + "\U0001F334" + "b";
            string kept = IslandNames.CleanGivenName(typed);
            Assert.That(kept, Is.EqualTo(new string('a', IslandNames.MaxGivenNameLength - 1) + "\U0001F334"));
        }

        [Test]
        public void LandingIsRecordedOnce()
        {
            var log = new NavigatorLog(() => 0f);
            Assert.That(log.HasLanded("name:a"), Is.False);
            Assert.That(log.Land("name:a"), Is.True, "first landing");
            Assert.That(log.Land("name:a"), Is.False, "already landed");
            Assert.That(log.HasLanded("name:a"), Is.True);
            Assert.That(log.Land(null), Is.False);
        }

        [Test]
        public void AGivenNameRenamesTheChartEntry()
        {
            var log = new NavigatorLog(() => 30f);
            log.AddIslandReading("name:a", "Atoll", true, 10f, true, 20f);
            Assert.That(log.GiveName("name:a", "  Gannet Atoll "), Is.True);
            Assert.That(log.TryGetGivenName("name:a", out string name) && name == "Gannet Atoll", Is.True);
            Assert.That(log.Islands["name:a"].DisplayName, Is.EqualTo("Gannet Atoll"));
            Assert.That(log.GiveName("name:a", "   "), Is.False, "nothing usable");
            Assert.That(log.TryGetGivenName("name:a", out name) && name == "Gannet Atoll", Is.True, "kept");
        }

        [Test]
        public void LandingsAndNamesRoundTrip()
        {
            var log = new NavigatorLog(() => 0f);
            log.Land("name:a");
            log.Land("scene:5");
            log.GiveName("name:a", "Gannet Atoll");
            var copy = new NavigatorLog(() => 0f);
            copy.RestoreLandings(log.LandedIslandsSnapshot(), log.GivenNamesSnapshot());
            Assert.That(copy.HasLanded("name:a") && copy.HasLanded("scene:5"), Is.True);
            Assert.That(copy.TryGetGivenName("name:a", out string name) && name == "Gannet Atoll", Is.True);
            copy.RestoreLandings(null, null);
            Assert.That(copy.HasLanded("name:a"), Is.False, "a save without them starts with none");
        }

        [Test]
        public void TheLookoutsNameFollowsARename()
        {
            var memory = new LookoutMemory(() => 0f);
            memory.SetCertainty("name:a", 1.5f);
            memory.RememberName("name:a", "Atoll");
            memory.Rename("name:a", "Gannet Atoll");
            Assert.That(memory.TryGetName("name:a", out string name) && name == "Gannet Atoll", Is.True);
            memory.Rename("name:b", "Nowhere");
            Assert.That(memory.TryGetName("name:b", out _), Is.False, "only names already given");
        }
    }
}
