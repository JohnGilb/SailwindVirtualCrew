using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    public enum WatchShift
    {
        Day,
        Night,
    }

    /// <summary>A moment in the watch schedule that the clock just passed.</summary>
    public enum WatchEvent
    {
        /// <summary>06:00: the day watch comes on (woken, given the helm and the lookout).</summary>
        DayWatchBegins,
        /// <summary>06:05: the night watch goes below.</summary>
        NightWatchToBed,
        /// <summary>18:00: the night watch comes on.</summary>
        NightWatchBegins,
        /// <summary>18:05: the day watch goes below.</summary>
        DayWatchToBed,
    }

    /// <summary>
    /// Hour arithmetic on the ship's local clock and the day/night watch schedule (architecture step 6). The game
    /// clock is sampled once a second; an hour counts as passed when it lies after the previous sample and at or
    /// before the current one, across midnight too. A small step backwards passes nothing: the local hour is the global
    /// clock plus the ship's longitude, so with the clock stopped (paused, a time-scale mod) a ship drifting west steps it
    /// back a hair each sample. Larger jumps backwards are still taken as passing midnight.
    /// </summary>
    public sealed class WatchClock
    {
        public const float DayWatchStartHour = 6f;
        public const float NightWatchStartHour = 18f;
        /// <summary>The off-going watch turns in this long after the change, once the new one is on deck.</summary>
        public const float TurnInDelayHours = 5f / 60f;

        /// <summary>A step back this long or shorter is longitude drift, not the clock going round: nothing passes.</summary>
        public const float BackwardDriftHours = 1f;

        private float _last = -1f;

        /// <summary>Forget the previous sample (first officer gone, a load): nothing fires until the next two samples.</summary>
        public void Reset() => _last = -1f;

        /// <summary>Takes a new sample of the local hour and returns the schedule moments passed since the last one.</summary>
        public List<WatchEvent> Advance(float localHour)
        {
            var passed = new List<WatchEvent>();
            float current = NormalizeHour(localHour);
            if (_last >= 0f)
            {
                if (CrossedHour(_last, current, DayWatchStartHour)) passed.Add(WatchEvent.DayWatchBegins);
                if (CrossedHour(_last, current, DayWatchStartHour + TurnInDelayHours)) passed.Add(WatchEvent.NightWatchToBed);
                if (CrossedHour(_last, current, NightWatchStartHour)) passed.Add(WatchEvent.NightWatchBegins);
                if (CrossedHour(_last, current, NightWatchStartHour + TurnInDelayHours)) passed.Add(WatchEvent.DayWatchToBed);
            }
            _last = _last >= 0f ? Settle(_last, current) : current;
            return passed;
        }

        /// <summary>
        /// The sample to keep as "previous" after <paramref name="current"/>: a small step back keeps the earlier,
        /// later one, so drifting back and forth over a schedule hour fires it once and not on every forward wobble.
        /// </summary>
        public static float Settle(float previous, float current) =>
            IsSmallBackwardStep(previous, current) ? NormalizeHour(previous) : NormalizeHour(current);

        /// <summary>Whether going from <paramref name="previous"/> to <paramref name="current"/> is a step back of at most <see cref="BackwardDriftHours"/>.</summary>
        public static bool IsSmallBackwardStep(float previous, float current)
        {
            previous = NormalizeHour(previous);
            current = NormalizeHour(current);
            if (Approximately(previous, current))
                return false;
            float back = NormalizeHour(previous - current);
            return back > 0f && back <= BackwardDriftHours;
        }

        public static WatchShift ShiftAt(float localHour)
        {
            float hour = NormalizeHour(localHour);
            return hour >= DayWatchStartHour && hour < NightWatchStartHour ? WatchShift.Day : WatchShift.Night;
        }

        /// <summary>True when <paramref name="hour"/> lies in (previous, current], going forward round the clock.</summary>
        public static bool CrossedHour(float previous, float current, float hour)
        {
            previous = NormalizeHour(previous);
            current = NormalizeHour(current);
            hour = NormalizeHour(hour);

            if (Approximately(previous, current) || IsSmallBackwardStep(previous, current))
                return false;
            if (previous < current)
                return previous < hour && hour <= current;
            return previous < hour || hour <= current;
        }

        /// <summary>Whether a local hour is in [start, end), wrapping past midnight; equal ends mean all day.</summary>
        public static bool IsHourInWindow(float hour, float start, float end)
        {
            hour = NormalizeHour(hour);
            start = NormalizeHour(start);
            end = NormalizeHour(end);
            if (Approximately(start, end))
                return true;
            if (start < end)
                return hour >= start && hour < end;
            return hour >= start || hour < end;
        }

        public static float NormalizeHour(float hour)
        {
            hour %= 24f;
            return hour < 0f ? hour + 24f : hour;
        }

        // Unity's Mathf.Approximately, so results match the code this replaced.
        private static bool Approximately(float a, float b) =>
            Math.Abs(b - a) < Math.Max(1E-06f * Math.Max(Math.Abs(a), Math.Abs(b)), float.Epsilon * 8f);
    }
}
