using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// A push that eases in until a speed or turn is reached, and out again (docs/Flotilla.md, The quiet help). Speeds and
    /// pushes share a unit (m/s and m/s², or degrees).
    /// </summary>
    public sealed class AssistDrive
    {
        private readonly float _gain, _hold, _max;
        private readonly bool _floor;
        private float _built;

        /// <param name="gain">How fast the push builds for each unit short.</param>
        /// <param name="hold">The push at once for each unit short.</param>
        /// <param name="floor">It only ever pushes ahead: nothing is added to, or taken from, one already doing better.</param>
        public AssistDrive(float gain, float hold, float max, bool floor = false)
        {
            _gain = gain;
            _hold = hold;
            _max = max;
            _floor = floor;
        }

        public float Push { get; private set; }

        public float Step(float want, float have, float dt)
        {
            float low = _floor ? 0f : -_max, error = want - have;
            _built = Clamp(_built + error * _gain * dt, low);
            return Push = Clamp(_built + error * _hold, low);
        }

        public void Reset() => _built = Push = 0f;

        private float Clamp(float v, float low) => v < low ? low : v > _max ? _max : v;
    }

    /// <summary>
    /// How much a remote vessel is helped: 1 knot and 5° a second with no sail, and never past 30° of heel. All of it as
    /// accelerations, so nothing jumps.
    /// </summary>
    public static class AssistRules
    {
        /// <summary>1 knot, in m/s.</summary>
        public const float Speed = 0.514f;
        /// <summary>
        /// 3 knots, in m/s: a ship that can only creep in or out goes bow first along her way at this. Sideways and astern, near
        /// the quay, she keeps to <see cref="Speed"/>; the push among the quays can't hold more than that beam-on.
        /// </summary>
        public const float CreepSpeed = 1.543f;
        /// <summary>
        /// The push that moves her among the quays, by which 1 knot is what she makes in any direction. Sideways the water holds a
        /// hull back by about 3 m/s² for each m/s, so 1 knot takes 1.5, and the wind comes on top.
        /// </summary>
        /// <remarks>It has to be given her speed as it is now (<see cref="HarbourSmoothing"/>): by one averaged over seconds it rocks her, ever harder.</remarks>
        public static AssistDrive InHarbour() => new AssistDrive(2f, 4f, 2.5f);
        /// <summary>Seconds her speed is averaged over for that push: enough for the jolts, no more.</summary>
        public const float HarbourSmoothing = 0.2f;
        /// <summary>How fast the speed it is asked for may change (m/s²), so that she starts without a lurch.</summary>
        public const float HarbourPace = 0.25f;
        /// <summary>Degrees a second.</summary>
        public const float TurnRate = 5f;
        /// <summary>The turn is helped in full below the first speed (m/s), and not at all above the second: a ship sailing well turns by her rudder.</summary>
        public const float FullTurnHelpSpeed = 1.5f, NoTurnHelpSpeed = 2f;

        /// <summary>
        /// Past the first the heel is resisted, more the further she goes; she is never let roll past the second, at all times
        /// (docs/Flotilla.md, Heel): her sails are set for drive alone, and this is what keeps her up.
        /// </summary>
        public const float HeelResistedFrom = 25f, HeelClamp = 30f;

        // Degrees a second, squared, for each degree past HeelResistedFrom, and for each degree a second of outward roll.
        private const float HeelStiffness = 30f, HeelDamping = 6f;

        /// <summary>How much of the turning help she gets at this speed, 0-1.</summary>
        public static float TurnHelp(float speed)
        {
            float s = (NoTurnHelpSpeed - Math.Abs(speed)) / (NoTurnHelpSpeed - FullTurnHelpSpeed);
            return s < 0f ? 0f : s > 1f ? 1f : s;
        }

        /// <summary>The turn wanted for a heading this far off (degrees, positive to starboard), easing off as she comes to it.</summary>
        public static float TurnWanted(float headingError) => Limit(headingError * 0.25f, TurnRate);

        /// <summary>The speed toward a place this far off (metres): 1 knot at most, easing off on the way in.</summary>
        public static float SpeedToward(float metres) => Limit(metres * 0.05f, Speed);

        /// <summary>Roll acceleration (degrees a second, squared) against <paramref name="heel"/>: 0 until she heels far.</summary>
        public static float Righting(float heel, float rollRate)
        {
            float over = Math.Abs(heel) - HeelResistedFrom;
            if (over <= 0f)
                return 0f;
            int side = Math.Sign(heel);
            return -side * (over * HeelStiffness + Math.Max(0f, rollRate * side) * HeelDamping);
        }

        /// <summary>The roll rate she may have at this heel: at the clamp, none outward.</summary>
        public static float RollAllowed(float heel, float rollRate) =>
            Math.Abs(heel) >= HeelClamp && rollRate * Math.Sign(heel) > 0f ? 0f : rollRate;

        /// <summary>Degrees she is to be turned about her fore-and-aft axis (to starboard down) to be back at the clamp: 0 within it.</summary>
        public static float BackToClamp(float heel) => Math.Abs(heel) <= HeelClamp ? 0f : Math.Sign(heel) * HeelClamp - heel;

        private static float Limit(float v, float most) => Math.Max(-most, Math.Min(most, v));
    }
}
