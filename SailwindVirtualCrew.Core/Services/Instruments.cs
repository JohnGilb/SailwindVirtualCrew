using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>The instruments the navigator knows (docs/CrewApi.md, step N1): ours, in the order windows list them.</summary>
    public static class Instruments
    {
        /// <summary>By the stars, 18:00 to 6:00.</summary>
        public static readonly Instrument Quadrant = new Instrument("vc.quadrant", "Quadrant", "quadrant")
        {
            OldMethod = NavigationMethod.Quadrant, MeasuresLatitude = true, FromLocalHour = 18f, UntilLocalHour = 6f, SpentHours = 8f, OrderedAt = 0f,
        };

        public static readonly Instrument SunCompass = new Instrument("vc.sun_compass", "Sun Compass", "sun compass")
        {
            OldMethod = NavigationMethod.SunCompass, MeasuresLatitude = true, FromLocalHour = 11f, UntilLocalHour = 13f, OrderedAt = 12f, OrderPlace = 2,
        };

        public static readonly Instrument Chronometer = new Instrument("vc.chronometer", "Chronometer", "chronometer")
        {
            OldMethod = NavigationMethod.Chronometer, MeasuresLongitude = true, FromLocalHour = 11f, UntilLocalHour = 13f, OrderedAt = 12f, OrderPlace = 1,
        };

        public static readonly Instrument Chronocompass = new Instrument("vc.chronocompass", "Chronocompass", "chronocompass")
        {
            OldMethod = NavigationMethod.Chronocompass, MeasuresLatitude = true, MeasuresLongitude = true, FromLocalHour = 8f, UntilLocalHour = 16f, OrderedAt = 12f, OrderPlace = 0,
        };

        /// <summary>Reads the water, so at any hour and in any weather. The First Officer asks for it hourly, by an order of its own.</summary>
        public static readonly Instrument ChipLog = new Instrument("vc.chip_log", "Chip Log", "chip log")
        {
            OldMethod = NavigationMethod.ChipLog, MeasuresSpeed = true, NeedsSky = false, SpentHours = 0f,
        };

        public static readonly IReadOnlyList<Instrument> All = new[] { Quadrant, SunCompass, Chronometer, Chronocompass, ChipLog };

        /// <summary>The instrument with this id; null when no one here knows it (a mod that is gone).</summary>
        public static Instrument Find(string id) => All.FirstOrDefault(i => i.Id == id);

        /// <summary>Those the First Officer asks for at this local hour, in the order they are asked for.</summary>
        public static IEnumerable<Instrument> OrderedAt(float localHour) =>
            All.Where(i => i.OrderedAt.HasValue && Math.Abs(i.OrderedAt.Value - localHour) < 0.01f).OrderBy(i => i.OrderPlace);
    }
}
