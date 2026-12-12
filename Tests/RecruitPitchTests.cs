using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>In-world hiring: what a recruit by the port trader says about their advertised stats (Lines/recruits.txt).</summary>
    [TestFixture]
    public class RecruitPitchTests
    {
        private static LineLibrary _shipped;

        // The shipped lines, as the game loads them.
        private static LineLibrary Shipped
        {
            get
            {
                if (_shipped != null) return _shipped;
                var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
                while (dir != null && !File.Exists(Path.Combine(dir.FullName, "SailwindVirtualCrew.csproj")))
                    dir = dir.Parent;
                Assert.That(dir, Is.Not.Null, "repo root");
                var lib = new LineLibrary();
                lib.LoadFolder(Path.Combine(dir.FullName, "Lines"), "Lines");
                Assert.That(lib.Warnings, Is.Empty, lib.Summary());
                return _shipped = lib;
            }
        }

        // Advertised stats only (the true ones are 3 throughout), in the constructor's order S D Co I W Ch.
        private static Crewman With(ShipRole role, int s = 3, int d = 3, int co = 3, int i = 3, int w = 3, int ch = 3, string name = "Ada", string id = "id-1") =>
            new Crewman(name, role, 3, 3, 3, 3, 3, 3, s, d, co, i, w, ch, id: id);

        private static string Pitch(Crewman c) => RecruitPitch.Pitch(c, Shipped);

        [TestCase(1, 0, "poor")]
        [TestCase(2, 1, "fair")]
        [TestCase(3, 2, "decent")]
        [TestCase(4, 3, "good")]
        [TestCase(5, 4, "excellent")]
        [TestCase(6, 5, "unmatched")]
        [TestCase(7, 6, "superhuman")]
        [TestCase(8, 7, "legendary")]
        [TestCase(9, 7, "legendary")]
        [TestCase(0, 0, "poor")]
        public void AdvertisedValuesBecomeTiersAndWords(int advertised, int tier, string word)
        {
            Assert.That(RecruitPitch.Tier(advertised), Is.EqualTo(tier));
            Assert.That(RecruitPitch.Quality(advertised), Is.EqualTo(word));
        }

        [Test]
        public void EverySectionThePitchUsesIsShipped()
        {
            foreach (var key in RecruitPitch.Keys())
                Assert.That(Shipped.Section(key)?.Lines, Is.Not.Null.And.Not.Empty, key);
            Assert.That(RecruitPitch.AbilityKey("Co", 9), Is.EqualTo("recruit.ability.con.8"));
            Assert.That(RecruitPitch.AbilityKey("S", 1), Is.EqualTo("recruit.ability.str.1"), "numbered as the game shows the stat");
            Assert.That(RecruitPitch.AbilityKey("S", 0), Is.EqualTo("recruit.ability.str.1"));
            Assert.That(RecruitPitch.AbilityKey("X", 3), Is.Null);
        }

        [Test]
        public void EveryStatHasADifferentPhrasePerTier()
        {
            var c = With(ShipRole.Deckhand);
            foreach (var code in new[] { "S", "D", "Co", "I", "W", "Ch" })
            {
                var phrases = Enumerable.Range(1, 8).Select(v => RecruitPitch.Phrase(Shipped, c, code, v)).ToList();
                Assert.That(phrases, Has.None.Null, code);
                Assert.That(phrases.Distinct().Count(), Is.EqualTo(8), code + ": one phrase per tier");
            }
            Assert.That(RecruitPitch.Phrase(Shipped, c, "X", 3), Is.Null);
        }

        [Test]
        public void PitchTalksAboutTheRolesTwoAdvertisedStats()
        {
            // Deckhand: Strength and Dexterity. Strength advertised 5 (excellent), Dexterity 2 (fair).
            var c = With(ShipRole.Deckhand, s: 5, d: 2, i: 1);
            string pitch = Pitch(c);
            Assert.That(pitch, Does.Contain("Ada, a Deckhand."));
            // Each tier has several phrasings, picked per crewman: build the expected sentence from the ones Ada gets.
            string str = RecruitPitch.Phrase(Shipped, c, "S", 5).Trim().TrimEnd('.', ',', ';');
            string dex = RecruitPitch.Phrase(Shipped, c, "D", 2).Trim();
            bool keepsI = dex[0] == 'I' && (dex.Length == 1 || dex[1] == ' ' || dex[1] == '\'');
            string expected = str + ", but " + (keepsI ? dex : char.ToLowerInvariant(dex[0]) + dex.Substring(1));
            Assert.That(pitch, Does.Contain(expected), "good and poor joined by 'but', second clause lowercase");
            Assert.That(pitch, Does.Not.Contain(RecruitPitch.Phrase(Shipped, c, "I", 1)), "only the role's stats");
            Assert.That(pitch, Does.EndWith("I'll sail for 1% of the profits."));
            Assert.That(pitch, Does.Not.Match(@"\d\s*(S|D)\b"), "no numbers for stats");
            Assert.That(pitch, Does.Not.Contain("{"), "every token filled");
        }

        [Test]
        public void QualityLineNamesTheRolesStats()
        {
            var navigator = With(ShipRole.Navigator, d: 4, i: 6);
            Assert.That(RecruitPitch.QualityLine(navigator), Is.EqualTo("Dexterity: good, Intelligence: unmatched"));
            var officer = With(ShipRole.ChiefOfficer, w: 1, ch: 3);
            Assert.That(RecruitPitch.QualityLine(officer), Is.EqualTo("Wisdom: poor, Charisma: decent"));
            Assert.That(Pitch(officer), Does.Contain("Ada, a First Officer."));
        }

        [Test]
        public void ThePitchIsTheSameEveryTimeForTheSameRecruit()
        {
            var a = With(ShipRole.Lookout, id: "abc");
            var again = With(ShipRole.Lookout, id: "abc");
            Assert.That(Pitch(again), Is.EqualTo(Pitch(a)));
            var greetings = Enumerable.Range(0, 40)
                .Select(n => Pitch(With(ShipRole.Lookout, id: "id" + n)).Split(new[] { " Ada," }, StringSplitOptions.None)[0])
                .Distinct().Count();
            Assert.That(greetings, Is.GreaterThan(1), "different recruits open differently");
        }

        [Test]
        public void AnArticleFitsTheRoleName()
        {
            Assert.That(Pitch(With(ShipRole.Navigator)), Does.Contain("Ada, a Navigator."));
            Assert.That(Pitch(With(ShipRole.Pilot)), Does.Contain("Ada, a Pilot."));
        }

        [Test]
        public void PlayersCanRewordThePitch()
        {
            var lib = new LineLibrary();
            lib.Load("[recruit.intro]\nAhoy! {name} the {role_name} here.\n[recruit.ability.str.5]\nI lift anchors for fun\n" +
                     "[recruit.ability.dex.5]\nI can thread a needle in a gale\n[recruit.join.good]\nAnd\n[recruit.terms]\n{share} parts in a hundred, no less!", "mine.txt");
            Assert.That(lib.Warnings, Is.Empty, lib.Summary());
            string pitch = RecruitPitch.Pitch(With(ShipRole.Deckhand, s: 5, d: 5), lib);
            Assert.That(pitch, Is.EqualTo("Ahoy! Ada the Deckhand here. I lift anchors for fun, and I can thread a needle in a gale. 1 parts in a hundred, no less!"));
        }

        [Test]
        public void MissingSectionsAreLeftOut()
        {
            Assert.That(RecruitPitch.Pitch(With(ShipRole.Deckhand), new LineLibrary()), Is.EqualTo("Ada, a Deckhand."), "only the fallback intro");
            var lib = LineLibrary.Parse("[recruit.ability.str.3]\nI'm fair strong");
            Assert.That(RecruitPitch.Pitch(With(ShipRole.Deckhand), lib), Is.EqualTo("Ada, a Deckhand. I'm fair strong."), "one clause, no joiner");
            Assert.That(RecruitPitch.Pitch(null, Shipped), Is.EqualTo(""));
        }

        [Test]
        public void ConditionsPickBetweenLines()
        {
            var lib = LineLibrary.Parse("[recruit.intro]\n(sex=female) She-{name}.\n(sex=male) He-{name}.");
            var c = With(ShipRole.Deckhand);
            Assert.That(RecruitPitch.Pitch(c, lib, new LineContext().WithSpeaker(c, true)), Does.StartWith("She-Ada."));
            Assert.That(RecruitPitch.Pitch(c, lib, new LineContext().WithSpeaker(c, false)), Does.StartWith("He-Ada."));
        }

        [Test]
        public void SeededPicksAreStableAndSpread()
        {
            var lib = LineLibrary.Parse("[k]\nA\nB\nC\n(weight=0) Never");
            var ctx = new LineContext();
            Assert.That(LinePicker.PickSeeded(lib, "k", ctx, 42).Text, Is.EqualTo(LinePicker.PickSeeded(lib, "k", ctx, 42).Text));
            var seen = Enumerable.Range(1, 60).Select(n => LinePicker.PickSeeded(lib, "k", ctx, StableHash.Fnv1a("r" + n)).Text).Distinct().ToList();
            Assert.That(seen, Is.EquivalentTo(new[] { "A", "B", "C" }));
            Assert.That(LinePicker.PickSeeded(lib, "missing", ctx, 1), Is.Null);
        }

        [Test]
        public void HailLinesFillForARecruit()
        {
            var c = With(ShipRole.Deckhand);
            var ctx = RecruitPitch.Context(c, new LineContext().Set("port", "Gold Rock"));
            var picker = new LinePicker(Shipped, new SystemRandom(3), new ManualClock());
            for (int i = 0; i < 20; i++)
                Assert.That(picker.Pick(RecruitPitch.HailKey, ctx)?.Text, Is.Not.Null.And.Not.Contains("{"));
        }

        [Test]
        public void WrapBreaksAtSpacesWithinTheWidth()
        {
            string wrapped = RecruitPitch.Wrap("Need crew, captain? Ada, a Deckhand. I've a strong back.", 20);
            foreach (var line in wrapped.Split('\n'))
                Assert.That(line.Length, Is.LessThanOrEqualTo(20), line);
            Assert.That(wrapped.Replace('\n', ' '), Is.EqualTo("Need crew, captain? Ada, a Deckhand. I've a strong back."));
            Assert.That(RecruitPitch.Wrap("supercalifragilistic word", 5), Is.EqualTo("supercalifragilistic\nword"), "a long word stands alone");
        }

        [Test]
        public void AdvertisedStatReadsEachCode()
        {
            var c = With(ShipRole.Deckhand, s: 1, d: 2, co: 3, i: 4, w: 5, ch: 6);
            Assert.That(new[] { "S", "D", "Co", "I", "W", "Ch", "?" }.Select(c.AdvertisedStat), Is.EqualTo(new[] { 1, 2, 3, 4, 5, 6, 0 }));
        }
    }
}
