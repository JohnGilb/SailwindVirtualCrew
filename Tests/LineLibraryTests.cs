using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The plain-text lines files the crew's words come from (docs/AnimaleseIntegration.md, "Lines files").</summary>
    [TestFixture]
    public class LineLibraryTests
    {
        private const string Sample = @"# Comments start with #. Blank lines are ignored.

[bark.sail.haul]
@chance 40%
I'm bringing in the {sail}!
Hauling on the {sail}!
(cha>=4) {sail}, coming in nice and tight, Captain!

[bark.mooring]
Line ashore, {side} side!
+ Make her fast!

[react.land_sighted.reply]
@chance 60%
@max 3
@delay 1-3s
@cooldown 6h
I hope the Captain grants us shore leave...
(hours_at_sea>=72) About time. My boots have forgotten what dirt feels like.
(role=navigator, weight=3) I'll mark {island|it} on the chart.
";

        private static LinePicker Picker(LineLibrary lib, int seed = 1, ManualClock clock = null) =>
            new LinePicker(lib, new SystemRandom(seed), clock ?? new ManualClock());

        // ------------------------------------------------------------------ parsing

        [Test]
        public void SampleParsesCleanly()
        {
            var lib = LineLibrary.Parse(Sample, "barks.txt");
            Assert.That(lib.Warnings, Is.Empty, lib.Summary());
            Assert.That(lib.SectionCount, Is.EqualTo(3));

            var haul = lib.Section("bark.sail.haul");
            Assert.That(haul.Lines.Count, Is.EqualTo(3));
            Assert.That(haul.Chance(), Is.EqualTo(0.4).Within(1e-9));
            Assert.That(haul.Lines[2].Conditions.Single().ToString(), Is.EqualTo("cha>=4"));
            Assert.That(haul.Lines[2].LineNumber, Is.EqualTo(7));
            Assert.That(haul.Lines[2].Source, Is.EqualTo("barks.txt"));

            var moor = lib.Section("BARK.MOORING");
            Assert.That(moor.Lines.Single().Parts, Is.EqualTo(new[] { "Line ashore, {side} side!", "Make her fast!" }));

            var reply = lib.Section("react.land_sighted.reply");
            Assert.That(reply.Max(1), Is.EqualTo(3));
            Assert.That(reply.TryDelay(out double lo, out double hi), Is.True);
            Assert.That(new[] { lo, hi }, Is.EqualTo(new[] { 1.0, 3.0 }));
            Assert.That(reply.CooldownHours(1), Is.EqualTo(6.0));
            Assert.That(reply.Lines[2].Weight, Is.EqualTo(3.0));
            Assert.That(reply.Lines[2].Conditions.Select(c => c.Key), Is.EqualTo(new[] { "role" }), "weight isn't a condition");
        }

        [Test]
        public void ProblemsBecomeLineNumberedWarningsAndOnlyThatLineIsSkipped()
        {
            const string bad = @"Stray text
[ok]
@volume loud
+ dangling
(cha>=) Bad condition
(colour=red) Unknown condition
(cha>=4 Missing bracket
(cha>=4)
Hello {nonsense}!
Fine line.
[bad key!]
";
            var lib = LineLibrary.Parse(bad, "bad.txt");
            var byLine = lib.Warnings.ToDictionary(w => w.Line, w => w.Message);

            Assert.That(byLine[1], Does.Contain("before any [section]"));
            Assert.That(byLine[3], Does.Contain("unknown option @volume"));
            Assert.That(byLine[4], Does.Contain("no line above"));
            Assert.That(byLine[5], Does.Contain("can't read condition"));
            Assert.That(byLine[6], Does.Contain("unknown condition \"colour\""));
            Assert.That(byLine[7], Does.Contain("missing \")\""));
            Assert.That(byLine[8], Does.Contain("nothing to say"));
            Assert.That(byLine[9], Does.Contain("unknown token {nonsense}"));
            Assert.That(byLine[11], Does.Contain("section header"));
            Assert.That(lib.Warnings.First().ToString(), Does.StartWith("bad.txt:1: "));

            // The unknown-token line is kept (it just never fills); the good line loads.
            Assert.That(lib.Section("ok").Lines.Select(l => l.Parts[0]), Is.EqualTo(new[] { "Hello {nonsense}!", "Fine line." }));
        }

        [Test]
        public void FilesMergeBySectionAndReplaceDropsEarlierLines()
        {
            var lib = new LineLibrary();
            lib.Load("[ack]\nAye!\n[bark.mooring]\nMooring {side} side!", "Lines/barks.txt");
            lib.Load("[ack]\nRight you are.", "OtherMod/VirtualCrewLines/extra.txt");
            lib.Load("[bark.mooring]\n@replace\nTying up, {side}!", "config/Lines/mine.txt");

            Assert.That(lib.Section("ack").Lines.Select(l => l.Parts[0]), Is.EqualTo(new[] { "Aye!", "Right you are." }));
            Assert.That(lib.Section("bark.mooring").Lines.Select(l => l.Parts[0]), Is.EqualTo(new[] { "Tying up, {side}!" }));
            Assert.That(lib.Section("bark.mooring").Lines[0].Source, Is.EqualTo("config/Lines/mine.txt"));
            Assert.That(lib.Sources.Count, Is.EqualTo(3));
            Assert.That(lib.Summary(), Does.StartWith("3 files, 2 sections, 0 warnings"));
        }

        [Test]
        public void ByteOrderMarkAndWindowsLineEndingsAreFine()
        {
            var lib = LineLibrary.Parse("﻿[ack]\r\nAye!\r\n+ Straight away.\r\n");
            Assert.That(lib.Warnings, Is.Empty, lib.Summary());
            Assert.That(lib.Section("ack").Lines[0].Parts, Is.EqualTo(new[] { "Aye!", "Straight away." }));
        }

        [Test]
        public void CodeCanTeachTheLibraryNewConditionsAndTokens()
        {
            var lib = new LineLibrary();
            lib.KnownConditions.Add("cargo_tons");
            Assert.That(LineLibrary.IsFactKey("cargo_tons"), Is.True);
            Assert.That(LineLibrary.IsFactKey("cargo.tons"), Is.False);
            Assert.That(LineLibrary.IsFactKey(""), Is.False);
            lib.KnownTokens.Add("cargo");
            lib.Load("[react.loaded]\n(cargo_tons>10) Heavy {cargo} today!", "mod.txt");
            Assert.That(lib.Warnings, Is.Empty, lib.Summary());
        }

        [TestCase("40%", 0.4)]
        [TestCase("0.25", 0.25)]
        [TestCase("150%", 1.0)]
        [TestCase("lots", 0.7)]
        [TestCase(null, 0.7)]
        public void ChanceReading(string text, double expected)
        {
            Assert.That(LineLibrary.ParseChance(text, 0.7), Is.EqualTo(expected).Within(1e-9));
        }

        [TestCase("2s", 2, 2)]
        [TestCase("1-3s", 1, 3)]
        [TestCase("1.5 - 0.5s", 0.5, 1.5)]
        [TestCase("500ms", 0.5, 0.5)]
        [TestCase("30m", 1800, 1800)]
        [TestCase("6h", 21600, 21600)]
        [TestCase("1d", 86400, 86400)]
        [TestCase("4", 4, 4)]
        public void DurationReading(string text, double lo, double hi)
        {
            Assert.That(LineLibrary.TryParseDurationRange(text, out double a, out double b), Is.True);
            Assert.That(a, Is.EqualTo(lo).Within(1e-9));
            Assert.That(b, Is.EqualTo(hi).Within(1e-9));
        }

        [TestCase("")]
        [TestCase("soon")]
        [TestCase("-2s")]
        public void BadDurationsAreRejected(string text)
        {
            Assert.That(LineLibrary.TryParseDurationRange(text, out _, out _), Is.False);
        }

        // ------------------------------------------------------------------ conditions and tokens

        [TestCase("cha>=4", "cha", "4", true)]
        [TestCase("cha>=4", "cha", "3", false)]
        [TestCase("cha>4", "cha", "4", false)]
        [TestCase("cha<4", "cha", "3.5", true)]
        [TestCase("cha<=4", "cha", "4", true)]
        [TestCase("cha=4", "cha", "4.0", true)]
        [TestCase("cha!=4", "cha", "5", true)]
        [TestCase("cha>=4", "cha", null, false)]
        [TestCase("role=Pilot", "role", "pilot", true)]
        [TestCase("role!=pilot", "role", "lookout", true)]
        [TestCase("role!=pilot", "role", null, true)]
        [TestCase("port=Gold Rock", "port", "gold rock", true)]
        [TestCase("role>pilot", "role", "pilot", false)]
        [TestCase("exhausted", "exhausted", "true", true)]
        [TestCase("exhausted", "exhausted", "false", false)]
        [TestCase("exhausted", "exhausted", null, false)]
        [TestCase("!exhausted", "exhausted", "false", true)]
        [TestCase("!exhausted", "exhausted", null, true)]
        [TestCase("!sex=female", "sex", "female", false)]
        public void ConditionsHold(string condition, string key, string value, bool expected)
        {
            var cond = LineLibrary.ParseCondition(condition);
            Assert.That(cond, Is.Not.Null);
            var ctx = new LineContext();
            if (value != null) ctx.Set(key, value);
            Assert.That(LinePicker.Holds(cond, ctx), Is.EqualTo(expected));
        }

        [Test]
        public void TokensFillFallBackOrSkipTheLine()
        {
            var ctx = new LineContext().Set("sail", "Main Port Sheet").Set("island", "");
            Assert.That(LinePicker.Fill("I'm bringing in the {sail}!", ctx), Is.EqualTo("I'm bringing in the Main Port Sheet!"));
            Assert.That(LinePicker.Fill("{sail}, coming in!", ctx), Is.EqualTo("Main Port Sheet, coming in!"));
            Assert.That(LinePicker.Fill("I'll mark {island|it} on the chart.", ctx), Is.EqualTo("I'll mark it on the chart."));
            Assert.That(LinePicker.Fill("Land! {island|}", ctx), Is.EqualTo("Land!"));
            Assert.That(LinePicker.Fill("Mooring {side} side!", ctx), Is.Null, "a token with no value and no fallback skips the line");
            Assert.That(LinePicker.Fill("{side|port} it is", ctx), Is.EqualTo("Port it is"), "first letter capitalised");
        }

        [Test]
        public void SpeakerFactsComeFromTheCrewman()
        {
            var c = new Crewman("Mireille", ShipRole.Navigator, 2, 3, 4, 5, 1, 4, 2, 3, 4, 5, 1, 4, id: "m-1");
            var ctx = new LineContext().Set("island", "Gold Rock").WithSpeaker(c, female: true);
            Assert.That(ctx.Get("name"), Is.EqualTo("Mireille"));
            Assert.That(ctx.Get("role"), Is.EqualTo("navigator"));
            Assert.That(ctx.Get("sex"), Is.EqualTo("female"));
            Assert.That(ctx.Get("int"), Is.EqualTo("5"));
            Assert.That(ctx.Get("cha"), Is.EqualTo("4"));
            Assert.That(ctx.Get("exhausted"), Is.EqualTo("false"));
            Assert.That(ctx.Get("island"), Is.EqualTo("Gold Rock"));
        }

        [Test]
        public void AmbientFactsReachEverySpeakerButTheSituationWins()
        {
            var previous = LineContext.Ambient;
            try
            {
                LineContext.Ambient = () => new LineContext().Set("unpaid", 3).Set("pay_outlook", "grim");
                var c = new Crewman("Mireille", ShipRole.Navigator, 2, 3, 4, 5, 1, 4, 2, 3, 4, 5, 1, 4, id: "m-1");
                var ctx = new LineContext().Set("pay_outlook", "hopeful").WithSpeaker(c, female: true);
                Assert.That(ctx.Get("unpaid"), Is.EqualTo("3"));
                Assert.That(ctx.Get("pay_outlook"), Is.EqualTo("hopeful"), "the situation's own value wins");
                var lib = LineLibrary.Parse("[x]\n(unpaid>=3) Owed {unpaid} days.\n(unpaid=0) Paid.");
                Assert.That(lib.Warnings, Is.Empty, lib.Summary());
                var picker = new LinePicker(lib, new SystemRandom(1), null);
                Assert.That(picker.Pick("x", new LineContext().WithSpeaker(c, true))?.Text, Is.EqualTo("Owed 3 days."));
            }
            finally
            {
                LineContext.Ambient = previous;
            }
        }

        // ------------------------------------------------------------------ picking

        [Test]
        public void PickRespectsConditionsAndTokens()
        {
            var lib = LineLibrary.Parse(Sample);
            var picker = Picker(lib);
            var lowCha = new LineContext().Set("sail", "Jib").Set("cha", 2);
            for (int i = 0; i < 50; i++)
            {
                picker.Reset();
                var p = picker.Pick("bark.sail.haul", lowCha);
                Assert.That(p.Text, Is.EqualTo("I'm bringing in the Jib!").Or.EqualTo("Hauling on the Jib!"));
            }
            Assert.That(picker.Pick("bark.sail.haul", new LineContext().Set("cha", 5)), Is.Null, "no {sail}: nothing fits");
            Assert.That(picker.Pick("no.such.section", lowCha), Is.Null);
        }

        [Test]
        public void ContinuationsComeBackAsSeparateParts()
        {
            var picker = Picker(LineLibrary.Parse(Sample));
            var p = picker.Pick("bark.mooring", new LineContext().Set("side", "port"));
            Assert.That(p.Parts, Is.EqualTo(new[] { "Line ashore, port side!", "Make her fast!" }));
            Assert.That(p.Text, Is.EqualTo("Line ashore, port side! Make her fast!"));
        }

        [Test]
        public void WeightsShiftTheOdds()
        {
            var lib = LineLibrary.Parse("[w]\n@cooldown 0s\nRare.\n(weight=9) Common.");
            var picker = Picker(lib, seed: 42);
            var counts = new Dictionary<string, int> { { "Rare.", 0 }, { "Common.", 0 } };
            for (int i = 0; i < 2000; i++)
                counts[picker.Pick("w", new LineContext()).Text]++;
            Assert.That(counts["Common."] / 2000.0, Is.EqualTo(0.9).Within(0.03));
        }

        [Test]
        public void ZeroWeightNeverSpeaks()
        {
            var picker = Picker(LineLibrary.Parse("[w]\n(weight=0) Never.\nAlways."));
            for (int i = 0; i < 20; i++)
            {
                picker.Reset();
                Assert.That(picker.Pick("w", new LineContext()).Text, Is.EqualTo("Always."));
            }
        }

        [Test]
        public void CooldownAvoidsRepeatsUntilNothingElseFits()
        {
            var clock = new ManualClock { GameHours = 100 };
            var picker = Picker(LineLibrary.Parse("[c]\n@cooldown 6h\nOne.\nTwo."), clock: clock);

            string first = picker.Pick("c", new LineContext()).Text;
            string second = picker.Pick("c", new LineContext()).Text;
            Assert.That(second, Is.Not.EqualTo(first), "the fresh line is preferred");

            clock.GameHours = 101;
            Assert.That(picker.Pick("c", new LineContext()), Is.Not.Null, "both recent: still says something");

            clock.GameHours = 200;
            var said = Enumerable.Range(0, 2).Select(_ => picker.Pick("c", new LineContext()).Text).ToList();
            Assert.That(said, Is.EquivalentTo(new[] { "One.", "Two." }), "after the cooldown both are fresh again");
        }

        [Test]
        public void ExcludeSkipsLinesAlreadyTakenByOthers()
        {
            var lib = LineLibrary.Parse("[r]\n@cooldown 0s\nA.\nB.");
            var picker = Picker(lib);
            var taken = new HashSet<LineEntry> { lib.Section("r").Lines[0] };
            for (int i = 0; i < 20; i++)
                Assert.That(picker.Pick("r", new LineContext(), taken).Text, Is.EqualTo("B."));
            taken.Add(lib.Section("r").Lines[1]);
            Assert.That(picker.Pick("r", new LineContext(), taken), Is.Null);
        }

        [Test]
        public void ReloadSwapsTheLibraryUnderTheSamePicker()
        {
            var lib = LineLibrary.Parse("[ack]\nAye!");
            var picker = new LinePicker(() => lib, new SystemRandom(1), new ManualClock());
            Assert.That(picker.Pick("ack", null).Text, Is.EqualTo("Aye!"));
            lib = LineLibrary.Parse("[ack]\nRight away!");
            picker.Reset();
            Assert.That(picker.Pick("ack", null).Text, Is.EqualTo("Right away!"));
        }
    }
}
