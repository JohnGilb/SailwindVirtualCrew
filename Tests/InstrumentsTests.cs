using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The navigator's instruments and what a save keeps of them (docs/CrewApi.md, step N1).</summary>
    public class InstrumentsTests
    {
        // As the rules had them before the registry, by enum value. Ids and labels are in saves: never change one here to pass.
        [TestCase(NavigationMethod.Quadrant, "vc.quadrant", "Quadrant", "quadrant", true, false, false, 18, 6, 8f)]
        [TestCase(NavigationMethod.SunCompass, "vc.sun_compass", "Sun Compass", "sun compass", true, false, false, 11, 13, 2f)]
        [TestCase(NavigationMethod.Chronometer, "vc.chronometer", "Chronometer", "chronometer", false, true, false, 11, 13, 2f)]
        [TestCase(NavigationMethod.Chronocompass, "vc.chronocompass", "Chronocompass", "chronocompass", true, true, false, 8, 16, 2f)]
        [TestCase(NavigationMethod.ChipLog, "vc.chip_log", "Chip Log", "chip log", false, false, true, 0, 24, 0f)]
        public void OursAreAsTheyWere(NavigationMethod old, string id, string label, string item, bool latitude, bool longitude, bool speed,
            int from, int until, float spent)
        {
            var i = Instruments.Find(id);
            Assert.That(i.OldMethod, Is.EqualTo(old));
            Assert.That((i.Label, i.ItemName, i.EventName), Is.EqualTo((label, item, old.ToString())));
            Assert.That((i.MeasuresLatitude, i.MeasuresLongitude, i.MeasuresSpeed, i.NeedsSky), Is.EqualTo((latitude, longitude, speed, !speed)));
            Assert.That(i.SpentHours, Is.EqualTo(spent));
            for (int quarter = 0; quarter < 96; quarter++)
            {
                float hour = quarter / 4f;
                bool open = from < until ? hour >= from && hour < until : hour >= from || hour < until;
                Assert.That(i.WorksAt(hour), Is.EqualTo(open), label + " at " + hour);
            }
        }

        [Test]
        public void TheListHoldsOursInTheWindowsOrder()
        {
            Assert.That(Instruments.All.Select(i => i.OldMethod), Is.EqualTo(Enum.GetValues(typeof(NavigationMethod))));
            Assert.That(Instruments.Find("other.star_fix"), Is.Null);
            Assert.That(Instruments.Find(null), Is.Null);
        }

        [Test]
        public void TheFirstOfficerAsksForTheSameOnesInTheSameOrder()
        {
            Assert.That(Instruments.OrderedAt(0f), Is.EqualTo(new[] { Instruments.Quadrant }));
            Assert.That(Instruments.OrderedAt(12f), Is.EqualTo(new[] { Instruments.Chronocompass, Instruments.Chronometer, Instruments.SunCompass }));
            Assert.That(Instruments.OrderedAt(9f), Is.Empty);
        }

        private static IEnumerable<Instrument> Disallowed(NavigatorSettings n) => Instruments.All.Where(i => !n.IsAllowed(i));

        private static NavigatorSettings SaveAndLoad(VirtualCrewSaveData data)
        {
            var loaded = ModSaveIO.FromJson(ModSaveIO.ToJson(data));
            var n = new NavigatorSettings();
            n.RestorePolicies(loaded.navigatorDisallowedInstrumentIds, loaded.navigatorDisallowedInstruments);
            return n;
        }

        private static VirtualCrewSaveData Save(NavigatorSettings n) => new VirtualCrewSaveData
        {
            navigatorDisallowedInstrumentIds = n.SaveDisallowed(), navigatorDisallowedInstruments = n.DisallowedMask,
        };

        [Test]
        public void EveryOldMaskLoadsAndIsWrittenBackForOlderBuilds()
        {
            for (int mask = 0; mask < 32; mask++)
            {
                var n = SaveAndLoad(new VirtualCrewSaveData { navigatorDisallowedInstruments = mask });
                Assert.That(Disallowed(n).Select(i => i.OldMethod.Value),
                    Is.EqualTo(Enum.GetValues(typeof(NavigationMethod)).Cast<NavigationMethod>().Where(m => (mask & (1 << (int)m)) != 0)));
                Assert.That(n.DisallowedMask, Is.EqualTo(mask));
                var again = SaveAndLoad(Save(n));
                Assert.That(again.DisallowedMask, Is.EqualTo(mask));
                Assert.That(again.SaveDisallowed(), Is.EqualTo(n.SaveDisallowed()));
            }
        }

        [Test]
        public void AMissingModsInstrumentStaysDisallowed()
        {
            var n = new NavigatorSettings();
            n.RestorePolicies(new[] { "vc.chip_log", "other.star_fix", null, "" }, 0);
            Assert.That(Disallowed(n), Is.EqualTo(new[] { Instruments.ChipLog }), "the ids count, not the bits");
            n.SetAllowed(Instruments.ChipLog, true);
            var again = SaveAndLoad(Save(n));
            Assert.That(again.SaveDisallowed(), Is.EqualTo(new[] { "other.star_fix" }));
            Assert.That(again.DisallowedMask, Is.EqualTo(0));
        }

        [Test]
        public void ToolsAboardLoadFromTheListOrAnOlderSavesBools()
        {
            NavigatorToolScanSaveData Load(NavigatorToolScanSaveData scan) =>
                ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData { navigatorToolScan = scan })).navigatorToolScan;

            var old = Load(new NavigatorToolScanSaveData { hasCompass = true, hasQuadrant = true, hasChipLog = true });
            Assert.That(old.instrumentsAboard, Is.Null);
            Assert.That(old.InstrumentIds(), Is.EqualTo(new[] { "vc.quadrant", "vc.chip_log" }));
            var all = Load(new NavigatorToolScanSaveData { hasQuadrant = true, hasSunCompass = true, hasChronometer = true, hasChronocompass = true, hasChipLog = true });
            Assert.That(all.InstrumentIds(), Is.EqualTo(Instruments.All.Select(i => i.Id)));
            var now = Load(new NavigatorToolScanSaveData { hasQuadrant = true, instrumentsAboard = new List<string> { "other.star_fix", "vc.quadrant" } });
            Assert.That(now.InstrumentIds(), Is.EqualTo(new[] { "other.star_fix", "vc.quadrant" }));
        }
    }
}
