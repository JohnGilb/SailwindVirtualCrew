using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>One landmass the lookout has some certainty in, as the Captain asks about it.</summary>
    public sealed class LookoutSighting
    {
        public string Key;
        /// <summary>The island's name, only when the lookout identified it and the Captain has been there.</summary>
        public string Name;
        /// <summary>Certainty reached "identified" (1 or more); short of it, the lookout isn't sure yet.</summary>
        public bool Identified;
        /// <summary>Compass bearing from the boat, degrees clockwise from north.</summary>
        public double Bearing;
        public double Distance;

        public bool Named => Identified && !string.IsNullOrEmpty(Name);

        /// <summary>
        /// Which kind of sighting this is, for line keys: "named" (Gold Rock City), "unfamiliar" (identified land the
        /// Captain has never visited) or "unsure" (glimpsed, not yet certain).
        /// </summary>
        public string Kind => Named ? "named" : Identified ? "unfamiliar" : "unsure";
    }

    /// <summary>
    /// The lookout's answers when the Captain talks to them (docs/CrewLinesCatalogue.md section 13): what to say first,
    /// whether there is more to offer, and the order of the full report.
    /// </summary>
    public static class LookoutSightings
    {
        /// <summary>
        /// The sightings in report order: the most immediate first (the nearest identified landmass), then the rest of
        /// the identified ones nearest first, then the unsure ones nearest first.
        /// </summary>
        public static List<LookoutSighting> Ordered(IEnumerable<LookoutSighting> sightings) =>
            (sightings ?? Enumerable.Empty<LookoutSighting>())
                .Where(s => s != null)
                .OrderBy(s => s.Identified ? 0 : 1)
                .ThenBy(s => s.Distance)
                .ToList();

        /// <summary>
        /// The first answer's line key: <c>look.lookout.named</c>, <c>.unfamiliar</c> (an identified landmass leads),
        /// <c>.unsure</c> (only glimpses) or <c>.none</c>. <paramref name="ordered"/> is from <see cref="Ordered"/>.
        /// </summary>
        public static string FirstKey(IReadOnlyList<LookoutSighting> ordered) =>
            ordered == null || ordered.Count == 0 ? "look.lookout.none" : "look.lookout." + ordered[0].Kind;

        /// <summary>
        /// How many landmasses besides the one named first, for the offer of a full report; 0 when the first answer
        /// named none (nothing in sight, or only glimpses), since "others" would then mean nothing.
        /// </summary>
        public static int Others(IReadOnlyList<LookoutSighting> ordered) =>
            ordered == null || ordered.Count == 0 || !ordered[0].Identified ? 0 : ordered.Count - 1;

        /// <summary>
        /// The full report's rows, in order: one per named landmass and per glimpse, and the unfamiliar landmasses
        /// together in one row where the first of them falls (its <see cref="LookoutReportRow.Bearings"/> holding
        /// each one's bearing, nearest first). <paramref name="ordered"/> is from <see cref="Ordered"/>.
        /// </summary>
        public static List<LookoutReportRow> Rows(IReadOnlyList<LookoutSighting> ordered)
        {
            var rows = new List<LookoutReportRow>();
            LookoutReportRow unfamiliar = null;
            foreach (var s in ordered ?? new List<LookoutSighting>())
            {
                if (s.Kind != "unfamiliar")
                {
                    rows.Add(new LookoutReportRow { Kind = s.Kind, Sighting = s, Bearings = { s.Bearing } });
                    continue;
                }
                if (unfamiliar == null)
                {
                    unfamiliar = new LookoutReportRow { Kind = "unfamiliar", Sighting = s };
                    rows.Add(unfamiliar);
                }
                unfamiliar.Bearings.Add(s.Bearing);
            }
            return rows;
        }

        /// <summary>"west, southwest and north": the words in order, repeats dropped.</summary>
        public static string JoinWords(IEnumerable<string> words)
        {
            var list = (words ?? Enumerable.Empty<string>()).Where(w => !string.IsNullOrEmpty(w)).Distinct().ToList();
            if (list.Count <= 1)
                return list.Count == 0 ? "" : list[0];
            return string.Join(", ", list.Take(list.Count - 1).ToArray()) + " and " + list[list.Count - 1];
        }
    }

    /// <summary>One row of the lookout's full report: a landmass, or every unfamiliar landmass together.</summary>
    public sealed class LookoutReportRow
    {
        /// <summary>"named", "unfamiliar" or "unsure", as <see cref="LookoutSighting.Kind"/>.</summary>
        public string Kind;
        /// <summary>The row's landmass (for a grouped row, the nearest of them).</summary>
        public LookoutSighting Sighting;
        /// <summary>The bearings the row covers, degrees, nearest landmass first.</summary>
        public readonly List<double> Bearings = new List<double>();

        public string Key => "look.lookout.item." + Kind;
    }
}
