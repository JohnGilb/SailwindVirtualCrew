using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Other mods' instruments (docs/CrewApi.md, step N2): registering, taking sights, averages and orders.</summary>
    public class ModInstrumentsTests
    {
        private sealed class StarFix : NavigationInstrument
        {
            internal string TheId = "test.star_fix";
            internal InstrumentItem[] Needs = { new InstrumentItem("quintant", _ => true) };
            internal int Dial = 1;
            internal float[] Hours = { 24f };
            internal string[] Over = { "vc.quadrant" };
            public override string Id => TheId;
            public override string DisplayName => "Star Fix";
            public override IReadOnlyList<InstrumentItem> Items => Needs;
            public override IEnumerable<Measurement> Take(SightSession session) { yield return Measurement.Latitude(0.025); }
            public override float FromLocalHour => 19f;
            public override float UntilLocalHour => 5f;
            public override IReadOnlyList<float> OrderedAt => Hours;
            public override IReadOnlyList<string> Supersedes => Over;
            public override int DialMinutes => Dial;
        }

        private readonly List<NavigationInstrument> _registered = new List<NavigationInstrument>();

        private Instrument Register(StarFix mod)
        {
            CrewNavigator.Register(mod);
            _registered.Add(mod);
            return Instruments.Find(mod.TheId);
        }

        [TearDown]
        public void TakeThemOut()
        {
            foreach (var mod in _registered) CrewNavigator.Unregister(mod);
            _registered.Clear();
            Assert.That(Instruments.All.All(i => i.IsOurs));
        }

        // ------------------------------------------------------------------ registering

        [Test]
        public void ARegisteredInstrumentJoinsOursAndLeavesAgain()
        {
            var mod = new StarFix();
            var i = Register(mod);
            Assert.That(Instruments.All.Last(), Is.SameAs(i));
            Assert.That((i.Label, i.ItemName, i.IsOurs, i.EventName, i.SpentHours, i.DialMinutes, i.NeedsSky), Is.EqualTo(("Star Fix", "quintant", false, "test.star_fix", 2f, 1, true)));
            Assert.That(new[] { 18.9f, 19f, 0f, 4.9f, 5f }.Select(i.WorksAt), Is.EqualTo(new[] { false, true, true, true, false }));
            Assert.That((i.AnyHour, Instruments.ChipLog.AnyHour, Instruments.Quadrant.AnyHour), Is.EqualTo((false, true, false)));
            Assert.That(new NavigatorSettings().DisallowedMask, Is.EqualTo(0), "it has no bit in older saves");
            Assert.That(CrewNavigator.Unregister(mod), Is.True);
            Assert.That(CrewNavigator.Unregister(mod), Is.False);
            Assert.That(Instruments.Find("test.star_fix"), Is.Null);
        }

        [Test]
        public void ABadOneIsRefusedAndLeavesNothingBehind()
        {
            Assert.Throws<ArgumentNullException>(() => CrewNavigator.Register(null));
            Assert.Throws<ArgumentException>(() => CrewNavigator.Register(new StarFix { TheId = "vc.star_fix" }));
            Assert.Throws<ArgumentException>(() => CrewNavigator.Register(new StarFix { TheId = "star_fix" }));
            Assert.Throws<ArgumentException>(() => CrewNavigator.Register(new StarFix { Needs = new InstrumentItem[0] }));
            Assert.Throws<ArgumentException>(() => CrewNavigator.Register(new StarFix { Dial = 0 }));
            Register(new StarFix());
            Assert.Throws<ArgumentException>(() => CrewNavigator.Register(new StarFix()), "taken");
            Assert.That(Instruments.All.Count(i => !i.IsOurs), Is.EqualTo(1));
        }

        [Test]
        public void ThePublishedIdsAreOurs()
        {
            Assert.That(new[] { NavigatorInstrumentIds.Quadrant, NavigatorInstrumentIds.SunCompass, NavigatorInstrumentIds.Chronometer,
                NavigatorInstrumentIds.Chronocompass, NavigatorInstrumentIds.ChipLog }, Is.EqualTo(Instruments.All.Select(i => i.Id)));
        }

        // ------------------------------------------------------------------ the first officer

        [Test]
        public void AnInstrumentIsOrderedInPlaceOfThoseItSupersedes()
        {
            var star = Register(new StarFix());
            Assert.That(Instruments.OrderedAt(0f), Is.EqualTo(new[] { Instruments.Quadrant, star }), "24:00 is midnight");
            var chosen = Instruments.Choose(Instruments.OrderedAt(0f)).Single();
            Assert.That(chosen.Instrument, Is.SameAs(star));
            Assert.That(chosen.Instead, Is.EqualTo(new[] { Instruments.Quadrant }));
            Assert.That(Instruments.Choose(new[] { Instruments.Quadrant }).Single().Instead, Is.Empty, "the star fix can't be used now");
        }

        [Test]
        public void NothingIsLeftAloneForOneThatIsItselfLeftAlone()
        {
            var star = Register(new StarFix { Over = new[] { "test.quintant" } });
            var quintant = Register(new StarFix { TheId = "test.quintant" });
            Assert.That(Instruments.Choose(new[] { Instruments.Quadrant, quintant, star }).Select(c => c.Instrument), Is.EqualTo(new[] { Instruments.Quadrant, star }));
        }

        [Test]
        public void OfTwoThatSupersedeEachOtherTheFirstIsOrdered()
        {
            var a = Register(new StarFix { Over = new[] { "test.b" } });
            var b = Register(new StarFix { TheId = "test.b", Over = new[] { "test.star_fix" } });
            Assert.That(Instruments.Choose(new[] { a, b }).Single().Instrument, Is.SameAs(a));
        }

        [Test]
        public void TheNoonOrdersAreAsBefore()
        {
            Assert.That(Instruments.Choose(Instruments.OrderedAt(12f)).Select(c => c.Instrument),
                Is.EqualTo(new[] { Instruments.Chronocompass, Instruments.Chronometer, Instruments.SunCompass }));
            Assert.That(Instruments.OrderHours, Is.EqualTo(new[] { 0f, 12f }));
        }

        [Test]
        public void OnlyWhatTheFixStillLacksIsOrderedAfterAll()
        {
            var other = Register(new StarFix());
            var left = new[] { Instruments.Quadrant, Instruments.Chronometer, other };
            NavigationResult Fix(bool lat, bool lon) => new NavigationResult(other, 1, 0f, lat, 1f, lon, 1f);
            Assert.That(NavigationRules.StillWanted(left, null), Is.EqualTo(left));
            Assert.That(NavigationRules.StillWanted(left, Fix(true, false)), Is.EqualTo(new[] { Instruments.Chronometer, other }));
            Assert.That(NavigationRules.StillWanted(left, Fix(true, true)), Is.Empty);
            Assert.That(NavigationRules.StillWanted(null, null), Is.Empty);
        }

        [Test]
        public void OrdersComeAtAnyHour()
        {
            var s = new FirstOfficerSchedule();
            var hours = new[] { 0f, 9f, 12f, 21f };
            Assert.That(s.SightHours(9.1f, hours), Is.Empty, "the first sample only sets the baseline");
            s.Observe(8.9f);
            Assert.That(s.SightHours(9.1f, hours), Is.EqualTo(new[] { 9f }));
            s.Observe(9.1f);
            Assert.That(s.SightHours(9.2f, hours), Is.Empty);
            Assert.That(s.SightHours(21.5f, hours), Is.EqualTo(new[] { 21f }), "noon and midnight have orders of their own");
        }

        // ------------------------------------------------------------------ a turn

        private static SightTurn Turn(IEnumerable<Measurement> sights, List<string> log) =>
            new SightTurn(() => sights, ex => log.Add("threw " + ex.GetType().Name), problem => log.Add("stopped"));

        [Test]
        public void SightsAreAskedForOneAtATime()
        {
            var log = new List<string>();
            IEnumerable<Measurement> Take()
            {
                log.Add("first");
                yield return Measurement.Latitude(0.1);
                yield return null;
                log.Add("second");
                yield return Measurement.Longitude(0.1);
                log.Add("end");
            }
            using (var turn = Turn(Take(), log))
            {
                Assert.That(turn.Next(), Is.True);
                Assert.That(log, Is.EqualTo(new[] { "first" }));
                Assert.That(turn.Next(), Is.True, "a null is passed over");
                Assert.That(turn.Current.Kind, Is.EqualTo(MeasurementKind.Longitude));
                Assert.That(turn.Next(), Is.False);
                Assert.That(turn.Next(), Is.False);
            }
            Assert.That(log, Is.EqualTo(new[] { "first", "second", "end" }));
        }

        [Test]
        public void AnEndlessTurnIsStoppedAtTwelveSights()
        {
            var log = new List<string>();
            IEnumerable<Measurement> Take(bool nulls) { while (true) yield return nulls ? null : Measurement.Latitude(0.1); }
            var turn = Turn(Take(false), log);
            int sights = 0;
            while (turn.Next()) sights++;
            Assert.That(sights, Is.EqualTo(12));
            Assert.That(Turn(Take(true), log).Next(), Is.False, "nor may it go on giving nothing");
            Assert.That(log, Is.EqualTo(new[] { "stopped", "stopped" }));
        }

        [Test]
        public void OneThatThrowsEndsItsTurn()
        {
            var log = new List<string>();
            IEnumerable<Measurement> Take()
            {
                yield return Measurement.Latitude(0.1);
                yield return Measurement.Latitude(double.NaN);
            }
            var turn = Turn(Take(), log);
            Assert.That((turn.Next(), turn.Next(), turn.Next()), Is.EqualTo((true, false, false)));
            Assert.That(new SightTurn(() => throw new InvalidOperationException(), ex => log.Add("threw"), null).Next(), Is.False);
            Assert.That(new SightTurn(() => null, null, null).Next(), Is.False);
            Assert.That(log, Is.EqualTo(new[] { "threw ArgumentOutOfRangeException", "threw" }));
        }

        [Test]
        public void ATurnCutShortRunsTheModsCleanUp()
        {
            var log = new List<string>();
            IEnumerable<Measurement> Take()
            {
                try { yield return Measurement.Latitude(0.1); yield return Measurement.Latitude(0.1); }
                finally { log.Add("cleaned up"); }
            }
            var turn = Turn(Take(), log);
            turn.Next();
            turn.Dispose();
            Assert.That(turn.Next(), Is.False);
            Assert.That(log, Is.EqualTo(new[] { "cleaned up" }));
        }

        [TestCase(0)]
        [TestCase(-1)]
        [TestCase(91)]
        [TestCase(double.NaN)]
        public void APrecisionThatIsNoneIsRefused(double precision) =>
            Assert.Throws<ArgumentOutOfRangeException>(() => Measurement.Latitude(precision));

        // ------------------------------------------------------------------ errors and averages

        [TestCase(7, 0.1)]
        [TestCase(6, 0.15)]
        [TestCase(5, 0.2)]
        [TestCase(4, 0.3)]
        [TestCase(3, 0.5)]
        [TestCase(2, 0.8)]
        [TestCase(1, 5.8)]
        public void ErrorsAreThePrecisionTimesTheTable(int intelligence, double error) =>
            Assert.That(NavigationRules.SightErrorDegrees(0.1, intelligence), Is.EqualTo(error).Within(1e-9));

        private static NavigationResult Lat(Instrument by, float value, double precision = 0, int claimed = 5) =>
            new NavigationResult(by, 5, 23f, true, value, false, 0f) { TakenBy = "Ann", TakerClaimedIntelligence = claimed, Precision = precision };

        [Test]
        public void AFinerReadingCountsForMore()
        {
            var star = Register(new StarFix());
            var log = new SightSessionLog();
            log.Add(Lat(Instruments.Quadrant, 21f), 130, "ship", false);
            Assert.That(log.Joined("Ann", 131, "ship", false).name, Is.EqualTo("D5-Night-1"));
            Assert.That(log.Joined("Bob", 131, "ship", false), Is.Null);
            var fix = log.Add(Lat(star, 20f, 0.025), 131, "ship", false);
            Assert.That(fix.Result.Latitude, Is.EqualTo(20f + 1f / 26f).Within(1e-4), "a precision five times ours weighs 25 times as much");
            Assert.That(NavigationRules.FixErrorDegrees(fix.Result), Is.EqualTo((25 * 0.05 + 0.25) / 26).Within(1e-4));
            Assert.That(fix.Result.LatitudeText, Is.EqualTo("20\u00b0 02' N"), "to the finest dial's minutes");
            Assert.That(fix.Instruments, Is.EqualTo("Quadrant+Star Fix"));
        }

        [Test]
        public void OursAloneKeepTheirOwnError()
        {
            var log = new SightSessionLog();
            log.Add(Lat(Instruments.Quadrant, 21f, claimed: 3), 130, "ship", false);
            var fix = log.Add(Lat(Instruments.Quadrant, 20f), 131, "ship", false);
            Assert.That(fix.Result.OwnErrorDegrees, Is.Null);
            Assert.That(NavigationRules.FixErrorDegrees(fix.Result), Is.EqualTo(0.75f));
            Assert.That(fix.Result.LatitudeText, Is.EqualTo("20\u00b0 30' N"));
        }

        [Test]
        public void ASavedReadingKeepsItsWeight()
        {
            var star = Register(new StarFix());
            var log = new SightSessionLog();
            var first = Lat(star, 20f, 0.025);
            first.Measured = "the pole star";
            log.Add(first, 130, "ship", false);
            var loaded = ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData { navigatorSessions = log.Snapshot() }));
            var r = loaded.navigatorSessions.open.readings.Single();
            Assert.That((r.instrument, r.measured, r.precision), Is.EqualTo(("test.star_fix", "the pole star", 0.025)));
        }

        [TestCase(20.24f, 15, "20\u00b0 15' N")]
        [TestCase(-20.24f, 15, "20\u00b0 15' S")]
        [TestCase(-20.24f, 1, "20\u00b0 14' S")]
        [TestCase(19.999f, 1, "20\u00b0 00' N")]
        [TestCase(-0.1f, 15, "0\u00b0 00' N")]
        public void PositionsAreWrittenToTheDial(float latitude, int dial, string text) =>
            Assert.That(NavigationResult.FormatLat(latitude, dial), Is.EqualTo(text));

        [Test]
        public void AModsLinesMayNameTheInstrumentAndWhatItMeasures()
        {
            var lib = new LineLibrary();
            lib.Load("[bark.nav.take.mymod_star_fix]\nHolding {measured} in the {instrument}.\n", "test");
            Assert.That(lib.Warnings, Is.Empty);
        }

        [Test]
        public void AModsLinesHaveItsIdInTheirName() =>
            Assert.That(BarkKeys.TakeSight("mymod.star_fix"), Is.EqualTo("bark.nav.take.mymod_star_fix"));

        [Test]
        public void AModsNarrationMayTellTheFirstSightFromTheRest()
        {
            var lib = LineLibrary.Parse("[bark.nav.narrate.mymod_star_fix.reading.int7]\n(sight=1) First {measured}.\n(sight>1) Then {measured}.");
            Assert.That(lib.Warnings, Is.Empty);
            string key = BarkKeys.ByWits(BarkKeys.NarrateReading("mymod.star_fix"), 7)[0];
            var picker = new LinePicker(lib, new SystemRandom(3), new ManualClock());
            Assert.That(picker.Pick(key, new LineContext().Set("sight", 2).Set("measured", "Vega")).Text, Is.EqualTo("Then Vega."));
        }

        [TestCase("Gone. {measured} next.", "Gone. Star A next.")]
        [TestCase("Now... {measured}.", "Now... star A.")]
        [TestCase("Next, {measured}.", "Next, star A.")]
        [TestCase("Ready? {other|the next}!", "Ready? The next!")]
        public void AStarThatOpensASentenceHasACapital(string line, string said) =>
            Assert.That(LinePicker.Fill(line, new LineContext().Set("measured", "star A")), Is.EqualTo(said));

        [TestCase(0, "k.int1,k")]
        [TestCase(1, "k.int1,k")]
        [TestCase(2, "k")]
        [TestCase(6, "k")]
        [TestCase(7, "k.int7,k")]
        [TestCase(8, "k.int7,k")]
        public void TheSimplestAndTheSharpestTalkASightThroughInTheirOwnWords(int intelligence, string keys) =>
            Assert.That(string.Join(",", BarkKeys.ByWits("k", intelligence)), Is.EqualTo(keys));

        /// <summary>A quarter of the readings with any of ours, whoever takes them, and something always fits.</summary>
        [Test]
        public void EveryInstrumentOfOursIsTalkedThrough()
        {
            var lib = new LineLibrary();
            lib.LoadFolder(System.IO.Path.Combine(ModSaveTests.RepoRoot(), "Lines"));
            var picker = new LinePicker(lib, new SystemRandom(3), new ManualClock());
            foreach (var instrument in new[] { Instruments.Quadrant, Instruments.SunCompass, Instruments.Chronometer, Instruments.Chronocompass, Instruments.ChipLog })
            {
                string key = BarkKeys.Narrate(instrument.Id);
                Assert.That(lib.Section(key)?.Chance(), Is.EqualTo(0.25), key);
                foreach (string section in new[] { key, key + ".int1", key + ".int7" })
                    Assert.That(picker.Pick(section, new LineContext()), Is.Not.Null, section);
            }
        }
    }
}
