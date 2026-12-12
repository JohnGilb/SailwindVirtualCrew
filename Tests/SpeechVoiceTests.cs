using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Formatters.Binary;
using NUnit.Framework;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Json;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Crew voices (docs/AnimaleseIntegration.md): the rolled defaults, the letter schedule and saving the voice.</summary>
    [TestFixture]
    public class SpeechVoiceTests
    {
        private static VoiceProfile Musical(int octave = 4, int root = 0, string scale = "major", int noteVar = 3) =>
            new VoiceProfile { Octave = octave, Root = root, Scale = scale, NoteVar = noteVar };

        // ------------------------------------------------------------------ hashing and randomness

        [Test]
        public void StableHashIsFnv1a()
        {
            Assert.That(StableHash.Fnv1a(""), Is.EqualTo(2166136261u));
            Assert.That(StableHash.Fnv1a("a"), Is.EqualTo(0xE40C292Cu));
            Assert.That(StableHash.Fnv1a(null), Is.EqualTo(StableHash.Fnv1a("")));
        }

        [Test]
        public void XorShiftMatchesTheMockupSequence()
        {
            // rng(1) in crew-chatter.html: s^=s<<13; s^=s>>>17; s^=s<<5 → 270369, 67634689, ...
            var r = new XorShift32(1);
            Assert.That(r.NextUInt(), Is.EqualTo(270369u));
            Assert.That(r.NextUInt(), Is.EqualTo(67634689u));
            Assert.That(new XorShift32(0).NextUInt(), Is.EqualTo(new XorShift32(1).NextUInt()), "seed 0 behaves as 1");
            var d = new XorShift32(12345);
            for (int i = 0; i < 1000; i++)
                Assert.That(d.NextDouble(), Is.InRange(0.0, 1.0).And.LessThan(1.0));
        }

        // ------------------------------------------------------------------ voice roll

        [Test]
        public void DefaultsAreTheChosenVoice()
        {
            var v = VoiceRoll.Roll("abc", female: false);
            Assert.That(v.Voice, Is.EqualTo("light"));
            Assert.That(v.Scale, Is.EqualTo("major"));
            Assert.That(v.Delay, Is.EqualTo(3));
            Assert.That(AnimaleseScheduler.SlotSeconds(v) * 1000, Is.EqualTo(66.67).Within(0.01), "67 ms per letter");
            Assert.That(v.Variance, Is.EqualTo(0.08f));
            Assert.That(v.NoteVar, Is.EqualTo(3));
            Assert.That(v.Custom, Is.False);
        }

        [Test]
        public void RolledPitchStaysInRangeAndCoversIt()
        {
            var male = Enumerable.Range(0, 3000).Select(i => VoiceRoll.RollSemitone("m" + i, false)).ToList();
            var female = Enumerable.Range(0, 3000).Select(i => VoiceRoll.RollSemitone("f" + i, true)).ToList();

            Assert.That(male, Is.All.InRange(36, 53), "male: octave 3 C .. octave 4 F");
            Assert.That(female, Is.All.InRange(48, 69), "female: octave 4 C .. octave 5 A");
            Assert.That(male.Distinct().Count(), Is.EqualTo(53 - 36 + 1), "every male pitch occurs");
            Assert.That(female.Distinct().Count(), Is.EqualTo(69 - 48 + 1), "every female pitch occurs");
        }

        [Test]
        public void RollIsDeterministicPerId()
        {
            var a = VoiceRoll.Roll("crew-42", true);
            var b = VoiceRoll.Roll("crew-42", true);
            Assert.That(a.Semitone, Is.EqualTo(b.Semitone));
            Assert.That(a.Octave * 12 + a.Root, Is.EqualTo(VoiceRoll.RollSemitone("crew-42", true)));
            Assert.That(a.Root, Is.InRange(0, 11));
        }

        [Test]
        public void EnsureRollsOnceAndKeepsAnExistingVoice()
        {
            var c = new Crewman("Ada", ShipRole.Deckhand, new Random(1));
            Assert.That(c.Voice, Is.Null);
            var v = VoiceRoll.Ensure(c, female: true);
            Assert.That(c.Voice, Is.SameAs(v));
            Assert.That(VoiceRoll.Ensure(c, female: false), Is.SameAs(v), "an existing voice is not re-rolled");
        }

        [Test]
        public void SexChangeRerollsPitchUnlessCustom()
        {
            var c = new Crewman("Sam", ShipRole.Deckhand, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, id: "sam-1");
            VoiceRoll.Ensure(c, female: false);
            var withScale = c.Voice.Clone();
            withScale.Scale = "blues";
            c.SetVoice(withScale);

            VoiceRoll.SexChanged(c, female: true);
            Assert.That(c.Voice.Semitone, Is.EqualTo(VoiceRoll.RollSemitone("sam-1", true)));
            Assert.That(c.Voice.Scale, Is.EqualTo("blues"), "only the pitch changes");

            var custom = c.Voice.Clone();
            custom.Custom = true;
            custom.Octave = 6;
            c.SetVoice(custom);
            VoiceRoll.SexChanged(c, female: false);
            Assert.That(c.Voice.Octave, Is.EqualTo(6), "a hand-edited voice is left alone");
        }

        [Test]
        public void NormalizeRepairsBadValues()
        {
            var v = new VoiceProfile { Voice = "nope", Scale = "polka", Octave = 40, Root = -3, Delay = -1, Variance = float.NaN, NoteVar = 99 }.Normalize();
            Assert.That(v.Voice, Is.EqualTo("light"));
            Assert.That(v.Scale, Is.EqualTo("major"));
            Assert.That(v.Octave, Is.EqualTo(7));
            Assert.That(v.Root, Is.EqualTo(0));
            Assert.That(v.Delay, Is.EqualTo(0));
            Assert.That(v.Variance, Is.EqualTo(0f));
            Assert.That(v.NoteVar, Is.EqualTo(12));
            Assert.That(new VoiceProfile { Root = 9, Octave = 5 }.Describe(), Is.EqualTo("light, A5, major"));
        }

        // ------------------------------------------------------------------ schedule

        [Test]
        public void EveryCharacterGetsASlotButOnlyLettersAndDigitsSound()
        {
            var v = Musical();
            var ev = AnimaleseScheduler.Schedule("Aye, 2 sir!", v, 7, out double[] reveal);

            Assert.That(reveal.Length, Is.EqualTo(11));
            double slot = 4 / 60.0;
            for (int i = 0; i < reveal.Length; i++)
                Assert.That(reveal[i], Is.EqualTo(0.03 + i * slot).Within(1e-9));

            Assert.That(ev.Select(e => e.Sample), Is.EqualTo(new[] { "a", "y", "e", "2", "s", "i", "r" }), "uppercase lowered; punctuation silent");
            Assert.That(ev.Select(e => e.CharIndex), Is.EqualTo(new[] { 0, 1, 2, 5, 7, 8, 9 }));
            foreach (var e in ev)
                Assert.That(e.Start, Is.EqualTo(reveal[e.CharIndex]));
            Assert.That(AnimaleseScheduler.Duration("Aye, 2 sir!", v), Is.EqualTo(0.03 + 11 * slot).Within(1e-9));
        }

        [TestCase("major")]
        [TestCase("pentatonic")]
        [TestCase("blues")]
        [TestCase("dorian")]
        [TestCase("harmonic minor")]
        public void MusicalNotesComeFromTheScaleWithinNoteVar(string scale)
        {
            int[] steps = VoiceProfile.Scales[scale];
            foreach (int noteVar in new[] { 0, 2, 3, 20 })
            {
                var v = Musical(root: 2, scale: scale, noteVar: noteVar);
                var allowed = steps.Take(Math.Min(noteVar + 1, steps.Length))
                    .Select(s => Math.Round(Math.Pow(2, (2 + s) / 12.0), 4)).ToList();
                var ev = AnimaleseScheduler.Schedule(new string('a', 300), v, 99, out _);
                var rates = ev.Select(e => Math.Round((double)e.Rate, 4)).Distinct().ToList();
                Assert.That(rates, Is.SubsetOf(allowed), $"{scale}, noteVar {noteVar}");
                Assert.That(rates.Count, Is.EqualTo(allowed.Count), "every allowed note turns up in 300 letters");
            }
        }

        [Test]
        public void OctaveDoublesTheRate()
        {
            var four = AnimaleseScheduler.Schedule("hello", Musical(octave: 4), 5, out _);
            var three = AnimaleseScheduler.Schedule("hello", Musical(octave: 3), 5, out _);
            var six = AnimaleseScheduler.Schedule("hello", Musical(octave: 6), 5, out _);
            for (int i = 0; i < four.Count; i++)
            {
                Assert.That(three[i].Rate * 2, Is.EqualTo(four[i].Rate).Within(1e-5));
                Assert.That(six[i].Rate, Is.EqualTo(four[i].Rate * 4).Within(1e-4));
            }
        }

        [Test]
        public void MonotoneRateIsTwoPlusVariance()
        {
            var v = new VoiceProfile { Scale = "monotone", Variance = 0.08f, Octave = 4 };
            var ev = AnimaleseScheduler.Schedule(new string('b', 200), v, 3, out _);
            Assert.That(ev.Select(e => (double)e.Rate), Is.All.InRange(2.0, 2.16 + 1e-6));
            Assert.That(ev.Select(e => e.Rate).Distinct().Count(), Is.GreaterThan(1), "it wobbles");
        }

        [TestCase("Ready?", 0, false)]          // too far from the '?'
        [TestCase("Ready?", 1, true)]
        [TestCase("Ready?", 4, true)]
        [TestCase("Is it, 'so'?", 8, true)]     // looks past , ' and spaces
        [TestCase("No. Why?", 1, false)]        // stops at '.'
        [TestCase("Ho! Eh?", 1, false)]         // stops at '!'
        [TestCase("Eh?", 2, true)]
        public void QuestionLookahead(string text, int i, bool expected)
        {
            Assert.That(AnimaleseScheduler.IsQuestion(text, i), Is.EqualTo(expected));
        }

        [Test]
        public void QuestionsLiftAFifth()
        {
            // noteVar 0: every note is the root, so the lift is the only difference.
            var ev = AnimaleseScheduler.Schedule("ab cd?", Musical(noteVar: 0), 1, out _);
            Assert.That(ev[0].Rate, Is.EqualTo(1f).Within(1e-6), "'a' is 5 characters from the '?'");
            Assert.That(ev.Last().Rate, Is.EqualTo((float)Math.Pow(2, 7 / 12.0)).Within(1e-6), "'d' just before it");

            var mono = AnimaleseScheduler.Schedule("ab?", new VoiceProfile { Scale = "monotone", Variance = 0f }, 1, out _);
            Assert.That(mono.Select(e => e.Rate), Is.All.EqualTo(2.25f).Within(1e-6), "monotone adds 0.25");
        }

        [Test]
        public void SameSpeakerSameLineSameSound()
        {
            var v = Musical();
            uint seed = AnimaleseScheduler.Seed("crew-1", "Hauling on the Jib!");
            var a = AnimaleseScheduler.Schedule("Hauling on the Jib!", v, seed, out _);
            var b = AnimaleseScheduler.Schedule("Hauling on the Jib!", v, seed, out _);
            Assert.That(a.Select(e => e.Rate), Is.EqualTo(b.Select(e => e.Rate)));

            uint other = AnimaleseScheduler.Seed("crew-2", "Hauling on the Jib!");
            var c = AnimaleseScheduler.Schedule("Hauling on the Jib!", v, other, out _);
            Assert.That(c.Select(e => e.Rate), Is.Not.EqualTo(a.Select(e => e.Rate)), "another sailor says it differently");
        }

        [Test]
        public void EmptyAndNullTextScheduleNothing()
        {
            Assert.That(AnimaleseScheduler.Schedule("", null, 0, out var r1), Is.Empty);
            Assert.That(r1, Is.Empty);
            Assert.That(AnimaleseScheduler.Schedule(null, new VoiceProfile(), 0, out var r2), Is.Empty);
            Assert.That(r2, Is.Empty);
        }

        // ------------------------------------------------------------------ saving

        [Test]
        public void VoiceRoundTripsThroughSaveDataAndJson()
        {
            var c = new Crewman("Ada", ShipRole.Lookout, new Random(3));
            var v = VoiceRoll.Roll(c.Id, true);
            v.Scale = "dorian";
            v.Voice = "squeaky";
            v.Custom = true;
            c.SetVoice(v);

            CrewmanSaveData d = c.ToSaveData();
            string json = JsonData.Serialize(d);
            CrewmanSaveData fromJson = JsonData.Deserialize<CrewmanSaveData>(json);
            CrewmanSaveData fromBinary = BinaryRoundTrip(d);

            foreach (var saved in new[] { fromJson, fromBinary })
            {
                Crewman back = ModSaveTests.ToCrewman(saved);
                Assert.That(back.Voice, Is.Not.Null);
                Assert.That(back.Voice.Semitone, Is.EqualTo(v.Semitone));
                Assert.That(back.Voice.Scale, Is.EqualTo("dorian"));
                Assert.That(back.Voice.Voice, Is.EqualTo("squeaky"));
                Assert.That(back.Voice.Custom, Is.True);
                Assert.That(back.Voice.Variance, Is.EqualTo(v.Variance));
            }
        }

        [Test]
        public void SavesWithoutAVoiceLoadWithNone()
        {
            var unrolled = new Crewman("Tom", ShipRole.Deckhand, new Random(5));
            Assert.That(unrolled.ToSaveData().voice, Is.Null, "nothing rolled, nothing saved");

            // JSON written before voices existed: no "voice" member at all.
            string json = JsonData.Serialize(unrolled.ToSaveData()).Replace("\"voice\":null,", "").Replace(",\"voice\":null", "");
            Assert.That(json, Does.Not.Contain("voice"));
            Crewman back = ModSaveTests.ToCrewman(JsonData.Deserialize<CrewmanSaveData>(json));
            Assert.That(back.Voice, Is.Null);
            Assert.That(VoiceRoll.Ensure(back, false).Semitone, Is.EqualTo(VoiceRoll.RollSemitone(back.Id, false)), "rolled on first use");
        }

        [Test]
        public void HandEditedVoiceIsRepairedOnLoad()
        {
            var d = new CrewmanSaveData
            {
                id = "x", name = "Odd", role = ShipRole.Deckhand,
                voice = new VoiceSaveData { sampleSet = "kazoo", scale = "polka", octave = 12, root = 15 },
            };
            Crewman c = ModSaveTests.ToCrewman(d);
            Assert.That(c.Voice.Voice, Is.EqualTo("light"));
            Assert.That(c.Voice.Scale, Is.EqualTo("major"));
            Assert.That(c.Voice.Octave, Is.EqualTo(7));
            Assert.That(c.Voice.Root, Is.EqualTo(11));
        }

        private static T BinaryRoundTrip<T>(T value)
        {
            using (var ms = new MemoryStream())
            {
                var bf = new BinaryFormatter();
                bf.Serialize(ms, value);
                ms.Position = 0;
                return (T)bf.Deserialize(ms);
            }
        }
    }
}
