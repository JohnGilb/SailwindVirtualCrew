using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Api;

namespace CrewApiSample.Crew
{
    /// <summary>
    /// An instrument for the navigator: the bearings of sea marks, and the distance to the nearest. The mod says what to
    /// measure; the navigator measures it, misreads it a little and works out the position.
    /// </summary>
    internal sealed class MarkBearings : NavigationInstrument
    {
        internal const string InstrumentId = "sample.mark_bearings";   // saved: never change it

        private static readonly HashSet<string> Compasses = new HashSet<string> { "compass", "sun compass", "chronocompass" };

        public override string Id => InstrumentId;
        public override string DisplayName => "Mark Bearings";
        public override IReadOnlyList<InstrumentItem> Items { get; } = new[] { new InstrumentItem("compass", item => Compasses.Contains(item.name)) };

        // The first officer orders it with our own noon and midnight sights, and in place of them: it gives both coordinates.
        public override IReadOnlyList<float> OrderedAt => new[] { 0f, 12f };
        public override IReadOnlyList<string> Supersedes => new[]
        {
            NavigatorInstrumentIds.Quadrant, NavigatorInstrumentIds.SunCompass, NavigatorInstrumentIds.Chronometer, NavigatorInstrumentIds.Chronocompass,
        };
        public override int DialMinutes => 1;

        public override bool CanUse(InstrumentContext context, out string why)
        {
            why = InSight().Any() ? null : "There's no sea mark in sight.";
            return why == null;
        }

        public override IEnumerable<Measurement> Take(SightSession session)
        {
            var marks = InSight().ToList();
            foreach (var bearing in session.BestOf(marks.Select(Bearing), 2))
                yield return bearing;       // taken before we carry on: session.Lines has it by the next line
            // A distance crosses the bearing of the same mark squarely, so one mark is enough.
            if (marks.Count > 0)
                yield return Distance(marks[0]);
        }

        // Nearest first.
        private static IEnumerable<SeaMark> InSight()
        {
            var ship = CrewStations.CrewBoat;
            return !ship ? Enumerable.Empty<SeaMark>() : SignalWorld.Marks.Select(mark =>
            {
                SignalWorld.Sight(ship, mark, out _, out double miles);
                return new { mark, miles };
            }).Where(m => m.miles <= SignalWorld.MarkVisibleMiles).OrderBy(m => m.miles).Select(m => m.mark);
        }

        // To where the navigator has the mark. Reads is what the compass shows, which differs once the mark has dragged:
        // then the fix is off too, and nobody aboard can know.
        private static Measurement Bearing(SeaMark mark)
        {
            var bearing = Measurement.BearingTo(mark.Name, mark.Latitude, mark.Longitude, precisionDegrees: 1);
            bearing.Reads = () =>
            {
                SignalWorld.Sight(CrewStations.CrewBoat, mark, out double degrees, out _);
                return degrees;
            };
            return bearing;
        }

        private static Measurement Distance(SeaMark mark)
        {
            var distance = Measurement.MilesTo(mark.Name, mark.Latitude, mark.Longitude, precisionMiles: 0.5);
            distance.Highest = SignalWorld.MarkVisibleMiles;
            distance.Reads = () =>
            {
                SignalWorld.Sight(CrewStations.CrewBoat, mark, out _, out double miles);
                return miles;
            };
            return distance;
        }
    }
}
