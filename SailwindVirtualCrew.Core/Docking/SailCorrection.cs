using System;
using System.Globalization;
using System.Text;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>
    /// How the sails' real push compares with the formula's, by where the apparent wind comes from (both tacks alike). Wind
    /// angles not sailed yet go by the nearest that were.
    /// </summary>
    public sealed class SailCorrection
    {
        private const int Bins = 12;
        private const float Width = 180f / Bins;
        /// <summary>Each look counts this much against what was seen before, and a push may be out by no more than these.</summary>
        private const float Newest = 0.05f, Least = 0.3f, Most = 3f;
        /// <summary>Looks before a wind angle counts as sailed.</summary>
        private const int Enough = 5;

        private readonly float[] _ahead = new float[Bins], _aside = new float[Bins];
        private readonly int[] _looks = new int[Bins];

        public void Forget() => Array.Clear(_looks, 0, Bins);

        public bool Any => Array.Exists(_looks, n => n >= Enough);

        /// <summary>One look: the wind over the deck, and the newtons the sails pushed ahead and to starboard in it.</summary>
        public void See(SailPush formula, float angle, float wind, float ahead, float aside)
        {
            formula.At(angle, wind, out float f, out float s, out _);
            if (f < 1f) return;
            int b = Bin(angle);
            float a = Within(ahead / f), side = Math.Abs(s) < 0.2f * f ? a : Within(aside / s);
            float share = Math.Max(Newest, 1f / ++_looks[b]);
            _ahead[b] += (a - _ahead[b]) * share;
            _aside[b] += (side - _aside[b]) * share;
        }

        /// <summary>Corrects the formula's push by what was seen; leaves it alone when nothing was.</summary>
        public void Apply(SailPush push)
        {
            if (!Any) return;
            for (int i = 0; i < SailPush.Count; i++)
            {
                // Between the middles of two bins, a share of each.
                float angle = i * SailPush.Step, at = Math.Min(angle, 360f - angle) / Width - 0.5f;
                int low = Math.Max(0, Math.Min(Bins - 1, (int)Math.Floor(at))), high = Math.Min(Bins - 1, low + 1);
                float k = Math.Max(0f, Math.Min(1f, at - low));
                int a = Nearest(low), b = Nearest(high);
                float aside = _aside[a] + (_aside[b] - _aside[a]) * k;
                float ahead = _ahead[a] + (_ahead[b] - _ahead[a]) * k;
                push.Forward[i] *= ahead;
                push.Lean[i] *= ahead;
                push.Side[i] *= aside;
                push.Turn[i] *= aside;
                push.Heel[i] *= aside;
            }
        }

        public string Describe()
        {
            var text = new StringBuilder();
            for (int b = 0; b < Bins; b++)
                if (_looks[b] >= Enough)
                    text.Append(text.Length == 0 ? "" : ", ").Append((b + 0.5f) * Width).Append(" deg x")
                        .Append(_ahead[b].ToString("0.00", CultureInfo.InvariantCulture)).Append('/').Append(_aside[b].ToString("0.00", CultureInfo.InvariantCulture));
            return text.Length == 0 ? "nothing seen yet" : text.ToString();
        }

        private static int Bin(float angle)
        {
            float off = Math.Abs(angle) % 360f;
            if (off > 180f) off = 360f - off;
            return Math.Min(Bins - 1, (int)(off / Width));
        }

        private int Nearest(int bin)
        {
            for (int d = 0; d < Bins; d++)
            {
                if (bin - d >= 0 && _looks[bin - d] >= Enough) return bin - d;
                if (bin + d < Bins && _looks[bin + d] >= Enough) return bin + d;
            }
            return bin;
        }

        private static float Within(float ratio) => Math.Max(Least, Math.Min(Most, ratio));
    }
}
