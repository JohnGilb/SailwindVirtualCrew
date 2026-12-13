using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Shape first, then placement (docs/ScrambledSeasCharting.md 6). Boards are good to half a mile and a fix to
    /// tens, so fixes don't trim each island's zone: that spreads every fix's error into every zone, though the error is
    /// one the whole shape shares. Each cluster of islands is solved as a sketch, without its fixes, then set down where
    /// it fits its fixes best. The error is told once (<see cref="ChartSolution.PlacementError"/>).
    /// </summary>
    public static partial class ChartSolver
    {
        /// <summary>
        /// Boards up to this far (chart miles) hold islands together as one shape; a longer one joins two clusters,
        /// each better placed by its own fixes than by the other's shape.
        /// </summary>
        public const double LocalMiles = 600;
        /// <summary>Two fixes turn a shape only when the line between them is good to this many degrees.</summary>
        public const double FixTurnDegrees = 30;
        /// <summary>A fixed island helps set its shape down when the shape holds it this tightly (root-mean-square miles).</summary>
        private const double AnchorSpread = 40;

        /// <summary>A cluster's shape and where its fixes set it down.</summary>
        internal sealed class PlacedGroup
        {
            public string Reference;
            public HashSet<string> Members;
            /// <summary>The shape, in chart miles about its reference.</summary>
            public ChartSolution Shape;
            /// <summary>Added to the shape's miles to give the sheet's.</summary>
            public double Dx, Dy;
            /// <summary>How far, each way, the fixes may have the whole shape off.</summary>
            public double Error;
            public readonly HashSet<string> CantSolve = new HashSet<string>();
            /// <summary>Distance of each member's zone from the reference, for how far a turn may carry it.</summary>
            public readonly Dictionary<string, double> Reach = new Dictionary<string, double>();

            /// <summary>How far the shape's turn (or its mirror) may have this island off, about the reference.</summary>
            public double Swing(string id)
            {
                if (Shape.RotatedBy == null || !Reach.TryGetValue(id, out double r)) return 0;
                if (!Shape.NorthKnown || !Shape.HandednessKnown) return 2 * r;
                return 2 * r * Math.Sin(Math.Min(180, Shape.TurnError) * Math.PI / 360);
            }
        }

        private static ChartSolution SolvePlaced(ChartSolverInput input)
        {
            var groups = FixedClusters(input).Select(m => Place(input, m)).ToList();
            foreach (var id in Disagreeing(input))
                groups.First(g => g.Members.Contains(id)).CantSolve.Add(id);
            var sol = Assemble(input, groups, null);
            var main = groups.FirstOrDefault(g => input.PreferredReference != null && g.Members.Contains(input.PreferredReference))
                ?? groups.OrderByDescending(g => g.Members.Count).First();
            var shape = main.Shape;
            sol.Groups = groups;
            sol.Absolute = true;
            sol.FixCount = input.Fixes.Count;
            sol.Reference = main.Reference;
            sol.PlacementError = main.Error;
            sol.RotatedBy = shape.RotatedBy;
            sol.MirroredBy = shape.MirroredBy;
            sol.NorthByBearing = shape.NorthByBearing;
            sol.NorthByFixes = shape.NorthByFixes;
            sol.HandednessByBearing = shape.HandednessByBearing;
            sol.TurnError = shape.TurnError;
            sol.NorthKnown = shape.NorthKnown;
            sol.HandednessKnown = shape.HandednessKnown;
            sol.HeadingsKnown = shape.HeadingsKnown;
            sol.HasAxis = shape.HasAxis;
            sol.AxisX = shape.AxisX + main.Dx;
            sol.AxisY = shape.AxisY + main.Dy;
            sol.AxisUx = shape.AxisUx;
            sol.AxisUy = shape.AxisUy;
            return sol;
        }

        /// <summary>
        /// Fixes that can't both be true: no two spots within their bounds lie as far apart as a board says. Which of
        /// the two is wrong can't be told, so both are named.
        /// </summary>
        private static HashSet<string> Disagreeing(ChartSolverInput input)
        {
            var result = new HashSet<string>();
            foreach (var l in input.Links)
            {
                if (!input.Fixes.TryGetValue(l.From, out var a) || !input.Fixes.TryGetValue(l.To, out var b)) continue;
                double dx = Math.Abs(b.X - a.X), dy = Math.Abs(b.Y - a.Y), h = a.Half + b.Half;
                double near = Hyp(Math.Max(0, dx - h), Math.Max(0, dy - h)), far = Hyp(dx + h, dy + h);
                if (l.Miles.HasValue ? l.Miles.Value + l.Tolerance < near || l.Miles.Value - l.Tolerance > far : l.MaxMiles.HasValue && l.MaxMiles.Value + l.Tolerance < near)
                {
                    result.Add(l.From);
                    result.Add(l.To);
                }
            }
            return result;
        }

        private static bool Local(SolverLink l) => !l.Miles.HasValue || l.Miles.Value <= LocalMiles;

        /// <summary>The clusters that hold a fix: islands joined by bearings and by boards no longer than <see cref="LocalMiles"/>.</summary>
        private static List<HashSet<string>> FixedClusters(ChartSolverInput input)
        {
            var local = input.Links.Where(Local).ToList();
            var result = new List<HashSet<string>>();
            foreach (var id in input.Fixes.Keys)
                if (!result.Any(g => g.Contains(id)))
                    result.Add(Joined(id, local));
            return result;
        }

        private static HashSet<string> Joined(string id, List<SolverLink> links)
        {
            var group = new HashSet<string> { id };
            for (bool grew = true; grew;)
            {
                grew = false;
                foreach (var l in links)
                    if (group.Contains(l.From) != group.Contains(l.To)) { group.Add(l.From); group.Add(l.To); grew = true; }
            }
            return group;
        }

        private static PlacedGroup Place(ChartSolverInput input, HashSet<string> members)
        {
            var fixes = input.Fixes.Where(kv => members.Contains(kv.Key)).ToList();
            var links = input.Links.Where(l => Local(l) && members.Contains(l.From) && members.Contains(l.To)).ToList();
            string reference = input.PreferredReference != null && fixes.Any(f => f.Key == input.PreferredReference)
                ? input.PreferredReference
                : fixes.OrderByDescending(f => links.Count(l => l.Miles.HasValue && (l.From == f.Key || l.To == f.Key))).First().Key;
            var group = new PlacedGroup { Reference = reference, Members = members };
            var own = input.Fixes[reference];
            double cell = Math.Min(input.Cell, ChartSheet.Cell);
            if (links.Count == 0)
            {
                // Nothing known of it but its fix: a spot there.
                var spot = new ChartSolution { NX = 4, NY = 4, X0 = -2 * cell, Y0 = -2 * cell, Cell = cell, Reference = reference };
                var m = new bool[16];
                foreach (int i in new[] { 5, 6, 9, 10 }) m[i] = true;
                spot.Masks[reference] = m;
                group.Shape = spot;
                group.Dx = own.X; group.Dy = own.Y; group.Error = own.Half;
                return group;
            }

            var shapeInput = new ChartSolverInput { Links = links, PreferredReference = reference, AnywhereFraction = input.AnywhereFraction };
            double half = ChartSheet.HalfFor(shapeInput, reference);
            // A bearing with no limit reaches as far as the sheet does.
            if (links.Any(l => !l.Miles.HasValue && !l.MaxMiles.HasValue)) half = Math.Max(half, (input.X1 - input.X0) / 2);
            cell *= ChartSheet.CellFor(half) / ChartSheet.Cell;
            half = Math.Ceiling(half / cell) * cell;
            shapeInput.Cell = cell;
            shapeInput.X0 = shapeInput.Y0 = -half;
            shapeInput.X1 = shapeInput.Y1 = half;

            // Fixes far enough apart to outweigh their errors say which way the shape lies, as bearings do.
            var turning = links.All(l => l.Sector.HasValue) ? new List<SolverLink>() : FixBearings(fixes);
            var shape = Solve(WithLinks(shapeInput, links.Concat(turning)), true, null);
            if (turning.Count > 0)
            {
                var lost = Empty(shape, members);
                if (lost.Count > 0)
                {
                    // The fixes can't all be true of this shape: do without their word, and own up to the islands it cost.
                    shape = Solve(shapeInput, true, null);
                    foreach (var id in lost.Except(Empty(shape, members))) group.CantSolve.Add(id);
                }
            }
            group.Shape = shape;

            Grid(shapeInput, out _, out _, out var cx, out var cy);
            var at = new Dictionary<string, KeyValuePair<double, double>>();
            foreach (var kv in shape.Masks)
            {
                if (!kv.Value.Any(v => v)) continue;
                at[kv.Key] = Centroid(kv.Value, cx, cy);
                group.Reach[kv.Key] = Hyp(at[kv.Key].Key, at[kv.Key].Value);
            }

            // Slide the shape to its best fit on the fixes it holds tightly, the surer ones counting for more.
            double sw = 0, sx = 0, sy = 0, se = 0;
            foreach (var f in fixes)
            {
                if (!at.TryGetValue(f.Key, out var p) || (f.Key != reference && Spread(shape.Masks[f.Key], p, cx, cy) > AnchorSpread)) continue;
                double h = Math.Max(1, f.Value.Half + group.Swing(f.Key)), w = 1 / (h * h);
                sw += w; sx += w * (f.Value.X - p.Key); sy += w * (f.Value.Y - p.Value); se += w * h;
            }
            if (sw > 0) { group.Dx = sx / sw; group.Dy = sy / sw; group.Error = se / sw; }
            else { group.Dx = own.X; group.Dy = own.Y; group.Error = own.Half; }

            // Each fix still bounds its own island, within both errors; one that can't hold was worse than claimed.
            var start = new Start();
            foreach (var kv in shape.Masks) start.Masks[kv.Key] = kv.Value;
            bool trimmed = false;
            foreach (var f in fixes)
            {
                if (!start.Masks.TryGetValue(f.Key, out var m) || !m.Any(v => v)) continue;
                double r = f.Value.Half + group.Error + group.Swing(f.Key) + cell, x0 = f.Value.X - group.Dx, y0 = f.Value.Y - group.Dy;
                var keep = new bool[m.Length];
                for (int i = 0; i < m.Length; i++) keep[i] = m[i] && Math.Abs(cx[i] - x0) <= r && Math.Abs(cy[i] - y0) <= r;
                if (!keep.Any(v => v)) { group.CantSolve.Add(f.Key); continue; }
                if (f.Key == reference) continue;
                trimmed |= keep.Count(v => v) != m.Count(v => v);
                start.Masks[f.Key] = keep;
            }
            if (trimmed)
            {
                var tight = Solve(shapeInput, true, start);
                if (Empty(tight, members).Count == Empty(shape, members).Count)
                {
                    shape.Masks = tight.Masks;
                    shape.Regions = tight.Regions;
                }
            }
            return group;
        }

        /// <summary>The bearing from fix to fix, for pairs whose errors leave it good to <see cref="FixTurnDegrees"/>.</summary>
        private static List<SolverLink> FixBearings(List<KeyValuePair<string, SolverFix>> fixes)
        {
            var result = new List<SolverLink>();
            for (int i = 0; i < fixes.Count; i++)
                for (int j = i + 1; j < fixes.Count; j++)
                {
                    SolverFix a = fixes[i].Value, b = fixes[j].Value;
                    double dx = b.X - a.X, dy = b.Y - a.Y, d = Hyp(dx, dy);
                    if (d < 1) continue;
                    // The furthest the two boxes can throw the line sideways.
                    double across = (a.Half + b.Half) * (Math.Abs(dx) + Math.Abs(dy)) / d;
                    if (across >= d) continue;
                    double off = Math.Asin(across / d) * 180 / Math.PI;
                    if (off <= FixTurnDegrees)
                        result.Add(new SolverLink { From = fixes[i].Key, To = fixes[j].Key, Heading = Bearing(dx, dy), HeadingHalf = off });
                }
            return result;
        }

        private static ChartSolverInput WithLinks(ChartSolverInput input, IEnumerable<SolverLink> links) => new ChartSolverInput
        {
            Links = links.ToList(), X0 = input.X0, X1 = input.X1, Y0 = input.Y0, Y1 = input.Y1, Cell = input.Cell,
            PreferredReference = input.PreferredReference, AnywhereFraction = input.AnywhereFraction,
        };

        private static List<string> Empty(ChartSolution sol, IEnumerable<string> ids) =>
            ids.Where(id => !sol.Masks.TryGetValue(id, out var m) || !m.Any(v => v)).ToList();

        /// <summary>
        /// The placed shapes on one sheet, and the islands no shape holds, ringed from them. For a finer window,
        /// <paramref name="coarse"/> is the solution those islands start from.
        /// </summary>
        private static ChartSolution Assemble(ChartSolverInput sheet, List<PlacedGroup> groups, ChartSolution coarse)
        {
            Grid(sheet, out int nx, out int ny, out var cx, out var cy);
            var of = new Dictionary<string, PlacedGroup>();
            foreach (var g in groups)
                foreach (var id in g.Members) of[id] = g;
            var start = coarse != null ? SeededStart(coarse, sheet, of.Keys) : new Start();
            foreach (var g in groups)
                foreach (var kv in g.Shape.Masks)
                {
                    start.Masks[kv.Key] = OnSheet(g, kv.Value, sheet, nx, ny, cx, cy);
                    start.Frozen.Add(kv.Key);
                    // A shape reaching past a finer window says nothing there that the coarse sheet hasn't said.
                    if (coarse != null && coarse.Masks.TryGetValue(kv.Key, out var cm) && !Within(coarse, cm, sheet)) start.Passive.Add(kv.Key);
                }
            var sol = Solve(WithLinks(sheet, OuterLinks(sheet.Links, of)), coarse != null, start);

            foreach (var g in groups)
                foreach (var id in g.Members)
                {
                    start.Masks.TryGetValue(id, out var mask);
                    var cells = mask == null ? new List<int>() : CellsOf(mask);
                    var r = cells.Count > 0 && g.Shape.Regions.TryGetValue(id, out var s) ? Moved(s, g.Dx, g.Dy) : new RegionSummary { Kind = RegionKind.Off };
                    if (sheet.Fixes.TryGetValue(id, out var f))
                    {
                        // Where the shape has it when it has it tightly, so distances from it are the boards'.
                        bool tight = r.Kind == RegionKind.Estimate;
                        r = new RegionSummary { Kind = RegionKind.Fixed, X = tight ? r.X : f.X, Y = tight ? r.Y : f.Y };
                    }
                    r.Cells = cells;
                    if (g.CantSolve.Contains(id) || (coarse == null && r.Kind == RegionKind.Area && cells.Count > nx * ny * sheet.AnywhereFraction))
                    {
                        sol.CantSolve.Add(id);
                        if (r.Kind != RegionKind.Fixed) r = new RegionSummary { Kind = RegionKind.CantSolve, Cells = cells };
                    }
                    sol.Regions[id] = r;
                    if (mask != null) sol.Masks[id] = mask;
                }
            return sol;
        }

        /// <summary>Every cell of the zone lies within the window.</summary>
        private static bool Within(ChartSolution sol, bool[] m, ChartSolverInput window)
        {
            double h = sol.Cell / 2 - 1e-6;
            for (int i = 0; i < m.Length; i++)
                if (m[i] && (sol.CellX(i) - h < window.X0 || sol.CellX(i) + h > window.X1 || sol.CellY(i) - h < window.Y0 || sol.CellY(i) + h > window.Y1))
                    return false;
            return true;
        }

        /// <summary>
        /// The links that reach an island outside every shape. Islands reached from two shapes get room for both
        /// shapes' errors on the links from the one that says less of them, since the two are off independently.
        /// </summary>
        private static List<SolverLink> OuterLinks(List<SolverLink> links, Dictionary<string, PlacedGroup> of)
        {
            var outer = links.Where(l => !of.ContainsKey(l.From) || !of.ContainsKey(l.To)).ToList();
            var between = outer.Where(l => !of.ContainsKey(l.From) && !of.ContainsKey(l.To)).ToList();
            PlacedGroup Source(SolverLink l) => of.TryGetValue(l.From, out var a) ? a : of.TryGetValue(l.To, out var b) ? b : null;
            var result = new List<SolverLink>();
            var done = new HashSet<string>();
            foreach (var id in outer.SelectMany(l => new[] { l.From, l.To }).Where(i => !of.ContainsKey(i)).ToList())
            {
                if (done.Contains(id)) continue;
                var block = Joined(id, between);
                done.UnionWith(block);
                var touching = outer.Where(l => block.Contains(l.From) || block.Contains(l.To)).ToList();
                var sources = touching.Select(Source).Where(g => g != null).GroupBy(g => g).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
                foreach (var l in touching)
                {
                    var g = Source(l);
                    double extra = 0;
                    if (g != null && sources.Count > 1)
                        extra = g.Swing(of.ContainsKey(l.From) ? l.From : l.To) + (g == sources[0] ? 0 : g.Error + sources[0].Error);
                    result.Add(extra <= 0 ? l : new SolverLink
                    {
                        From = l.From, To = l.To, Miles = l.Miles, DisplayMiles = l.DisplayMiles, Tolerance = l.Tolerance + extra, MaxMiles = l.MaxMiles,
                        Sector = l.Sector, Sectors = l.Sectors, Heading = l.Heading, HeadingHalf = l.HeadingHalf,
                    });
                }
            }
            return result;
        }

        private static RegionSummary Moved(RegionSummary s, double dx, double dy) => s == null ? null : new RegionSummary
        {
            Kind = s.Kind, X = s.X + dx, Y = s.Y + dy, R1 = s.R1, R2 = s.R2, Theta = s.Theta, Extent = s.Extent, Parts = s.Parts,
            A = Moved(s.A, dx, dy), B = Moved(s.B, dx, dy),
        };

        /// <summary>A shape's zone on the sheet's cells: the shape's cell under each centre, or on a coarser sheet, any within the cell.</summary>
        private static bool[] OnSheet(PlacedGroup g, bool[] m, ChartSolverInput sheet, int nx, int ny, double[] cx, double[] cy)
        {
            var s = g.Shape;
            var r = new bool[nx * ny];
            if (sheet.Cell > s.Cell + 1e-6)
            {
                for (int i = 0; i < m.Length; i++)
                {
                    if (!m[i]) continue;
                    int a = (int)Math.Floor((s.CellX(i) + g.Dx - sheet.X0) / sheet.Cell), b = (int)Math.Floor((s.CellY(i) + g.Dy - sheet.Y0) / sheet.Cell);
                    if (a >= 0 && b >= 0 && a < nx && b < ny) r[b * nx + a] = true;
                }
                return r;
            }
            for (int i = 0; i < r.Length; i++)
            {
                int a = (int)Math.Floor((cx[i] - g.Dx - s.X0) / s.Cell), b = (int)Math.Floor((cy[i] - g.Dy - s.Y0) / s.Cell);
                r[i] = a >= 0 && b >= 0 && a < s.NX && b < s.NY && m[b * s.NX + a];
            }
            return r;
        }
    }
}
