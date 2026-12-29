using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Crew waiting for hire at each port (architecture step 6): five at a hub, one elsewhere, drawn afresh for
    /// every known port once a week. Legendary crew wait only at their home port, and only while they are neither
    /// aboard nor already waiting there; a fired legendary goes home, anyone else stays where they were let go.
    /// Crew the Captain has heard of or sent for are held: the weekly draw leaves them until their days are up.
    /// </summary>
    public sealed class PortCrewPools
    {
        public const int RefreshIntervalDays = 7;
        public const int HubPoolSize = 5;
        public const int PortPoolSize = 1;

        private readonly Func<int> _today;
        private readonly Func<string, bool, Crewman> _recruit;
        private readonly Func<string, bool> _isAboard;
        private readonly Dictionary<string, bool> _isHub = new Dictionary<string, bool>();

        /// <param name="today">The game's current day.</param>
        /// <param name="recruit">A new random recruit, for a hub port or not.</param>
        /// <param name="isAboard">Whether a crewman with this id is on the ship's roster.</param>
        public PortCrewPools(Func<int> today, Func<bool, Crewman> recruit, Func<string, bool> isAboard)
            : this(today, recruit == null ? null : (Func<string, bool, Crewman>)((port, hub) => recruit(hub)), isAboard)
        {
        }

        /// <param name="today">The game's current day.</param>
        /// <param name="recruit">A new random recruit for this port (by name; a hub or not).</param>
        /// <param name="isAboard">Whether a crewman with this id is on the ship's roster.</param>
        public PortCrewPools(Func<int> today, Func<string, bool, Crewman> recruit, Func<string, bool> isAboard)
        {
            _today = today ?? throw new ArgumentNullException(nameof(today));
            _recruit = recruit ?? throw new ArgumentNullException(nameof(recruit));
            _isAboard = isAboard ?? throw new ArgumentNullException(nameof(isAboard));
        }

        /// <summary>Each port's pool, by port name. The lists are live: hiring takes from them.</summary>
        public Dictionary<string, List<Crewman>> Pools { get; } = new Dictionary<string, List<Crewman>>();

        /// <summary>The day until which each crewman held waits, by id.</summary>
        public Dictionary<string, int> Holds { get; } = new Dictionary<string, int>();

        /// <summary>Keeps a crewman waiting where they are for so many days from now.</summary>
        public void Hold(string crewId, int days) => Holds[crewId] = _today() + days;

        /// <summary>Adds a crewman to those waiting at a port, and holds them there.</summary>
        public void Add(string port, bool hub, Crewman crewman, int holdDays)
        {
            PoolAt(port, hub).Add(crewman);
            Hold(crewman.Id, holdDays);
        }

        public void RestoreHolds(IDictionary<string, int> holds)
        {
            Holds.Clear();
            if (holds == null)
                return;
            foreach (var kv in holds)
                Holds[kv.Key] = kv.Value;
        }

        // Those hired since, and those whose days are up, are forgotten.
        private void ForgetHolds()
        {
            var waiting = new HashSet<string>(Pools.Values.SelectMany(p => p).Select(c => c.Id));
            foreach (string id in Holds.Where(h => h.Value <= _today() || !waiting.Contains(h.Key)).Select(h => h.Key).ToList())
                Holds.Remove(id);
        }

        /// <summary>The day pools were last drawn, or -1 before the first day is seen.</summary>
        public int LastRefreshDay { get; private set; } = -1;

        /// <summary>The pool at a port the player visits: drawn the first time, with its legendary crew added.</summary>
        public List<Crewman> PoolAt(string port, bool hub)
        {
            _isHub[port] = hub;
            if (!Pools.ContainsKey(port))
                Pools[port] = Draw(port, hub);
            PlaceLegendaryCrew(port);
            return Pools[port];
        }

        /// <summary>On a new day: true when a week has passed since the last draw. The first day seen only sets the baseline.</summary>
        public bool IsRefreshDue()
        {
            if (LastRefreshDay < 0)
            {
                LastRefreshDay = _today();
                return false;
            }
            return _today() - LastRefreshDay >= RefreshIntervalDays;
        }

        /// <summary>Whole days until the next draw (rounded up), from the game clock in hours.</summary>
        public int DaysUntilRefresh(float gameHours)
        {
            if (LastRefreshDay < 0)
                return RefreshIntervalDays;
            float hoursRemaining = (LastRefreshDay + RefreshIntervalDays) * 24f - gameHours;
            return hoursRemaining <= 0f ? 0 : (int)Math.Ceiling(hoursRemaining / 24f);
        }

        /// <summary>
        /// Draws every known port's pool afresh: the ports the game lists (name to hub), then any port seen before,
        /// and any port with a pool (as a non-hub). Nothing happens when no port is known.
        /// </summary>
        public void RefreshAll(IDictionary<string, bool> gamePorts)
        {
            var ports = new Dictionary<string, bool>();
            if (gamePorts != null)
                foreach (var kv in gamePorts)
                    if (!string.IsNullOrEmpty(kv.Key))
                        ports[kv.Key] = kv.Value;
            foreach (var kv in _isHub)
                if (!ports.ContainsKey(kv.Key))
                    ports[kv.Key] = kv.Value;
            foreach (var key in Pools.Keys)
                if (!ports.ContainsKey(key))
                    ports[key] = false;
            if (ports.Count == 0)
                return;

            ForgetHolds();
            foreach (var kv in ports)
            {
                Pools[kv.Key] = Draw(kv.Key, kv.Value);
                _isHub[kv.Key] = kv.Value;
                PlaceLegendaryCrew(kv.Key);
            }
            LastRefreshDay = _today();
        }

        /// <summary>A fired crewman waits at a port again: a legendary one at home, anyone else at <paramref name="port"/> (if any).</summary>
        /// <returns>The port they now wait at, or null.</returns>
        public string Return(Crewman crewman, string port)
        {
            if (crewman == null)
                return null;
            if (LegendaryCrewCatalog.TryGet(crewman.Id, out var legendary))
                port = legendary.HomePort;
            if (string.IsNullOrEmpty(port))
                return null;
            if (!Pools.TryGetValue(port, out var pool))
                Pools[port] = pool = new List<Crewman>();
            if (!pool.Any(c => c.Id == crewman.Id))
                pool.Add(crewman);
            return port;
        }

        /// <summary>A legendary crewman is taken aboard from wherever they wait.</summary>
        public void Remove(string crewId)
        {
            foreach (var pool in Pools.Values)
                pool.RemoveAll(c => SameId(c, crewId));
        }

        public void Restore(Dictionary<string, List<Crewman>> pools, int lastRefreshDay)
        {
            Pools.Clear();
            LastRefreshDay = lastRefreshDay;
            if (pools == null)
                return;
            foreach (var kv in pools)
            {
                Pools[kv.Key] = kv.Value?.Where(c => c != null).ToList() ?? new List<Crewman>();
                PlaceLegendaryCrew(kv.Key);
            }
        }

        /// <summary>Restores the refresh day alone (older call order: pools, then the day).</summary>
        public void RestoreLastRefreshDay(int day) => LastRefreshDay = day;

        private List<Crewman> Draw(string port, bool hub)
        {
            int count = hub ? HubPoolSize : PortPoolSize;
            var pool = Pools.TryGetValue(port, out var before) ? before.Where(c => Holds.ContainsKey(c.Id)).ToList() : new List<Crewman>(count);
            for (int i = pool.Count; i < count; i++)
                pool.Add(_recruit(port, hub));
            return pool;
        }

        private void PlaceLegendaryCrew(string port)
        {
            if (string.IsNullOrEmpty(port))
                return;
            if (!Pools.ContainsKey(port))
                Pools[port] = new List<Crewman>();

            foreach (var definition in LegendaryCrewCatalog.ForPort(port))
            {
                foreach (var kv in Pools)
                    if (!LegendaryCrewCatalog.IsPortMatch(definition.HomePort, kv.Key))
                        kv.Value.RemoveAll(c => SameId(c, definition.Id));
                if (_isAboard(definition.Id) || IsWaitingAtHome(definition))
                    continue;
                Pools[port].Add(LegendaryCrewCatalog.Create(definition));
            }
        }

        // The first pool matching the home port decides, as before.
        private bool IsWaitingAtHome(LegendaryCrewDefinition definition)
        {
            foreach (var kv in Pools)
                if (LegendaryCrewCatalog.IsPortMatch(definition.HomePort, kv.Key))
                    return kv.Value.Any(c => SameId(c, definition.Id));
            return false;
        }

        private static bool SameId(Crewman c, string id) => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase);
    }
}
