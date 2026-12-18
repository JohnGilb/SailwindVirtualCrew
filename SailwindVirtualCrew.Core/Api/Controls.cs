using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>What kind of ship control a <see cref="ControlKey"/> names.</summary>
    public enum ControlKind
    {
        /// <summary>The wheel or tiller.</summary>
        Helm,
        /// <summary>Every sail at once.</summary>
        AllSails,
        /// <summary>One sail, by its identifier (mast and sail name).</summary>
        Sail,
        /// <summary>The anchor and its winch.</summary>
        Anchor,
    }

    /// <summary>
    /// A ship control that can be held (docs/CrewApi.md, Control holds). Compared by value. A hold on
    /// <see cref="AllSails"/> and one on a single sail overlap.
    /// </summary>
    public struct ControlKey : IEquatable<ControlKey>
    {
        public readonly ControlKind Kind;
        /// <summary>The sail's identifier for <see cref="ControlKind.Sail"/>; null otherwise.</summary>
        public readonly string Id;

        private ControlKey(ControlKind kind, string id)
        {
            Kind = kind;
            Id = id;
        }

        public static ControlKey Helm => new ControlKey(ControlKind.Helm, null);
        public static ControlKey AllSails => new ControlKey(ControlKind.AllSails, null);
        public static ControlKey Anchor => new ControlKey(ControlKind.Anchor, null);

        /// <summary>
        /// One sail by its identifier. From a game sail, use <c>CrewControls.SailKey(sail)</c> in the plugin's API,
        /// which finds the identifier for you.
        /// </summary>
        public static ControlKey Sail(string sailId)
        {
            if (string.IsNullOrEmpty(sailId))
                throw new ArgumentException("give the sail's identifier", nameof(sailId));
            return new ControlKey(ControlKind.Sail, sailId);
        }

        /// <summary>Whether a hold on one would hold the other: the same control, or a sail and every sail.</summary>
        public bool Overlaps(ControlKey other) =>
            Equals(other)
            || Kind == ControlKind.AllSails && other.Kind == ControlKind.Sail
            || Kind == ControlKind.Sail && other.Kind == ControlKind.AllSails;

        public bool Equals(ControlKey other) => Kind == other.Kind && string.Equals(Id, other.Id, StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is ControlKey k && Equals(k);
        public override int GetHashCode() => (int)Kind * 397 ^ (Id?.GetHashCode() ?? 0);
        public static bool operator ==(ControlKey a, ControlKey b) => a.Equals(b);
        public static bool operator !=(ControlKey a, ControlKey b) => !a.Equals(b);
        public override string ToString() => Kind == ControlKind.Sail ? "sail '" + Id + "'" : Kind == ControlKind.AllSails ? "the sails" : Kind.ToString().ToLowerInvariant();
    }

    /// <summary>How strongly a control is held.</summary>
    public enum HoldStrength
    {
        /// <summary>Others may still act; the hold is shown ("the jib is held by Dangerous Waters").</summary>
        Advise,
        /// <summary>
        /// The crew's automatic work (the pilot on the helm, auto-trim, standing orders, docking, kedging) leaves it
        /// alone, and stops what it was doing there. The player's own orders still go through: no mod can refuse the
        /// Captain. The strongest hold there is.
        /// </summary>
        Block,
    }

    /// <summary>One hold, as a read-only snapshot.</summary>
    public sealed class ControlHoldInfo
    {
        internal ControlHoldInfo(ControlKey key, string holderId, string modId, HoldStrength strength, string reason, RealSeconds expires)
        {
            Key = key;
            HolderId = holderId;
            ModId = modId;
            Strength = strength;
            Reason = reason;
            Expires = expires;
        }

        public ControlKey Key { get; }
        /// <summary>"dw.shot_away": the hold's own id, starting with the mod's.</summary>
        public string HolderId { get; }
        public string ModId { get; }
        public HoldStrength Strength { get; }
        /// <summary>Shown to the player, or null.</summary>
        public string Reason { get; }
        /// <summary>When it lapses unless renewed (play time, stopped while paused).</summary>
        public RealSeconds Expires { get; }

        public override string ToString() => Key + " held by " + HolderId + " (" + Strength + ")" + (Reason != null ? ": " + Reason : "");
    }

    /// <summary>A hold you took: dispose it to let go, renew it before its time-out to keep it.</summary>
    public interface IControlHold : IDisposable
    {
        ControlKey Key { get; }
        string HolderId { get; }
        /// <summary>False once released, lapsed or replaced by a new load.</summary>
        bool IsActive { get; }
        /// <summary>Starts the time-out again. Taking the same hold again does the same.</summary>
        void Renew();
    }

    public interface ICrewControls
    {
        /// <summary>
        /// Holds <paramref name="key"/> for <paramref name="holderId"/>, which must start with "<paramref name="modId"/>.".
        /// Taking a hold you already have renews it (with the new strength and reason). It lapses unless renewed within
        /// <paramref name="timeout"/> (1 minute by default), so a mod that stops working frees the control.
        /// </summary>
        IControlHold Hold(ControlKey key, string holderId, HoldStrength strength, string modId, string reason = null, RealSeconds? timeout = null);
        /// <summary>Lets go of a hold by id; false when it wasn't held.</summary>
        bool Release(ControlKey key, string holderId);
        /// <summary>
        /// Whether <paramref name="source"/> may work <paramref name="key"/> now: always for the player, and for a mod's
        /// own holds; otherwise not while anyone else holds it with <see cref="HoldStrength.Block"/>.
        /// </summary>
        bool CanAct(ControlKey key, CommandSource source);
        /// <summary>The holds on <paramref name="key"/> or overlapping it, strongest first.</summary>
        IReadOnlyList<ControlHoldInfo> HoldsOn(ControlKey key);
        IReadOnlyList<ControlHoldInfo> Active { get; }
    }

    /// <summary>A control was held or let go. <see cref="How"/>: taken, renewed, released, lapsed.</summary>
    public sealed class CrewControlChanged : CrewApiEvent
    {
        public CrewControlChanged(ControlKey key, string holderId, string modId, HoldStrength strength, string how)
        {
            Key = key;
            HolderId = holderId;
            ModId = modId;
            Strength = strength;
            How = how;
        }

        public ControlKey Key { get; }
        public string HolderId { get; }
        public string ModId { get; }
        public HoldStrength Strength { get; }
        public string How { get; }
    }

    internal sealed class CrewControlsApi : ICrewControls
    {
        private readonly ControlBoard _board;

        public CrewControlsApi(ControlBoard board) { _board = board; }

        public IControlHold Hold(ControlKey key, string holderId, HoldStrength strength, string modId, string reason = null, RealSeconds? timeout = null)
        {
            if (string.IsNullOrEmpty(modId))
                throw new ArgumentException("give your mod's id", nameof(modId));
            if (string.IsNullOrEmpty(holderId) || !holderId.StartsWith(modId + ".", StringComparison.Ordinal) || holderId.Length <= modId.Length + 1)
                throw new ArgumentException("a hold id starts with your mod's id and a dot: '" + modId + ".grappled'", nameof(holderId));
            if (strength != HoldStrength.Advise && strength != HoldStrength.Block)
                throw new ArgumentOutOfRangeException(nameof(strength));
            if (key.Kind == ControlKind.Sail && string.IsNullOrEmpty(key.Id))
                throw new ArgumentException("a sail key needs the sail's identifier: use ControlKey.Sail(id)", nameof(key));
            double seconds = (timeout ?? ControlBoard.DefaultTimeout).Value;
            if (!(seconds > 0))
                throw new ArgumentOutOfRangeException(nameof(timeout), "the time-out must be more than 0");
            return _board.Hold(key, holderId, modId, strength, reason, seconds);
        }

        public bool Release(ControlKey key, string holderId) => _board.Release(key, holderId);

        public bool CanAct(ControlKey key, CommandSource source) => _board.CanAct(key, source);

        public IReadOnlyList<ControlHoldInfo> HoldsOn(ControlKey key) => _board.HoldsOn(key);

        public IReadOnlyList<ControlHoldInfo> Active => _board.Active;
    }
}

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Who holds which ship controls (docs/CrewApi.md, Control holds). Pure bookkeeping and the one rule,
    /// <see cref="CanAct"/>; the task board refuses and stops blocked work, and the plugin's pilot, docking and
    /// kedging ask before acting. Times are play seconds (RealSeconds).
    /// </summary>
    public sealed class ControlBoard
    {
        public static readonly Api.RealSeconds DefaultTimeout = Api.RealSeconds.FromMinutes(1);

        private sealed class Entry
        {
            public Api.ControlKey Key;
            public string HolderId, ModId, Reason;
            public Api.HoldStrength Strength;
            public double Expires;
            public long Generation;
        }

        private readonly Func<double> _now;
        private readonly EventBus _events;
        private readonly List<Entry> _holds = new List<Entry>();
        private long _generation;

        public ControlBoard(Func<double> playSeconds, EventBus events = null)
        {
            _now = playSeconds ?? throw new ArgumentNullException(nameof(playSeconds));
            _events = events;
        }

        /// <summary>Raised after every change, a renewal included.</summary>
        public event Action<ControlChanged> Changed;

        /// <summary>Whether any <see cref="Api.HoldStrength.Block"/> hold is in force (cheap; for per-tick checks).</summary>
        public bool AnyBlock { get; private set; }

        public IReadOnlyList<Api.ControlHoldInfo> Active =>
            _holds.OrderByDescending(h => h.Strength).Select(Info).ToList();

        public IReadOnlyList<Api.ControlHoldInfo> HoldsOn(Api.ControlKey key) =>
            _holds.Where(h => h.Key.Overlaps(key)).OrderByDescending(h => h.Strength).Select(Info).ToList();

        /// <summary>Takes or renews a hold. The handle lets go when disposed.</summary>
        public Api.IControlHold Hold(Api.ControlKey key, string holderId, string modId, Api.HoldStrength strength, string reason, double timeoutSeconds)
        {
            if (string.IsNullOrEmpty(holderId)) throw new ArgumentException("give the hold an id", nameof(holderId));
            if (!(timeoutSeconds > 0)) throw new ArgumentOutOfRangeException(nameof(timeoutSeconds), "the time-out must be more than 0");

            var entry = Find(key, holderId);
            string how = entry == null ? "taken" : "renewed";
            bool changed = entry == null || entry.Strength != strength || entry.Reason != reason;
            if (entry == null)
            {
                entry = new Entry { Key = key, HolderId = holderId, Generation = ++_generation };
                _holds.Add(entry);
            }
            entry.ModId = modId;
            entry.Strength = strength;
            entry.Reason = reason;
            entry.Expires = _now() + timeoutSeconds;
            // A renewal that changes nothing a reader would see is not reported again.
            if (changed)
                Report(entry, how);
            return new Handle(this, key, holderId, entry.Generation, timeoutSeconds);
        }

        /// <summary>Lets go; false when it wasn't held.</summary>
        public bool Release(Api.ControlKey key, string holderId, string how = "released")
        {
            var entry = Find(key, holderId);
            if (entry == null)
                return false;
            _holds.Remove(entry);
            Report(entry, how);
            return true;
        }

        /// <summary>Lets go of every hold (a new game was loaded).</summary>
        public void Clear()
        {
            foreach (var h in _holds.ToList())
                Release(h.Key, h.HolderId, "released");
        }

        /// <summary>Lets go of the holds whose time is up. Call regularly.</summary>
        public void Tick()
        {
            double now = _now();
            foreach (var h in _holds.Where(x => now >= x.Expires).ToList())
                Release(h.Key, h.HolderId, "lapsed");
        }

        /// <summary>
        /// The player (and the harness) always may; a mod may work what it holds itself; otherwise nobody may work a
        /// control someone else holds with <see cref="Api.HoldStrength.Block"/>.
        /// </summary>
        public bool CanAct(Api.ControlKey key, CommandSource source) => BlockerFor(key, source) == null;

        /// <summary>The hold that stops <paramref name="source"/> working <paramref name="key"/>, or null.</summary>
        public Api.ControlHoldInfo BlockerFor(Api.ControlKey key, CommandSource source)
        {
            if (!AnyBlock || source.Kind == CommandSourceKind.Player || source.Kind == CommandSourceKind.Harness)
                return null;
            foreach (var h in _holds)
            {
                if (h.Strength != Api.HoldStrength.Block || !h.Key.Overlaps(key))
                    continue;
                if (source.Kind == CommandSourceKind.Mod && string.Equals(source.Detail, h.ModId, StringComparison.Ordinal))
                    continue;
                // The holder's own work: an operation of VC's works as its holder id (docs/CrewApi.md, operations).
                if (source.Detail != null && string.Equals(source.Detail, h.HolderId, StringComparison.Ordinal))
                    continue;
                return Info(h);
            }
            return null;
        }

        internal bool IsCurrent(Api.ControlKey key, string holderId, long generation)
        {
            var e = Find(key, holderId);
            return e != null && e.Generation == generation;
        }

        internal void Renew(Api.ControlKey key, string holderId, long generation, double timeoutSeconds)
        {
            var e = Find(key, holderId);
            if (e != null && e.Generation == generation)
                e.Expires = _now() + timeoutSeconds;
        }

        private Entry Find(Api.ControlKey key, string holderId) =>
            _holds.FirstOrDefault(h => h.Key.Equals(key) && h.HolderId == holderId);

        private void Update() => AnyBlock = _holds.Any(h => h.Strength == Api.HoldStrength.Block);

        private void Report(Entry entry, string how)
        {
            Update();
            var e = new ControlChanged
            {
                Kind = (int)entry.Key.Kind,
                KeyId = entry.Key.Id,
                HolderId = entry.HolderId,
                ModId = entry.ModId,
                Strength = (int)entry.Strength,
                Reason = entry.Reason,
                How = how,
            };
            _events?.Publish(e);
            Changed?.Invoke(e);
        }

        private static Api.ControlHoldInfo Info(Entry e) =>
            new Api.ControlHoldInfo(e.Key, e.HolderId, e.ModId, e.Strength, e.Reason, new Api.RealSeconds(e.Expires));

        private sealed class Handle : Api.IControlHold
        {
            private readonly ControlBoard _board;
            private readonly long _generation;
            private readonly double _timeout;

            public Handle(ControlBoard board, Api.ControlKey key, string holderId, long generation, double timeout)
            {
                _board = board;
                Key = key;
                HolderId = holderId;
                _generation = generation;
                _timeout = timeout;
            }

            public Api.ControlKey Key { get; }
            public string HolderId { get; }
            public bool IsActive => _board.IsCurrent(Key, HolderId, _generation);
            public void Renew() => _board.Renew(Key, HolderId, _generation, _timeout);

            public void Dispose()
            {
                if (IsActive)
                    _board.Release(Key, HolderId);
            }
        }
    }
}
