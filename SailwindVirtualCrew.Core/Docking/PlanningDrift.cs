using System;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>
    /// Where she will be once the crew have worked out a way in: she sails on meanwhile, and with time sped up that is
    /// hundreds of metres. She comes round to the heading ordered on her turning circle, then stands on.
    /// </summary>
    public static class PlanningDrift
    {
        private const float Step = 4f;
        /// <summary>She is taken no further than where her hull is this clear.</summary>
        private const float Clear = 5f;

        /// <summary>
        /// Moves her place and heading (degrees) on by this many metres. <paramref name="clearance"/> gives the hull's clearance
        /// at x, z and a heading in radians (<see cref="DockingHarbour.HullClearance"/>); null: open water.
        /// </summary>
        public static void Ahead(ref float x, ref float z, ref float heading, float ordered, float metres, float radius,
            Func<float, float, float, float> clearance = null)
        {
            float perMetre = (float)(180 / Math.PI) / Math.Max(1f, radius);
            while (metres > 0.01f)
            {
                float step = Math.Min(Step, metres), most = perMetre * step;
                float turn = Math.Max(-most, Math.Min(most, DockingHelm.Delta(heading, ordered)));
                float mid = (float)((heading + turn / 2f) * Math.PI / 180);
                float nx = x + (float)Math.Sin(mid) * step, nz = z + (float)Math.Cos(mid) * step, nh = heading + turn;
                if (clearance != null && clearance(nx, nz, (float)(nh * Math.PI / 180)) < Clear) return;
                x = nx;
                z = nz;
                heading = (nh % 360f + 360f) % 360f;
                metres -= step;
            }
        }
    }
}
