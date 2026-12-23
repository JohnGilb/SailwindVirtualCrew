using System.Collections.Generic;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The navigator's rules and records as core services (architecture step 6).</summary>
    [TestFixture]
    public class NavigationRulesTests
    {
        private static NavigationResult Reading(float localTime, bool lat = true, bool lon = true, float latV = 10f, float lonV = -20f, int day = 3) =>
            new NavigationResult(NavigationMethod.Chronocompass, day, localTime, lat, latV, lon, lonV);

        [Test]
        public void InstrumentsWorkInTheirHoursAndMeasureTheirCoordinates()
        {
            Assert.That(NavigationRules.IsInTimeWindow(NavigationMethod.Quadrant, 2f), Is.True);
            Assert.That(NavigationRules.IsInTimeWindow(NavigationMethod.Quadrant, 12f), Is.False);
            Assert.That(NavigationRules.IsInTimeWindow(NavigationMethod.SunCompass, 12.5f), Is.True);
            Assert.That(NavigationRules.IsInTimeWindow(NavigationMethod.Chronometer, 13f), Is.False, "end excluded");
            Assert.That(NavigationRules.IsInTimeWindow(NavigationMethod.Chronocompass, 8f), Is.True);
            Assert.That(NavigationRules.MeasuresLatitude(NavigationMethod.Chronometer), Is.False);
            Assert.That(NavigationRules.MeasuresLongitude(NavigationMethod.Chronometer), Is.True);
            Assert.That(NavigationRules.MeasuresLongitude(NavigationMethod.SunCompass), Is.False);
            Assert.That(NavigationRules.CooldownHours(NavigationMethod.Quadrant), Is.EqualTo(8f));
            Assert.That(NavigationRules.CooldownHours(NavigationMethod.SunCompass), Is.EqualTo(2f));
            Assert.That(NavigationRules.ToolItemName(NavigationMethod.SunCompass), Is.EqualTo("sun compass"));
        }

        [Test]
        public void ErrorShrinksWithIntelligence()
        {
            Assert.That(NavigationRules.MaxErrorDegrees(1), Is.EqualTo(5f));
            Assert.That(NavigationRules.MaxErrorDegrees(2), Is.EqualTo(1f));
            Assert.That(NavigationRules.MaxErrorDegrees(5), Is.EqualTo(0.25f));
            Assert.That(NavigationRules.MaxErrorDegrees(6), Is.EqualTo(0f));
            Assert.That(NavigationRules.MaxErrorDegrees(8), Is.EqualTo(0f));
        }

        [Test]
        public void ChipLogReadsSpeedAtAnyHourInAnyWeather()
        {
            Assert.That(NavigationRules.IsInTimeWindow(NavigationMethod.ChipLog, 3f), Is.True);
            Assert.That(NavigationRules.IsInTimeWindow(NavigationMethod.ChipLog, 15f), Is.True);
            Assert.That(NavigationRules.MeasuresLatitude(NavigationMethod.ChipLog), Is.False);
            Assert.That(NavigationRules.MeasuresLongitude(NavigationMethod.ChipLog), Is.False);
            Assert.That(NavigationRules.MeasuresSpeed(NavigationMethod.ChipLog), Is.True);
            Assert.That(NavigationRules.MeasuresSpeed(NavigationMethod.Quadrant), Is.False);
            Assert.That(NavigationRules.NeedsSky(NavigationMethod.ChipLog), Is.False);
            Assert.That(NavigationRules.NeedsSky(NavigationMethod.Quadrant), Is.True);
            Assert.That(NavigationRules.CooldownHours(NavigationMethod.ChipLog), Is.EqualTo(0f));
            Assert.That(NavigationRules.ToolItemName(NavigationMethod.ChipLog), Is.EqualTo("chip log"));
        }

        [Test]
        public void ChipLogDialAndMisreading()
        {
            // The game's needle: 28 degrees per m/s on a dial of 15 degrees a knot.
            Assert.That(ChipLogRules.DialKnots(3.0), Is.EqualTo(5.6).Within(1e-9));
            Assert.That(ChipLogRules.DialKnots(-1.0), Is.EqualTo(0.0));
            Assert.That(ChipLogRules.MaxErrorFraction(1), Is.EqualTo(0.5));
            Assert.That(ChipLogRules.MaxErrorFraction(3), Is.EqualTo(0.15).Within(1e-9));
            Assert.That(ChipLogRules.MaxErrorFraction(5), Is.EqualTo(0.05).Within(1e-9));
            Assert.That(ChipLogRules.MaxErrorFraction(6), Is.EqualTo(0.0));
            Assert.That(ChipLogRules.Reading(3.0, 6, 1.0), Is.EqualTo(5.6).Within(1e-9), "a perfect reader reads the dial");
            Assert.That(ChipLogRules.Reading(3.0, 3, 1.0), Is.EqualTo(5.6 * 1.15).Within(1e-9));
            Assert.That(ChipLogRules.Reading(3.0, 3, -1.0), Is.EqualTo(5.6 * 0.85).Within(1e-9));
            Assert.That(ChipLogRules.Reading(20.0, 6, 0.0), Is.EqualTo(24.0), "the dial stops at 24");
            Assert.That(ChipLogRules.Reading(0.0, 1, 1.0), Is.EqualTo(0.0), "becalmed reads nothing");
        }

        [Test]
        public void ChipLogResultCarriesASpeedAndNoPosition()
        {
            var r = NavigationResult.Speed(4, 9.5f, 5.6f, false);
            Assert.That(r.Method, Is.EqualTo(NavigationMethod.ChipLog));
            Assert.That(r.HasSpeed, Is.True);
            Assert.That(r.HasLatitude || r.HasLongitude, Is.False);
            Assert.That(r.SpeedText, Is.EqualTo("about 5½ knots"));
            Assert.That(r.Header, Is.EqualTo("D4 Day Chip Log"));
            Assert.That(NavigationRules.RecordFix(null, r), Is.Null, "a speed is no fix");
        }

        [Test]
        public void LocalDayFollowsTheLocalClockAcrossMidnight()
        {
            Assert.That(NavigationRules.LocalDay(10, 12f, 14f), Is.EqualTo(10));
            Assert.That(NavigationRules.LocalDay(10, 23f, 1f), Is.EqualTo(11), "local already past midnight");
            Assert.That(NavigationRules.LocalDay(10, 1f, 23f), Is.EqualTo(9), "local not yet past midnight");
        }

        [Test]
        public void ReadingsArePlacedByNoonAndMooring()
        {
            var underWayNoon = NavigationRules.Place(12.5f, false, false);
            Assert.That((underWayNoon.ShipLog, underWayNoon.Island), Is.EqualTo((true, false)));
            var underWayNight = NavigationRules.Place(2f, false, false);
            Assert.That((underWayNight.ShipLog, underWayNight.Island), Is.EqualTo((false, false)));
            var mooredNoIsland = NavigationRules.Place(12f, true, false);
            Assert.That((mooredNoIsland.ShipLog, mooredNoIsland.Island), Is.EqualTo((false, false)));
            var mooredAtIsland = NavigationRules.Place(20f, true, true);
            Assert.That((mooredAtIsland.ShipLog, mooredAtIsland.Island), Is.EqualTo((false, true)));
        }

        [Test]
        public void TheShipLogAveragesADaysReadings()
        {
            var log = new List<NavigatorShipLogEntrySaveData>();
            NavigationRules.RecordInShipLog(log, 3, Reading(12f, latV: 10f));
            NavigationRules.RecordInShipLog(log, 3, Reading(12.5f, lon: false, latV: 12f));
            NavigationRules.RecordInShipLog(log, 4, Reading(12f));
            Assert.That(log.Count, Is.EqualTo(2));
            Assert.That((log[0].Latitude, log[0].latitudeCount, log[0].longitudeCount), Is.EqualTo((11f, 2, 1)));
        }

        [Test]
        public void TheLastFixKeepsEachCoordinateSeparately()
        {
            var fix = NavigationRules.RecordFix(null, Reading(12f, lon: false, latV: 5f));
            Assert.That((fix.hasLatitude, fix.hasLongitude, fix.latitude), Is.EqualTo((true, false, 5f)));
            fix = NavigationRules.RecordFix(fix, Reading(12f, lat: false, lonV: -7f));
            Assert.That((fix.hasLatitude, fix.latitude, fix.hasLongitude, fix.longitude), Is.EqualTo((true, 5f, true, -7f)));
            Assert.That(NavigationRules.RecordFix(fix, NavigationResult.Failure(NavigationMethod.Quadrant, "the rain")), Is.SameAs(fix));
        }

        [Test]
        public void TheLastFixKeepsEachCoordinatesErrorByItsTakersWord()
        {
            var careless = Reading(12f, lon: false, latV: 5f);
            careless.TakerClaimedIntelligence = 2;
            var fix = NavigationRules.RecordFix(null, careless);
            Assert.That(fix.errorsKnown, Is.True);
            Assert.That(fix.latitudeErrorDegrees, Is.EqualTo(NavigationRules.MaxErrorDegrees(2)));
            var sharp = Reading(12f, lat: false, lonV: -7f);
            sharp.TakerClaimedIntelligence = 6;
            fix = NavigationRules.RecordFix(fix, sharp);
            Assert.That((fix.latitudeErrorDegrees, fix.longitudeErrorDegrees), Is.EqualTo((1f, 0f)), "each coordinate keeps its own taker's bound");

            // A fix from a save before errors were kept: its old coordinate gets the old sights' bound.
            var old = new NavigatorFixSaveData { hasLatitude = true, latitude = 3f };
            old = NavigationRules.RecordFix(old, sharp);
            Assert.That((old.latitudeErrorDegrees, old.longitudeErrorDegrees), Is.EqualTo((NavigationRules.UnknownFixErrorDegrees, 0f)));
        }

        [Test]
        public void FailuresSayWhy()
        {
            var r = NavigationResult.Failure(NavigationMethod.SunCompass, "the storm");
            Assert.That(r.IsFailure, Is.True);
            Assert.That(r.FailureMessage, Is.EqualTo("I can't use the Sun Compass; I can't see through the storm!"));
            Assert.That(Reading(12.25f).Header, Is.EqualTo("D3 H12:15 Chronocompass"));
        }
    }
}
