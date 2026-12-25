using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Sight sessions (docs/CrewApi.md, "Sessions: what makes a fix").</summary>
    public class SightSessionTests
    {
        private static NavigationResult Lat(float value, float localTime = 12f, int day = 5, string by = "Eadric", int claimed = 5) =>
            new NavigationResult(NavigationMethod.SunCompass, day, localTime, true, value, false, 0f) { TakenBy = by, TakerClaimedIntelligence = claimed };

        private static NavigationResult Lon(float value, float localTime = 12f, int day = 5, int claimed = 5) =>
            new NavigationResult(NavigationMethod.Chronometer, day, localTime, false, 0f, true, value) { TakenBy = "Eadric", TakerClaimedIntelligence = claimed };

        private static NavigationResult Both(float lat, float lon, float localTime = 12f, int day = 5) =>
            new NavigationResult(NavigationMethod.Chronocompass, day, localTime, true, lat, true, lon) { TakenBy = "Eadric" };

        [TestCase(5, 5.98f, "D4-Night-1")]
        [TestCase(5, 6f, "D5-Day-1")]
        [TestCase(5, 17.98f, "D5-Day-1")]
        [TestCase(5, 18f, "D5-Night-1")]
        [TestCase(5, 23.98f, "D5-Night-1")]
        [TestCase(6, 0f, "D5-Night-1")]
        [TestCase(0, 2f, "D0-Night-1")]
        public void ANightBelongsToTheDayItBeganOn(int day, float hour, string name)
        {
            Assert.That(new SightSessionLog().Add(Lat(20f, hour, day), 100, "ship", false).Name, Is.EqualTo(name));
        }

        [Test]
        public void TheThreeNoonReadingsMakeOneAveragedFix()
        {
            var log = new SightSessionLog();
            log.Add(Both(20f, 10f), 132, "ship", false);
            log.Add(Lon(10.5f, claimed: 3), 132.01, "ship", false);
            var fix = log.Add(Lat(21f), 132.02, "ship", false);
            Assert.That((fix.Result.Latitude, fix.Result.Longitude), Is.EqualTo((20.5f, 10.25f)));
            Assert.That((fix.LatitudeReadings, fix.LongitudeReadings, fix.HasPosition), Is.EqualTo((2, 2, true)));
            Assert.That(fix.Instruments, Is.EqualTo("Chronocompass+Chronometer+Sun Compass"));
            Assert.That(fix.Result.TakerClaimedIntelligence, Is.EqualTo(3), "trusted as the least sure of them");
            var entry = fix.TrackEntry(99f);
            Assert.That((entry.name, entry.Latitude, entry.Longitude, entry.hasReckoned, entry.lastReadingHours), Is.EqualTo(("D5-Day-1", 20.5f, 10.25f, false, 132.02)));
        }

        [Test]
        public void ASessionLastsThreeHoursFromItsFirstReading()
        {
            var log = new SightSessionLog();
            log.Add(Lat(20f, 10f), 130, "ship", false);
            Assert.That(log.Add(Lon(10f, 11.5f), 131.5, "ship", false).Name, Is.EqualTo("D5-Day-1"));
            Assert.That(log.Add(Lon(10f, 12.98f), 130 + 2 + 59 / 60.0, "ship", false).Name, Is.EqualTo("D5-Day-1"));
            Assert.That(log.Add(Lon(10f, 13.02f), 130 + 3 + 1 / 60.0, "ship", false).Name, Is.EqualTo("D5-Day-2"), "from the first, not the last");
        }

        [Test]
        public void ASessionKeepsItsNamePastTheHour()
        {
            var log = new SightSessionLog();
            log.Add(Lat(20f, 17.5f), 137.5, "ship", false);
            Assert.That(log.Add(Lat(20f, 18.5f), 138.5, "ship", false).Name, Is.EqualTo("D5-Day-1"));
        }

        [Test]
        public void AnotherNavigatorOrShipOrMooringStartsAnother()
        {
            var log = new SightSessionLog();
            log.Add(Lat(20f), 132, "ship", false);
            Assert.That(log.Add(Lat(20f, by: "Aldric"), 132.1, "ship", false).Name, Is.EqualTo("D5-Day-2"));
            Assert.That(log.Add(Lat(20f, by: "Aldric"), 132.2, "other", false).Name, Is.EqualTo("D5-Day-3"));
            Assert.That(log.Add(Lat(20f, by: "Aldric"), 132.3, "other", true).Name, Is.EqualTo("D5-Day-4"));
            log.Watch(null, false);
            Assert.That(log.Open, Is.Not.Null, "no ship to tell by");
            log.Watch("other", true);
            Assert.That(log.Open, Is.Not.Null);
            log.Watch("other", false);
            Assert.That(log.Open, Is.Null, "cast off");
        }

        [Test]
        public void WhatIsNoPositionStartsNothing()
        {
            var log = new SightSessionLog();
            Assert.That(log.Add(NavigationResult.Failure(NavigationMethod.Quadrant, "the rain"), 1, "ship", false), Is.Null);
            Assert.That(log.Add(NavigationResult.Speed(5, 12f, 6f, false), 1, "ship", false), Is.Null);
            Assert.That(log.Open, Is.Null);
        }

        [Test]
        public void EarlierReadingsAreMovedAlongByTheReckoning()
        {
            var reckoning = new DeadReckoningLog();
            reckoning.OnFix(130, true, 20f, true, 10f, "ship");
            reckoning.AddLeg(131, 0, 7f, "Eadric");  // seven miles north: a twentieth of a degree
            reckoning.AddLeg(132, 8, 14f, "Eadric"); // fourteen east
            var log = new SightSessionLog();
            log.Add(Both(20f, 10f, 10f), 130, "ship", false, reckoning.Chains);
            var fix = log.Add(Both(20.05f, 10.1f), 132, "ship", false, reckoning.Chains);
            Assert.That(fix.Result.Latitude, Is.EqualTo(20.05f).Within(1e-5f), "the two agree once the first is moved");
            Assert.That(fix.Result.Longitude, Is.EqualTo(10.1f).Within(1e-5f));

            DeadReckoningRules.Sailed(reckoning.Chains, 130.5, 131.5, out double east, out double north);
            Assert.That((north, east), Is.EqualTo((0.025, 0.05)).Using<(double, double)>((a, b) =>
                System.Math.Abs(a.Item1 - b.Item1) + System.Math.Abs(a.Item2 - b.Item2) < 1e-9 ? 0 : 1), "a leg cut in part");
        }

        [Test]
        public void ASessionGoesOnAfterALoad()
        {
            var log = new SightSessionLog();
            log.Add(Lat(20f), 132, "ship", false);
            var back = new SightSessionLog();
            back.Restore(log.Snapshot());
            var fix = back.Add(Lon(10f), 133, "ship", false);
            Assert.That((fix.Name, fix.HasPosition), Is.EqualTo(("D5-Day-1", true)));
            back.End();
            Assert.That(back.Add(Lon(10f), 133.5, "ship", false).Name, Is.EqualTo("D5-Day-2"), "the number goes on too");
            back.Restore(null);
            Assert.That(back.Open, Is.Null);
        }

        [Test]
        public void ATrackFromBeforeSessionsHasTheDaysFirst()
        {
            var track = new List<NavigatorShipLogEntrySaveData> { new NavigatorShipLogEntrySaveData { localDay = 5, latitudeCount = 1 } };
            Assert.That(NavigationRules.TrackLabel(track[0]), Is.EqualTo("D5-Day-1"));
            Assert.That(new SightSessionLog().Add(Lat(20f), 132, "ship", false, null, track).Name, Is.EqualTo("D5-Day-2"));
        }

        [Test]
        public void TheTrackByDayStaysOneNoonEntryADay()
        {
            var log = new SightSessionLog();
            var track = new List<NavigatorShipLogEntrySaveData> { new NavigatorShipLogEntrySaveData { localDay = 4, latitudeCount = 1 } };
            void Take(NavigationResult r, double hours) => NavigationRules.RecordInShipLog(track, log.Add(r, hours, "ship", false, null, track).TrackEntry());
            Take(Lat(1f, 0f), 120);               // D4-Night-1
            Take(Both(2f, 2f, 8f), 128);          // D5-Day-1, not near noon
            Take(Both(3f, 3f, 11.5f), 131.5);     // D5-Day-2
            Take(Lat(4f, 12.9f, by: "Aldric"), 132.9); // D5-Day-3, no position
            Assert.That(track.Count, Is.EqualTo(5));
            var days = NavigationRules.NoonOfEachDay(track);
            Assert.That(days.Select(e => e.localDay), Is.EqualTo(new[] { 4, 5 }), "as API 1.1 has it");
            Assert.That(days[1].Latitude, Is.EqualTo(3f));
        }

        [Test]
        public void TheLogReplacesASessionsEntry()
        {
            var sessions = new SightSessionLog();
            var log = new List<NavigatorShipLogEntrySaveData>();
            NavigationRules.RecordInShipLog(log, sessions.Add(Lat(20f), 132, "ship", false).TrackEntry(9.5f));
            Assert.That((log[0].hasReckoned, log[0].reckoned), Is.EqualTo((true, 9.5f)));
            NavigationRules.RecordInShipLog(log, sessions.Add(Lon(10f), 132.1, "ship", false).TrackEntry());
            Assert.That(log.Single().HasPosition, Is.True);
        }

        [Test]
        public void ASessionIsOneSightOfAnIslandAndStrikingItEndsIt()
        {
            var log = new NavigatorLog(() => 0f);
            void Take(NavigationResult r, double hours)
            {
                var fix = log.Sessions.Add(r, hours, "ship", true);
                log.AddIslandSight("k", "Gold Rock", new IslandSight
                {
                    Session = fix.Name, Hours = hours, Method = fix.Instruments, Navigator = "Eadric",
                    HasLatitude = fix.Result.HasLatitude, Latitude = fix.Result.Latitude, HasLongitude = fix.Result.HasLongitude, Longitude = fix.Result.Longitude,
                });
            }
            Take(Lat(20f), 132);
            Take(Lat(21f), 132.1);
            Take(Lon(10f), 132.2);
            var sight = log.Islands["k"].Sights.Single();
            Assert.That((sight.Latitude, sight.Longitude, sight.Method), Is.EqualTo((20.5f, 10f, "Sun Compass+Chronometer")));

            Assert.That(log.StrikeSight("k", 0), Is.True);
            Assert.That(log.Sessions.Open, Is.Null);
            Take(Lat(22f), 132.3);
            Assert.That((log.Islands["k"].Sights.Single().Latitude, log.Islands["k"].Sights.Single().Session), Is.EqualTo((22f, "D5-Day-2")), "the struck ones stay out");
        }

        [Test]
        public void AClaimOfSevenIsPerfectAndSixIsNot()
        {
            Assert.That(new IslandSight { ClaimedIntelligence = 6 }.BoundDegrees, Is.EqualTo(0.125f));
            Assert.That(new IslandSight { ClaimedIntelligence = 7 }.BoundDegrees, Is.EqualTo(0f));
            Assert.That(NavigationRules.FixErrorDegrees(Lat(1f, claimed: 7)), Is.EqualTo(0f));
        }
    }
}
