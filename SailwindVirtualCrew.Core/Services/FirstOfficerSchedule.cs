using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    public enum FirstOfficerOrder
    {
        /// <summary>00:00: the navigator takes a night reading.</summary>
        MidnightReading,
        /// <summary>12:00: the navigator takes a noon reading.</summary>
        NoonReading,
        /// <summary>04:00 and 14:00: the navigator turns in.</summary>
        NavigatorToBed,
        /// <summary>10:00 and 20:00: the navigator is woken if rested.</summary>
        WakeNavigator,
        /// <summary>
        /// Every two game hours with auto-trim on, once the sails have been left alone for a while: look over the
        /// sails and trim those the officer notices need it.
        /// </summary>
        TrimAllSails,
        /// <summary>Every whole game hour: the navigator heaves the chip log for the ship's speed.</summary>
        ChipLogReading,
    }

    /// <summary>
    /// The first officer's timed orders (architecture step 6), from one sample of the clock a second while a first
    /// officer is available. Hours passed between samples count, so nothing is missed by a long step; the first
    /// sample (and any while no officer is about) only sets the baseline. Auto-trim waits its interval from when it
    /// was last allowed, so a pause in auto-trim (switched off, time sped up) doesn't fire as soon as it ends.
    ///
    /// When the interval comes round the trim falls due, but it is only ordered once the sails are quiet (no sail
    /// work on the board, and none finished in the last little while), so it never lands on top of the player's or
    /// the standing orders' sail handling. At most one trim waits: an interval that comes round while one is still
    /// waiting is skipped.
    /// </summary>
    public sealed class FirstOfficerSchedule
    {
        public const float TrimIntervalHours = 2f;

        /// <summary>Seconds the sails must have been left alone (no sail work finished) before a due trim is ordered.</summary>
        public const float QuietSailsSeconds = 30f;

        /// <summary>
        /// The smallest sheet error (fraction of rope length) a first officer of this Wisdom notices: (5 - Wisdom) x 2
        /// percent, so Wisdom 3 misses 3% but sees 5%, and Wisdom 5 or more sees any error.
        /// </summary>
        public static float TrimNoticeThreshold(int wisdom) => System.Math.Max(0, 5 - wisdom) * 0.02f;

        /// <summary>Whether a first officer of this Wisdom notices a sheet <paramref name="deviation"/> off its ideal length.</summary>
        public static bool NoticesTrimError(int wisdom, float deviation) => deviation > TrimNoticeThreshold(wisdom);

        private float _lastLocalHour = -1f;
        private float _lastTrimHours = -1f;

        /// <summary>An auto-trim fell due and waits for the sails to be quiet.</summary>
        public bool TrimPending { get; private set; }

        // A trim round asked for now (auto-trim switched on): it waits only for the sails to be quiet.
        private bool _trimRequested;

        /// <summary>Auto-trim was switched on: trim all sails as soon as auto-trim is allowed and the sails are quiet.</summary>
        public void RequestTrimNow() => _trimRequested = true;

        public void Reset()
        {
            _lastLocalHour = -1f;
            _lastTrimHours = -1f;
            TrimPending = false;
            _trimRequested = false;
        }

        /// <summary>No first officer is available: keep the clock, order nothing.</summary>
        public void Observe(float localHour) => _lastLocalHour = SettleLocalHour(localHour);

        /// <summary>Auto-trim was switched off: its interval starts again from now, and a waiting trim is dropped.</summary>
        public void RestartTrimInterval(float gameHours)
        {
            _lastTrimHours = gameHours;
            TrimPending = false;
            _trimRequested = false;
        }

        /// <summary>
        /// Which of these local hours have come since the last sample: the times other mods' instruments are ordered at,
        /// asked before <see cref="Advance"/>. Midnight and noon are its own.
        /// </summary>
        public List<float> SightHours(float localHour, IEnumerable<float> hours) =>
            _lastLocalHour < 0f ? new List<float>()
                : hours.Where(h => h != 0f && h != 12f && WatchClock.CrossedHour(_lastLocalHour, localHour, h)).ToList();

        /// <param name="localHour">The local time of day (0-24).</param>
        /// <param name="gameHours">The game's clock in hours (day * 24 + hour).</param>
        /// <param name="autoTrimAllowed">Auto-trim is on and not suppressed (waiting, sleeping, time sped up).</param>
        /// <param name="sailsQuiet">No sail work is queued or under way, and none finished recently.</param>
        public List<FirstOfficerOrder> Advance(float localHour, float gameHours, bool autoTrimAllowed, bool sailsQuiet = true)
        {
            var orders = new List<FirstOfficerOrder>();
            if (_lastLocalHour >= 0f)
            {
                float last = _lastLocalHour;
                if (WatchClock.CrossedHour(last, localHour, 0f))
                    orders.Add(FirstOfficerOrder.MidnightReading);
                if (WatchClock.CrossedHour(last, localHour, 12f))
                    orders.Add(FirstOfficerOrder.NoonReading);
                if (WatchClock.CrossedHour(last, localHour, 4f) || WatchClock.CrossedHour(last, localHour, 14f))
                    orders.Add(FirstOfficerOrder.NavigatorToBed);
                if (WatchClock.CrossedHour(last, localHour, 10f) || WatchClock.CrossedHour(last, localHour, 20f))
                    orders.Add(FirstOfficerOrder.WakeNavigator);
                // One reading however many hours a long step crossed: only the latest speed matters.
                if (CrossedAnyWholeHour(last, localHour))
                    orders.Add(FirstOfficerOrder.ChipLogReading);
            }

            if (!autoTrimAllowed || (_lastTrimHours < 0f && !_trimRequested))
            {
                // A requested round outlasts a hold (fast time, sleep): it fires once auto-trim is allowed again.
                _lastTrimHours = gameHours;
                TrimPending = false;
            }
            else
            {
                // Falling due again while one still waits adds nothing: only one trim ever waits.
                if (_trimRequested)
                {
                    _trimRequested = false;
                    TrimPending = true;
                    _lastTrimHours = gameHours;
                }
                else if (gameHours - _lastTrimHours >= TrimIntervalHours)
                {
                    TrimPending = true;
                    _lastTrimHours = gameHours;
                }
                if (TrimPending && sailsQuiet)
                {
                    orders.Add(FirstOfficerOrder.TrimAllSails);
                    TrimPending = false;
                }
            }

            _lastLocalHour = SettleLocalHour(localHour);
            return orders;
        }

        // Longitude drift with the clock stopped steps the local hour back a hair: keep the later sample (WatchClock.Settle).
        private float SettleLocalHour(float localHour) =>
            _lastLocalHour >= 0f ? WatchClock.Settle(_lastLocalHour, localHour) : localHour;

        private static bool CrossedAnyWholeHour(float previous, float current)
        {
            for (int h = 0; h < 24; h++)
                if (WatchClock.CrossedHour(previous, current, h))
                    return true;
            return false;
        }
    }
}
