using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Things allowed again from a game day on, by key (architecture step 6): the quartermaster refills a port's
    /// water once a week. Expired entries are dropped, so a save keeps only cooldowns still running. The "day" is whatever
    /// the clock counts: automatic resupplies count in minutes.
    /// </summary>
    public sealed class DayCooldowns
    {
        private readonly Func<int> _today;
        private readonly Dictionary<string, int> _nextAllowedDay = new Dictionary<string, int>();

        /// <param name="today">The game's current day.</param>
        public DayCooldowns(Func<int> today)
        {
            _today = today ?? throw new ArgumentNullException(nameof(today));
        }

        public bool IsReady(string key) =>
            !string.IsNullOrEmpty(key)
            && (!_nextAllowedDay.TryGetValue(key, out int next) || _today() >= next);

        public void Start(string key, int days)
        {
            if (!string.IsNullOrEmpty(key))
                _nextAllowedDay[key] = _today() + days;
        }

        public Dictionary<string, int> Snapshot()
        {
            int today = _today();
            foreach (string key in _nextAllowedDay.Where(kv => kv.Value <= today).Select(kv => kv.Key).ToList())
                _nextAllowedDay.Remove(key);
            return new Dictionary<string, int>(_nextAllowedDay);
        }

        public void Restore(Dictionary<string, int> nextAllowedDays)
        {
            _nextAllowedDay.Clear();
            if (nextAllowedDays == null)
                return;
            int today = _today();
            foreach (var kv in nextAllowedDays)
                if (!string.IsNullOrEmpty(kv.Key) && kv.Value > today)
                    _nextAllowedDay[kv.Key] = kv.Value;
        }
    }
}
