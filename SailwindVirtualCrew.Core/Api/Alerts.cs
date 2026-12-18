using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>How alarmed the ship is (docs/CrewApi.md, Alerts). Several alerts may be up at once; the highest wins.</summary>
    public enum AlertLevel
    {
        None = 0,
        /// <summary>Something to watch for. The crew's work doesn't change; other mods and lines can react.</summary>
        Watch = 1,
        /// <summary>
        /// The off watch is woken, work below <see cref="CrewPriorities.Mooring"/> is stopped and not started (orders
        /// the player gives directly still are), no shore leave, and the raising mod's tasks rank +5.
        /// </summary>
        BattleStations = 2,
        /// <summary>What "All hands on deck" does: everyone awake and at full stamina, stats raised, an adrenaline crash after.</summary>
        AllHands = 3,
    }

    /// <summary>One alert, as a read-only snapshot.</summary>
    public sealed class AlertInfo
    {
        internal AlertInfo(string id, string raisedBy, AlertLevel level, string reason, RealSeconds expires)
        {
            Id = id;
            RaisedBy = raisedBy;
            Level = level;
            Reason = reason;
            Expires = expires;
        }

        public string Id { get; }
        /// <summary>The mod that raised it, or "vc".</summary>
        public string RaisedBy { get; }
        public AlertLevel Level { get; }
        /// <summary>Shown to the player: "Sail ho! Pirate closing".</summary>
        public string Reason { get; }
        /// <summary>When it ends unless renewed (<see cref="RealSeconds"/>: play time, stopped while paused).</summary>
        public RealSeconds Expires { get; }

        public override string ToString() => Id + " " + Level + (Reason != null ? ": " + Reason : "");
    }

    public interface ICrewAlerts
    {
        /// <summary>
        /// Raises (or renews) alert <paramref name="alertId"/>, which must start with "<paramref name="modId"/>.".
        /// It ends when cleared, when the player stands down, or after <paramref name="timeout"/> (10 minutes by
        /// default): renew a long one by raising it again.
        /// </summary>
        void Raise(string alertId, AlertLevel level, string reason, string modId, RealSeconds? timeout = null);
        void Clear(string alertId);
        /// <summary>The highest level up now.</summary>
        AlertLevel Level { get; }
        IReadOnlyList<AlertInfo> Active { get; }
    }

    /// <summary>The ship's alert level changed. <see cref="How"/>: raised, renewed, cleared, expired, stood down.</summary>
    public sealed class CrewAlertChanged : CrewApiEvent
    {
        public CrewAlertChanged(string alertId, string raisedBy, AlertLevel from, AlertLevel to, string reason, string how)
        {
            AlertId = alertId;
            RaisedBy = raisedBy;
            From = from;
            To = to;
            Reason = reason;
            How = how;
        }

        public string AlertId { get; }
        public string RaisedBy { get; }
        public AlertLevel From { get; }
        public AlertLevel To { get; }
        public string Reason { get; }
        public string How { get; }
    }

    internal sealed class CrewAlertsApi : ICrewAlerts
    {
        private readonly AlertBoard _board;

        public CrewAlertsApi(AlertBoard board) { _board = board; }

        public void Raise(string alertId, AlertLevel level, string reason, string modId, RealSeconds? timeout = null)
        {
            if (string.IsNullOrEmpty(modId))
                throw new ArgumentException("give your mod's id", nameof(modId));
            if (string.IsNullOrEmpty(alertId) || !alertId.StartsWith(modId + ".", StringComparison.Ordinal) || alertId.Length <= modId.Length + 1)
                throw new ArgumentException("an alert id starts with your mod's id and a dot: '" + modId + ".battle'", nameof(alertId));
            if (level <= AlertLevel.None || level > AlertLevel.AllHands)
                throw new ArgumentOutOfRangeException(nameof(level));
            double seconds = (timeout ?? AlertBoard.DefaultTimeout).Value;
            if (!(seconds > 0))
                throw new ArgumentOutOfRangeException(nameof(timeout), "the time-out must be more than 0");
            _board.Raise(alertId, level, reason, modId, seconds);
        }

        public void Clear(string alertId) => _board.Clear(alertId);

        public AlertLevel Level => _board.Level;

        public IReadOnlyList<AlertInfo> Active => _board.Active;
    }
}

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The alerts up on the ship, highest level first (docs/CrewApi.md, Alerts). Pure bookkeeping: what a level
    /// does to the crew is the plugin's, on <see cref="Changed"/>. Times are play seconds (RealSeconds).
    /// </summary>
    public sealed class AlertBoard
    {
        public static readonly Api.RealSeconds DefaultTimeout = Api.RealSeconds.FromMinutes(10);

        private sealed class Entry
        {
            public string Id, RaisedBy, Reason;
            public Api.AlertLevel Level;
            public double Expires;
            public long Order;
        }

        private readonly Func<double> _now;
        private readonly EventBus _events;
        private readonly List<Entry> _alerts = new List<Entry>();
        private long _order;

        public AlertBoard(Func<double> playSeconds, EventBus events = null)
        {
            _now = playSeconds ?? throw new ArgumentNullException(nameof(playSeconds));
            _events = events;
        }

        /// <summary>The highest level up now.</summary>
        public Api.AlertLevel Level => _alerts.Count == 0 ? Api.AlertLevel.None : _alerts.Max(a => a.Level);

        /// <summary>The alert that sets the level (the highest; the latest of equals), or null.</summary>
        public Api.AlertInfo Top => Info(_alerts.OrderByDescending(a => a.Level).ThenByDescending(a => a.Order).FirstOrDefault());

        public IReadOnlyList<Api.AlertInfo> Active =>
            _alerts.OrderByDescending(a => a.Level).ThenByDescending(a => a.Order).Select(Info).ToList();

        /// <summary>Old level, new level, and the alert that changed. Raised after every change, a renewal included.</summary>
        public event Action<Api.AlertLevel, Api.AlertLevel, AlertChanged> Changed;

        public bool IsUp(string alertId) => _alerts.Any(a => a.Id == alertId);

        /// <summary>Seconds left on <paramref name="alertId"/>; 0 when it isn't up.</summary>
        public double Remaining(string alertId)
        {
            var a = _alerts.FirstOrDefault(x => x.Id == alertId);
            return a == null ? 0 : Math.Max(0, a.Expires - _now());
        }

        /// <summary>Seconds until the level drops below <paramref name="level"/> unless something is renewed (0: not at it).</summary>
        public double RemainingAt(Api.AlertLevel level)
        {
            var at = _alerts.Where(a => a.Level >= level).ToList();
            return at.Count == 0 ? 0 : Math.Max(0, at.Max(a => a.Expires) - _now());
        }

        /// <summary>Raises or renews (new level, reason and time-out).</summary>
        public void Raise(string alertId, Api.AlertLevel level, string reason, string raisedBy, double timeoutSeconds)
        {
            if (string.IsNullOrEmpty(alertId)) throw new ArgumentException("give the alert an id", nameof(alertId));
            if (level <= Api.AlertLevel.None || level > Api.AlertLevel.AllHands) throw new ArgumentOutOfRangeException(nameof(level));
            if (!(timeoutSeconds > 0)) throw new ArgumentOutOfRangeException(nameof(timeoutSeconds), "the time-out must be more than 0");

            var before = Level;
            var entry = _alerts.FirstOrDefault(a => a.Id == alertId);
            string how = entry == null ? "raised" : "renewed";
            if (entry == null)
            {
                entry = new Entry { Id = alertId };
                _alerts.Add(entry);
            }
            entry.RaisedBy = raisedBy;
            entry.Level = level;
            entry.Reason = reason;
            entry.Expires = _now() + timeoutSeconds;
            entry.Order = ++_order;
            Report(before, entry, how, reason);
        }

        /// <summary>Takes the alert down; false when it wasn't up.</summary>
        public bool Clear(string alertId, string how = "cleared")
        {
            var entry = _alerts.FirstOrDefault(a => a.Id == alertId);
            if (entry == null)
                return false;
            var before = Level;
            _alerts.Remove(entry);
            Report(before, entry, how, entry.Reason);
            return true;
        }

        /// <summary>The player stands the crew down: every alert ends.</summary>
        public void StandDown()
        {
            foreach (var a in _alerts.ToList())
                Clear(a.Id, "stood down");
        }

        /// <summary>Ends the alerts whose time is up. Call regularly.</summary>
        public void Tick()
        {
            double now = _now();
            foreach (var a in _alerts.Where(x => now >= x.Expires).ToList())
                Clear(a.Id, "expired");
        }

        private void Report(Api.AlertLevel before, Entry entry, string how, string reason)
        {
            var e = new AlertChanged
            {
                AlertId = entry.Id,
                RaisedBy = entry.RaisedBy,
                From = (int)before,
                To = (int)Level,
                Reason = reason,
                How = how,
            };
            _events?.Publish(e);
            Changed?.Invoke(before, Level, e);
        }

        private Api.AlertInfo Info(Entry e) =>
            e == null ? null : new Api.AlertInfo(e.Id, e.RaisedBy, e.Level, e.Reason, new Api.RealSeconds(e.Expires));
    }
}
