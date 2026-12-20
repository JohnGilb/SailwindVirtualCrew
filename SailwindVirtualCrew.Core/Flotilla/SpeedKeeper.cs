using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// How much the sails must drive for a speed (docs/Flotilla.md, Follow me). What the water takes from her is known
    /// (the game's drag, as <see cref="ShipModel"/>); what a unit of the sail planner's drive gives her is learned from how
    /// she goes. Halving 4 m/s takes a sixth of the drive, so it has to be worked out.
    /// </summary>
    public sealed class SpeedKeeper
    {
        /// <summary>A speed is closed over about this long: sails take that to set or take in.</summary>
        public const float Seconds = 40f;
        private const float LeastSpeed = 1f, LeastPush = 0.004f, MostGain = 0.04f;

        private readonly float _body, _hull, _fixed;
        private double _each;

        /// <param name="body">The rigidbody's own drag.</param>
        /// <param name="hull">The game's HullDrag, times 2 + v²; 0 for a hull without it.</param>
        /// <param name="plain">The drag of a hull without HullDrag, the same at any speed.</param>
        public SpeedKeeper(float body, float hull, float plain)
        {
            _body = body;
            _hull = hull;
            _fixed = plain;
        }

        public bool Known => _each > 0;

        /// <summary>The water's deceleration at this speed (m/s²).</summary>
        public float Drag(float speed) => speed * (_body + (_hull > 0f ? _hull * (2f + speed * speed) : _fixed));

        /// <summary>What she does under this drive.</summary>
        /// <param name="helped">The quiet help's own push ahead (m/s²).</param>
        public void Learn(double drive, float speed, float acceleration, float helped)
        {
            float push = Drag(speed) + acceleration - helped;
            if (drive <= 0 || speed < LeastSpeed || push < LeastPush)
                return;
            double each = push / drive;
            _each = _each > 0 ? _each + (Math.Max(_each / 3, Math.Min(_each * 3, each)) - _each) * 0.4 : each;
        }

        /// <summary>The drive that brings her from one speed to another and holds it; null: not known yet.</summary>
        public double? DriveFor(float wanted, float speed)
        {
            if (!Known)
                return null;
            float gain = Math.Max(-MostGain, Math.Min(MostGain, (wanted - speed) / Seconds));
            return Math.Max(0f, Drag(wanted) + gain) / _each;
        }
    }
}
