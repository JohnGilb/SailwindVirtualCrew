using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Mixes a line's scheduled letter samples into one mono buffer and levels it, the way the chatter mockup does:
    /// each letter resampled at its rate (linear interpolation) at gain 0.5 and added at its start; then the
    /// sounding parts brought to an RMS of 0.2 with a tanh soft clip, and short fades at both ends. Without the
    /// levelling the pack plays about 13 dB quieter than other game sounds. Pure arithmetic, so it is unit-tested;
    /// the plugin only copies the result into an AudioClip.
    /// </summary>
    public static class AnimaleseMixer
    {
        public const float TargetRms = 0.2f;
        /// <summary>Silence kept after the last letter ends, seconds.</summary>
        public const double Tail = 0.05;
        /// <summary>Fade in and out at the buffer's ends, seconds.</summary>
        public const double EdgeFade = 0.004;
        private const float Silent = 1e-4f;

        /// <summary>
        /// The mixed, levelled line. <paramref name="sample"/> gives a letter's samples (mono, at
        /// <paramref name="sampleRate"/>) or null when the set lacks it (that letter stays silent).
        /// </summary>
        public static float[] Mix(IReadOnlyList<LetterEvent> letters, Func<string, float[]> sample, int sampleRate, bool level = true)
        {
            if (letters == null || letters.Count == 0 || sampleRate <= 0)
                return new float[0];

            double end = 0;
            foreach (var e in letters)
            {
                var s = sample(e.Sample);
                if (s != null && e.Rate > 0)
                    end = Math.Max(end, e.Start + s.Length / (double)sampleRate / e.Rate);
            }
            if (end <= 0)
                return new float[0];

            var output = new float[(int)Math.Ceiling((end + Tail) * sampleRate)];
            foreach (var e in letters)
            {
                var s = sample(e.Sample);
                if (s == null || s.Length < 2 || e.Rate <= 0)
                    continue;
                int at = (int)Math.Round(e.Start * sampleRate);
                double rate = e.Rate;
                int count = (int)((s.Length - 1) / rate);
                for (int n = 0; n < count; n++)
                {
                    int o = at + n;
                    if (o >= output.Length) break;
                    double pos = n * rate;
                    int i = (int)pos;
                    float frac = (float)(pos - i);
                    output[o] += (s[i] + (s[i + 1] - s[i]) * frac) * AnimaleseScheduler.LetterGain;
                }
            }

            if (level)
                Level(output);
            Fade(output, (int)(EdgeFade * sampleRate));
            return output;
        }

        /// <summary>Brings the sounding parts to <see cref="TargetRms"/> and soft-clips, in place.</summary>
        public static void Level(float[] buffer)
        {
            double sumSquares = 0;
            int count = 0;
            foreach (float x in buffer)
                if (Math.Abs(x) > Silent)
                {
                    sumSquares += x * x;
                    count++;
                }
            if (count == 0)
                return;
            double gain = TargetRms / Math.Sqrt(sumSquares / count);
            for (int i = 0; i < buffer.Length; i++)
                buffer[i] = (float)(Math.Tanh(buffer[i] * gain * 1.1) / 1.1 * 0.9);
        }

        /// <summary>Linear fade over the first and last <paramref name="samples"/> samples, in place.</summary>
        public static void Fade(float[] buffer, int samples)
        {
            samples = Math.Min(samples, buffer.Length / 2);
            for (int i = 0; i < samples; i++)
            {
                float g = i / (float)samples;
                buffer[i] *= g;
                buffer[buffer.Length - 1 - i] *= g;
            }
        }

        /// <summary>Peak and RMS of a buffer, for logs and tests.</summary>
        public static void Measure(float[] buffer, out float peak, out float rms)
        {
            peak = 0;
            double ss = 0;
            foreach (float x in buffer)
            {
                peak = Math.Max(peak, Math.Abs(x));
                ss += x * x;
            }
            rms = buffer.Length == 0 ? 0 : (float)Math.Sqrt(ss / buffer.Length);
        }
    }
}
