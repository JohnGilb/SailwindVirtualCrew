using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>Another ship the lookout can see.</summary>
    public sealed class ShipSighting
    {
        /// <summary>The scene object's instance id. Economy Overhaul reuses objects, so it only means one ship while she is in sight.</summary>
        public int Id;
        /// <summary>Her type ("brig"), or the name the Captain gave her when <see cref="Own"/> ("Albatross").</summary>
        public string Name;
        /// <summary>One of the Captain's own, called by her name.</summary>
        public bool Own;
        /// <summary>Whose colors she flies ("Aestrin"); empty when she is known to fly none (an independent), null when it isn't known.</summary>
        public string Colors;
        /// <summary>The line fact "flagged": yes, none for an independent, or no when there is nothing to say of her colors.</summary>
        public string Flagged => Colors == null ? "no" : Colors.Length == 0 ? "none" : "yes";
        /// <summary>Compass bearing from our ship, degrees clockwise from north.</summary>
        public double Bearing;
        public double Distance;
        /// <summary>Where her bow points, degrees clockwise from north.</summary>
        public double Course;
        public bool UnderWay;

        /// <summary>"brig" or "the Albatross".</summary>
        public string Ship => Own ? "the " + Name : Name;
        /// <summary>"a brig" or "the Albatross".</summary>
        public string AShip => Own ? "the " + Name : VesselNames.WithArticle(Name);
    }

    /// <summary>One row of the ship report.</summary>
    public sealed class ShipReportRow
    {
        public const string UnderWayKey = "look.lookout.ship.underway", MoreKey = "look.lookout.ship.more", StillKey = "look.lookout.ship.still";

        public string Key;
        /// <summary>The ship, for a row of one under way.</summary>
        public ShipSighting Sighting;
        /// <summary>How many more are under way, for the "more" row.</summary>
        public int Count;
        /// <summary>"two dhows and a cog", for those lying still.</summary>
        public string Ships;
        /// <summary>"northeast and east", for those lying still.</summary>
        public string Bearings;
    }

    /// <summary>The lookout's report of the other ships in sight (docs/LookoutShipReport.md).</summary>
    public static class ShipSightings
    {
        /// <summary>Ships under way given a row of their own; the rest are counted.</summary>
        public const int MaxRows = 5;

        /// <summary>Those under way first, then those lying still; each nearest first.</summary>
        public static List<ShipSighting> Ordered(IEnumerable<ShipSighting> ships) =>
            (ships ?? Enumerable.Empty<ShipSighting>())
                .Where(s => s != null)
                .OrderBy(s => s.UnderWay ? 0 : 1)
                .ThenBy(s => s.Distance)
                .ToList();

        /// <summary>The report's rows: one to a ship under way, a count of any past <see cref="MaxRows"/>, and one for all lying still.</summary>
        public static List<ShipReportRow> Rows(IReadOnlyList<ShipSighting> ordered)
        {
            var all = ordered ?? new List<ShipSighting>();
            var moving = all.Where(s => s.UnderWay).ToList();
            var rows = moving.Take(MaxRows).Select(s => new ShipReportRow { Key = ShipReportRow.UnderWayKey, Sighting = s }).ToList();
            if (moving.Count > MaxRows)
                rows.Add(new ShipReportRow { Key = ShipReportRow.MoreKey, Count = moving.Count - MaxRows });
            var still = all.Where(s => !s.UnderWay).ToList();
            if (still.Count > 0)
                rows.Add(new ShipReportRow
                {
                    Key = ShipReportRow.StillKey,
                    Ships = Counted(still),
                    Bearings = LookoutSightings.JoinWords(still.Select(s => CompassWords.Point8(s.Bearing))),
                });
            return rows;
        }

        /// <summary>"two Aestrin dhows, a cog and the Albatross": types and colors in order of the nearest of each, the Captain's own last.</summary>
        public static string Counted(IEnumerable<ShipSighting> ships)
        {
            var list = ships.ToList();
            var words = list.Where(s => !s.Own).GroupBy(s => string.IsNullOrEmpty(s.Colors) ? s.Name : s.Colors + " " + s.Name)
                .Select(g => g.Count() == 1 ? VesselNames.WithArticle(g.Key) : CompassWords.Number(g.Count()) + " " + g.Key + "s")
                .Concat(list.Where(s => s.Own).Select(s => s.Ship));
            return LookoutSightings.JoinWords(words);
        }

        /// <summary>
        /// How far off a masthead <paramref name="mastHeight"/> above the sea can be made out by a lookout whose smallest
        /// visible angle is <paramref name="thresholdDeg"/>, from an eye <paramref name="eyeHeight"/> above it. The rule land
        /// is sighted by: what stands above the horizon must fill that angle. The game doesn't sink ships below the horizon
        /// as it does land, so a spyglass alone would show a moored dhow 30 km off.
        /// </summary>
        public static double VisibleRange(double mastHeight, double thresholdDeg, double eyeHeight)
        {
            double tan = Math.Tan(Math.Max(0, thresholdDeg) * Math.PI / 180.0);
            double near = 0, far = FarthestSight;
            for (int i = 0; i < 24; i++)
            {
                double d = (near + far) / 2;
                double drop = LookoutHorizon.Drop((float)d, (float)Math.Max(0, eyeHeight), EmergedMetres, 0f);
                if (mastHeight - drop > d * tan) near = d;
                else far = d;
            }
            return near;
        }

        private const double FarthestSight = 30000;
        /// <summary>The game's BoatHorizon.fullyEmergedDistance: a ship nearer than this stands clear of the horizon.</summary>
        private const float EmergedMetres = 750f;
    }
}
