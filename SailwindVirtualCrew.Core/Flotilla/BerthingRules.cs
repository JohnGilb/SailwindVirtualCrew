using System;
using SailwindVirtualCrew.Core.Docking;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Whether the flagship lies in a berth, or is on her way into one, so that the ships following her go alongside too, and
    /// whether she has left it, so that they cast off (docs/Flotilla.md, Follow me). Between the two they go on as they are:
    /// lines are shifted, and a Captain who takes the wheel close in mostly means to dock by hand. Metres and seconds.
    /// </summary>
    public sealed class FlagshipBerth
    {
        /// <summary>Cast off, she has left when this far from where she lay, or after so long if her crew aren't putting her to sea.</summary>
        public const float LeftMetres = 50f, LeftSeconds = 30f;
        /// <summary>A docking broken off before any line was ashore is given up after this.</summary>
        public const float GivenUpMetres = 250f, GivenUpSeconds = 180f;

        // A game loaded, or another flagship: as if she had just cast off.
        private bool _wasMoored = true, _loose;
        private float _since, _x, _z;

        /// <summary>She is made fast, or being sailed in to a berth.</summary>
        public bool Joins { get; private set; }
        /// <summary>She is gone from it.</summary>
        public bool Left { get; private set; }

        /// <param name="docking">Her crew have a way in, and are sailing it.</param>
        /// <param name="puttingToSea">Her crew are taking her out: they may be slow about it, and need the room.</param>
        public void Update(float now, bool docking, bool moored, bool puttingToSea, float x, float z)
        {
            Joins = docking || moored;
            if (Joins)
            {
                _wasMoored = moored || _wasMoored && !Left && !_loose;
                _loose = Left = false;
                return;
            }
            if (Left)
                return;
            if (!_loose)
            {
                _loose = true;
                _since = now;
                _x = x;
                _z = z;
            }
            float gone = SeaRules.Far(x - _x, z - _z), passed = now - _since;
            Left = _wasMoored ? gone >= LeftMetres || passed >= LeftSeconds && !puttingToSea : gone >= GivenUpMetres || passed >= GivenUpSeconds;
        }
    }

    /// <summary>Two ships can't lie in the same berth.</summary>
    public static class BerthRules
    {
        /// <summary>The hulls would overlap, or come nearer than <paramref name="room"/> metres.</summary>
        public static bool Clash(MooredVessel a, MooredVessel b, float room)
        {
            return !Apart(a, b, a.Heading, room) && !Apart(a, b, a.Heading + 90f, room) && !Apart(a, b, b.Heading, room) && !Apart(a, b, b.Heading + 90f, room);
        }

        // There is a gap between them, looked at along that heading.
        private static bool Apart(MooredVessel a, MooredVessel b, float along, float room)
        {
            float gap = Math.Abs((b.X - a.X) * SeaRules.Sin(along) + (b.Z - a.Z) * SeaRules.Cos(along));
            return gap >= Reach(a, along) + Reach(b, along) + room;
        }

        private static float Reach(MooredVessel v, float along) =>
            v.HalfLength * Math.Abs(SeaRules.Cos(along - v.Heading)) + v.HalfWidth * Math.Abs(SeaRules.Sin(along - v.Heading));
    }
}
