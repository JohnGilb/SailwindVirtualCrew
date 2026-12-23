using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>What people call the player (PlayerTitles.txt), and how it gets into the lines.</summary>
    [TestFixture]
    public class PlayerTitlesTests
    {
        private static readonly Crewman Sailor = new Crewman("Ada", ShipRole.Deckhand, new System.Random(1));

        // Everything said for the key over many picks, by the crew or (crew: false) by someone without a Crewman.
        private static HashSet<string> Said(string titles, string lines, string key, bool crew)
        {
            var lib = LineLibrary.Parse(lines);
            lib.Titles = PlayerTitles.Parse(titles);
            var picker = new LinePicker(lib, new SystemRandom(1), new ManualClock());
            var ctx = crew ? new LineContext().WithSpeaker(Sailor, true) : new LineContext();
            ctx.Set("ship", "Captain's Folly");
            return new HashSet<string>(Enumerable.Range(0, 200).Select(_ => picker.Pick(key, ctx).Text));
        }

        [Test]
        public void TheFileAsFirstWritten()
        {
            var titles = PlayerTitles.Parse(PlayerTitles.DefaultText.Replace("\n", "\r\n"));
            Assert.That(titles.Warnings, Is.Empty);
            Assert.That(titles.Formal, Is.EqualTo(new[] { "Captain", "Commander", "Master Mariner" }));
            Assert.That(titles.Informal, Is.EqualTo(new[] { "Skipper" }));
        }

        [Test]
        public void TheCrewUseBothSetsAndOthersOnlyTheFormal()
        {
            const string lines = "[hi]\nAye, Captain.";
            Assert.That(Said(PlayerTitles.DefaultText, lines, "hi", crew: true),
                Is.EquivalentTo(new[] { "Aye, Captain.", "Aye, Commander.", "Aye, Master Mariner.", "Aye, Skipper." }));
            Assert.That(Said(PlayerTitles.DefaultText, lines, "hi", crew: false),
                Is.EquivalentTo(new[] { "Aye, Captain.", "Aye, Commander.", "Aye, Master Mariner." }));
        }

        [Test]
        public void RecruitsForHireAreFormalAndKeepTheirTitle()
        {
            const string lines = "[recruit.hail]\nHiring, Captain?";
            Assert.That(Said("[Formal]\nSir\n[Informal]\nBoss", lines, "recruit.hail", crew: true), Is.EquivalentTo(new[] { "Hiring, Sir?" }));

            var lib = LineLibrary.Parse(lines);
            lib.Titles = PlayerTitles.Parse(PlayerTitles.DefaultText);
            var said = Enumerable.Range(0, 60).Select(i => LinePicker.PickSeeded(lib, "recruit.hail", null, (uint)i * 7919).Text).ToList();
            Assert.That(said.Distinct().Count(), Is.EqualTo(3));
            Assert.That(Enumerable.Range(0, 60).Select(i => LinePicker.PickSeeded(lib, "recruit.hail", null, (uint)i * 7919).Text), Is.EqualTo(said));
        }

        [TestCase("[Formal]\nCommander\n[Informal]", true, "Commander")]
        [TestCase("[Formal]\n[Informal]\nSkipper", true, "Skipper")]
        [TestCase("[Formal]\n[Informal]\nSkipper", false, "Captain")]
        [TestCase("[Formal]\n[Informal]", true, "Captain")]
        [TestCase("", true, "Captain")]
        [TestCase(null, false, "Captain")]
        [TestCase("{ \"formal\": 3 }\n[Sea]\nDog", true, "Captain")]
        public void AnEmptySetIsNotUsedAndNothingAtAllMeansCaptain(string file, bool crew, string expected) =>
            Assert.That(Said(file, "[hi]\nCaptain?", "hi", crew), Is.EquivalentTo(new[] { expected + "?" }));

        [Test]
        public void HeadingsWithoutBracketsStillCountAndBadTitlesAreSkipped()
        {
            var titles = PlayerTitles.Parse("Formal:\n Admiral \n{name}\ninformal\n# Boss\nOld One");
            Assert.That(titles.Formal, Is.EqualTo(new[] { "Admiral" }));
            Assert.That(titles.Informal, Is.EqualTo(new[] { "Old One" }));
            Assert.That(titles.Warnings.Single().Line, Is.EqualTo(3));
        }

        [Test]
        public void OnlyThePlayersTitleIsReplacedAndOnceForTheWholeLine()
        {
            const string lines = "[a]\nCaptain's aboard the {ship}, Captain! Not that captain, nor Captains.\n+ Captain'll see.";
            Assert.That(Said("[Formal]\nCommander\nAdmiral", lines, "a", crew: true), Is.EquivalentTo(new[]
            {
                "Commander's aboard the Captain's Folly, Commander! Not that captain, nor Captains. Commander'll see.",
                "Admiral's aboard the Captain's Folly, Admiral! Not that captain, nor Captains. Admiral'll see.",
            }));
        }
    }
}
