using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Api;

namespace SailwindVirtualCrew.Core
{
    /// <summary>One measurement as the solver sees it: what it would read anywhere, and what it did read.</summary>
    public sealed class SolverLine
    {
        private const double Radians = Math.PI / 180.0;
        // Degrees to either side when a mod's function is tried for its slope.
        private const double Probe = 0.01;

        public MeasurementKind Kind;
        /// <summary>What it reads at a latitude and longitude, for <see cref="MeasurementKind.Other"/>.</summary>
        public Func<double, double, double> At;
        public double TargetLatitude, TargetLongitude;
        /// <summary>360 for a bearing; 0: it doesn't wrap.</summary>
        public double WrapsAt;
        public double Read;
        /// <summary>How finely it was read, and the most it may be out by, in its own units.</summary>
        public double Precision, Error;
        /// <summary>Degrees either way on each axis the line may be out by besides: its target's place.</summary>
        public double PlaceError;
        /// <summary>Degrees the ship may have sailed since with no reckoning of it.</summary>
        public double WayError;
        /// <summary>Degrees the ship is known to have sailed since: the whole line is moved along by it.</summary>
        public double MovedNorth, MovedEast;

        internal bool HasTarget => Kind == MeasurementKind.Bearing || Kind == MeasurementKind.Distance;

        public double Residual(double latitude, double longitude)
        {
            double off = Read - Value(latitude - MovedNorth, longitude - MovedEast);
            return Wrap(off);
        }

        private double Wrap(double off) => WrapsAt > 0 ? off - WrapsAt * Math.Round(off / WrapsAt) : off;

        private double Value(double latitude, double longitude)
        {
            switch (Kind)
            {
                case MeasurementKind.Latitude: return latitude;
                case MeasurementKind.Longitude: return longitude;
                case MeasurementKind.Bearing: return Bearing(latitude, longitude, TargetLatitude, TargetLongitude);
                case MeasurementKind.Distance: return Miles(latitude, longitude, TargetLatitude, TargetLongitude);
                default: return At(latitude, longitude);
            }
        }

        /// <summary>How fast it changes to the north and to the east, in its own units a degree.</summary>
        internal void Slope(double latitude, double longitude, out double north, out double east)
        {
            latitude -= MovedNorth;
            longitude -= MovedEast;
            north = east = 0;
            double toNorth = TargetLatitude - latitude, toEast = TargetLongitude - longitude, square = toNorth * toNorth + toEast * toEast;
            switch (Kind)
            {
                case MeasurementKind.Latitude: north = 1; break;
                case MeasurementKind.Longitude: east = 1; break;
                case MeasurementKind.Bearing:
                    if (square <= 1e-18) break;
                    north = toEast / square / Radians;
                    east = -toNorth / square / Radians;
                    break;
                case MeasurementKind.Distance:
                    if (square <= 1e-18) break;
                    north = -toNorth / Math.Sqrt(square) * NavigatorMapRules.MilesPerDegree;
                    east = -toEast / Math.Sqrt(square) * NavigatorMapRules.MilesPerDegree;
                    break;
                default:
                    north = Wrap(At(latitude + Probe, longitude) - At(latitude - Probe, longitude)) / (2 * Probe);
                    east = Wrap(At(latitude, longitude + Probe) - At(latitude, longitude - Probe)) / (2 * Probe);
                    break;
            }
        }

        /// <summary>Degrees from true north, 0 to 360, from one place to another.</summary>
        public static double Bearing(double fromLatitude, double fromLongitude, double toLatitude, double toLongitude)
        {
            double degrees = Math.Atan2(toLongitude - fromLongitude, toLatitude - fromLatitude) / Radians;
            return degrees < 0 ? degrees + 360 : degrees;
        }

        public static double Miles(double fromLatitude, double fromLongitude, double toLatitude, double toLongitude)
        {
            double north = toLatitude - fromLatitude, east = toLongitude - fromLongitude;
            return Math.Sqrt(north * north + east * east) * NavigatorMapRules.MilesPerDegree;
        }
    }

    /// <summary>A line of position where it passes the ship: straight enough there, whatever it is of.</summary>
    public struct LineAt
    {
        /// <summary>False when the measurement tells nothing here (it reads the same on every side).</summary>
        public bool Known;
        /// <summary>The nearest point on it, not moved along.</summary>
        public double Latitude, Longitude;
        /// <summary>How fast the reading changes to the north and east, in its own units a degree. The line runs square to it.</summary>
        public double SlopeNorth, SlopeEast;
    }

