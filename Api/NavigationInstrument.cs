using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// An instrument for the navigator, from another mod (docs/CrewApi.md, "Navigator: instruments"): pass one to
    /// <see cref="CrewNavigator.Register"/> and the navigator uses it as one of ours. It gets a button in the Navigator
    /// window and a row in Allowed Instruments, the first officer orders it, and what is read with it goes into the
    /// session's fix, the reckoning, the charts and <see cref="CrewNavigatorReading"/>. New in API 1.2.
    /// </summary>
    /// <remarks>
    /// All but <see cref="Take"/>, <see cref="CanUse"/>, <see cref="SightTime"/> and <see cref="SightSpeed"/> are read once,
    /// when it is registered. One that throws is logged and left out until the next load.
    /// </remarks>
    public abstract class NavigationInstrument
    {
        /// <summary>Your mod's id, a dot and a name: "mymod.star_fix". It is saved, so never change it.</summary>
        public abstract string Id { get; }
        /// <summary>As the button, the policy and the logs name it: "Star Fix".</summary>
        public abstract string DisplayName { get; }
        /// <summary>What must be aboard: one item for each, and at least one. The navigator holds the first.</summary>
        public abstract IReadOnlyList<InstrumentItem> Items { get; }

        /// <summary>
        /// What to measure this time, one at a time, 12 at most. Each is read before the next is asked for, so an iterator
        /// (yield return) can look at <see cref="SightSession.Lines"/> as it goes. Rain, or the navigator called away, may
        /// end it early: what was read still counts.
        /// </summary>
        public abstract IEnumerable<Measurement> Take(SightSession session);

        /// <summary>
        /// The local hours it works in, the last excluded: 18 and 6 for the night. Any hour by default. A navigator without a
        /// shift is only up from 20:00 to 4:00 and from 10:00 to 14:00.
        /// </summary>
        public virtual float FromLocalHour => 0f;
        public virtual float UntilLocalHour => 24f;
        /// <summary>Rain and storms spoil it.</summary>
        public virtual bool NeedsSky => true;
        /// <summary>How long before it can be used again.</summary>
        public virtual GameHours SpentFor => new GameHours(2);

        /// <summary>How long each sight takes, before <see cref="SightSpeed"/>. While the Captain sleeps they are all taken at once.</summary>
        public virtual GameSeconds SightTime => new GameSeconds(10);
        /// <summary>Who is quick at it. By default as with ours: 9 seconds at Dexterity 1, 5 at 5.</summary>
        public virtual StatCurve SightSpeed => StatCurves.Linear("D", 0.9, 0.5);

        /// <summary>The local hours the first officer orders it at. Never by default: only the Captain does.</summary>
        public virtual IReadOnlyList<float> OrderedAt => Array.Empty<float>();
        /// <summary>
        /// Ids of instruments the first officer leaves alone at that hour when this one can be used
        /// (<see cref="NavigatorInstrumentIds"/> has ours). They are ordered after it if they could still add to its fix.
        /// </summary>
        public virtual IReadOnlyList<string> Supersedes => Array.Empty<string>();

        /// <summary>The navigator writes positions read with it to the nearest this many minutes, however good they are. Ours: 15.</summary>
        public virtual int DialMinutes => 15;

        /// <summary>
        /// Anything else that must be so, once the rest is: false, and <paramref name="why"/> for the Captain ("The almanac is
        /// out of date.").
        /// </summary>
        /// <remarks>Asked about once a second while the Navigator window is open, and before a reading.</remarks>
        public virtual bool CanUse(InstrumentContext context, out string why)
        {
            why = null;
            return true;
        }
    }

    /// <summary>One item an instrument needs aboard. New in API 1.2.</summary>
    public sealed class InstrumentItem
    {
        public InstrumentItem(string name, Func<ShipItem, bool> matches)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("give it a name", nameof(name));
            Name = name;
            Matches = matches ?? throw new ArgumentNullException(nameof(matches));
        }

        /// <summary>As the crew name it: "almanac", for "Can't find almanac nearby!".</summary>
        public string Name { get; }
        /// <summary>Whether an item is one.</summary>
        /// <remarks>Asked of every item aboard, in the search for tools and before a reading: a component or name check.</remarks>
        public Func<ShipItem, bool> Matches { get; }
    }

    /// <summary>What an instrument may know. Never where the ship truly is, nor how good the navigator is. New in API 1.2.</summary>
    public class InstrumentContext
    {
        internal InstrumentContext(IReadOnlyList<ShipItem> items) { Items = items; }

        /// <summary>Now: days * 24 + the hour at longitude 0.</summary>
        public GameHours GlobalTime => GameHours.Now;
        /// <summary>The hour here, 0 to 24.</summary>
        public float LocalHour => Sun.sun != null ? Sun.sun.localTime : 0f;
        /// <summary>The items found, in the order of <see cref="NavigationInstrument.Items"/>.</summary>
        public IReadOnlyList<ShipItem> Items { get; }
        /// <summary>Where the navigator thinks the ship is; null with neither a fix nor a reckoning.</summary>
        public NavigatorPosition Estimated => CrewNavigator.Position();
    }

    /// <summary>
    /// The sight session an instrument's readings go into, up to date whenever you look. Every reading of three game hours,
    /// with any instrument, makes one fix. New in API 1.2.
    /// </summary>
    public sealed class SightSession : InstrumentContext
    {
        internal SightSession(IReadOnlyList<ShipItem> items) : base(items) { }

        /// <summary>"D125-Night-1"; null before its first line.</summary>
        public string Label { get; private set; }
        /// <summary>Everything read in it so far, oldest first, with other instruments too.</summary>
        public IReadOnlyList<PositionLine> Lines { get; private set; } = Array.Empty<PositionLine>();

        /// <summary>
        /// The <paramref name="count"/> of some measurements that cross best with each other and with <see cref="Lines"/>, in
        /// the order given: fewer when some can't be read from where the navigator thinks they are. With no idea where that
        /// is, the first ones.
        /// </summary>
        /// <remarks>Tries every candidate's function a few times.</remarks>
        public IReadOnlyList<Measurement> BestOf(IEnumerable<Measurement> candidates, int count)
        {
            if (candidates == null) throw new ArgumentNullException(nameof(candidates));
            var here = Estimated;
            var all = candidates.Where(m => m != null).ToList();
            if (here == null)
                return all.Take(Math.Max(0, count)).ToList();
            return ApiHost.BestOf(all, count, _session, here.Latitude, here.Longitude, GlobalTime);
        }

        private SightSessionSaveData _session;

        internal void Follow(SightSessionSaveData session)
        {
            _session = session;
            Label = session?.name;
            Lines = ApiHost.LinesOf(session);
        }
    }

    /// <summary>One of the navigator's instruments, ours or a mod's, as it is now (<see cref="CrewNavigator.Instruments"/>). New in API 1.2.</summary>
    public sealed class InstrumentInfo
    {
        internal InstrumentInfo(string id, string displayName, bool aboard, bool allowed, string whyNot)
        {
            Id = id; DisplayName = displayName; Aboard = aboard; Allowed = allowed; WhyNot = whyNot;
        }

        public string Id { get; }
        public string DisplayName { get; }
        /// <summary>All it needs was found in the last search for tools (every half hour of play, or when the Captain asks).</summary>
        public bool Aboard { get; }
        /// <summary>The first officer may order it (the navigator's Allowed Instruments policy).</summary>
        public bool Allowed { get; }
        /// <summary>It could be used now, by a navigator who is free.</summary>
        public bool Ready => WhyNot == null;
        /// <summary>Why not, for the player; null when <see cref="Ready"/>.</summary>
        public string WhyNot { get; }
    }
}
