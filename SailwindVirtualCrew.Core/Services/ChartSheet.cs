using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The one sheet the board book is solved on (docs/ScrambledSeasCharting.md 10b): cells of a fixed size, so what
    /// the solver can tell never depends on how a chart is framed, and wide enough for every island the book can bound.
    /// Charts at any scale draw from it.
    /// </summary>
    public static class ChartSheet
    {
        /// <summary>The cell, chart miles: fine enough for a harbour chart, cheap enough for a sheet out to <see cref="FineHalf"/>.</summary>
        public const double Cell = 6;
        /// <summary>The widest sheet kept at <see cref="Cell"/>; a wider one takes whole multiples of it, so the cost holds.</summary>
        public const double FineHalf = 2500;
        /// <summary>The narrowest sheet (± chart miles), so a small book still has room about it.</summary>
        public const double MinHalf = 600;
        /// <summary>The widest sheet (± chart miles): the globe, 180° of longitude either way; islands bound only further out are left off it.</summary>
        public const double MaxHalf = 180 * 140;

        /// <summary>The cell for a sheet <paramref name="half"/> wide: <see cref="Cell"/>, coarsened past <see cref="FineHalf"/>.</summary>
        public static double CellFor(double half) => Cell * Math.Max(1, Math.Ceiling(half / FineHalf - 1e-9));
        /// <summary>Room beyond the furthest island the book bounds.</summary>
        public const double Margin = 60;

        /// <summary>
        /// How far (± chart miles about the sheet's centre) the sheet must reach to hold every island the input can
        /// bound: from the fixes and coordinate boxes (else the reference, at the centre), along links that give a
        /// distance or a furthest distance, whichever path is shortest. Between <see cref="MinHalf"/> and
        /// <see cref="MaxHalf"/>; an island bound beyond the widest sheet takes the widest when part of it may lie on it,
        /// and is left off otherwise.
        /// </summary>
        public static double HalfFor(ChartSolverInput input, string reference)
        {
            var bound = new Dictionary<string, double>();
            void Seed(string id, double d)
            {
                if (!bound.TryGetValue(id, out var b) || d < b) bound[id] = d;
            }
            foreach (var kv in input.Fixes)
                Seed(kv.Key, Math.Max(Math.Abs(kv.Value.X), Math.Abs(kv.Value.Y)) + kv.Value.Half);
            foreach (var kv in input.Boxes)
                Seed(kv.Key, new[] { kv.Value.X0, kv.Value.X1, kv.Value.Y0, kv.Value.Y1 }.Max(Math.Abs));
            if (bound.Count == 0)
            {
                string r = reference != null && input.Links.Any(l => l.From == reference || l.To == reference)
                    ? reference : input.Links.Select(l => l.From).FirstOrDefault();
                if (r == null) return MinHalf;
                Seed(r, 0);
            }

            // Shortest bounding path from the anchors (Dijkstra over the few dozen islands a book holds).
            var edges = new Dictionary<string, List<KeyValuePair<string, double>>>();
            void Edge(string a, string b, double w)
            {
                if (!edges.TryGetValue(a, out var list)) edges[a] = list = new List<KeyValuePair<string, double>>();
                list.Add(new KeyValuePair<string, double>(b, w));
            }
            foreach (var l in input.Links)
            {
                double? w = l.Miles.HasValue ? l.Miles.Value + l.Tolerance : l.MaxMiles;
                if (!w.HasValue || l.From == l.To) continue;
                Edge(l.From, l.To, w.Value);
                Edge(l.To, l.From, w.Value);
            }
            var done = new HashSet<string>();
            while (true)
            {
                string next = null;
                double best = double.MaxValue;
                foreach (var kv in bound)
                    if (!done.Contains(kv.Key) && kv.Value < best) { best = kv.Value; next = kv.Key; }
                if (next == null) break;
                done.Add(next);
                if (!edges.TryGetValue(next, out var out_)) continue;
                foreach (var e in out_) Seed(e.Key, best + e.Value);
            }

            double far = bound.Values.Where(d => d + Margin <= MaxHalf).DefaultIfEmpty(0).Max();
            // An island bound only beyond the widest sheet may still lie partly on it (a ring whose near side comes in):
            // then the widest sheet, or a narrower one would cut its region off at an edge no island accounts for. Its
            // nearest is at least a link's distance less how far the other end can be; the sheet's corners reach √2 out.
            foreach (var kv in bound)
            {
                if (kv.Value + Margin <= MaxHalf) continue;
                double near = 0;
                foreach (var l in input.Links)
                {
                    if (!l.Miles.HasValue) continue;
                    string other = l.From == kv.Key ? l.To : l.To == kv.Key ? l.From : null;
                    if (other != null && bound.TryGetValue(other, out var b))
                        near = Math.Max(near, l.Miles.Value - l.Tolerance - b);
                }
                if (near < MaxHalf * Math.Sqrt(2)) return MaxHalf;
            }
            return Math.Min(MaxHalf, Math.Max(MinHalf, far + Margin));
        }

        /// <summary>
        /// The window a chart showing (<paramref name="cx"/>, <paramref name="cy"/>) ± (<paramref name="halfW"/>,
        /// <paramref name="halfH"/>) chart miles of a sheet solved at <paramref name="sheetCell"/> is refined on, at
        /// <see cref="Cell"/>: its view and a little room, out to whole sheet cells and within the sheet. False when the
        /// sheet is already that fine, or the view is wider than <see cref="FineHalf"/> (the sheet's cells suit it).
        /// </summary>
        public static bool Window(double sheetX0, double sheetX1, double sheetY0, double sheetY1, double sheetCell,
            double cx, double cy, double halfW, double halfH, out double x0, out double x1, out double y0, out double y1)
        {
            x0 = x1 = y0 = y1 = 0;
            if (sheetCell <= Cell) return false;
            double pad = Math.Max(2 * sheetCell, 0.1 * Math.Max(halfW, halfH));
            if (Math.Max(halfW, halfH) + pad > FineHalf) return false;
            double Down(double v) => Math.Floor((v - sheetX0) / sheetCell) * sheetCell + sheetX0;
            double DownY(double v) => Math.Floor((v - sheetY0) / sheetCell) * sheetCell + sheetY0;
            x0 = Math.Max(sheetX0, Down(cx - halfW - pad));
            x1 = Math.Min(sheetX1, Down(cx + halfW + pad) + sheetCell);
            y0 = Math.Max(sheetY0, DownY(cy - halfH - pad));
            y1 = Math.Min(sheetY1, DownY(cy + halfH + pad) + sheetCell);
            return x1 > x0 && y1 > y0;
        }

        /// <summary>Sets the input's sheet to the one sheet: centred, <see cref="HalfFor"/> wide, cells of <see cref="CellFor"/>.</summary>
        public static void Apply(ChartSolverInput input, string reference)
        {
            double half = HalfFor(input, reference);
            double cell = CellFor(half);
            // Whole cells, so every sheet's grid lines fall at the same miles about its centre (a coarse cell is whole fine ones).
            half = Math.Ceiling(half / cell) * cell;
            input.X0 = -half;
            input.X1 = half;
            input.Y0 = -half;
            input.Y1 = half;
            input.Cell = cell;
        }
    }
}
