using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A ship as the flotilla's rules see her: metres east (X) and north (Z) of a fixed place, m/s, compass degrees.</summary>
    public struct SeaShip
    {
        public float X, Z, VelocityX, VelocityZ, Heading, HalfLength;
        /// <summary>The flagship or another of the Captain's ships: company, so nearness on the same course is no danger.</summary>
        public bool Mate;
        /// <summary>It is for the other to give way: this ship acts only at the last.</summary>
        public bool GivesWay;

        public float Speed => (float)Math.Sqrt(VelocityX * VelocityX + VelocityZ * VelocityZ);
    }

    /// <summary>Keeping clear of ships and shallow water (docs/Flotilla.md, Safety): one fan of headings for both.</summary>
    public static class SeaRules
    {
        /// <summary>Metres of water between two hulls that she acts to keep. Acting at this keeps the 40 m promised.</summary>
        public const float ActUnder = 60f;
        /// <summary>How far ahead she looks for another ship, seconds: any, one in company on the same course, and one who should give way.</summary>
        public const float Horizon = 60f, InLineHorizon = 20f, LastMoment = 15f;
        private const float InLine = 60f, Fan = 10f;
        private const float OtherSide = 30f, AcrossWind = 20f, AheadOfHer = 20f;

        /// <summary>Metres of water between the hulls at the closest, within <paramref name="seconds"/>, if she steers so.</summary>
        public static float Closest(SeaShip me, float heading, float speed, SeaShip other, float seconds)
        {
            float rx = other.X - me.X, rz = other.Z - me.Z;
            float wx = other.VelocityX - Sin(heading) * speed, wz = other.VelocityZ - Cos(heading) * speed;
            float w = wx * wx + wz * wz, t = w < 1e-6f ? 0f : Math.Max(0f, Math.Min(seconds, -(rx * wx + rz * wz) / w));
            return Far(rx + wx * t, rz + wz * t) - me.HalfLength - other.HalfLength;
        }

        /// <summary>Metres of water between two hulls, end to end at the worst.</summary>
        public static float Between(SeaShip a, SeaShip b) => Far(a.X - b.X, a.Z - b.Z) - a.HalfLength - b.HalfLength;

        /// <summary>How wrong a heading is: 0 when it is clear. Metres of clear run short of <paramref name="look"/>, and of room short of what is kept.</summary>
        /// <param name="clearRun">Metres she can go on a heading before shoal water or something solid; null: no land near.</param>
        public static float Fault(SeaShip me, float heading, IList<SeaShip> others, Func<float, float> clearRun, float look)
        {
            float fault = clearRun == null ? 0f : Math.Max(0f, look - clearRun(heading));
            foreach (var o in others)
            {
                float need = Math.Min(ActUnder, Between(me, o) - 0.5f), pass = Pass(me, heading, o);
                if (pass < need)
                    fault += 10f * (need - pass);
            }
            return fault;
        }

        /// <summary>The heading to steer for the one wanted: itself when clear, else the clear one that costs least, else the least bad.</summary>
        /// <param name="limit">The closest she sails to the true wind.</param>
        /// <param name="lastSide">1 right, -1 left, 0: she wasn't avoiding anything.</param>
        public static float Choose(SeaShip me, float wanted, IList<SeaShip> others, float windFrom, float limit,
            Func<float, float> clearRun, float look, ref int lastSide, out bool clear)
        {
            clear = Fault(me, wanted, others, clearRun, look) <= 0f;
            if (clear)
            {
                lastSide = 0;
                return wanted;
            }
            float best = wanted, bestCost = float.MaxValue, onWind = RemoteCourse.Delta(me.Heading, windFrom);
            int side = 0;
            for (int i = 0; i <= 36; i++)
            {
                int s = i % 2 == 1 ? 1 : -1;
                float off = (i + 1) / 2 * Fan, heading = RemoteCourse.Compass(wanted + s * off);
                float angle = RemoteCourse.Delta(heading, windFrom);
                // The caller gives a heading she can sail; the others must be.
                if (i > 0 && Math.Abs(angle) < limit)
                    continue;
                float fault = Fault(me, heading, others, clearRun, look);
                float cost = off + (lastSide != 0 && s != lastSide ? OtherSide : 0f) + (angle * onWind < 0f ? AcrossWind : 0f);
                foreach (var o in others)
                    if (o.Speed > 0.5f && CrossesAhead(me, heading, o) && Pass(me, heading, o) < 2f * ActUnder)
                        cost += AheadOfHer;
                if (fault > 0f)
                    cost += 10000f + fault * 10f;
                if (cost >= bestCost)
                    continue;
                bestCost = cost;
                best = heading;
                side = s;
                clear = fault <= 0f;
            }
            lastSide = side;
            return best;
        }

        private static float Pass(SeaShip me, float heading, SeaShip o)
        {
            bool inLine = o.Mate && Math.Abs(RemoteCourse.Delta(me.Heading, o.Heading)) < InLine;
            return Closest(me, heading, Math.Max(1f, me.Speed), o, o.GivesWay ? LastMoment : inLine ? InLineHorizon : Horizon);
        }

        private static bool CrossesAhead(SeaShip me, float heading, SeaShip o)
        {
            float dx = me.X - o.X, dz = me.Z - o.Z, sin = Sin(o.Heading), cos = Cos(o.Heading);
            float side = dx * cos - dz * sin, ahead = dx * sin + dz * cos;
            float across = Sin(heading) * cos - Cos(heading) * sin;
            return ahead > 0f && side * across < 0f;
        }

        /// <summary>Metres of water she must have under the sea's level: her draught, and something for the waves.</summary>
        public static float WaterNeeded(float draught, float wind) => draught + Math.Max(1f, 0.3f + 0.1f * wind);

        public static float Bearing(float x, float z) => RemoteCourse.Compass((float)(Math.Atan2(x, z) * 180 / Math.PI));
        public static float Far(float x, float z) => (float)Math.Sqrt(x * x + z * z);
        internal static float Sin(float degrees) => (float)Math.Sin(degrees * Math.PI / 180);
        internal static float Cos(float degrees) => (float)Math.Cos(degrees * Math.PI / 180);
    }
}
