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

        /// <summary>
        /// She is in a shipyard, which casts off her lines and moves her: she hasn't left, and once out of it she has the usual
        /// time to make fast again.
        /// </summary>
        public void InShipyard() => _loose = false;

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

    /// <summary>
    /// Whether a ship bound for her place by a berthed flagship is getting there. She steers straight for it, and with shoals
    /// between she may sail round them for good.
    /// </summary>
    public sealed class NearingWatch
    {
        /// <summary>No nearer than ever by so much (metres) in this long (seconds), she gets no nearer.</summary>
        public const float Nearer = 40f, Seconds = 300f;

        private float _least = float.MaxValue, _since;

        /// <summary>She is as near as she gets. It stands until <see cref="Forget"/>.</summary>
        public bool Over { get; private set; }

        public void Forget()
        {
            _least = float.MaxValue;
            Over = false;
        }

        /// <param name="off">Metres to her place.</param>
        public void Update(float off, float now)
        {
            if (off < _least - Nearer)
            {
                _least = off;
                _since = now;
            }
            else if (now - _since >= Seconds)
                Over = true;
        }
    }

    /// <summary>Two ships can't lie in the same berth.</summary>
    public static class BerthRules
    {
        /// <summary>
        /// Lying to this near the flagship (metres), a ship following her in is there; and the furthest off she may count as there
        /// when she can get no nearer by following, which is as far as she looks for a way in from sea.
        /// </summary>
        public const float ThereWithin = 500f, ThereAtMost = 1500f;

        /// <summary>
        /// A ship lying to with her sails in may look for a berth by any means, and anchor where she is if there is none.
        /// </summary>
        /// <param name="off">Metres to the flagship.</param>
        /// <param name="flagshipMoored">The flagship is made fast: she won't move on, so waiting for her is no use.</param>
        /// <param name="nearest">She lies where following has taken her, and will take her no nearer.</param>
        public static bool LiesThere(float off, bool flagshipMoored, bool nearest) =>
            off < ThereWithin || flagshipMoored && nearest && off < ThereAtMost;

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
