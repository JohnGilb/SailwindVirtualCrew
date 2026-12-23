using System.IO;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Remarks on things looked over: by what kind of thing it is, else by its price.</summary>
    [TestFixture]
    public class BrowseBarksTests
    {
        [TestCase(DowntimeSightKind.Painting, "furniture", "art")]   // the game sells paintings as furniture
        [TestCase(DowntimeSightKind.ModelShip, "otherItems", "model")]
        [TestCase(DowntimeSightKind.Instrument, "toolsAndSupplies", "tool")]
        [TestCase(DowntimeSightKind.None, "toolsAndSupplies", "tool")]
        [TestCase(DowntimeSightKind.None, "furniture", "furniture")]
        [TestCase(DowntimeSightKind.None, "otherItems", null)]
        public void TheClassGoesByTheSightThenTheShopCategory(DowntimeSightKind kind, string category, string expected)
        {
            Assert.That(BrowseBarks.ClassOf(kind, category), Is.EqualTo(expected));
        }

        [Test]
        public void AnUnknownClassFallsBackToTheGeneralSection()
        {
            Assert.That(BrowseBarks.Sections("art"), Is.EqualTo(new[] { "bark.browse.art", "bark.browse" }));
            Assert.That(BrowseBarks.Sections(null), Is.EqualTo(new[] { "bark.browse" }));
        }

        [TestCase(0, null)]
        [TestCase(499, "cheap")]
        [TestCase(500, "fair")]
        [TestCase(16000, "dear")]
        [TestCase(66000, "fortune")]
        public void PriceBands(int value, string expected)
        {
            Assert.That(BrowseBarks.PriceBand(value), Is.EqualTo(expected));
        }

        [Test]
        public void EveryClassHasLinesAnyoneCanSayAndEveryBandItsOwn()
        {
            var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Lines", "barks.txt"))) dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "Lines/barks.txt");
            var lines = LineLibrary.Parse(File.ReadAllText(Path.Combine(dir.FullName, "Lines", "barks.txt")), "barks.txt");
            Assert.That(lines.Warnings, Is.Empty, lines.Summary());
            foreach (var c in new[] { BrowseBarks.Art, BrowseBarks.Model, BrowseBarks.Tool, BrowseBarks.Furniture, null })
            {
                string key = BrowseBarks.Sections(c).First();
                Assert.That(lines.Section(key)?.Lines.Any(l => l.Conditions.Count == 0), Is.True, key);
            }
            foreach (int value in new[] { 100, 1000, 10000, 100000 })
                Assert.That(lines.Section(BrowseBarks.General).Lines.Any(l => l.Conditions.Any(x => x.Key == "price_band" && x.Value == BrowseBarks.PriceBand(value))),
                    Is.True, BrowseBarks.PriceBand(value));
        }
    }
}
