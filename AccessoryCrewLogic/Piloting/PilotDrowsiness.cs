using System;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>What a drowsy pilot did this tick, for barks and logs.</summary>
    internal enum DrowseEvent
    {
        None,
        /// <summary>A microsleep is due in <see cref="PilotDrowsiness.WarnLeadSeconds"/>: the pilot yawns or says so.</summary>
        Warn,
        /// <summary>The pilot nodded off at the wheel.</summary>
        FellAsleep,
        /// <summary>The pilot jerked awake by themselves and is over-correcting.</summary>
        Jolted,
        /// <summary>The post-microsleep over-correction has worn off.</summary>
        Steadied,
    }

    /// <summary>
    /// An exhausted pilot left at the helm (no First Officer to stand them down) has microsleeps: every so often their
    /// hands go slack for a few seconds and the wheel sags, then they jerk awake and over-correct (high gain, little
    /// damping) for a few seconds more. They come more often the longer the pilot has been exhausted, and more often
    /// still in the small hours. A poke from the Captain ends a microsleep and the grogginess at once and keeps them
    /// awake for <see cref="PokeAlertSeconds"/>. Pure state; <see cref="Autopilot"/> applies it to the wheel.
    /// Times are in game-scaled seconds (Time.deltaTime).
    /// </summary>
    internal sealed class PilotDrowsiness
    {
        internal enum Phase { Inactive, Alert, Asleep, Groggy }

        // Mean seconds between microsleeps: freshly exhausted, then after WornAfterSeconds exhausted.
        internal const float MeanIntervalFresh = 150f;
        internal const float MeanIntervalWorn = 45f;
        internal const float WornAfterSeconds = 900f;
        internal const float MinIntervalSeconds = 20f;
        // 02:00 to 06:00: the body's low point; intervals shrink by this factor.
        internal const float SmallHoursFactor = 0.6f;
        // How long the hands stay slack: up to the fresh maximum at first, up to the worn maximum later.
        internal const float SleepMinSeconds = 3f;
        internal const float SleepMaxFresh = 7f;
        internal const float SleepMaxWorn = 14f;
        // After waking by themselves: the over-correction, fading back to normal steering.
        internal const float GroggySeconds = 8f;
        internal const float GroggyGainP = 2.5f;
        internal const float GroggyGainD = 0.3f;
        // The slack wheel sags toward a rudder of this size (fraction of full lock), over this time constant. Holding a
        // course already takes ~0.1 of weather helm, so the sag must be well past that to make her wander visibly.
        internal const float SlumpMin = 0.35f, SlumpMax = 0.75f;
        internal const float SlumpSeconds = 2f;
        // The warning bark comes this long before a microsleep, on this share of them.
        internal const float WarnLeadSeconds = 8f;
        internal const double WarnChance = 0.75;
        internal const float PokeAlertSeconds = 60f;

        private readonly IRandom _random;

        internal PilotDrowsiness(IRandom random = null)
        {
            _random = random ?? new SystemRandom();
        }

        internal Phase State { get; private set; } = Phase.Inactive;
        /// <summary>Seconds this pilot has been exhausted at the helm.</summary>
        internal float ExhaustedFor { get; private set; }
        /// <summary>Seconds until the next microsleep (Alert only).</summary>
        internal float NextSleepIn { get; private set; }
        /// <summary>Seconds left asleep (Asleep) or groggy (Groggy).</summary>
        internal float PhaseLeft { get; private set; }
        /// <summary>The wheel command while asleep: sags from the last awake command toward <see cref="Slump"/>.</summary>
        internal float Command { get; private set; }
        internal float Slump { get; private set; }
        internal int Microsleeps { get; private set; }

        private bool _warnThisOne;
        private bool _warned;

        internal bool Active => State != Phase.Inactive;
        internal bool Asleep => State == Phase.Asleep;

        /// <summary>Proportional gain multiplier now: high just after a jolt, fading back to 1.</summary>
        internal float GainScaleP => State == Phase.Groggy ? 1f + (GroggyGainP - 1f) * Fade : 1f;
        /// <summary>Derivative gain multiplier now: low just after a jolt, fading back to 1.</summary>
        internal float GainScaleD => State == Phase.Groggy ? 1f + (GroggyGainD - 1f) * Fade : 1f;
        private float Fade => GroggySeconds > 0f ? Clamp01(PhaseLeft / GroggySeconds) : 0f;

        /// <summary>
        /// Advances by <paramref name="dt"/> s. <paramref name="active"/>: an exhausted pilot is steering now.
        /// <paramref name="awakeCommand"/>: what the controller asks of the wheel this frame (the sag starts from it).
        /// Afterwards, apply <see cref="Command"/> instead of the controller's while <see cref="Asleep"/>.
        /// </summary>
        internal DrowseEvent Tick(float dt, bool active, bool smallHours, float awakeCommand)
        {
            if (!active)
            {
                Reset();
                return DrowseEvent.None;
            }
            if (State == Phase.Inactive)
            {
                State = Phase.Alert;
                ExhaustedFor = 0f;
                ScheduleNext(smallHours);
            }
            ExhaustedFor += dt;

            switch (State)
            {
                case Phase.Alert:
                    Command = awakeCommand;
                    NextSleepIn -= dt;
                    if (NextSleepIn <= 0f)
                    {
                        FallAsleep(awakeCommand);
                        return DrowseEvent.FellAsleep;
                    }
                    if (_warnThisOne && !_warned && NextSleepIn <= WarnLeadSeconds)
                    {
                        _warned = true;
                        return DrowseEvent.Warn;
                    }
                    return DrowseEvent.None;

                case Phase.Asleep:
                    float k = SlumpSeconds > 0f ? 1f - (float)Math.Exp(-dt / SlumpSeconds) : 1f;
                    Command += (Slump - Command) * k;
                    PhaseLeft -= dt;
                    if (PhaseLeft <= 0f)
                    {
                        State = Phase.Groggy;
                        PhaseLeft = GroggySeconds;
                        Command = awakeCommand;
                        return DrowseEvent.Jolted;
                    }
                    return DrowseEvent.None;

                case Phase.Groggy:
                    Command = awakeCommand;
                    PhaseLeft -= dt;
                    if (PhaseLeft <= 0f)
                    {
                        State = Phase.Alert;
                        PhaseLeft = 0f;
                        ScheduleNext(smallHours);
                        return DrowseEvent.Steadied;
                    }
                    return DrowseEvent.None;
            }
            return DrowseEvent.None;
        }

        /// <summary>
        /// The Captain pokes the pilot: any microsleep and grogginess end now, and none comes for
        /// <see cref="PokeAlertSeconds"/>. Returns the phase they were in (Inactive: nothing to poke).
        /// </summary>
        internal Phase Poke(bool smallHours)
        {
            var was = State;
            if (was == Phase.Inactive)
                return was;
            State = Phase.Alert;
            PhaseLeft = 0f;
            ScheduleNext(smallHours);
            if (NextSleepIn < PokeAlertSeconds)
                NextSleepIn = PokeAlertSeconds;
            return was;
        }

        /// <summary>Harness: nod off now.</summary>
        internal void ForceSleep(float awakeCommand)
        {
            if (State == Phase.Inactive)
                State = Phase.Alert;
            FallAsleep(awakeCommand);
        }

        internal void Reset()
        {
            State = Phase.Inactive;
            ExhaustedFor = 0f;
            NextSleepIn = 0f;
            PhaseLeft = 0f;
            Command = 0f;
            Slump = 0f;
            _warnThisOne = false;
            _warned = false;
        }

        /// <summary>0 when freshly exhausted, 1 after <see cref="WornAfterSeconds"/>.</summary>
        internal float Wear => WornAfterSeconds > 0f ? Clamp01(ExhaustedFor / WornAfterSeconds) : 1f;

        /// <summary>The mean interval to draw the next microsleep from, now.</summary>
        internal float MeanInterval(bool smallHours) =>
            (MeanIntervalFresh + (MeanIntervalWorn - MeanIntervalFresh) * Wear) * (smallHours ? SmallHoursFactor : 1f);

        private void ScheduleNext(bool smallHours)
        {
            // Exponential above the minimum: mostly near the mean, now and then very soon or a long while.
            float mean = Math.Max(MinIntervalSeconds + 1f, MeanInterval(smallHours));
            double u = Math.Max(1e-6, 1.0 - _random.NextDouble());
            NextSleepIn = MinIntervalSeconds + (float)(-Math.Log(u) * (mean - MinIntervalSeconds));
            _warnThisOne = _random.NextDouble() < WarnChance;
            _warned = false;
        }

        private void FallAsleep(float awakeCommand)
        {
            State = Phase.Asleep;
            float maxSleep = SleepMaxFresh + (SleepMaxWorn - SleepMaxFresh) * Wear;
            PhaseLeft = SleepMinSeconds + (float)_random.NextDouble() * (maxSleep - SleepMinSeconds);
            float size = SlumpMin + (float)_random.NextDouble() * (SlumpMax - SlumpMin);
            Slump = _random.NextDouble() < 0.5 ? -size : size;
            Command = awakeCommand;
            Microsleeps++;
        }

        private static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
    }
}