    /// <summary>What some lines come to.</summary>
    public sealed class SolvedPosition
    {
        /// <summary>They cross well enough to say where the ship is.</summary>
        public bool HasPosition;
        public double Latitude, Longitude;
        /// <summary>The furthest it can be out on each axis if every line is out by its Error.</summary>
        public double LatitudeError, LongitudeError;
        public SightShape Shape;
        /// <summary>Degrees from the position to the furthest line, those that run together counted as one.</summary>
        public double Spread;
        /// <summary>Each line as it passes the position, else the estimate; in the order given. Empty with neither.</summary>
        public LineAt[] Lines = new LineAt[0];
        /// <summary>The lines as they are drawn, those that run together as one: that of the newest last.</summary>
        public List<SightMarkSaveData> Marks = new List<SightMarkSaveData>();
        /// <summary>
        /// With an estimate and no position, the nearest point to it on the newest line, and how far off the line may be:
        /// all it says of where the ship is.
        /// </summary>
        public (double Latitude, double Longitude, double Error)? Nearest;
    }

    /// <summary>
    /// The position that fits some measurements best (docs/CrewApi.md, "Groups: from lines to a position"). It weighs them
    /// only by how finely they were read, and believes them all. Pure arithmetic: it sees functions and numbers.
    /// </summary>
    public static class PositionSolver
    {
        /// <summary>Lines within this many degrees of each other are averaged into one.</summary>
        public const double MergeDegrees = 10;
        /// <summary>Lines that cross at less than this say too little of where along them the ship is.</summary>
        public const double CrossingDegrees = 30;

        private const int MaxSteps = 80;
        private const double SamePlace = 0.01, LongestStep = 10, FurthestOut = 400;

        private struct Place
        {
            internal double Latitude, Longitude, Misfit;
        }

        /// <param name="estimate">Where the navigator thinks the ship is (latitude, longitude): of two places the lines
        /// fit, the nearer. Without it such lines give no position.</param>
        public static SolvedPosition Solve(IReadOnlyList<SolverLine> lines, (double Latitude, double Longitude)? estimate)
        {
            var solved = new SolvedPosition { Shape = lines.Count == 1 ? SightShape.Line : SightShape.None };
            if (lines.Count == 0)
                return solved;
            if (lines.Count > 1 && TryFit(lines, estimate, out var fit))
            {
                Combine(lines, fit, solved);
                if (solved.HasPosition)
                    return solved;
            }
            if (estimate.HasValue)
            {
                // Worked out where the newest passes, since any but the straightest runs another way far from there.
                var (latitude, longitude) = NearestOn(lines[lines.Count - 1], estimate.Value.Latitude, estimate.Value.Longitude);
                var passing = lines.Select(l => Linear(l, latitude, longitude)).ToArray();
                var groups = Merge(lines, passing);
                solved.Lines = passing.Select((p, i) => p.Unmoved(lines[i])).ToArray();
                solved.Shape = groups.Count == 1 ? SightShape.Line : SightShape.None;
                solved.Marks = Marks(lines, groups, latitude, longitude);
                var newest = groups.FirstOrDefault(g => g.Members.Contains(lines.Count - 1));
                if (newest != null)
                {
                    double error = newest.Members.Sum(i => ErrorAcross(lines[i], passing[i]) * passing[i].Weight) / newest.Members.Sum(i => passing[i].Weight);
                    solved.Nearest = (latitude + newest.North * newest.Off, longitude + newest.East * newest.Off, error);
                }
            }
            return solved;
        }

        // How far a line may lie off, square to it, in degrees.
        private static double ErrorAcross(SolverLine line, Passing p) =>
            line.Error / p.Slope + line.PlaceError * (Math.Abs(p.North) + Math.Abs(p.East)) + line.WayError;

