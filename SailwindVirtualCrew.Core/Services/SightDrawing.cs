using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Api;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// How a fix's lines are drawn on a chart (docs/CrewApi.md, "On the chart"): a tick of each through the dot, the
    /// triangle three make, or a piece of each and a ring that just touches them all. In degrees, for the renderer to
    /// put on the sheet. Pure arithmetic.
    /// </summary>
    public sealed class SightDrawing
    {
        /// <summary>Half the length, in pixels, of a tick, a piece of line, and a line alone.</summary>
        public const double HalfPixels = 20;
        /// <summary>The dot and the ring round it, in pixels: what is no bigger is lost under them.</summary>
        public const double DotPixels = 8.5;
        // Curves are drawn in steps of this many pixels.
        private const double StepPixels = 5;
        /// <summary>Half the arc of a distance alone, in degrees round its target.</summary>
        private const double LoneArcDegrees = 15;

        /// <summary>Each a line through these places (latitude, longitude).</summary>
        public readonly List<(double Latitude, double Longitude)[]> Lines = new List<(double, double)[]>();
        /// <summary>The ring round the fix, in degrees; 0: none.</summary>
        public double Ring;

        /// <summary><paramref name="degreesPerPixel"/>: the sheet's scale, the same both ways.</summary>
        public static SightDrawing Of(NavigatorMapDrawnFix fix, double degreesPerPixel)
        {
            var drawing = new SightDrawing();
            var marks = fix?.marks?.Where(m => m != null).ToList();
            if (marks == null || marks.Count == 0 || !(degreesPerPixel > 0))
                return drawing;
            double half = HalfPixels * degreesPerPixel, dot = DotPixels * degreesPerPixel, step = StepPixels * degreesPerPixel;
            if (fix.kind != NavigatorMapFixKind.Position)
            {
                foreach (var m in marks)
                    drawing.Lines.Add(Alone(m, half, step));
                return drawing;
            }
            if (fix.shape == (int)SightShape.Triangle && marks.Count == 3)
            {
                var corners = new[] { Crossing(marks[1], marks[2], fix), Crossing(marks[2], marks[0], fix), Crossing(marks[0], marks[1], fix) };
                if (corners.All(c => !double.IsNaN(c.Item1 + c.Item2)) && corners.Any(c => Away(c, (fix.latitude, fix.longitude)) > dot))
                {
                    for (int i = 0; i < 3; i++)
                        drawing.Lines.Add(Side(marks[i], corners[(i + 1) % 3], corners[(i + 2) % 3], step));
                    return drawing;
                }
            }
            foreach (var m in marks)
                drawing.Lines.Add(Piece(m, half, half, step));
            if (fix.shape == (int)SightShape.Ring)
            {
                double furthest = marks.Max(m => Away((m.latitude, m.longitude), (fix.latitude, fix.longitude)));
                if (furthest > dot)
                    drawing.Ring = furthest;
            }
            return drawing;
        }

        private static double Away((double Latitude, double Longitude) a, (double Latitude, double Longitude) b) =>
            Math.Sqrt(Math.Pow(a.Latitude - b.Latitude, 2) + Math.Pow(a.Longitude - b.Longitude, 2));

        private static bool IsCircle(SightMarkSaveData m, out double radius)
        {
            radius = Away((m.latitude, m.longitude), (m.targetLatitude, m.targetLongitude));
            return m.kind == (int)MeasurementKind.Distance && radius > 1e-6;
        }

        private static (double North, double East) Way(SightMarkSaveData m) => (Math.Cos(m.direction * Math.PI / 180), Math.Sin(m.direction * Math.PI / 180));

        private static (double, double)[] Alone(SightMarkSaveData m, double half, double step)
        {
            if (m.kind == (int)MeasurementKind.Bearing)
            {
                double away = Away((m.latitude, m.longitude), (m.targetLatitude, m.targetLongitude));
                if (away > 1e-6)
                {
                    double past = (away + half) / away;
                    return new[]
                    {
                        ((double)m.targetLatitude, (double)m.targetLongitude),
                        (m.targetLatitude + (m.latitude - m.targetLatitude) * past, m.targetLongitude + (m.longitude - m.targetLongitude) * past),
                    };
                }
            }
            if (IsCircle(m, out double radius))
                half = Math.Max(half, radius * LoneArcDegrees * Math.PI / 180);
            return Piece(m, half, half, step);
        }

        // From this far before the mark to this far after it, along the line.
        private static (double, double)[] Piece(SightMarkSaveData m, double before, double after, double step)
        {
            if (!IsCircle(m, out double radius))
            {
                var (north, east) = Way(m);
                return new[] { (m.latitude - north * before, m.longitude - east * before), (m.latitude + north * after, m.longitude + east * after) };
            }
            double at = Math.Atan2(m.longitude - m.targetLongitude, m.latitude - m.targetLatitude);
            // Nearly all the way round: the whole of it.
            if (before + after > radius * 1.5 * Math.PI)
                before = after = radius * Math.PI;
            return Arc(m, radius, at - before / radius, at + after / radius, step);
        }

        private static (double, double)[] Arc(SightMarkSaveData m, double radius, double from, double to, double step)
        {
            int steps = Math.Max(4, Math.Min(90, (int)Math.Ceiling(Math.Abs(to - from) * radius / step)));
            return Enumerable.Range(0, steps + 1).Select(i => from + (to - from) * i / steps)
                .Select(a => (m.targetLatitude + radius * Math.Cos(a), m.targetLongitude + radius * Math.Sin(a))).ToArray();
        }

        private static (double, double)[] Side(SightMarkSaveData m, (double Latitude, double Longitude) a, (double Latitude, double Longitude) b, double step)
        {
            if (!IsCircle(m, out double radius))
                return new[] { a, b };
            double from = Math.Atan2(a.Longitude - m.targetLongitude, a.Latitude - m.targetLatitude), to = Math.Atan2(b.Longitude - m.targetLongitude, b.Latitude - m.targetLatitude);
            // The short way round.
            to -= 2 * Math.PI * Math.Round((to - from) / (2 * Math.PI));
            return Arc(m, radius, from, to, step);
        }

        // Where two of them cross, near the fix. Circles that don't reach cross as if they ran straight on from there.
        private static (double, double) Crossing(SightMarkSaveData a, SightMarkSaveData b, NavigatorMapDrawnFix fix)
        {
            var straight = Straight(a, b);
            bool circleA = IsCircle(a, out double radiusA), circleB = IsCircle(b, out double radiusB);
            if (!circleA && !circleB)
                return straight;
            // Two unknowns, two curves: Newton's steps from where their straight lines cross.
            double north = straight.Item1, east = straight.Item2;
            for (int i = 0; i < 20; i++)
            {
                Off(a, circleA, radiusA, north, east, out double offA, out double nA, out double eA);
                Off(b, circleB, radiusB, north, east, out double offB, out double nB, out double eB);
                double det = nA * eB - eA * nB;
                if (Math.Abs(det) < 0.05)
                    return straight;
                north += (offA * eB - offB * eA) / det;
                east += (nA * offB - nB * offA) / det;
                if (Math.Abs(offA) + Math.Abs(offB) < 1e-9)
                    return Away((north, east), (fix.latitude, fix.longitude)) <= 3 * Away(straight, (fix.latitude, fix.longitude)) + 1e-6 ? (north, east) : straight;
            }
            return straight;
        }

        private static (double, double) Straight(SightMarkSaveData a, SightMarkSaveData b)
        {
            var (northA, eastA) = Way(a);
            var (northB, eastB) = Way(b);
            double det = northA * eastB - eastA * northB;
            if (Math.Abs(det) < 1e-6)
                return (double.NaN, double.NaN);
            double along = ((b.latitude - a.latitude) * eastB - (b.longitude - a.longitude) * northB) / det;
            return (a.latitude + northA * along, a.longitude + eastA * along);
        }

        // How far a place is off the line, and the way to it.
        private static void Off(SightMarkSaveData m, bool circle, double radius, double latitude, double longitude, out double off, out double north, out double east)
        {
            if (circle)
            {
                north = latitude - m.targetLatitude;
                east = longitude - m.targetLongitude;
                double away = Math.Max(1e-9, Math.Sqrt(north * north + east * east));
                north /= away;
                east /= away;
                off = radius - away;
                return;
            }
            var (n, e) = Way(m);
            north = -e;
            east = n;
            off = (m.latitude - latitude) * north + (m.longitude - longitude) * east;
        }
    }
}
