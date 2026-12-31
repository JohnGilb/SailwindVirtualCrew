using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>What crew a ship needs to sail on her own, and crew posted to one ship (docs/Flotilla.md, Crew).</summary>
    [TestFixture]
    public class FlotillaCrewRulesTests
    {
        [Test]
        public void AtTheirPostsUnderWayAndByTheWatch()
        {
            var rng = new Random(1);
            var day = new Crewman("Day", ShipRole.Pilot, rng);
            day.SetShift(CrewShift.Day);
            var night = new Crewman("Night", ShipRole.Pilot, rng);
            night.SetShift(CrewShift.Night);
            var crew = new[] { day, night, new Crewman("Hand", ShipRole.Deckhand, rng) };
            Assert.That(RemoteCrewRules.AtPost(crew, ShipRole.Pilot, true, 12f), Is.SameAs(day));
            Assert.That(RemoteCrewRules.AtPost(crew, ShipRole.Pilot, true, 0f), Is.SameAs(night));
            Assert.That(RemoteCrewRules.AtPost(new[] { day }, ShipRole.Pilot, true, 0f), Is.SameAs(day), "the only one steers at night too");
            Assert.That(RemoteCrewRules.AtPost(crew, ShipRole.Lookout, true, 12f), Is.Null);
            Assert.That(RemoteCrewRules.AtPost(crew, ShipRole.Pilot, false, 12f), Is.Null, "she is moored");
        }

        [Test]
        public void SheIsUnderWayUntilMadeFast()
        {
            Assert.That(RemoteCrewRules.UnderWay(true, false, false, false), Is.True);
            Assert.That(RemoteCrewRules.UnderWay(true, true, true, false), Is.True, "going alongside with her first lines over");
            Assert.That(RemoteCrewRules.UnderWay(true, false, true, false), Is.False);
            Assert.That(RemoteCrewRules.UnderWay(true, false, false, true), Is.False);
            Assert.That(RemoteCrewRules.UnderWay(false, false, false, false), Is.False, "left adrift without orders");
        }

        private static List<ShipRole> Crew(int pilots, int navigators, int officers, int lookouts, int quartermasters, int deckhands) =>
            Enumerable.Repeat(ShipRole.Pilot, pilots).Concat(Enumerable.Repeat(ShipRole.Navigator, navigators))
                .Concat(Enumerable.Repeat(ShipRole.ChiefOfficer, officers)).Concat(Enumerable.Repeat(ShipRole.Lookout, lookouts))
                .Concat(Enumerable.Repeat(ShipRole.Quartermaster, quartermasters)).Concat(Enumerable.Repeat(ShipRole.Deckhand, deckhands)).ToList();

        [TestCase("BOAT dhow small (10)", ShipSize.Small)]
        [TestCase("BOAT medi small (40)", ShipSize.Small)]
        [TestCase("BOAT junk small singleroof(90)", ShipSize.Small)]
        [TestCase("BOAT dhow medium (20)", ShipSize.Medium)]
        [TestCase("BOAT medi medium (50)", ShipSize.Medium)]
        [TestCase("BOAT junk medium (80)", ShipSize.Medium)]
        [TestCase("BOAT dhow large (30)", ShipSize.Large)]
        [TestCase("BOAT junk large (70)", ShipSize.Large)]
        [TestCase("Shroud Large", ShipSize.Large)]
        [TestCase("BOAT schooner medium (300)", ShipSize.Medium)]
        public void ShipsAreSizedByName(string name, ShipSize size) => Assert.That(FlotillaCrewRules.SizeOf(name), Is.EqualTo(size));

        [Test]
        public void AnUnknownHullIsSizedByMass()
        {
            Assert.That(FlotillaCrewRules.SizeOf("BOAT pelican (301)", 1500f), Is.EqualTo(ShipSize.Small));
            Assert.That(FlotillaCrewRules.SizeOf("BOAT pelican (301)", 5300f), Is.EqualTo(ShipSize.Medium));
            Assert.That(FlotillaCrewRules.SizeOf("BOAT pelican (301)", 15000f), Is.EqualTo(ShipSize.Large));
            Assert.That(FlotillaCrewRules.SizeOf(null), Is.EqualTo(ShipSize.Small));
        }

        [TestCase(ShipSize.Small, 3, 5)]
        [TestCase(ShipSize.Medium, 8, 12)]
        [TestCase(ShipSize.Large, 16, 16)]
        public void TheNumbersAreTheCaptains(ShipSize size, int day, int night)
        {
            Assert.That(FlotillaCrewRules.Needs(size).Sum(n => n.Value), Is.EqualTo(day));
            Assert.That(FlotillaCrewRules.Needs(size, night: true).Sum(n => n.Value), Is.EqualTo(night));
        }

        [Test]
        public void ASmallShipAnswersByDayAndWithTwoWatchesAtNight()
        {
            var lean = Crew(1, 1, 0, 0, 0, 1);
            Assert.That(FlotillaCrewRules.Answers(ShipSize.Small, lean, 6f, "Margot", out _), Is.True);
            Assert.That(FlotillaCrewRules.Answers(ShipSize.Small, lean, 17.9f, "Margot", out _), Is.True);
            Assert.That(FlotillaCrewRules.Answers(ShipSize.Small, lean, 18f, "Margot", out string why), Is.False);
            Assert.That(why, Is.EqualTo("Nobody is on watch aboard Margot until six."));
            Assert.That(FlotillaCrewRules.Answers(ShipSize.Small, Crew(2, 1, 0, 0, 0, 2), 2f, "Margot", out _), Is.True);
            Assert.That(FlotillaCrewRules.Answers(ShipSize.Small, Crew(2, 1, 0, 0, 0, 1), 2f, "Margot", out _), Is.False, "one deckhand keeps one watch");
        }

        [Test]
        public void MediumAndLargeShipsAtNight()
        {
            Assert.That(FlotillaCrewRules.Answers(ShipSize.Medium, Crew(1, 1, 1, 1, 1, 3), 12f, "Brig", out _), Is.True);
            Assert.That(FlotillaCrewRules.Answers(ShipSize.Medium, Crew(1, 1, 1, 1, 1, 6), 0f, "Brig", out _), Is.False, "one pilot");
            Assert.That(FlotillaCrewRules.Answers(ShipSize.Medium, Crew(2, 1, 1, 1, 1, 6), 0f, "Brig", out _), Is.True);
            Assert.That(FlotillaCrewRules.Answers(ShipSize.Large, Crew(2, 1, 2, 2, 1, 8), 0f, "Jong", out _), Is.True);
        }

        [Test]
        public void ShortHandedSheSaysWhoIsMissing()
        {
            Assert.That(FlotillaCrewRules.Answers(ShipSize.Medium, Crew(1, 1, 0, 1, 1, 1), 12f, "Brig", out string why), Is.False);
            Assert.That(why, Is.EqualTo("Brig needs a First Officer and two deckhands."));
        }

        [Test]
        public void FillTakesOnlyWhatIsNeeded()
        {
            var rng = new Random(1);
            var spare = new[] { ShipRole.Deckhand, ShipRole.Deckhand, ShipRole.Pilot, ShipRole.Chef, ShipRole.Navigator }
                .Select((r, i) => new Crewman("S" + i, r, rng)).ToList();
            var picked = FlotillaCrewRules.Fill(ShipSize.Small, new[] { spare[2] }, spare.Where(c => c != spare[2]));
            Assert.That(picked, Is.EquivalentTo(new[] { spare[0], spare[4] }));
        }

        [Test]
        public void OfficersAreCountedByShip()
        {
            var postings = new Dictionary<Crewman, string>();
            string flagship = "a";
            var roster = new CrewRoster(new Random(5));
            roster.SetPostings(c => postings.TryGetValue(c, out string ship) ? ship : null, () => flagship);
            Crewman Officer(string ship)
            {
                var c = new Crewman("FO", ShipRole.ChiefOfficer, new Random(2));
                if (ship != null) postings[c] = ship;
                roster.Add(c);
                return c;
            }

            Officer("b");
            Assert.That(roster.HasFirstOfficer, Is.False, "an officer away on another ship keeps no watches here");
            Officer("b");
            Assert.That(roster.CanJoin(ShipRole.ChiefOfficer, "b", out _), Is.False);
            Assert.That(roster.CanJoin(ShipRole.Deckhand, "b", out _), Is.True);
            Assert.That(roster.CanJoin(ShipRole.ChiefOfficer, out _), Is.True);
            Officer(null);
            Officer("a");
            Assert.That(roster.CanJoin(ShipRole.ChiefOfficer, "a", out _), Is.False, "posted here and with the Captain both count");
            Assert.That(roster.FirstOfficerCount, Is.EqualTo(2));
        }

        [Test]
        public void CrewPostedToTheShipYouSailAreWithYou()
        {
            var roster = new CrewRoster(new Random(5));
            var unposted = new Crewman("Unposted", ShipRole.Deckhand, new Random(1));
            var here = new Crewman("Here", ShipRole.Pilot, new Random(1));
            var away = new Crewman("Away", ShipRole.Navigator, new Random(1));
            string flagship = "a";
            roster.SetPostings(c => c == here ? "a" : c == away ? "b" : null, () => flagship);
            roster.Add(unposted);
            roster.Add(here);
            roster.Add(away);
            Assert.That(roster.WithFlagship, Is.EqualTo(new[] { unposted, here }), "a share for those posted here, none for those away");
            flagship = "b";
            Assert.That(roster.WithFlagship, Is.EqualTo(new[] { unposted, away }), "it follows the Captain to another ship");
        }

        [Test]
        public void LosingTheOfficerLeavesOtherShipsWatchesAlone()
        {
            var roster = new CrewRoster(new Random(5));
            var away = new Crewman("Away", ShipRole.Deckhand, new Random(1));
            var here = new Crewman("Here", ShipRole.Deckhand, new Random(1));
            roster.SetPostings(c => c == away ? "b" : null, () => "a");
            roster.Add(away);
            roster.Add(here);
            away.SetShift(CrewShift.Night);
            here.SetShift(CrewShift.Night);
            roster.ResetShiftsToAdHoc();
            Assert.That(away.Shift, Is.EqualTo(CrewShift.Night));
            Assert.That(here.Shift, Is.EqualTo(CrewShift.AdHoc));
        }

        [Test]
        public void DeckhandsShareTheCargo()
        {
            Assert.That(RemoteCargoRules.SecondsPerPiece(1), Is.EqualTo(12f));
            Assert.That(RemoteCargoRules.SecondsPerPiece(3), Is.EqualTo(4f));
            Assert.That(RemoteCargoRules.SecondsPerPiece(0), Is.EqualTo(12f));
            Assert.That(RemoteCargoRules.SecondsPerPiece(40), Is.EqualTo(RemoteCargoRules.LeastSeconds));
        }

        [TestCase(2, 20, 6)] // As many as a port has to spare.
        [TestCase(2, 5, 3)]
        [TestCase(3, 3, 0)] // Her own can take what is left.
        [TestCase(3, 1, 0)]
        [TestCase(1, 0, 0)]
        public void DockhandsTakeWhatHerDeckhandsCant(int deckhands, int left, int hired) =>
            Assert.That(RemoteCargoRules.Dockhands(deckhands, left), Is.EqualTo(hired));

        [Test]
        public void DockhandsArePaidForTheirPartOnly()
        {
            Assert.That(RemoteCargoRules.DockhandShare(2, 6), Is.EqualTo(0.75f));
            Assert.That(RemoteCargoRules.DockhandShare(3, 0), Is.EqualTo(0f));
            Assert.That(RemoteCargoRules.SecondsPerPiece(2 + 6), Is.EqualTo(1.5f));
            Assert.That(RemoteCargoRules.Progress(true, 3, 8, 4), Is.EqualTo("loading cargo, 3 of 8 aboard, with 4 dockhands"));
            Assert.That(RemoteCargoRules.Progress(false, 3, 8, 1), Is.EqualTo("selling cargo, 3 of 8 sold, with a dockhand"));
        }

        [Test]
        public void TheCaptainIsToldHowTheCargoStands()
        {
            Assert.That(RemoteCargoRules.Progress(true, 0, 0), Is.EqualTo("looking over the dock"));
            Assert.That(RemoteCargoRules.Progress(true, 3, 8), Is.EqualTo("loading cargo, 3 of 8 aboard"));
            Assert.That(RemoteCargoRules.Progress(false, 3, 8), Is.EqualTo("selling cargo, 3 of 8 sold"));
            Assert.That(RemoteCargoRules.SoldReport(0, 4, 0, "lions"), Is.EqualTo("sold nothing"));
            Assert.That(RemoteCargoRules.SoldReport(1, 1, 90, "lions"), Is.EqualTo("sold 1 piece for 90 lions"));
            Assert.That(RemoteCargoRules.SoldReport(8, 8, 1234, "lions"), Is.EqualTo("sold 8 pieces for 1,234 lions"));
            Assert.That(RemoteCargoRules.SoldReport(5, 8, 700, "lions"), Is.EqualTo("sold 5 of 8 pieces for 700 lions"));
        }

        [Test]
        public void APostedCrewmanServesOnOneShipOnly()
        {
            var v = new VesselRecords();
            v.SetCrewActive("a", "x", false);
            Assert.That(v.PostCrew("x", "a"), Is.True);
            Assert.That(v.IsCrewActive("a", "x"), Is.True, "posted there, whatever was ticked before");
            Assert.That(v.IsCrewActive("b", "x"), Is.False);
            Assert.That(v.SetCrewActive("b", "x", true), Is.False, "the posting decides");
            v.PostCrew("x", "b");
            Assert.That(v.All["a"].postedCrewIds, Is.Null, "off the first ship");
            Assert.That(v.PostedVessel("x"), Is.EqualTo("b"));
            v.PostCrew("x", null);
            Assert.That(v.IsCrewActive("b", "x"), Is.True);
            Assert.That(v.IsCrewActive("a", "x"), Is.False, "back with the Captain, the old ticks stand");

            v.PostCrew("x", "b");
            v.PruneInactiveCrew(new[] { "y" });
            Assert.That(v.PostedVessel("x"), Is.Null, "no longer on the roster");
        }
    }
}