        /// <summary>The nearest point on a line, moved along. The same place back when it tells nothing there.</summary>
        private static (double Latitude, double Longitude) NearestOn(SolverLine line, double latitude, double longitude)
        {
            if (line.Kind == MeasurementKind.Bearing)
            {
                // The line starts at the target, and she can't be on top of it.
                double angle = (line.Read + 180) * Math.PI / 180.0, targetNorth = line.TargetLatitude + line.MovedNorth, targetEast = line.TargetLongitude + line.MovedEast;
                double along = Math.Max(0.02, (latitude - targetNorth) * Math.Cos(angle) + (longitude - targetEast) * Math.Sin(angle));
                return (targetNorth + along * Math.Cos(angle), targetEast + along * Math.Sin(angle));
            }
            // Straight across to it: at once for a circle, a few steps for a curve that isn't one.
            double north = latitude, east = longitude;
            for (int step = 0; step < 8; step++)
            {
                var p = Linear(line, north, east);
                if (!p.Known || Math.Abs(p.Off) > 90)
                    return (latitude, longitude);
                north += p.North * p.Off;
                east += p.East * p.Off;
                if (Math.Abs(p.Off) < 1e-7)
                    break;
            }
            return double.IsNaN(north + east) ? (latitude, longitude) : (north, east);
        }

        private static List<SightMarkSaveData> Marks(IReadOnlyList<SolverLine> lines, List<Group> groups, double latitude, double longitude) =>
            groups.OrderBy(g => g.Members.Max()).Select(g =>
            {
                var first = lines[g.Members[0]];
                // A bearing and a distance merged, or stars, are drawn as one straight line.
                bool target = first.HasTarget && g.Members.All(i => lines[i].Kind == first.Kind
                    && SolverLine.Miles(first.TargetLatitude, first.TargetLongitude, lines[i].TargetLatitude, lines[i].TargetLongitude) <= 1);
                double direction = Math.Atan2(-g.North, g.East) * 180.0 / Math.PI;
                return new SightMarkSaveData
                {
                    latitude = (float)(latitude + g.North * g.Off), longitude = (float)(longitude + g.East * g.Off), direction = (float)((direction + 360) % 180),
                    kind = (int)(target ? first.Kind : MeasurementKind.Other),
                    targetLatitude = target ? (float)(first.TargetLatitude + first.MovedNorth) : 0f, targetLongitude = target ? (float)(first.TargetLongitude + first.MovedEast) : 0f,
                };
            }).ToList();

        // ------------------------------------------------------------------ the best fit

        private static bool TryFit(IReadOnlyList<SolverLine> lines, (double Latitude, double Longitude)? estimate, out Place fit)
        {
            fit = default(Place);
            var places = new List<Place>();
            foreach (var start in Starts(lines, estimate))
                if (TryDescend(lines, start.Latitude, start.Longitude, out var place)
                    && !places.Any(p => Math.Abs(p.Latitude - place.Latitude) + Math.Abs(p.Longitude - place.Longitude) < SamePlace))
                    places.Add(place);
            if (places.Count == 0)
                return false;
            // Two places fit when neither is worse by more than the readings may be out.
            double best = places.Min(p => p.Misfit);
            var fitting = places.Where(p => p.Misfit <= best + 4).ToList();
            if (fitting.Count > 1 && !estimate.HasValue)
                return false;
            fit = !estimate.HasValue ? fitting[0] : fitting.OrderBy(p =>
                Math.Pow(p.Latitude - estimate.Value.Latitude, 2) + Math.Pow(p.Longitude - estimate.Value.Longitude, 2)).First();
            return true;
        }

        private static IEnumerable<Place> Starts(IReadOnlyList<SolverLine> lines, (double Latitude, double Longitude)? estimate)
        {
            if (estimate.HasValue)
                yield return new Place { Latitude = estimate.Value.Latitude, Longitude = estimate.Value.Longitude };
            var latitude = lines.FirstOrDefault(l => l.Kind == MeasurementKind.Latitude);
            var longitude = lines.FirstOrDefault(l => l.Kind == MeasurementKind.Longitude);
            if (latitude != null && longitude != null)
                yield return new Place { Latitude = latitude.Read + latitude.MovedNorth, Longitude = longitude.Read + longitude.MovedEast };
            // Round each target, where a poor estimate goes wrong most easily.
            foreach (var l in lines.Where(l => l.HasTarget))
            {
                double north = l.TargetLatitude + l.MovedNorth, east = l.TargetLongitude + l.MovedEast;
                if (l.Kind == MeasurementKind.Distance)
                    for (int i = 0; i < 8; i++)
                        yield return Off(north, east, i * 45 + 10, l.Read / NavigatorMapRules.MilesPerDegree);
                else
                    foreach (double away in new[] { 0.05, 0.3, 1.5 })
                        yield return Off(north, east, l.Read + 180, away);
            }
            if (estimate.HasValue || lines.All(l => l.Kind != MeasurementKind.Other))
                yield break;
            // A mod's own function and no idea where to begin: the likeliest of a coarse net over the world.
            var net = new List<Place>();
            for (int north = -75; north <= 75; north += 15)
                for (int east = -180; east < 180; east += 20)
                    net.Add(new Place { Latitude = north + 0.5, Longitude = east + 0.5, Misfit = Misfit(lines, north + 0.5, east + 0.5) });
            foreach (var place in net.Where(p => !double.IsNaN(p.Misfit)).OrderBy(p => p.Misfit).Take(12))
                yield return place;
        }

