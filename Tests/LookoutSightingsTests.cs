using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The lookout's tiered answers to the Captain: what comes first, the offer of more, the report's order.</summary>
    [TestFixture]
    public class LookoutSightingsTests
    {
        private static LookoutSighting Named(string name, double distance) =>
            new LookoutSighting { Key = name, Name = name, Identified = true, Distance = distance };
        private static LookoutSighting Unfamiliar(double distance) =>
            new LookoutSighting { Key = "u" + distance, Identified = true, Distance = distance };
        private static LookoutSighting Unsure(double distance) =>
            new LookoutSighting { Key = "g" + distance, Distance = distance };

        [Test]
        public void NothingInSight()
        {
            var ordered = LookoutSightings.Ordered(new LookoutSighting[0]);
            Assert.That(LookoutSightings.FirstKey(ordered), Is.EqualTo("look.lookout.none"));
            Assert.That(LookoutSightings.Others(ordered), Is.EqualTo(0));
        }

        [Test]
        public void TheNearestIdentifiedLandmassLeadsEvenWithACloserGlimpse()
        {
            var ordered = LookoutSightings.Ordered(new[] { Unsure(1000), Named("Al'Nilem", 9000), Named("Gold Rock City", 4000) });
            Assert.That(ordered[0].Name, Is.EqualTo("Gold Rock City"));
            Assert.That(LookoutSightings.FirstKey(ordered), Is.EqualTo("look.lookout.named"));
            Assert.That(ordered[1].Name, Is.EqualTo("Al'Nilem"));
            Assert.That(ordered[2].Kind, Is.EqualTo("unsure"), "glimpses come last");
            Assert.That(LookoutSightings.Others(ordered), Is.EqualTo(2));
        }

        [Test]
        public void UnvisitedLandIsUnfamiliarEvenWithAName()
        {
            var s = new LookoutSighting { Identified = true, Name = null, Distance = 5 };
            Assert.That(LookoutSightings.FirstKey(new List<LookoutSighting> { s }), Is.EqualTo("look.lookout.unfamiliar"));
            var glimpsed = new LookoutSighting { Identified = false, Name = "Gold Rock City" };
            Assert.That(glimpsed.Kind, Is.EqualTo("unsure"), "a name only counts once identified");
        }

        [Test]
        public void OnlyGlimpsesOfferNoReport()
        {
            var ordered = LookoutSightings.Ordered(new[] { Unsure(3000), Unsure(2000) });
            Assert.That(LookoutSightings.FirstKey(ordered), Is.EqualTo("look.lookout.unsure"));
            Assert.That(LookoutSightings.Others(ordered), Is.EqualTo(0));
        }

        [Test]
        public void OneLandmassOffersNoReport()
        {
            var ordered = LookoutSightings.Ordered(new[] { Unfamiliar(3000) });
            Assert.That(LookoutSightings.Others(ordered), Is.EqualTo(0));
        }

        [Test]
        public void UnfamiliarLandmassesShareOneRow()
        {
            var u1 = Unfamiliar(3000); u1.Bearing = 292.5;
            var u2 = Unfamiliar(3500); u2.Bearing = 270;
            var u3 = Unfamiliar(4000); u3.Bearing = 225;
            var ordered = LookoutSightings.Ordered(new[] { u3, Named("Gold Rock City", 1000), Unsure(500), u1, Named("Al'Nilem", 5000), u2 });
            var rows = LookoutSightings.Rows(ordered);
            Assert.That(rows.Select(r => r.Kind), Is.EqualTo(new[] { "named", "unfamiliar", "named", "unsure" }));
            Assert.That(rows[1].Key, Is.EqualTo("look.lookout.item.unfamiliar"));
            Assert.That(rows[1].Bearings, Is.EqualTo(new[] { 292.5, 270.0, 225.0 }), "nearest first");
            Assert.That(rows[1].Sighting, Is.SameAs(u1));
        }

        [Test]
        public void WordsJoinWithCommasAndAnd()
        {
            Assert.That(LookoutSightings.JoinWords(new string[0]), Is.EqualTo(""));
            Assert.That(LookoutSightings.JoinWords(new[] { "west" }), Is.EqualTo("west"));
            Assert.That(LookoutSightings.JoinWords(new[] { "west", "north" }), Is.EqualTo("west and north"));
            Assert.That(LookoutSightings.JoinWords(new[] { "west-northwest", "west", "west", "southwest", "north" }),
                Is.EqualTo("west-northwest, west, southwest and north"), "repeats dropped");
        }

        [Test]
        public void WrapKeepsLineBreaks()
        {
            string text = RecruitPitch.Wrap("Gold Rock City: north-northeast.\nOld Ankh Town: south-southwest.", 40);
            Assert.That(text, Is.EqualTo("Gold Rock City: north-northeast.\nOld Ankh Town: south-southwest."));
            Assert.That(RecruitPitch.Wrap("aaa bbb\nccc", 3), Is.EqualTo("aaa\nbbb\nccc"));
        }
    }
}
