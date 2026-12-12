using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Important lines that wait for the crew to be free to talk instead of being lost: a storm sighted while the
    /// Captain is in a menu or asleep is still called when they come back, as long as it is still true then (a storm
    /// "on the horizon" is not called once the ship is inside it) and not too long after (game hours, so a paused
    /// game holds it).
    /// <para>
    /// Each line has a key (one pending per key: queuing it again replaces it), a condition checked every tick (false:
    /// dropped), a deadline in game hours, and a say action that reports whether anyone actually spoke (nobody free:
    /// it is tried again after <see cref="RetrySeconds"/> of play).
    /// </para>
    /// </summary>
    public sealed class PendingLines
    {
        /// <summary>How long an important line waits by default, in game hours.</summary>
        public const double DefaultHoldHours = 2.0;

        /// <summary>Seconds of play between attempts when the line was tried and nobody spoke.</summary>
        public double RetrySeconds = 10.0;

        private sealed class Entry
        {
            internal string Key;
            internal Func<bool> StillTrue;
            internal Func<bool> Say;
            internal double QueuedAt, ExpiresAt;
            internal double NextTry = double.MinValue;
            internal int Attempts;
        }

        private readonly List<Entry> _entries = new List<Entry>();

        public int Count => _entries.Count;

        public bool Contains(string key) => _entries.Exists(e => e.Key == key);

        /// <summary>
        /// Queues <paramref name="key"/> (replacing one already pending under it, deadline included). It is said on the
        /// next <see cref="Tick"/> the crew may talk, while <paramref name="stillTrue"/> (null: always) holds and before
        /// <paramref name="holdHours"/> of game time have passed.
        /// </summary>
        public void Add(string key, Func<bool> stillTrue, Func<bool> say, double nowHours, double holdHours = DefaultHoldHours)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("key");
            if (say == null) throw new ArgumentNullException(nameof(say));
            Remove(key);
            _entries.Add(new Entry
            {
                Key = key,
                StillTrue = stillTrue,
                Say = say,
                QueuedAt = nowHours,
                ExpiresAt = nowHours + Math.Max(0, holdHours),
            });
        }

        public bool Remove(string key) => _entries.RemoveAll(e => e.Key == key) > 0;

        public void Clear() => _entries.Clear();

        /// <summary>
        /// Drops lines no longer true or past their deadline (reported through <paramref name="dropped"/>: key, reason),
        /// then, when <paramref name="mayTalk"/>, says the rest in the order they were queued. Returns the keys said.
        /// </summary>
        /// <param name="nowHours">Game hours (the deadline clock).</param>
        /// <param name="nowSeconds">Seconds of play (the retry clock).</param>
        public List<string> Tick(double nowHours, double nowSeconds, bool mayTalk, Action<string, string> dropped = null)
        {
            var said = new List<string>();
            if (_entries.Count == 0)
                return said;
            foreach (var e in _entries.ToArray())
            {
                string why = null;
                if (e.StillTrue != null && !e.StillTrue())
                    why = "no longer true after " + Hours(nowHours - e.QueuedAt);
                else if (nowHours > e.ExpiresAt)
                    why = "waited " + Hours(nowHours - e.QueuedAt) + " unsaid" + (e.Attempts > 0 ? " (" + e.Attempts + " tries, nobody spoke)" : "");
                if (why != null)
                {
                    _entries.Remove(e);
                    dropped?.Invoke(e.Key, why);
                    continue;
                }
                if (!mayTalk || nowSeconds < e.NextTry)
                    continue;
                e.Attempts++;
                if (e.Say())
                {
                    _entries.Remove(e);
                    said.Add(e.Key);
                }
                else
                    e.NextTry = nowSeconds + RetrySeconds;
            }
            return said;
        }

        /// <summary>For the harness and logs: "react.storm_near (0.4 h, 1.6 h left)" per pending line.</summary>
        public string Describe(double nowHours)
        {
            if (_entries.Count == 0) return "none";
            var parts = new List<string>();
            foreach (var e in _entries)
                parts.Add(e.Key + " (" + Hours(nowHours - e.QueuedAt) + " waiting, " + Hours(e.ExpiresAt - nowHours) + " left"
                    + (e.Attempts > 0 ? ", " + e.Attempts + " tries" : "") + ")");
            return string.Join("; ", parts.ToArray());
        }

        private static string Hours(double h) => Math.Max(0, h).ToString("0.00") + " h";
    }
}
