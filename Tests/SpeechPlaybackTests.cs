using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Crew speech, phase 2: mixing the letters, the shipped lines files, the shipped voice samples.</summary>
    [TestFixture]
    public class SpeechPlaybackTests
    {
        private const int Rate = 44100;

        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "SailwindVirtualCrew.csproj")))
                dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "repo root");
            return dir.FullName;
        }

        // A 0.1 s sine at 440 Hz, amplitude 0.5: stands in for a letter sample.
        private static float[] Tone(double seconds = 0.1, double hz = 440, float amp = 0.5f) =>
            Enumerable.Range(0, (int)(seconds * Rate)).Select(i => (float)(amp * Math.Sin(2 * Math.PI * hz * i / Rate))).ToArray();

        // ------------------------------------------------------------------ mixer

        [Test]
        public void MixPlacesEachLetterAtItsStartAndRate()
        {
            var tone = Tone();
            var letters = new List<LetterEvent>
            {
                new LetterEvent { Sample = "a", Start = 0.0, Rate = 1f },
                new LetterEvent { Sample = "b", Start = 0.5, Rate = 2f },
            };
            var mix = AnimaleseMixer.Mix(letters, _ => tone, Rate, level: false);

            // Ends at the later letter's end (0.5 + 0.1 / 2) plus the tail.
            Assert.That(mix.Length, Is.EqualTo((int)Math.Ceiling((0.55 + AnimaleseMixer.Tail) * Rate)).Within(2));
            // Silence between the letters, sound during each, at gain 0.5.
            Assert.That(mix.Skip((int)(0.2 * Rate)).Take((int)(0.25 * Rate)).Max(Math.Abs), Is.EqualTo(0f));
            Assert.That(mix.Take((int)(0.1 * Rate)).Max(Math.Abs), Is.EqualTo(0.25f).Within(0.01f));
            Assert.That(mix.Skip((int)(0.5 * Rate)).Take((int)(0.05 * Rate)).Max(Math.Abs), Is.EqualTo(0.25f).Within(0.01f));
            Assert.That(mix.Skip((int)(0.551 * Rate)).Max(Math.Abs), Is.LessThan(0.01f), "rate 2 makes it half as long");
        }

        [Test]
        public void LevellingReachesTheTargetLoudnessWithoutClipping()
        {
            foreach (float amp in new[] { 0.02f, 0.3f, 1.5f })
            {
                var tone = Tone(amp: amp);
                var letters = Enumerable.Range(0, 10).Select(i => new LetterEvent { Sample = "a", Start = i * 0.067, Rate = 1.3f }).ToList();
                var mix = AnimaleseMixer.Mix(letters, _ => tone, Rate);
                AnimaleseMixer.Measure(mix, out float peak, out _);
                double ss = 0; int n = 0;
                foreach (var x in mix) if (Math.Abs(x) > 1e-4f) { ss += x * x; n++; }
                Assert.That(Math.Sqrt(ss / n), Is.EqualTo(0.2).Within(0.04), "sounding RMS for amplitude " + amp);
                Assert.That(peak, Is.LessThan(0.9f), "soft clip keeps peaks below full scale");
            }
        }

        [Test]
        public void EndsFadeInAndOut()
        {
            var tone = Enumerable.Repeat(0.5f, Rate / 10).ToArray();
            var mix = AnimaleseMixer.Mix(new[] { new LetterEvent { Sample = "a", Start = 0, Rate = 1f } }, _ => tone, Rate, level: false);
            Assert.That(mix[0], Is.EqualTo(0f));
            Assert.That(mix[mix.Length - 1], Is.EqualTo(0f));
            Assert.That(Math.Abs(mix[1]), Is.LessThan(0.01f), "no step at the start");
        }

        [Test]
        public void MissingSamplesAndEmptyLinesMixToSilence()
        {
            Assert.That(AnimaleseMixer.Mix(new LetterEvent[0], _ => Tone(), Rate), Is.Empty);
            Assert.That(AnimaleseMixer.Mix(new[] { new LetterEvent { Sample = "q", Rate = 1f } }, _ => null, Rate), Is.Empty);
            Assert.That(AnimaleseMixer.Mix(null, _ => Tone(), Rate), Is.Empty);
        }

        [Test]
        public void AScheduledLineMixesToItsDuration()
        {
            var v = VoiceRoll.Roll("crew-1", true);
            string text = "Mooring port side!";
            var letters = AnimaleseScheduler.Schedule(text, v, AnimaleseScheduler.Seed("crew-1", text), out _);
            var mix = AnimaleseMixer.Mix(letters, _ => Tone(0.12), Rate);
            double seconds = mix.Length / (double)Rate;
            Assert.That(seconds, Is.GreaterThan(AnimaleseScheduler.Duration(text, v) - 0.1));
            Assert.That(seconds, Is.LessThan(AnimaleseScheduler.Duration(text, v) + 0.3));
        }

        // ------------------------------------------------------------------ shipped files

        [Test]
        public void ShippedLinesLoadWithoutWarnings()
        {
            var lib = new LineLibrary();
            int files = lib.LoadFolder(Path.Combine(RepoRoot(), "Lines"), "Lines");
            Assert.That(files, Is.GreaterThanOrEqualTo(2));
            Assert.That(lib.Warnings, Is.Empty, lib.Summary());
            Assert.That(lib.Section("ack"), Is.Not.Null);
            Assert.That(lib.Section("bark.mooring"), Is.Not.Null);
            Assert.That(lib.Section("react.land_sighted.reply"), Is.Not.Null);
            foreach (var section in lib.Sections)
                Assert.That(section.Lines, Is.Not.Empty, section.Key + " has lines");
        }

        [Test]
        public void EveryShippedLineFitsSomeSailorWithItsTokens()
        {
            var lib = new LineLibrary();
            lib.LoadFolder(Path.Combine(RepoRoot(), "Lines"));
            // Every token the game can supply, and a context where each line's conditions can be met.
            foreach (var section in lib.Sections)
                foreach (var line in section.Lines)
                {
                    var ctx = new LineContext().Set("sail", "Jib").Set("side", "port").Set("bearing", "Dead ahead")
                        .Set("island", "Gold Rock").Set("heading", "NE").Set("lat", "32").Set("port", "Gold Rock")
                        .Set("tool", "bucket").Set("name", "Ada").Set("cargo", "rum").Set("food", "bread").Set("task", "a job").Set("target", "Tom")
                        .Set("role_name", "Deckhand").Set("a_role", "a Deckhand").Set("share", "1")
                        .Set("points", "a point").Set("turn", "port").Set("bearing8", "northeast").Set("profit", "57 Crowns")
                        .Set("payout", "3 Crowns").Set("destination", "Gold Rock")
                        .Set("bearing16", "north-northwest").Set("lon", "12 degrees east").Set("days", "a day")
                        .Set("days_left", "half a day").Set("nutrient", "vitamins").Set("new_task", "bailing")
                        .Set("fuel_left", "1").Set("station", "helm").Set("order_name", "Port Beam")
                        .Set("count", "3").Set("total", "5").Set("no_room", "2")
                        .Set("position", "22°14'N 15°15'E").Set("age", "three hours ago").Set("direction", "north-north-east")
                        .Set("distance", "84").Set("speed", "about 3½ knots").Set("northing", "north").Set("fixage", "yesterday").Set("measured", "Vega")
                        .Set("report", "Gold Rock City: north-northeast.\nAl'Nilem: west-northwest.")
                        .Set("bearings", "west, southwest and north")
                        .Set("spent", "340 lions and 20 crowns").Set("pounds", "1,200")
                        .Set("ship", "brig").Set("a_ship", "a brig").Set("ships", "two dhows and a cog").Set("course", "southeast").Set("colors", "Aestrin")
                        .Set("thing", "a pirate brig").Set("kind_name", "Pirates")
                        .Set("operation", "Clear for action").Set("stage", "running out the guns")
                        .Set("tack", "starboard").Set("wind_from", "east").Set("fo", "Brann").Set("navigator", "Ama")
                        .Set("pilot", "Tom").Set("region", "Al'Ankh").Set("degrees", "15°")
                        .Set("sights", "sights").Set("day", "12").Set("here", "Gold Rock").Set("direction2", "west-southwest")
                        .Set("fixes_needed", "two islands fixed").Set("hint", "heading").Set("lookout", "Wren")
                        .Set("item", "a bolt of silk").Set("price", "40 Crowns")
                        .Set("currency", "lions").Set("drink", "coffee").Set("reason", "the fire died").Set("why", "no limes").Set("hours", "12")
                        .Set("unpaid", "5").Set("days_since_share", "2");
                    foreach (var c in line.Conditions)
                        ctx.Set(c.Key, c.Op == LineOp.Truthy ? (c.Negate ? "false" : "true") : Satisfying(c));
                    Assert.That(LinePicker.Holds(line.Conditions, ctx), Is.True, line.ToString());
                    Assert.That(line.Parts.Select(p => LinePicker.Fill(p, ctx)), Has.None.Null, line.ToString());
                }
        }

        private static string Satisfying(LineCondition c)
        {
            if (!double.TryParse(c.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v))
                return c.Op == LineOp.NotEqual ? c.Value + "x" : c.Value;
            switch (c.Op)
            {
                case LineOp.Greater: return (v + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                case LineOp.Less: return (v - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                case LineOp.NotEqual: return (v + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                default: return c.Value;
            }
        }

        [Test]
        public void FoldersLoadInNameOrderAndLaterFoldersWin()
        {
            string root = Path.Combine(Path.GetTempPath(), "vc-lines-" + Guid.NewGuid().ToString("N"));
            try
            {
                string shipped = Path.Combine(root, "shipped"), mine = Path.Combine(root, "mine");
                Directory.CreateDirectory(shipped);
                Directory.CreateDirectory(mine);
                File.WriteAllText(Path.Combine(shipped, "b.txt"), "[ack]\nSecond.");
                File.WriteAllText(Path.Combine(shipped, "a.txt"), "[ack]\nFirst.");
                File.WriteAllText(Path.Combine(shipped, "notes.md"), "not a lines file");
                File.WriteAllText(Path.Combine(mine, "x.txt"), "[ack]\n@replace\nMine.");

                var lib = new LineLibrary();
                Assert.That(lib.LoadFolder(shipped, "Lines"), Is.EqualTo(2));
                Assert.That(lib.Section("ack").Lines.Select(l => l.Parts[0]), Is.EqualTo(new[] { "First.", "Second." }));
                Assert.That(lib.Sources, Is.EqualTo(new[] { "Lines/a.txt", "Lines/b.txt" }));

                lib.LoadFolder(mine, "config/Lines");
                Assert.That(lib.Section("ack").Lines.Select(l => l.Parts[0]), Is.EqualTo(new[] { "Mine." }));
                Assert.That(lib.LoadFolder(Path.Combine(root, "missing")), Is.EqualTo(0));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Test]
        public void EveryVoiceShipsAllItsLetters()
        {
            string folder = Path.Combine(RepoRoot(), "audio", "Animalese");
            Assert.That(File.Exists(Path.Combine(folder, "LICENSE.txt")), "CC BY credit ships with the samples");
            foreach (var voice in VoiceProfile.Voices)
                foreach (char c in "abcdefghijklmnopqrstuvwxyz0123456789")
                {
                    // Ogg, except where the pack itself has a WAV (light/s): the bank reads either, by content.
                    string ogg = Path.Combine(folder, voice, c + ".ogg"), wav = Path.Combine(folder, voice, c + ".wav");
                    string file = File.Exists(ogg) ? ogg : wav;
                    Assert.That(File.Exists(file), voice + "/" + c);
                    var head = new byte[4];
                    using (var f = File.OpenRead(file)) f.Read(head, 0, 4);
                    string magic = System.Text.Encoding.ASCII.GetString(head);
                    Assert.That(magic, Is.EqualTo(file == ogg ? "OggS" : "RIFF"), file + " is what its extension says");
                }
        }
    }
}
