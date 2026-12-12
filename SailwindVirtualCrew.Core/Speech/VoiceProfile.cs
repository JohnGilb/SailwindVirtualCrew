using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// How one crewman sounds when they speak (Animalese letter samples, docs/AnimaleseIntegration.md): which
    /// sample set, the pitch (octave + root note), the scale notes are drawn from, the speed and how much it wobbles.
    /// Rolled once per crewman by <see cref="VoiceRoll"/> and saved with them.
    /// </summary>
    public sealed class VoiceProfile
    {
        /// <summary>The sample sets in Pinguis' Animalese Voices pack.</summary>
        public static readonly string[] Voices = { "light", "deep", "robot", "squeaky", "tired" };

        /// <summary>Scale name → semitone steps from the root. "monotone" has none: pitch comes from the variance.</summary>
        public static readonly IReadOnlyDictionary<string, int[]> Scales = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "monotone",       null },
            { "major",          new[] { 0, 2, 4, 5, 7, 9, 11, 12 } },
            { "pentatonic",     new[] { 0, 2, 4, 7, 9, 12 } },
            { "blues",          new[] { 0, 3, 5, 6, 7, 10, 12 } },
            { "dorian",         new[] { 0, 2, 3, 5, 6, 7, 9, 10, 12 } },
            { "harmonic minor", new[] { 0, 2, 3, 5, 7, 8, 11, 12 } },
        };

        public static readonly string[] NoteNames = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

        public const string DefaultVoice = "light";
        public const string DefaultScale = "major";
        public const int DefaultDelay = 3;
        public const float DefaultVariance = 0.08f;
        public const int DefaultNoteVar = 3;

        /// <summary>Sample set, one of <see cref="Voices"/>.</summary>
        public string Voice = DefaultVoice;
        /// <summary>Octave; 4 plays the samples as recorded (with root C), each step up or down doubles or halves.</summary>
        public int Octave = 4;
        /// <summary>Root note, 0 (C) to 11 (B).</summary>
        public int Root;
        /// <summary>Scale name, a key of <see cref="Scales"/>.</summary>
        public string Scale = DefaultScale;
        /// <summary>Frames (at 60 per second) between letters, less one: 3 means a letter every 4/60 s (67 ms).</summary>
        public int Delay = DefaultDelay;
        /// <summary>Monotone only: how far each letter's speed may rise above 2x.</summary>
        public float Variance = DefaultVariance;
        /// <summary>Musical only: how many scale steps above the root a letter may land on.</summary>
        public int NoteVar = DefaultNoteVar;
        /// <summary>Set once a player has edited the voice by hand, so changing their sex no longer re-rolls it.</summary>
        public bool Custom;

        /// <summary>Pitch as semitones above C0 (octave * 12 + root).</summary>
        public int Semitone => Octave * 12 + Root;

        /// <summary>"Light, C4, major" for UI and logs.</summary>
        public string Describe() => $"{Voice}, {NoteNames[((Root % 12) + 12) % 12]}{Octave}, {Scale}";

        public VoiceProfile Clone() => (VoiceProfile)MemberwiseClone();

        /// <summary>The steps of <see cref="Scale"/>, or null for monotone (and for an unknown name).</summary>
        public int[] ScaleSteps() => Scale != null && Scales.TryGetValue(Scale, out var steps) ? steps : null;

        /// <summary>Repairs out-of-range values (hand-edited saves); returns this.</summary>
        public VoiceProfile Normalize()
        {
            if (Array.IndexOf(Voices, Voice) < 0) Voice = DefaultVoice;
            if (Scale == null || !Scales.ContainsKey(Scale)) Scale = DefaultScale;
            Octave = Clamp(Octave, 1, 7);
            Root = Clamp(Root, 0, 11);
            Delay = Clamp(Delay, 0, 30);
            NoteVar = Clamp(NoteVar, 0, 12);
            if (float.IsNaN(Variance) || Variance < 0f) Variance = 0f;
            if (Variance > 2f) Variance = 2f;
            return this;
        }

        private static int Clamp(int v, int lo, int hi) => v < lo ? lo : v > hi ? hi : v;
    }

    /// <summary>
    /// Every crewman's starting voice: the chosen defaults (light, major, 67 ms, variance 0.08, note variance 3)
    /// with a pitch rolled from their id, from a range by sex. The same id always rolls the same pitch, so a recruit
    /// who has never been saved already has the voice they will keep once hired.
    /// </summary>
    public static class VoiceRoll
    {
        /// <summary>Male range: octave 3 C .. octave 4 F, as semitones above C0.</summary>
        public const int MaleLow = 3 * 12 + 0, MaleHigh = 4 * 12 + 5;
        /// <summary>Female range: octave 4 C .. octave 5 A.</summary>
        public const int FemaleLow = 4 * 12 + 0, FemaleHigh = 5 * 12 + 9;

        public static VoiceProfile Roll(string crewmanId, bool female)
        {
            var v = new VoiceProfile();
            SetPitch(v, RollSemitone(crewmanId, female));
            return v;
        }

        /// <summary>The rolled pitch alone, semitones above C0 (same seed as the mockup: id + "/av-pitch").</summary>
        public static int RollSemitone(string crewmanId, bool female)
        {
            int lo = female ? FemaleLow : MaleLow, hi = female ? FemaleHigh : MaleHigh;
            var r = new XorShift32(StableHash.Fnv1a((crewmanId ?? "") + "/av-pitch"));
            return lo + (int)Math.Floor(r.NextDouble() * (hi - lo + 1));
        }

        public static void SetPitch(VoiceProfile v, int semitone)
        {
            v.Octave = semitone / 12;
            v.Root = semitone % 12;
        }

        /// <summary>The crewman's voice, rolled now if they have none yet.</summary>
        public static VoiceProfile Ensure(Crewman crewman, bool female)
        {
            if (crewman.Voice == null)
                crewman.SetVoice(Roll(crewman.Id, female));
            return crewman.Voice;
        }

        /// <summary>
        /// After a crewman's sex changes (appearance editor): re-roll the pitch into the new range, unless the voice
        /// was edited by hand. Everything but the pitch is kept.
        /// </summary>
        public static void SexChanged(Crewman crewman, bool female)
        {
            var v = crewman.Voice;
            if (v == null) { crewman.SetVoice(Roll(crewman.Id, female)); return; }
            if (v.Custom) return;
            var updated = v.Clone();
            SetPitch(updated, RollSemitone(crewman.Id, female));
            crewman.SetVoice(updated);
        }
    }
}
