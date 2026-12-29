using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The lookout's ship report and ship bell (docs/LookoutShipReport.md).</summary>
    [TestFixture]
    public class ShipSightingsTests
    {
        // ------------------------------------------------------------------ names

        [TestCase("BOAT dhow small (10)", "dhow")]
        [TestCase("BOAT dhow medium (20)", "sanbuq")]
        [TestCase("BOAT dhow large (30)", "baghlah")]
        [TestCase("BOAT medi small (40)", "cog")]
        [TestCase("BOAT medi medium (50)", "brig")]
        [TestCase("BOAT junk small singleroof(90)", "kakam")]
        [TestCase("BOAT junk medium (80)", "junk")]
        [TestCase("BOAT junk large (70)", "jong")]
        [TestCase("BOAT medi medium (50) (trader)", "brig")]
        [TestCase("BOAT dhow small (10) (trader)(Clone)", "dhow")]
        [TestCase("BOAT NPC medi small (120)", "cog")]
        [TestCase("BOAT NPC junk small (110)", "small junk")]
        [TestCase("Shroud Large", "clipper")]
        [TestCase("BOAT NPC Fishing dhow small (101)", "fishing dhow")]
        [TestCase("BOAT junk small singleroof (copy)", "kakam")]
        [TestCase("BOAT (12)", "ship")]
        [TestCase(null, "ship")]
        public void AShipGoesByWhatSheIs(string objectName, string spoken) =>
            Assert.That(VesselNames.Spoken(objectName), Is.EqualTo(spoken));

        [Test]
        public void Articles()
        {
            Assert.That(VesselNames.WithArticle("brig"), Is.EqualTo("a brig"));
            Assert.That(VesselNames.WithArticle("old junk"), Is.EqualTo("an old junk"));
            Assert.That(new ShipSighting { Name = "Albatross", Own = true }.AShip, Is.EqualTo("the Albatross"));
        }

        // ------------------------------------------------------------------ the report

        private static ShipSighting Ship(string name, double distance, bool underWay, double bearing = 0) =>
            new ShipSighting { Name = name, Distance = distance, UnderWay = underWay, Bearing = bearing };

        [Test]
        public void ThoseUnderWayComeFirstThenAllLyingStillTogether()
        {
            var rows = ShipSightings.Rows(ShipSightings.Ordered(new[]
            {
                Ship("dhow", 100, false, 45), Ship("brig", 900, true), Ship("dhow", 200, false, 50),
                Ship("sanbuq", 600, true), Ship("cog", 300, false, 90),
                new ShipSighting { Name = "Albatross", Own = true, Distance = 50, Bearing = 90 },
            }));
            Assert.That(rows.Select(r => r.Key), Is.EqualTo(new[] { ShipReportRow.UnderWayKey, ShipReportRow.UnderWayKey, ShipReportRow.StillKey }));
            Assert.That(rows[0].Sighting.Name, Is.EqualTo("sanbuq"), "nearest first");
            Assert.That(rows[2].Ships, Is.EqualTo("two dhows, a cog and the Albatross"));
            Assert.That(rows[2].Bearings, Is.EqualTo("east and northeast"), "each bearing once, nearest first");
        }

        [Test]
        public void ThoseLyingStillAreCountedByTheirColors()
        {
            ShipSighting Flying(string colors, string name) => new ShipSighting { Name = name, Colors = colors };
            Assert.That(ShipSightings.Counted(new[] { Flying("Aestrin", "dhow"), Flying(null, "dhow"), Flying("Aestrin", "dhow"), Flying("Chronos", "brig") }),
                Is.EqualTo("two Aestrin dhows, a dhow and a Chronos brig"));
        }

        // Ports as the game has them; every one trades as Al'Ankh, Emerald or Aestrin.
        [TestCase("alankh", "alankh", "Gold Rock City", "Al'Ankh")]
        [TestCase("emerald", "emerald", "Dragon Cliffs", "Emerald")]
        [TestCase("medi", "medi", "Fort Aestrin", "Aestrin")]
        [TestCase("lagoon", "emerald", "Kicia Bay", "Fire Fish")]
        [TestCase("none", "medi", "Chronos", "Chronos")]
        [TestCase("none", "medi", "Happy Bay", "Happy Bay")]
        [TestCase("alankh", "medi", "A modded port", "A modded port")]
        public void APortFliesTheColorsOfItsWaters(string localMap, string region, string port, string colors) =>
            Assert.That(ShipColors.Of(localMap, region, port), Is.EqualTo(colors));

        [Test]
        public void AnIndependentFliesNone()
        {
            Assert.That(ShipColors.OfRegion(2), Is.EqualTo("Aestrin"));
            Assert.That(ShipColors.OfRegion(-1), Is.Null);
            Assert.That(new ShipSighting { Colors = "" }.Flagged, Is.EqualTo("none"));
            Assert.That(new ShipSighting { Colors = null }.Flagged, Is.EqualTo("no"), "not a trader: nothing is said of her colors");
            Assert.That(new ShipSighting { Colors = "Aestrin" }.Flagged, Is.EqualTo("yes"));
            Assert.That(ShipSightings.Counted(new[] { new ShipSighting { Name = "brig", Colors = "" } }), Is.EqualTo("a brig"));
        }

        [Test]
        public void PastFiveTheRestAreCounted()
        {
            var rows = ShipSightings.Rows(ShipSightings.Ordered(Enumerable.Range(1, 8).Select(i => Ship("cog", i * 100, true))));
            Assert.That(rows.Count, Is.EqualTo(6));
            Assert.That((rows[5].Key, rows[5].Count), Is.EqualTo((ShipReportRow.MoreKey, 3)));
        }

        [Test]
        public void NoShipsNoRows() => Assert.That(ShipSightings.Rows(ShipSightings.Ordered(null)), Is.Empty);

        [Test]
        public void MastsAreSeenByTheRuleForLand()
        {
            // Wisdom 3: 0.7 degrees by day, 3.5 at night.
            Assert.That(ShipSightings.VisibleRange(15, 0.7, 5), Is.EqualTo(1228).Within(1));
            Assert.That(ShipSightings.VisibleRange(15, 3.5, 5), Is.EqualTo(245).Within(1));
            Assert.That(ShipSightings.VisibleRange(15, 0.35, 5), Is.EqualTo(2 * 1228).Within(2 * 1228 * 0.1), "a 2x spyglass about doubles it");
            Assert.That(ShipSightings.VisibleRange(0, 0.7, 0), Is.EqualTo(0).Within(1));
        }

        [Test]
        public void NoSpyglassSeesPastTheHorizon()
        {
            double deck = ShipSightings.VisibleRange(20, 0.033, 5), aloft = ShipSightings.VisibleRange(20, 0.033, 20);
            Assert.That(deck, Is.InRange(4500, 5600), "from the deck");
            Assert.That(aloft, Is.InRange(deck + 1500, 8000), "farther from aloft");
        }

        [Test]
        public void TheLinesNeverLeaveABlankOrContradictTheReport()
        {
            var lib = new LineLibrary();
            lib.LoadFolder(System.IO.Path.Combine(ModSaveTests.RepoRoot(), "Lines"));
            var ctx = new LineContext().Set("ship", "brig").Set("a_ship", "a brig").Set("bearing16", "west").Set("bearing8", "west")
                .Set("course", "southeast").Set("side", "port").Set("count", 3).Set("ships", "two dhows").Set("bearings", "east");
            ctx.Set("flagged", "no");
            foreach (string key in new[] { ShipReportRow.UnderWayKey, ShipReportRow.MoreKey, ShipReportRow.StillKey, "bark.lookout.sail" })
                for (uint seed = 1; seed < 12; seed++)
                    Assert.That(LinePicker.PickSeeded(lib, key, ctx, seed * 7919)?.Text, Is.Not.Null.And.Not.Contains("{"), key);
            ctx.Set("flagged", "yes").Set("colors", "Chronos").Set("wis", 5);
            foreach (string key in new[] { ShipReportRow.UnderWayKey, "bark.lookout.sail" })
                for (uint seed = 1; seed < 24; seed++)
                    Assert.That(LinePicker.PickSeeded(lib, key, ctx, seed * 7919)?.Text, Does.Contain("Chronos"), key + ": known colors are always told");
            ctx.Set("flagged", "none").Set("colors", "");
            foreach (string key in new[] { ShipReportRow.UnderWayKey, "bark.lookout.sail" })
                for (uint seed = 1; seed < 24; seed++)
                    Assert.That(LinePicker.PickSeeded(lib, key, ctx, seed * 7919)?.Text, Does.Match("[Nn]o (flag|colors)|any colors").And.Not.Contains("{"),
                        key + ": an independent is told by flying none");
            foreach (string changed in new[] { "yes", "no" })
                foreach (string bell in new[] { "yes", "no" })
                    Assert.That(LinePicker.PickSeeded(lib, "lookout.policy.bell.set",
                        new LineContext().Set("changed", changed).Set("ship_bell", bell), 5), Is.Not.Null, changed + " " + bell);
            for (uint seed = 1; seed < 40; seed++)
                Assert.That(LinePicker.PickSeeded(lib, "look.lookout.none", new LineContext().Set("has_ships", "yes").Set("cha", 1), seed * 7919).Text,
                    Does.Contain("No land"), "with a ship in sight it is not all water");
        }

        // ------------------------------------------------------------------ contacts

        private static ShipFix At(int id, double x, double distance = 500, bool hidden = false, bool sailing = false) =>
            new ShipFix { Id = id, X = x, Distance = distance, Range = 1000, Hidden = hidden, Sailing = sailing };

        private static List<int> Sweep(ShipContacts c, double hours, params ShipFix[] ships) => c.Update(ships, 2, hours, false);

        [Test]
        public void AShipUnderWayIsNewsOnce()
        {
            var c = new ShipContacts();
            Assert.That(Sweep(c, 0, At(1, 0)), Is.Empty, "one look doesn't tell whether she moves");
            Assert.That(c.UnderWay(1), Is.True, "until then she is taken to be under way");
            Assert.That(Sweep(c, 0.1, At(1, 6)), Is.EqualTo(new[] { 1 }));
            Assert.That(Sweep(c, 0.2, At(1, 12)), Is.Empty);
        }

        [Test]
        public void AShipLyingStillIsNoNews()
        {
            var c = new ShipContacts();
            Sweep(c, 0, At(1, 0));
            Assert.That(Sweep(c, 0.1, At(1, 0.2)), Is.Empty);
            Assert.That((c.InSight(1), c.UnderWay(1)), Is.EqualTo((true, false)));
            Assert.That(Sweep(c, 0.2, At(1, 8)), Is.Empty, "nor when she sets sail: she has been in sight all along");
            Assert.That(c.UnderWay(1), Is.True);
        }

        [Test]
        public void AFrozenShipUnderSailCountsAsUnderWay()
        {
            var c = new ShipContacts();
            Sweep(c, 0, At(1, 0, sailing: true));
            Assert.That(Sweep(c, 0.1, At(1, 0, sailing: true)), Is.EqualTo(new[] { 1 }));
        }

        [Test]
        public void WhatTheWatchBeginsWithIsNoNews()
        {
            var c = new ShipContacts();
            for (int i = 0; i < 3; i++)
                Assert.That(c.Update(new[] { At(1, i * 6) }, 2, 0, quiet: true), Is.Empty);
            Assert.That(Sweep(c, 0.1, At(1, 18)), Is.Empty);
            Sweep(c, 0.2, At(1, 24), At(2, 0));
            Assert.That(Sweep(c, 0.3, At(1, 30), At(2, 6)), Is.EqualTo(new[] { 2 }), "but a later ship is");
        }

        [Test]
        public void AReusedObjectIsAnotherShip()
        {
            var c = new ShipContacts();
            Sweep(c, 0, At(1, 0));
            Sweep(c, 0.1, At(1, 6));
            Sweep(c, 0.2);
            Assert.That(c.Count, Is.EqualTo(0), "no longer drawn");
            Sweep(c, 0.3, At(1, 900));
            Assert.That(Sweep(c, 0.4, At(1, 906)), Is.EqualTo(new[] { 1 }));
            Sweep(c, 0.5, At(1, 3000));
            Assert.That(Sweep(c, 0.6, At(1, 3006)), Is.EqualTo(new[] { 1 }), "she jumped: another ship");
        }

        [Test]
        public void AShipAtTheEdgeOfSightDoesNotFlicker()
        {
            var c = new ShipContacts();
            Sweep(c, 0, At(1, 0, 1050));
            Assert.That(c.InSight(1), Is.False);
            Sweep(c, 0.1, At(1, 6, 990));
            Assert.That(c.InSight(1), Is.True);
            Sweep(c, 0.2, At(1, 12, 1100));
            Assert.That(c.InSight(1), Is.True, "still in sight a little past it");
            Sweep(c, 0.3, At(1, 18, 1200));
            Assert.That(c.InSight(1), Is.False);
        }

        [Test]
        public void LostAndSeenAgainSheIsTheSameShipForSixHours()
        {
            var c = new ShipContacts();
            Sweep(c, 0, At(1, 0));
            Sweep(c, 0.1, At(1, 6));
            Sweep(c, 0.2, At(1, 12, hidden: true));
            Assert.That(c.InSight(1), Is.False, "behind land");
            Assert.That(Sweep(c, 4, At(1, 18)), Is.Empty);
            Sweep(c, 4.1, At(1, 24, hidden: true));
            Assert.That(Sweep(c, 10.5, At(1, 30)), Is.EqualTo(new[] { 1 }));
        }

        // ------------------------------------------------------------------ the bell

        [TestCase(true, false, 5, true)]
        [TestCase(false, false, 5, false)]
        [TestCase(true, true, 5, false)]
        [TestCase(true, false, 0.5, false)]
        public void TheBellRingsWhenWantedUnmooredAndNotTooOften(bool wanted, bool moored, double since, bool rings) =>
            Assert.That(ShipBellRules.Rings(wanted, moored, since), Is.EqualTo(rings));

        [Test]
        public void AReportHoldsTheNearestOfEachKindWhenAsked()
        {
            var lookout = new CrewSettings().Lookout;
            var seen = new[] { ("pirate", 900.0), ("whale", 50.0), ("pirate", 300.0) };
            Assert.That(lookout.ForReport(seen, x => x.Item1, x => x.Item2), Is.EqualTo(seen), "everything, by default");
            lookout.NearestOnly = true;
            Assert.That(lookout.ForReport(seen, x => x.Item1, x => x.Item2), Is.EqualTo(new[] { ("pirate", 300.0), ("whale", 50.0) }));
        }

        [Test]
        public void TheBellIsOffByDefault() => Assert.That(new CrewSettings().Lookout.RingBellForShips, Is.False);
    }
}
