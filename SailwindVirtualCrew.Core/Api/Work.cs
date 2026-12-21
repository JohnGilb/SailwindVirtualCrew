using System;
using System.Linq;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// What a crewman's body does at a station (docs/CrewApi.md, Bodies). New poses are added in minor versions;
    /// a pose a build can't show yet is shown as <see cref="Work"/>.
    /// </summary>
    public enum CrewPose
    {
        /// <summary>Standing, hands free: waiting, giving orders.</summary>
        Stand = 0,
        /// <summary>Hands on the work at hand height, toward the station's face point: loading, priming.</summary>
        Work = 1,
        /// <summary>Hauling on a line: run-out tackles, halyards.</summary>
        Heave = 2,
        /// <summary>Turning a crank: windlass, pumps.</summary>
        Crank = 3,
        /// <summary>Carrying the held item, no other pose.</summary>
        Carry = 4,
        /// <summary>Working low down: a swivel, a hatch. Hands as Work, crouched (with Player Model).</summary>
        Crouch = 5,
        /// <summary>A two-handed push along his facing, in and out: sponge and rammer (with Player Model; Work without).</summary>
        Ram = 6,
    }

    /// <summary>
    /// How a crewman's effective stats (exhaustion, panic and shore-leave refreshment included) change the time a
    /// piece of work takes: the base duration is multiplied by the result. 1 is the base time, 0.5 twice as fast.
    /// Not clamped: the author owns the shape.
    /// </summary>
    /// <remarks>Called once per crewman each time a stage starts: it may do a little arithmetic, nothing more.</remarks>
    public delegate double StatCurve(CrewStats effective);

    /// <summary>Ready-made <see cref="StatCurve"/>s. Stats are usually 1 to 5; the lines carry on past either end.</summary>
    public static class StatCurves
    {
        /// <summary>Stats don't matter: always the base time.</summary>
        public static readonly StatCurve Fixed = _ => 1.0;

        /// <summary>One stat, a straight line through (1, <paramref name="atOne"/>) and (5, <paramref name="atFive"/>).</summary>
        public static StatCurve Linear(string stat, double atOne, double atFive)
        {
            Check(stat);
            return s => Line(s[stat], atOne, atFive);
        }

        /// <summary>
        /// A weighted mean of several stats on one straight line: <c>Blend(1.6, 0.7, ("D", 0.7), ("S", 0.3))</c>.
        /// Weights needn't sum to 1; they are normalised.
        /// </summary>
        public static StatCurve Blend(double atOne, double atFive, params (string stat, double weight)[] stats)
        {
            if (stats == null || stats.Length == 0)
                throw new ArgumentException("give at least one stat", nameof(stats));
            foreach (var s in stats)
                Check(s.stat);
            double total = stats.Sum(s => s.weight);
            if (!(total > 0))
                throw new ArgumentException("the weights must add up to more than 0", nameof(stats));
            var copy = stats.ToArray();
            return s => Line(copy.Sum(x => s[x.stat] * x.weight) / total, atOne, atFive);
        }

        /// <summary>
        /// <paramref name="baseTime"/> scaled by <paramref name="curve"/> for <paramref name="stats"/>. A curve that
        /// throws, or gives a negative or non-finite multiplier, counts as 1 and <paramref name="problem"/> says why:
        /// the work still gets done.
        /// </summary>
        public static GameSeconds Scale(StatCurve curve, CrewStats stats, GameSeconds baseTime, out string problem)
        {
            problem = null;
            if (curve == null)
                return baseTime;
            double k;
            try
            {
                k = curve(stats);
            }
            catch (Exception ex)
            {
                problem = "stat curve threw " + ex.GetType().Name + ": " + ex.Message;
                return baseTime;
            }
            if (double.IsNaN(k) || double.IsInfinity(k) || k < 0)
            {
                problem = "stat curve gave " + k;
                return baseTime;
            }
            return baseTime * k;
        }

        private static double Line(double x, double atOne, double atFive) => atOne + (atFive - atOne) * (x - 1) / 4.0;

        private static void Check(string stat)
        {
            switch (stat)
            {
                case "S": case "D": case "Co": case "I": case "W": case "Ch": return;
                default: throw new ArgumentException("unknown stat '" + stat + "' (S, D, Co, I, W, Ch)", nameof(stat));
            }
        }
    }
}

namespace SailwindVirtualCrew.Api
{
    /// <summary>How an aiming stage ended for one man (<see cref="WorkStage"/> Aim).</summary>
    public enum AimResult
    {
        /// <summary>He held his aim on the target for the hold time: fire.</summary>
        OnAim,
        /// <summary>The give-up time passed with the target in view but never held (out of his arc, moving too fast).</summary>
        GaveUp,
        /// <summary>The give-up time passed with the target lost (the mod's target gave null at the end).</summary>
        Lost,
    }
}

namespace SailwindVirtualCrew.Core
{
    using SailwindVirtualCrew.Api;

    /// <summary>
    /// One man's aim during an aiming stage (docs/CrewApi.md, Aiming): his body turns toward the target, within an arc
    /// either side of the station's facing, at a limited rate; once the arms have had time to come up, he is on aim
    /// while the turn is within the tolerance of the target, and the aim ends when he has held it for the hold time or
    /// the give-up time passes. Angles are degrees about the up axis, from the station's facing.
    /// </summary>
    public sealed class AimTracker
    {
        /// <summary>Time to bring the weapon up before an aim can count.</summary>
        public const double PresentSeconds = 0.5;
        public const float TurnRateDegrees = 150f;

        private readonly double _hold, _giveUp;
        private readonly float _tolerance, _arc;
        private double _held;

        public AimTracker(double holdSeconds, double giveUpSeconds, float toleranceDegrees, float arcDegrees)
        {
            _hold = Math.Max(0, holdSeconds);
            _giveUp = Math.Max(0, giveUpSeconds);
            _tolerance = Math.Max(0.1f, toleranceDegrees);
            _arc = Math.Max(0f, arcDegrees);
        }

        /// <summary>His turn from the station's facing now.</summary>
        public float Yaw { get; private set; }
        public double Elapsed { get; private set; }
        /// <summary>On aim this tick.</summary>
        public bool OnAim { get; private set; }
        /// <summary>Set once the aim has ended.</summary>
        public AimResult? Result { get; private set; }
        /// <summary>0 to 1: how far through the give-up time.</summary>
        public double Progress => _giveUp <= 0 ? 1 : Math.Min(1, Elapsed / _giveUp);

        /// <summary>
        /// One step. <paramref name="targetYaw"/> is the target's bearing from the station's facing, null when it is lost.
        /// Returns the result on the step the aim ends, and keeps returning it after.
        /// </summary>
        public AimResult? Tick(double dt, float? targetYaw)
        {
            if (Result.HasValue)
                return Result;
            dt = Math.Max(0, dt);
            Elapsed += dt;
            if (targetYaw.HasValue && !float.IsNaN(targetYaw.Value))
            {
                float want = Math.Max(-_arc, Math.Min(_arc, targetYaw.Value));
                Yaw = TurnToward.Ease(Yaw, want, TurnRateDegrees, (float)dt);
                OnAim = Elapsed >= PresentSeconds && Math.Abs(Yaw - targetYaw.Value) <= _tolerance;
            }
            else
                OnAim = false;
            _held = OnAim ? _held + dt : 0;
            if (OnAim && _held >= _hold)
                Result = AimResult.OnAim;
            else if (Elapsed >= _giveUp)
                Result = targetYaw.HasValue ? AimResult.GaveUp : AimResult.Lost;
            return Result;
        }
    }
}