        private static Place Off(double latitude, double longitude, double bearing, double degrees)
        {
            double angle = bearing * Math.PI / 180.0;
            return new Place { Latitude = latitude + degrees * Math.Cos(angle), Longitude = longitude + degrees * Math.Sin(angle) };
        }

        // How badly the lines disagree with a place, as shares of what each may be out by.
        private static double Misfit(IReadOnlyList<SolverLine> lines, double latitude, double longitude)
        {
            double sum = 0;
            foreach (var l in lines)
                sum += Math.Pow(l.Residual(latitude, longitude) / Math.Max(l.Error, 1e-9), 2);
            return sum;
        }

        private static double Cost(IReadOnlyList<SolverLine> lines, double latitude, double longitude)
        {
            double sum = 0;
            foreach (var l in lines)
                sum += Math.Pow(l.Residual(latitude, longitude) / l.Precision, 2);
            return sum;
        }

        // Least squares by damped steps (Levenberg-Marquardt). False when it doesn't settle.
        private static bool TryDescend(IReadOnlyList<SolverLine> lines, double latitude, double longitude, out Place place)
        {
            place = default(Place);
            double cost = Cost(lines, latitude, longitude), damping = 1e-3;
            for (int step = 0; step < MaxSteps; step++)
            {
                double nn = 0, ne = 0, ee = 0, bn = 0, be = 0;
                foreach (var l in lines)
                {
                    l.Slope(latitude, longitude, out double north, out double east);
                    double off = l.Residual(latitude, longitude) / l.Precision;
                    north /= l.Precision;
                    east /= l.Precision;
                    nn += north * north; ne += north * east; ee += east * east;
                    bn += north * off; be += east * off;
                }
                if (double.IsNaN(cost) || double.IsInfinity(cost) || double.IsNaN(nn + ee + bn + be) || nn + ee <= 0)
                    return false;
                bool better = false;
                while (!better && damping < 1e12)
                {
                    double d = damping * (nn + ee), det = (nn + d) * (ee + d) - ne * ne;
                    double north = ((ee + d) * bn - ne * be) / det, east = ((nn + d) * be - ne * bn) / det;
                    double length = Math.Sqrt(north * north + east * east);
                    if (length < 1e-7)
                    {
                        place = new Place { Latitude = latitude + north, Longitude = longitude + east };
                        place.Misfit = Misfit(lines, place.Latitude, place.Longitude);
                        return !double.IsNaN(place.Misfit);
                    }
                    if (length > LongestStep)
                    {
                        north *= LongestStep / length;
                        east *= LongestStep / length;
                    }
                    double then = Cost(lines, latitude + north, longitude + east);
                    better = then < cost;
                    if (better)
                    {
                        latitude += north;
                        longitude += east;
                        cost = then;
                        damping = Math.Max(damping / 10, 1e-9);
                    }
                    else
                        damping *= 10;
                }
                if (!better || Math.Abs(latitude) + Math.Abs(longitude) > FurthestOut)
                    return false;
            }
            return false;
        }

        // ------------------------------------------------------------------ lines to a shape

        // A line where it passes a place: its unit normal and how far off it is, in degrees.
        private struct Passing
        {
            internal bool Known;
            internal double Latitude, Longitude, Slope, North, East, Off, Weight;

            internal LineAt Unmoved(SolverLine line) => !Known ? default(LineAt) : new LineAt
            {
                Known = true, Latitude = Latitude + North * Off - line.MovedNorth, Longitude = Longitude + East * Off - line.MovedEast,
                SlopeNorth = North * Slope, SlopeEast = East * Slope,
            };
        }

        private static Passing Linear(SolverLine line, double latitude, double longitude)
        {
            line.Slope(latitude, longitude, out double north, out double east);
            double slope = Math.Sqrt(north * north + east * east), off = line.Residual(latitude, longitude);
            if (!(slope > 1e-9) || double.IsNaN(off) || double.IsInfinity(slope))
                return default(Passing);
            return new Passing
            {
                Known = true, Latitude = latitude, Longitude = longitude, Slope = slope, North = north / slope, East = east / slope, Off = off / slope,
                Weight = Math.Pow(slope / line.Precision, 2),
            };
        }

