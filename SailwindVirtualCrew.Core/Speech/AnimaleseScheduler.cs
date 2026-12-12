using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>One letter sample to play: which character it voices, its sample, when (seconds from the start) and how fast.</summary>
    public struct LetterEvent
    {
        public int CharIndex;
        /// <summary>The sample's name in the voice's set: "a".."z" or "0".."9".</summary>
        public string Sample;
        public double Start;
        /// <summary>Playback rate: 1 plays as recorded, 2 is an octave up (and half as long).</summary>
        public float Rate;
    }

    /// <summary>
    /// When each letter of a line sounds and at what pitch, after Pinguis' Animalese Voices (MIT example logic),
    /// with the mod's additions: seeded randomness, an octave shift in both modes. Returns data only; the plugin
    /// mixes the samples. Each character gets one slot of (delay + 1) / 60 s; spaces and punctuation take their slot
    /// silently, so the text reveal and the sound stay in step.
    /// </summary>
    public static class AnimaleseScheduler
    {
        /// <summary>Silence before the first letter, seconds.</summary>
        public const double LeadIn = 0.03;

        /// <summary>Gain the original plays each letter at; the plugin applies it before levelling.</summary>
        public const float LetterGain = 0.5f;

        public static double SlotSeconds(VoiceProfile v) => (v.Delay + 1) / 60.0;

        /// <summary>Seconds from start until the whole line has been revealed.</summary>
        public static double Duration(string text, VoiceProfile v) => LeadIn + (text?.Length ?? 0) * SlotSeconds(v);

        /// <summary>The seed for a crewman saying a line: the same sailor says the same line the same way every time.</summary>
        public static uint Seed(string crewmanId, string text) => StableHash.Fnv1a(crewmanId) ^ StableHash.Fnv1a(text);

        /// <summary>
        /// The letters to play for <paramref name="text"/>. <paramref name="revealTimes"/> gets one entry per
        /// character (when it appears over the speaker's head), sounding or not.
        /// </summary>
        public static List<LetterEvent> Schedule(string text, VoiceProfile v, uint seed, out double[] revealTimes)
        {
            text = text ?? "";
            v = v ?? new VoiceProfile();
            double slot = SlotSeconds(v);
            int[] scale = v.ScaleSteps();
            double octave = Math.Pow(2, v.Octave - 4);
            var r = new XorShift32(seed);

            revealTimes = new double[text.Length];
            var events = new List<LetterEvent>(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                double start = LeadIn + i * slot;
                revealTimes[i] = start;
                string sample = SampleFor(text[i]);
                if (sample == null)
                    continue;

                double rate;
                bool question = IsQuestion(text, i);
                if (scale == null)
                {
                    rate = 2 * (1 + r.NextDouble() * v.Variance);
                    if (question) rate += QuestionLiftMonotone;
                }
                else
                {
                    int step = Math.Min((int)Math.Floor(r.NextDouble() * (v.NoteVar + 1)), scale.Length - 1);
                    int semi = v.Root + scale[step];
                    if (question) semi += QuestionLiftSemitones;
                    rate = Math.Pow(2, semi / 12.0);
                }
                rate *= octave;

                events.Add(new LetterEvent { CharIndex = i, Sample = sample, Start = start, Rate = (float)rate });
            }
            return events;
        }

        /// <summary>Musical voices lift a fifth near a '?' (×1.5, half an octave's rise in frequency). Was an octave.</summary>
        public const int QuestionLiftSemitones = 7;

        /// <summary>Monotone voices add this to the rate (about 2 rising to 2.25) near a '?'. Was 0.5.</summary>
        public const double QuestionLiftMonotone = 0.25;

        /// <summary>The sample a character plays: a-z (either case) and 0-9; null for everything else.</summary>
        public static string SampleFor(char c)
        {
            if (c >= 'a' && c <= 'z' || c >= '0' && c <= '9') return c.ToString();
            if (c >= 'A' && c <= 'Z') return char.ToLowerInvariant(c).ToString();
            return null;
        }

        /// <summary>
        /// Whether the letter at <paramref name="i"/> ends a question: a '?' within the next five characters,
        /// looking past spaces and , : ; " ' but stopping at '.' or '!'. Questions are lifted in pitch.
        /// </summary>
        public static bool IsQuestion(string text, int i)
        {
            int end = Math.Min(text.Length, i + 5);
            for (int k = i; k < end; k++)
            {
                char ch = text[k];
                if (ch == ' ' || ch == ',' || ch == ':' || ch == ';' || ch == '"' || ch == '\'') continue;
                if (ch == '?') return true;
                if (ch == '.' || ch == '!') return false;
            }
            return false;
        }
    }
}
