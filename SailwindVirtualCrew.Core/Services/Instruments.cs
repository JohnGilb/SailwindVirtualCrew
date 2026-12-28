using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>One reading the First Officer orders, and those left alone for it (<see cref="Instruments.Choose"/>).</summary>
    public sealed class OrderedReading
    {
        internal OrderedReading(Instrument instrument, IReadOnlyList<Instrument> instead) { Instrument = instrument; Instead = instead; }
        public Instrument Instrument { get; }
        /// <summary>To order after all, should it not give a fix.</summary>
        public IReadOnlyList<Instrument> Instead { get; }
    }

    /// <summary>
    /// The instruments the navigator knows (docs/CrewApi.md, "Navigator: instruments"): ours, in the order windows list
    /// them, then other mods' as they were registered.
    /// </summary>
    public static class Instruments
    {
        /// <summary>By the stars, 18:00 to 6:00.</summary>
        public static readonly Instrument Quadrant = new Instrument("vc.quadrant", "Quadrant", "quadrant")
        {
            OldMethod = NavigationMethod.Quadrant, MeasuresLatitude = true, FromLocalHour = 18f, UntilLocalHour = 6f, SpentHours = 8f, OrderedAt = new[] { 0f },
        };

        public static readonly Instrument SunCompass = new Instrument("vc.sun_compass", "Sun Compass", "sun compass")
        {
            OldMethod = NavigationMethod.SunCompass, MeasuresLatitude = true, FromLocalHour = 11f, UntilLocalHour = 13f, OrderedAt = new[] { 12f }, OrderPlace = 2,
        };

        public static readonly Instrument Chronometer = new Instrument("vc.chronometer", "Chronometer", "chronometer")
        {
            OldMethod = NavigationMethod.Chronometer, MeasuresLongitude = true, FromLocalHour = 11f, UntilLocalHour = 13f, OrderedAt = new[] { 12f }, OrderPlace = 1,
        };

        public static readonly Instrument Chronocompass = new Instrument("vc.chronocompass", "Chronocompass", "chronocompass")
        {
            OldMethod = NavigationMethod.Chronocompass, MeasuresLatitude = true, MeasuresLongitude = true, FromLocalHour = 8f, UntilLocalHour = 16f, OrderedAt = new[] { 12f }, OrderPlace = 0,
        };

        /// <summary>Reads the water, so at any hour and in any weather. The First Officer asks for it hourly, by an order of its own.</summary>
        public static readonly Instrument ChipLog = new Instrument("vc.chip_log", "Chip Log", "chip log")
        {
            OldMethod = NavigationMethod.ChipLog, MeasuresSpeed = true, NeedsSky = false, SpentHours = 0f,
        };

        /// <summary>
        /// Not an instrument: a position the Captain worked out and had the navigator write in the log. Not in <see cref="All"/>,
        /// so nobody is ordered to use it.
        /// </summary>
        public static readonly Instrument CaptainsEntry = new Instrument("vc.captains_entry", "Captain's Entry", null)
        {
            MeasuresLatitude = true, MeasuresLongitude = true, NeedsSky = false, SpentHours = 0f, DialMinutes = 1,
        };

        /// <summary>Replaced, not changed, when a mod adds or takes out one: safe to go through while that happens.</summary>
        public static IReadOnlyList<Instrument> All { get; private set; } = new[] { Quadrant, SunCompass, Chronometer, Chronocompass, ChipLog };

        /// <summary>Adds a mod's instrument. The caller has checked its id (HookList.CheckId).</summary>
        public static Instrument Add(string id, string label, string itemName, float fromLocalHour, float untilLocalHour, bool needsSky,
            float spentHours, IEnumerable<float> orderedAt, IEnumerable<string> supersedes, int dialMinutes)
        {
            if (Find(id) != null) throw new ArgumentException("'" + id + "' is already registered", nameof(id));
            var added = new Instrument(id, label, itemName)
            {
                IsOurs = false, FromLocalHour = fromLocalHour, UntilLocalHour = untilLocalHour, NeedsSky = needsSky, SpentHours = spentHours,
                OrderedAt = orderedAt?.Select(WatchClock.NormalizeHour).Distinct().ToArray() ?? Array.Empty<float>(), OrderPlace = 100,
                Supersedes = supersedes?.Where(s => s != null && s != id).ToArray() ?? Array.Empty<string>(), DialMinutes = dialMinutes,
            };
            All = All.Concat(new[] { added }).ToArray();
            return added;
        }

        /// <summary>Takes out a mod's instrument; ours stay.</summary>
        public static bool Remove(Instrument instrument)
        {
            if (instrument == null || instrument.IsOurs || !All.Contains(instrument)) return false;
            All = All.Where(i => i != instrument).ToArray();
            return true;
        }

        /// <summary>The instrument with this id; null when no one here knows it (a mod that is gone).</summary>
        public static Instrument Find(string id) =>
            id == CaptainsEntry.Id ? CaptainsEntry : All.FirstOrDefault(i => i.Id == id);

        /// <summary>Those the First Officer asks for at this local hour, in the order they are asked for.</summary>
        public static IEnumerable<Instrument> OrderedAt(float localHour) =>
            All.Where(i => i.OrderedAt.Any(h => Math.Abs(h - WatchClock.NormalizeHour(localHour)) < 0.01f)).OrderBy(i => i.OrderPlace);

        /// <summary>Every local hour an instrument is asked for at, once each.</summary>
        public static IEnumerable<float> OrderHours => All.SelectMany(i => i.OrderedAt).Distinct().OrderBy(h => h);

        /// <summary>
        /// Which of those that can be used now to order: not one superseded by another that is. One superseded only by an
        /// instrument itself left alone is ordered, so nothing is dropped for something that isn't used.
        /// </summary>
        public static List<OrderedReading> Choose(IEnumerable<Instrument> usable)
        {
            var all = usable.ToList();
            var left = all.ToList();
            var chosen = new List<OrderedReading>();
            while (left.Count > 0)
            {
                // Two that supersede each other: the first.
                var next = left.FirstOrDefault(i => !left.Any(j => j != i && j.Supersedes.Contains(i.Id))) ?? left[0];
                left.Remove(next);
                var instead = left.Where(i => next.Supersedes.Contains(i.Id)).ToList();
                left.RemoveAll(instead.Contains);
                chosen.Add(new OrderedReading(next, instead));
            }
            return chosen.OrderBy(c => all.IndexOf(c.Instrument)).ToList();
        }
    }
}