        private sealed class Group
        {
            internal readonly List<int> Members = new List<int>();
            internal double North, East, Off, Weight;
        }

        private static double Between(double northA, double eastA, double northB, double eastB) =>
            Math.Acos(Math.Min(1, Math.Abs(northA * northB + eastA * eastB))) * 180.0 / Math.PI;

        private static List<Group> Merge(IReadOnlyList<SolverLine> lines, IReadOnlyList<Passing> passing)
        {
            var groups = new List<Group>();
            for (int i = 0; i < passing.Count; i++)
            {
                var p = passing[i];
                if (!p.Known)
                    continue;
                var into = groups.Where(g => Between(g.North, g.East, p.North, p.East) <= MergeDegrees && !g.Members.Any(m => OtherRange(lines[m], lines[i])))
                    .OrderBy(g => Between(g.North, g.East, p.North, p.East)).FirstOrDefault();
                if (into == null)
                    groups.Add(into = new Group { North = p.North, East = p.East });
                double side = into.North * p.North + into.East * p.East < 0 ? -1 : 1, weight = into.Weight + p.Weight;
                double north = (into.North * into.Weight + side * p.North * p.Weight) / weight, east = (into.East * into.Weight + side * p.East * p.Weight) / weight;
                double off = (into.Off * into.Weight + side * p.Off * p.Weight) / weight, length = Math.Sqrt(north * north + east * east);
                into.North = north / length;
                into.East = east / length;
                into.Off = off / length;
                into.Weight = weight;
                into.Members.Add(i);
            }
            return groups;
        }

        // Circles round different targets only touch where they run together: two measurements, not one taken twice.
        private static bool OtherRange(SolverLine a, SolverLine b) =>
            a.Kind == MeasurementKind.Distance && b.Kind == MeasurementKind.Distance
            && SolverLine.Miles(a.TargetLatitude, a.TargetLongitude, b.TargetLatitude, b.TargetLongitude) > 1;

        private static void Combine(IReadOnlyList<SolverLine> lines, Place fit, SolvedPosition solved)
        {
            var passing = lines.Select(l => Linear(l, fit.Latitude, fit.Longitude)).ToArray();
            var groups = Merge(lines, passing);
            double widest = 0, narrowest = 90;
            for (int a = 0; a < groups.Count; a++)
                for (int b = a + 1; b < groups.Count; b++)
                {
                    double angle = Between(groups[a].North, groups[a].East, groups[b].North, groups[b].East);
                    widest = Math.Max(widest, angle);
                    narrowest = Math.Min(narrowest, angle);
                }
            if (widest < CrossingDegrees)
                return;

            // Again from the merged lines, so that two of them give exactly where they cross.
            Normal(groups.Select(g => (g.North, g.East, g.Weight)), out double nn, out double ne, out double ee);
            double bn = groups.Sum(g => g.Weight * g.North * g.Off), be = groups.Sum(g => g.Weight * g.East * g.Off), det = nn * ee - ne * ne;
            double north = (ee * bn - ne * be) / det, east = (nn * be - ne * bn) / det;
            solved.HasPosition = true;
            solved.Latitude = fit.Latitude + north;
            solved.Longitude = fit.Longitude + east;
            solved.Spread = groups.Max(g => Math.Abs(g.Off - g.North * north - g.East * east));
            solved.Shape = groups.Count == 2 ? SightShape.Crossing
                : groups.Count == 3 && narrowest >= CrossingDegrees ? SightShape.Triangle : SightShape.Ring;
            solved.Lines = lines.Select(l => Linear(l, solved.Latitude, solved.Longitude).Unmoved(l)).ToArray();
            foreach (var g in groups)
                g.Off -= g.North * north + g.East * east;
            solved.Marks = Marks(lines, groups, solved.Latitude, solved.Longitude);

            // How far each line moves the position, times how far out it may be.
            Normal(passing.Where(p => p.Known).Select(p => (p.North, p.East, p.Weight)), out nn, out ne, out ee);
            det = nn * ee - ne * ne;
            for (int i = 0; i < lines.Count; i++)
            {
                var p = passing[i];
                if (!p.Known)
                    continue;
                double error = ErrorAcross(lines[i], p);
                solved.LatitudeError += Math.Abs((ee * p.North - ne * p.East) / det) * p.Weight * error;
                solved.LongitudeError += Math.Abs((nn * p.East - ne * p.North) / det) * p.Weight * error;
            }
        }

