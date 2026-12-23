using System;
using SailwindVirtualCrew.Core.Docking;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// A frozen ship among the quays (docs/Flotilla.md, Docking on rails): no wind or water moves her, so she is carried along the
    /// very way she would have been sailed or crept. The helms are stepped with her all the while, so that she can be let go at any
    /// moment and go on from there.
    /// </summary>
    public sealed class HarbourRails
    {
        /// <summary>No step longer than this (seconds).</summary>
        public const float LongestStep = 0.25f;
        /// <summary>Degrees a second: enough for the tightest bend of a route.</summary>
        private const float TurnRate = 10f;
        /// <summary>However far off the route she was when she was frozen, she is back on it in about so long.</summary>
        private const float BackSeconds = 20f;
        private const float GatherSeconds = 25f, CoastSeconds = 15f;
        /// <summary>Her heading is that of the route from so far astern of her to so far ahead (metres).</summary>
        private const float Astern = 4f, Ahead = 8f;

        private readonly DockingHelm _helm;
        private float _at, _offX, _offZ;

        /// <param name="helm">Stepped at least once where she is now.</param>
        public HarbourRails(DockingHelm helm, float x, float z)
        {
            _helm = helm;
            _at = helm.Total - helm.Remaining;
            helm.PointAt(_at, out float onX, out float onZ);
            _offX = x - onX;
            _offZ = z - onZ;
        }

        public DockingHelm Helm => _helm;

        /// <summary>One step along the route.</summary>
        /// <param name="wanted">The speed she would come to (m/s).</param>
        /// <param name="most">The fastest she may go here; infinite: no limit.</param>
        /// <param name="speed">Her speed along the route, followed on.</param>
        public CreepPoint Step(float dt, float heading, float wanted, float most, ref float speed)
        {
            wanted = Math.Max(AssistRules.Speed, wanted);
            float next = speed + (wanted - speed) * (1f - (float)Math.Exp(-dt / (wanted < speed ? CoastSeconds : GatherSeconds)));
            // The help sees to the first knot.
            if (next < AssistRules.Speed)
                next = Math.Min(AssistRules.Speed, Math.Max(next, speed + AssistRules.HarbourPace * dt));
            speed = Math.Min(next, Math.Max(AssistRules.Speed, most));
            _at = Math.Min(_helm.Total, _at + speed * dt);

            float off = (float)Math.Sqrt(_offX * _offX + _offZ * _offZ);
            if (off > 0f)
            {
                float left = Math.Max(0f, off - Math.Max(AssistRules.Speed, off / BackSeconds) * dt) / off;
                _offX *= left;
                _offZ *= left;
            }
            _helm.PointAt(_at, out float x, out float z);
            _helm.PointAt(_at - Astern, out float x0, out float z0);
            _helm.PointAt(_at + Ahead, out float x1, out float z1);
            float turn = RemoteCourse.Delta(heading, SeaRules.Bearing(x1 - x0, z1 - z0)), turned = TurnRate * dt;
            return new CreepPoint
            {
                X = x + _offX, Z = z + _offZ,
                Heading = RemoteCourse.Compass(heading + Math.Max(-turned, Math.Min(turned, turn))),
            };
        }

        /// <summary>One step of what the help is to do (creeping, shoving off, sliding in), done to the letter.</summary>
        /// <param name="speedX">Her speed over the ground, followed on: it eases as the push does.</param>
        public static CreepPoint Push(float dt, CreepPoint from, CreepWish wish, ref float speedX, ref float speedZ)
        {
            float dx = wish.SpeedX - speedX, dz = wish.SpeedZ - speedZ, change = (float)Math.Sqrt(dx * dx + dz * dz), may = AssistRules.HarbourPace * dt;
            float share = change <= may ? 1f : may / change;
            speedX += dx * share;
            speedZ += dz * share;
            from.X += speedX * dt;
            from.Z += speedZ * dt;
            from.Heading = RemoteCourse.Compass(from.Heading + AssistRules.TurnWanted(RemoteCourse.Delta(from.Heading, wish.Heading)) * dt);
            return from;
        }
    }
}