        private static void Normal(IEnumerable<(double North, double East, double Weight)> lines, out double nn, out double ne, out double ee)
        {
            nn = ne = ee = 0;
            foreach (var (north, east, weight) in lines)
            {
                nn += weight * north * north;
                ne += weight * north * east;
                ee += weight * east * east;
            }
        }

        // ------------------------------------------------------------------ choosing what to measure

        /// <summary>
        /// Which <paramref name="count"/> of the candidates cross best with each other and with those already taken, as
        /// indices in their order. Each is how it changes to the north and east, over its precision.
        /// </summary>
        public static List<int> Best(IReadOnlyList<(double North, double East)> candidates, int count, IEnumerable<(double North, double East)> taken)
        {
            double nn = 1e-9, ne = 0, ee = 1e-9;
            void Put((double North, double East) line, int sign)
            {
                nn += sign * line.North * line.North;
                ne += sign * line.North * line.East;
                ee += sign * line.East * line.East;
            }
            // The more, the smaller the area the lines leave the ship in.
            double With((double North, double East) l) =>
                (nn + l.North * l.North) * (ee + l.East * l.East) - Math.Pow(ne + l.North * l.East, 2);

            foreach (var line in taken) Put(line, 1);
            var left = Enumerable.Range(0, candidates.Count)
                .Where(i => !double.IsNaN(candidates[i].North + candidates[i].East) && !double.IsInfinity(candidates[i].North + candidates[i].East)).ToList();
            var chosen = new List<int>();
            while (chosen.Count < count && left.Count > 0)
            {
                int next = left.OrderByDescending(i => With(candidates[i])).First();
                left.Remove(next);
                chosen.Add(next);
                Put(candidates[next], 1);
            }
            // Two changed at once, for when changing either alone gains nothing: with lines north and east, any third is as good,
            // yet three at 60° beat them all. Of a long list, only the finest few each way are tried.
            bool SwapTwo()
            {
                var pool = left.GroupBy(i => (int)Math.Floor((Math.Atan2(candidates[i].East, candidates[i].North) * 180 / Math.PI + 360) % 180 / 5))
                    .SelectMany(g => g.OrderByDescending(i => candidates[i].North * candidates[i].North + candidates[i].East * candidates[i].East).Take(3)).ToList();
                double most = (nn * ee - ne * ne) * (1 + 1e-9);
                int outA = -1, outB = -1, inA = -1, inB = -1;
                for (int a = 0; a < chosen.Count; a++)
                    for (int b = a + 1; b < chosen.Count; b++)
                    {
                        Put(candidates[chosen[a]], -1);
                        Put(candidates[chosen[b]], -1);
                        for (int i = 0; i < pool.Count; i++)
                        {
                            Put(candidates[pool[i]], 1);
                            for (int j = i + 1; j < pool.Count; j++)
                            {
                                double got = With(candidates[pool[j]]);
                                if (got <= most) continue;
                                most = got;
                                (outA, outB, inA, inB) = (a, b, pool[i], pool[j]);
                            }
                            Put(candidates[pool[i]], -1);
                        }
                        Put(candidates[chosen[a]], 1);
                        Put(candidates[chosen[b]], 1);
                    }
                if (outA < 0) return false;
                foreach (var (from, to) in new[] { (outA, inA), (outB, inB) })
                {
                    Put(candidates[chosen[from]], -1);
                    Put(candidates[to], 1);
                    left.Add(chosen[from]);
                    left.Remove(to);
                    chosen[from] = to;
                }
                return true;
            }

            // The first were chosen before the rest: change any that no longer earn their place.
            bool changed = true;
            for (int round = 0; changed && round < 20; round++)
            {
                changed = false;
                for (int c = 0; c < chosen.Count && left.Count > 0; c++)
                {
                    Put(candidates[chosen[c]], -1);
                    int better = left.OrderByDescending(i => With(candidates[i])).First();
                    if (With(candidates[better]) > With(candidates[chosen[c]]) * (1 + 1e-9))
                    {
                        left.Add(chosen[c]);
                        left.Remove(better);
                        chosen[c] = better;
                        changed = true;
                    }
                    Put(candidates[chosen[c]], 1);
                }
                if (!changed) changed = SwapTwo();
            }
            chosen.Sort();
            return chosen;
        }
    }
}
