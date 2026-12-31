using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A board entry between two islands: a distance (chart miles), a heading sector, or both.</summary>
    public sealed class SolverLink
    {
        public string From;
        public string To;
        /// <summary>Distance in chart miles (140 to a degree); null when the board hides it.</summary>
        public double? Miles;
        /// <summary>The distance as the board showed it (its own miles), for what the navigator says; null: use <see cref="Miles"/>.</summary>
        public double? DisplayMiles;
        /// <summary>Extra tolerance in chart miles (half a displayed mile, or a logged run's ±12%).</summary>
        public double Tolerance;
        /// <summary>The furthest apart the islands can be, in chart miles (a lookout's bearing: land in sight); null: no limit.</summary>
        public double? MaxMiles;
        /// <summary>Heading sector from <see cref="From"/> to <see cref="To"/> (0 north), of <see cref="Sectors"/>.</summary>
        public int? Sector;
        public int Sectors = 16;
        /// <summary>
        /// A bearing worked out from two fixes (degrees, 0 north) and how far off it may be, instead of a sector
        /// (<see cref="ChartSolver"/> adds these itself).
        /// </summary>
        public double? Heading;
        public double HeadingHalf;

        public bool HasBearing => Sector.HasValue || Heading.HasValue;
        public double BearingCentre => Heading ?? Sector.Value * 360.0 / Math.Max(1, Sectors);
        public double BearingHalf => Heading.HasValue ? HeadingHalf : 180.0 / Math.Max(1, Sectors);
    }

    /// <summary>An island's absolute fix: a box ±<see cref="Half"/> chart miles about (X east, Y north) of the sheet.</summary>
    public sealed class SolverFix
    {
        public double X, Y, Half;
    }

    /// <summary>A coordinate hint: the island lies in this box (chart miles of the sheet).</summary>
    public sealed class SolverBox
    {
        public double X0, X1, Y0, Y1;
        /// <summary>Above 0: only as far as this from the box's centre (an island marked on a printed chart).</summary>
        public double Radius;

        public static SolverBox Around(double x, double y, double radius) =>
            new SolverBox { X0 = x - radius, X1 = x + radius, Y0 = y - radius, Y1 = y + radius, Radius = radius };
    }

    public sealed class ChartSolverInput
    {
        public List<SolverLink> Links = new List<SolverLink>();
        public Dictionary<string, SolverFix> Fixes = new Dictionary<string, SolverFix>();
        public Dictionary<string, SolverBox> Boxes = new Dictionary<string, SolverBox>();
        /// <summary>The sheet, chart miles about its centre (absolute: the sheet's centre in lat/lon; relative: the reference).</summary>
        public double X0 = -320, X1 = 320, Y0 = -256, Y1 = 256;
        public double Cell = 4;
        /// <summary>
        /// A printed chart gives the sheet (<see cref="PrintedCharts"/>): north and the lie of the land are known, so no
        /// convention turns or mirrors a shape, and every fix and box holds where it stands.
        /// </summary>
        public bool TrueSheet;
        /// <summary>The island to centre a relative sketch on, if it has links (the port we lie at, say).</summary>
        public string PreferredReference;
        /// <summary>Islands whose own region may span a fraction of the sheet before they count as "could be anywhere".</summary>
        public double AnywhereFraction = 0.4;
    }

    public enum RegionKind { Unknown, Off, Fixed, Estimate, Twin, Area, CantSolve }

    public sealed class RegionSummary
    {
        public RegionKind Kind;
        /// <summary>Estimate or fix: the position; area: the centre of mass.</summary>
        public double X, Y;
        /// <summary>Estimate: 2σ ellipse axes and angle (radians), and the furthest cell from the mean.</summary>
        public double R1, R2, Theta, Extent;
        public RegionSummary A, B;
        /// <summary>Cells of the region (area, and every kind the solver kept a region for).</summary>
        public List<int> Cells;
        public int Parts;
    }

    public sealed class ChartSolution
    {
        public Dictionary<string, RegionSummary> Regions = new Dictionary<string, RegionSummary>();
        public Dictionary<string, bool[]> Masks = new Dictionary<string, bool[]>();
        public bool Absolute;
        public int FixCount;
        public string Reference;
        public string RotatedBy, MirroredBy;
        /// <summary>The sketch was turned by a lookout's bearing (north within a compass point), not by convention.</summary>
        public bool NorthByBearing;
        /// <summary>The lookout's bearings fit one mirror image of the sketch and not the other.</summary>
        public bool HandednessByBearing;
        /// <summary>The shape was turned by two or more of our fixes, with no bearing to turn it by.</summary>
        public bool NorthByFixes;
        /// <summary>How far (degrees) the turn may be off, when the shape was turned by bearings or fixes; 0 when nothing was turned.</summary>
        public double TurnError;
        /// <summary>How far (chart miles, each way) the fixes may have the whole shape off, all of it together (absolute only).</summary>
        public double PlacementError;
        /// <summary>The shapes the fixes placed (absolute solutions without coordinate boxes); null otherwise.</summary>
        internal List<ChartSolver.PlacedGroup> Groups;
        public bool NorthKnown, HandednessKnown, HeadingsKnown;
        /// <summary>
        /// A side was picked by convention and only it is drawn, so the whole may be its mirror image. While no side has
        /// been picked, each island's zone shows both its sides, and there is nothing more to warn of.
        /// </summary>
        public bool MayBeMirrored => MirroredBy != null && !HandednessKnown;
        /// <summary>The mirror line (point and direction), when north is known and handedness isn't.</summary>
        public double AxisX, AxisY, AxisUx, AxisUy;
        public bool HasAxis;
        /// <summary>Islands whose constraints can't all be met, or that could be anywhere on the sheet.</summary>
        public List<string> CantSolve = new List<string>();
        public int NX, NY;
        public double X0, Y0, Cell;

        public double CellX(int i) => X0 + (i % NX + 0.5) * Cell;
        public double CellY(int i) => Y0 + (i / NX + 0.5) * Cell;
    }

    /// <summary>
    /// Where islands known only from trader boards could be (docs/ScrambledSeasCharting.md 6): constraint propagation
    /// on a grid of cells. Each island starts as anywhere on the sheet; coordinate boxes, rings and heading
    /// sweeps prune it, pairwise, until nothing changes. Gauge conventions pin what nothing absolute does: the
    /// reference at the centre, a second board port due east, the first island that could lie either side of that
    /// line on its north side. Fixes don't prune: the shape is solved without them and then set down on them
    /// (ChartPlacement.cs), so a fix's error moves the whole shape instead of smearing every island. Pure code, no Unity.
    /// </summary>
    public static partial class ChartSolver
    {
        public const double CompactMiles = 30;
        private const int MaxPasses = 8;
        /// <summary>How far past its own half-width (degrees) a turned sketch may leave a bearing and still fit it.</summary>
        private const double BearingSlack = 12;

        public static ChartSolution Solve(ChartSolverInput input) =>
            input.Fixes.Count > 0 && input.Boxes.Count == 0 && !input.TrueSheet ? SolvePlaced(input) : Solve(input, false, null);

        /// <summary>Where a solve starts from instead of "anywhere": the gauge is settled already, and the bearings hold.</summary>
        private sealed class Start
        {
            public Dictionary<string, bool[]> Masks = new Dictionary<string, bool[]>();
            /// <summary>Islands that don't trim others.</summary>
            public HashSet<string> Passive = new HashSet<string>();
            /// <summary>Islands that others don't trim.</summary>
            public HashSet<string> Frozen = new HashSet<string>();
        }

        /// <summary>
        /// A finer look at part of a solved sheet: the window (chart miles about the same centre) in cells of
        /// <paramref name="cell"/>, each island starting from its zone in <paramref name="coarse"/> (one coarse cell
        /// wider, for the resampling) rather than anywhere. The coarse solve already settled the gauge (turn and mirror)
        /// and what islands reaching beyond the window say; here only islands wholly inside it trim the others, at the
        /// finer cell. Everything but the zones (north, handedness, can't-solve) is the coarse solution's.
        /// </summary>
        public static ChartSolution Refine(ChartSolution coarse, ChartSolverInput input, double x0, double x1, double y0, double y1, double cell)
        {
            var window = new ChartSolverInput
            {
                Links = input.Links, Fixes = input.Fixes, Boxes = input.Boxes, X0 = x0, X1 = x1, Y0 = y0, Y1 = y1, Cell = cell, TrueSheet = input.TrueSheet,
                PreferredReference = input.PreferredReference, AnywhereFraction = input.AnywhereFraction,
            };
            var sol = coarse.Groups != null ? Assemble(window, coarse.Groups, coarse) : Solve(window, true, SeededStart(coarse, window, null));
            sol.Absolute = coarse.Absolute;
            sol.FixCount = coarse.FixCount;
            sol.Reference = coarse.Reference;
            sol.RotatedBy = coarse.RotatedBy;
            sol.MirroredBy = coarse.MirroredBy;
            sol.NorthByBearing = coarse.NorthByBearing;
            sol.HandednessByBearing = coarse.HandednessByBearing;
            sol.NorthByFixes = coarse.NorthByFixes;
            sol.TurnError = coarse.TurnError;
            sol.PlacementError = coarse.PlacementError;
            sol.NorthKnown = coarse.NorthKnown;
            sol.HandednessKnown = coarse.HandednessKnown;
            sol.HeadingsKnown = coarse.HeadingsKnown;
            sol.HasAxis = coarse.HasAxis;
            sol.AxisX = coarse.AxisX; sol.AxisY = coarse.AxisY; sol.AxisUx = coarse.AxisUx; sol.AxisUy = coarse.AxisUy;
            sol.CantSolve = coarse.CantSolve.ToList();
            foreach (var id in sol.CantSolve)
                if (!input.Fixes.ContainsKey(id))
                    sol.Regions[id] = new RegionSummary { Kind = RegionKind.CantSolve };
            return sol;
        }

        /// <summary>A start for a finer window from the zones of a coarse solution; islands in <paramref name="skip"/> are left out.</summary>
        private static Start SeededStart(ChartSolution coarse, ChartSolverInput window, ICollection<string> skip)
        {
            Grid(window, out int nx, out int ny, out var cx, out var cy);
            var start = new Start();
            foreach (var kv in coarse.Masks)
            {
                if (kv.Value == null || (skip != null && skip.Contains(kv.Key))) continue;
                start.Masks[kv.Key] = Seeded(coarse, kv.Value, window, nx, ny, cx, cy, out bool inside);
                // Islands whose coarse zone reaches outside the window don't trim others (their say is in the seed).
                if (!inside) start.Passive.Add(kv.Key);
            }
            return start;
        }

        private static void Grid(ChartSolverInput input, out int nx, out int ny, out double[] cx, out double[] cy)
        {
            double C = input.Cell;
            nx = Math.Max(1, (int)Math.Round((input.X1 - input.X0) / C));
            ny = Math.Max(1, (int)Math.Round((input.Y1 - input.Y0) / C));
            cx = new double[nx * ny];
            cy = new double[nx * ny];
            for (int i = 0; i < cx.Length; i++) { cx[i] = input.X0 + (i % nx + 0.5) * C; cy[i] = input.Y0 + (i / nx + 0.5) * C; }
        }

        private struct Sample { public double X, Y; }

        /// <summary>
        /// Where an island may be: cells of the sheet, in order. Never changed once made (trimming makes a new one), so
        /// what is worked out from it is worked out once, and the same zone twice means nothing has changed.
        /// </summary>
        private sealed class Zone
        {
            public readonly int[] Cells;
            private readonly int _n;
            private bool[] _mask;
            private Sample[] _samples;
            private double _tolerance;
            private bool _measured;
            private KeyValuePair<double, double> _centre;
            private double _spread;

            public Zone(int[] cells, int n) { Cells = cells; _n = n; }

            public Zone(bool[] mask)
            {
                _mask = mask;
                _n = mask.Length;
                int k = 0;
                for (int i = 0; i < mask.Length; i++) if (mask[i]) k++;
                Cells = new int[k];
                k = 0;
                for (int i = 0; i < mask.Length; i++) if (mask[i]) Cells[k++] = i;
            }

            public bool[] Mask
            {
                get
                {
                    if (_mask != null) return _mask;
                    var m = new bool[_n];
                    foreach (int i in Cells) m[i] = true;
                    return _mask = m;
                }
            }

            /// <summary>Points standing for the zone, and the slack a link from one of them needs.</summary>
            public Sample[] Samples(double[] cx, double[] cy, double C, out double tolerance)
            {
                if (_samples == null)
                {
                    int count = Cells.Length, K = count > 3000 ? 110 : 260;
                    double st = Math.Max(1.0, count / (double)K);
                    double sp = count > K ? C * Math.Sqrt(count / (double)K) : C * 0.5;
                    // A link's slack must cover the cell-centre error at both ends (C·√2) and the sample spacing.
                    _tolerance = 1 + C * 1.42 + sp * 0.6;
                    var outp = new List<Sample>();
                    for (double k = 0; k < count; k += st) { int i = Cells[(int)k]; outp.Add(new Sample { X = cx[i], Y = cy[i] }); }
                    _samples = outp.ToArray();
                }
                tolerance = _tolerance;
                return _samples;
            }

            /// <summary>The zone's centre and the root-mean-square distance of its cells from it.</summary>
            public void Measure(double[] cx, double[] cy, out KeyValuePair<double, double> centre, out double spread)
            {
                if (!_measured)
                {
                    double sx = 0, sy = 0, s = 0;
                    foreach (int i in Cells) { sx += cx[i]; sy += cy[i]; }
                    if (Cells.Length > 0) _centre = new KeyValuePair<double, double>(sx / Cells.Length, sy / Cells.Length);
                    foreach (int i in Cells)
                    {
                        double dx = cx[i] - _centre.Key, dy = cy[i] - _centre.Value;
                        s += dx * dx + dy * dy;
                    }
                    _spread = Cells.Length == 0 ? 0 : Math.Sqrt(s / Cells.Length);
                    _measured = true;
                }
                centre = _centre;
                spread = _spread;
            }
        }

        private static ChartSolution Solve(ChartSolverInput input, bool plain, Start start)
        {
            double C = input.Cell;
            Grid(input, out int nx, out int ny, out var cx, out var cy);
            int n = nx * ny;
            var sol = new ChartSolution { NX = nx, NY = ny, X0 = input.X0, Y0 = input.Y0, Cell = C };

            var ids = new HashSet<string>();
            foreach (var l in input.Links) { ids.Add(l.From); ids.Add(l.To); }
            foreach (var f in input.Fixes.Keys) ids.Add(f);
            foreach (var b in input.Boxes.Keys) ids.Add(b);
            var R = new Dictionary<string, Zone>();
            // The zone each link last trimmed its other end from (both ways): from the same one again it would trim nothing.
            var settled = new Zone[input.Links.Count * 2];
            if (start != null)
                foreach (var kv in start.Masks)
                    if (ids.Contains(kv.Key)) R[kv.Key] = new Zone(kv.Value);

            Zone anywhere = null;
            Zone Get(string id)
            {
                if (!R.TryGetValue(id, out var r))
                    R[id] = r = anywhere ?? (anywhere = new Zone(Enumerable.Range(0, n).ToArray(), n));
                return r;
            }
            void Restrict(string id, Func<double, double, bool> keep)
            {
                var r = Get(id);
                var left = new List<int>();
                foreach (int i in r.Cells) if (keep(cx[i], cy[i])) left.Add(i);
                if (left.Count != r.Cells.Length) R[id] = new Zone(left.ToArray(), n);
            }

            int fixN = input.Fixes.Count;
            bool coords = input.Boxes.Count > 0 || input.TrueSheet;
            // Headings on every link (Scrambled Seas heading boards) fix north and handedness between them. A few headings
            // among distance links (a lookout's bearings from port) only turn the shape roughly to north: the gauge
            // conventions still hold the shape, with a bearing standing in for "due east".
            var headLinks = input.Links.Where(l => l.HasBearing).ToList();
            bool head = headLinks.Count > 0 && headLinks.Count == input.Links.Count;
            bool sparse = headLinks.Count > 0 && !head;
            // Fixes get here only alongside coordinate boxes; otherwise the shape is set down on them (SolvePlaced).
            foreach (var kv in input.Fixes)
            {
                var f = kv.Value;
                double r = Math.Max(f.Half, C) + C * 0.5;
                Restrict(kv.Key, (x, y) => Math.Abs(x - f.X) <= r && Math.Abs(y - f.Y) <= r);
            }
            foreach (var kv in input.Boxes)
            {
                var b = kv.Value;
                if (b.Radius > 0)
                {
                    // Never so small that no cell's centre falls in it.
                    double mx = (b.X0 + b.X1) / 2, my = (b.Y0 + b.Y1) / 2, r = Math.Max(b.Radius, C * 1.1);
                    Restrict(kv.Key, (x, y) => Hyp(x - mx, y - my) <= r);
                }
                else
                    Restrict(kv.Key, (x, y) => x >= b.X0 && x <= b.X1 && y >= b.Y0 && y <= b.Y1);
            }
            bool absolute = fixN > 0 || coords;
            var origins = input.Links.Select(l => l.From).Distinct().ToList();
            string reference = null;
            if (start != null) { }
            else if (!absolute && origins.Count > 0)
            {
                reference = input.PreferredReference != null && input.Links.Any(l => l.From == input.PreferredReference || l.To == input.PreferredReference)
                    ? input.PreferredReference : origins[0];
                Restrict(reference, (x, y) => Math.Abs(x) < C * 0.6 && Math.Abs(y) < C * 0.6);
            }
            else if (fixN > 0)
                reference = input.PreferredReference != null && input.Fixes.ContainsKey(input.PreferredReference) ? input.PreferredReference : input.Fixes.Keys.First();

            // Sparse bearings wait until the sketch has been solved and turned to them (below).
            bool useSectors = start != null || !sparse || coords;

            bool Ok(SolverLink l, double px, double py, double ptol, double qx, double qy)
            {
                double dx = qx - px, dy = qy - py, D = Hyp(dx, dy);
                if (l.Miles.HasValue && Math.Abs(D - l.Miles.Value) > ptol + l.Tolerance) return false;
                if (l.MaxMiles.HasValue && D > l.MaxMiles.Value + ptol + l.Tolerance) return false;
                if (l.HasBearing && useSectors)
                {
                    if (D < ptol) return true;
                    double at = Math.Atan(ptol / D) * 180 / Math.PI;
                    if (AngleDiff(Bearing(dx, dy), l.BearingCentre) > l.BearingHalf + at) return false;
                }
                return true;
            }

            var reached = new bool[n];

            // The cells of a zone that some sample of the link's other end allows.
            int[] Trim(SolverLink l, bool back, Zone from, Zone zone)
            {
                var sm = from.Samples(cx, cy, C, out double tol);
                var cells = zone.Cells;
                // Rings a hair wide of the link's, to pass over most cells without a square root; Ok has the last word.
                double lo = l.Miles.HasValue ? l.Miles.Value - tol - l.Tolerance - 1e-6 : 0;
                double hi = l.Miles.HasValue ? l.Miles.Value + tol + l.Tolerance + 1e-6 : double.PositiveInfinity;
                if (l.MaxMiles.HasValue) hi = Math.Min(hi, l.MaxMiles.Value + tol + l.Tolerance + 1e-6);
                if (hi < 0) return new int[0];
                double lo2 = lo > 0 ? lo * lo : 0, hi2 = hi * hi;
                // Likewise the bearing, without its angle: how far outside the edge of its sweep a cell lies. Ok allows less than tol.
                bool swept = l.HasBearing && useSectors, sweptOnly = swept && !l.Miles.HasValue && !l.MaxMiles.HasValue;
                double centre = swept ? l.BearingCentre * Math.PI / 180 : 0, half = swept ? l.BearingHalf * Math.PI / 180 : 0;
                double ux = Math.Sin(centre), uy = Math.Cos(centre), hs = Math.Sin(half), hc = Math.Cos(half);
                bool Reaches(in Sample p, int i)
                {
                    double dx = cx[i] - p.X, dy = cy[i] - p.Y, d2 = dx * dx + dy * dy;
                    if (d2 < lo2 || d2 > hi2) return false;
                    if (swept)
                    {
                        if (back) { dx = -dx; dy = -dy; }
                        double outside = Math.Abs(dx * uy - dy * ux) * hc - (dx * ux + dy * uy) * hs;
                        if (outside > tol + 1e-6) return false;
                        if (sweptOnly && outside < -1e-6) return true;
                    }
                    return back ? Ok(l, cx[i], cy[i], tol, p.X, p.Y) : Ok(l, p.X, p.Y, tol, cx[i], cy[i]);
                }

                var left = new List<int>();
                if (double.IsInfinity(hi) || (long)cells.Length * sm.Length < 100000)
                {
                    // Neighbouring cells are mostly reached from the same sample: try the last one first.
                    int last = 0;
                    foreach (int i in cells)
                    {
                        bool good = Reaches(sm[last], i);
                        for (int k = 0; k < sm.Length && !good; k++)
                            if (Reaches(sm[k], i)) { good = true; last = k; }
                        if (good) left.Add(i);
                    }
                }
                else
                {
                    // A wide zone: only the cells near each sample's ring, row by row, not every cell against every sample.
                    var mask = zone.Mask;
                    Array.Clear(reached, 0, n);
                    for (int s = 0; s < sm.Length; s++)
                    {
                        var p = sm[s];
                        int y0 = (int)Math.Max(0, Math.Floor((p.Y - hi - input.Y0) / C) - 1), y1 = (int)Math.Min(ny - 1, Math.Ceiling((p.Y + hi - input.Y0) / C) + 1);
                        for (int y = y0; y <= y1; y++)
                        {
                            double dy = cy[y * nx] - p.Y, dy2 = dy * dy;
                            if (dy2 > hi2) continue;
                            double wide = Math.Sqrt(hi2 - dy2), hole = dy2 < lo2 ? Math.Sqrt(lo2 - dy2) : 0;
                            void Span(double from0, double to0)
                            {
                                int x0 = (int)Math.Max(0, Math.Floor((from0 - input.X0) / C) - 1), x1 = (int)Math.Min(nx - 1, Math.Ceiling((to0 - input.X0) / C) + 1);
                                for (int i = y * nx + x0; i <= y * nx + x1; i++)
                                    if (mask[i] && !reached[i] && Reaches(p, i)) reached[i] = true;
                            }
                            if (hole > 2 * C) { Span(p.X - wide, p.X - hole); Span(p.X + hole, p.X + wide); }
                            else Span(p.X - wide, p.X + wide);
                        }
                    }
                    foreach (int i in cells) if (reached[i]) left.Add(i);
                }
                return left.Count == cells.Length ? cells : left.ToArray();
            }

            void Propagate()
            {
                for (int pass = 0; pass < MaxPasses; pass++)
                {
                    bool changed = false;
                    for (int k = 0; k < input.Links.Count; k++)
                    {
                        var l = input.Links[k];
                        for (int dir = 0; dir < 2; dir++)
                        {
                            string tgt = dir == 1 ? l.From : l.To, src = dir == 1 ? l.To : l.From;
                            if (start != null && (start.Passive.Contains(src) || start.Frozen.Contains(tgt))) continue;
                            if (!R.TryGetValue(src, out var from) || from.Cells.Length == 0) continue;
                            if (settled[k * 2 + dir] == from) continue;
                            settled[k * 2 + dir] = from;
                            var r = Get(tgt);
                            // A bearing that waits says nothing yet.
                            if (!l.Miles.HasValue && !l.MaxMiles.HasValue && !(l.HasBearing && useSectors)) continue;
                            var left = Trim(l, dir == 1, from, r);
                            if (left.Length == r.Cells.Length) continue;
                            R[tgt] = new Zone(left, n);
                            changed = true;
                        }
                    }
                    if (!changed) break;
                }
            }

            // The bearings have their say from here on, over every link.
            void UseBearings()
            {
                useSectors = true;
                Array.Clear(settled, 0, settled.Length);
            }

            Propagate();
            bool free = !head && !coords;
            if (start == null && reference != null && R.ContainsKey(reference))
            {
                R[reference].Measure(cx, cy, out var rp, out _);
                bool haveAxis = false;
                double ax = rp.Key, ay = rp.Value, ux = 1, uy = 0;
                if (free && origins.Count > 1)
                {
                    // A port the reference's distance links reach (a bearing alone can't hold the shape's turn).
                    string b = origins.FirstOrDefault(o => o != reference && input.Links.Any(l => l.Miles.HasValue
                        && ((l.From == reference && l.To == o) || (l.From == o && l.To == reference))));
                    if (b != null)
                    {
                        Restrict(b, (x, y) => Math.Abs(y - rp.Value) < C * 0.9 && x > rp.Key);
                        sol.RotatedBy = b;
                        Propagate();
                        haveAxis = true;
                    }
                }
                double? turn = null, mirrorTurn = null;
                if (free && haveAxis)
                {
                    double px = ax, py = ay, qx = ux, qy = uy;
                    bool North(double x, double y) => qx * (y - py) - qy * (x - px) > 0;
                    // Two bearings that aren't in line tell the sketch from its mirror image: turned to the one bearing,
                    // the mirror puts the other off its point. Cut an island's zone on each side of the line in turn,
                    // and keep the side the bearings fit. Returns whether exactly one side fits (R then holds it); else
                    // R holds the convention's north side.
                    bool Sides(string o)
                    {
                        var before = new Dictionary<string, Zone>(R);
                        var settledBefore = (Zone[])settled.Clone();
                        Restrict(o, North);
                        Propagate();
                        var turnA = BearingTurn(headLinks, R, cx, cy, out double worstA, out _);
                        var north = R;
                        var settledNorth = settled;
                        R = before;
                        settled = settledBefore;
                        Restrict(o, (x, y) => !North(x, y));
                        Propagate();
                        var turnB = BearingTurn(headLinks, R, cx, cy, out double worstB, out _);
                        bool okA = turnA.HasValue && worstA <= BearingSlack, okB = turnB.HasValue && worstB <= BearingSlack;
                        if (okA != okB)
                        {
                            if (okA) { R = north; settled = settledNorth; }
                            turn = okA ? turnA : turnB;
                            return true;
                        }
                        R = north;
                        settled = settledNorth;
                        turn = turnA;
                        mirrorTurn = turnB;
                        return false;
                    }

                    // The convention: the first board port that could lie either side of the line goes on its north side.
                    string twin = origins.Concat(headLinks.Where(l => l.Heading.HasValue).Select(l => l.To)).FirstOrDefault(o => o != reference && R.ContainsKey(o) && Clusters(R[o].Mask, nx, ny).Count == 2);
                    if (twin != null)
                    {
                        sol.MirroredBy = twin;
                        if (sparse)
                            sol.HandednessByBearing = Sides(twin);
                        else
                        {
                            Restrict(twin, North);
                            Propagate();
                        }
                    }
                }
                if (free && sparse && haveAxis)
                {
                    // The sketch is solved; turn it, rigidly about the reference, so the bearings point true, then let
                    // the bearings trim it (and place islands only a bearing knows of).
                    if (!turn.HasValue)
                        turn = BearingTurn(headLinks, R, cx, cy, out _, out _);
                    if (turn.HasValue)
                    {
                        BearingTurn(headLinks, R, cx, cy, out _, out double turnError);
                        double t = turn.Value * Math.PI / 180, cos = Math.Cos(t), sin = Math.Sin(t);
                        foreach (var id in R.Keys.ToList())
                            if (id != reference) R[id] = new Zone(Turned(R[id].Mask, rp.Key, rp.Value, cos, sin, input.X0, input.Y0, C, nx, ny, cx, cy));
                        // The mirror image, turned to the same bearings by its own turn, lies across the line halfway
                        // between the two turns of this one.
                        double lean = mirrorTurn.HasValue ? (((mirrorTurn.Value - turn.Value) % 360 + 540) % 360 - 180) / 2 : 0;
                        double at = (turn.Value + lean) * Math.PI / 180, ac = Math.Cos(at), asn = Math.Sin(at);
                        double ux2 = ux * ac + uy * asn, uy2 = -ux * asn + uy * ac;
                        ux = ux2; uy = uy2;
                        sol.TurnError = turnError;
                        sol.NorthByBearing = headLinks.Any(l => l.Sector.HasValue);
                        sol.NorthByFixes = !sol.NorthByBearing;
                    }
                    UseBearings();
                    Propagate();
                }
                if (haveAxis) { sol.HasAxis = true; sol.AxisX = ax; sol.AxisY = ay; sol.AxisUx = ux; sol.AxisUy = uy; }
            }
            if (!useSectors)
            {
                // No sketch to turn (one board's rings, which any turn leaves alone): the bearings apply as they stand.
                UseBearings();
                Propagate();
                sol.NorthByBearing = headLinks.Any(l => l.Sector.HasValue);
                sol.NorthByFixes = !sol.NorthByBearing;
            }

            foreach (var id in ids)
            {
                R.TryGetValue(id, out var r);
                sol.Regions[id] = Summarise(id, r?.Mask, input, nx, ny, cx, cy);
                if (r != null) sol.Masks[id] = r.Mask;
            }

            if (!plain)
            {
                var emptied = ids.Where(id => (start == null || !start.Frozen.Contains(id)) && sol.Regions[id].Kind == RegionKind.Off
                    || (sol.Regions[id].Kind == RegionKind.Fixed && (!R.ContainsKey(id) || R[id].Cells.Length == 0))).ToList();
                if (emptied.Count > 0 && (fixN > 0 || start != null))
                {
                    var loose = Solve(new ChartSolverInput
                    {
                        Links = input.Links, Boxes = input.Boxes, TrueSheet = input.TrueSheet, X0 = input.X0, X1 = input.X1, Y0 = input.Y0, Y1 = input.Y1,
                        Cell = input.Cell, PreferredReference = input.PreferredReference, AnywhereFraction = input.AnywhereFraction,
                    }, true, null);
                    foreach (var id in emptied)
                    {
                        bool fixedOne = input.Fixes.ContainsKey(id);
                        if (fixedOne || (loose.Regions.TryGetValue(id, out var fr) && fr.Kind != RegionKind.Off))
                        {
                            sol.CantSolve.Add(id);
                            if (!fixedOne) sol.Regions[id] = new RegionSummary { Kind = RegionKind.CantSolve };
                        }
                    }
                }
                foreach (var id in ids)
                {
                    var s = sol.Regions[id];
                    if (start != null && start.Frozen.Contains(id)) continue;
                    if (s.Kind == RegionKind.Area && s.Cells.Count > n * input.AnywhereFraction && !sol.CantSolve.Contains(id))
                    {
                        sol.CantSolve.Add(id);
                        sol.Regions[id] = new RegionSummary { Kind = RegionKind.CantSolve, Cells = s.Cells };
                    }
                }
            }

            sol.Absolute = absolute;
            sol.FixCount = fixN;
            sol.Reference = reference;
            sol.HeadingsKnown = head;
            sol.NorthKnown = head || coords || sol.NorthByBearing || sol.NorthByFixes;
            sol.HandednessKnown = head || coords || sol.HandednessByBearing;
            return sol;
        }

        /// <summary>
        /// A coarse zone on a finer window: a fine cell is in when the coarse cell under its centre, or one next to it,
        /// is. <paramref name="inside"/>: every coarse cell of the zone lies within the window.
        /// </summary>
        private static bool[] Seeded(ChartSolution coarse, bool[] m, ChartSolverInput window, int nx, int ny, double[] cx, double[] cy, out bool inside)
        {
            int cnx = coarse.NX, cny = coarse.NY;
            double cc = coarse.Cell, eps = 1e-6;
            inside = true;
            for (int k = 0; k < m.Length && inside; k++)
            {
                if (!m[k]) continue;
                double x0 = coarse.X0 + (k % cnx) * cc, y0 = coarse.Y0 + (k / cnx) * cc;
                if (x0 < window.X0 - eps || x0 + cc > window.X1 + eps || y0 < window.Y0 - eps || y0 + cc > window.Y1 + eps) inside = false;
            }
            var r = new bool[nx * ny];
            for (int i = 0; i < r.Length; i++)
            {
                int ci = (int)Math.Floor((cx[i] - coarse.X0) / cc), cj = (int)Math.Floor((cy[i] - coarse.Y0) / cc);
                for (int dj = -1; dj <= 1 && !r[i]; dj++)
                    for (int di = -1; di <= 1; di++)
                    {
                        int a = ci + di, b = cj + dj;
                        if (a >= 0 && b >= 0 && a < cnx && b < cny && m[b * cnx + a]) { r[i] = true; break; }
                    }
            }
            return r;
        }

        /// <summary>
        /// How far (degrees, clockwise) to turn a sketch so its bearings point true: the weighted circular mean, over the
        /// bearings whose two islands both have places, of the sector's centre less the sketch's direction between their
        /// centres (weighted by that distance, since a far pair says more, and by how fine the bearing is). Null when no
        /// bearing can be read. A bearing is read only when both its islands are placed tighter than the distance between
        /// them (not one known only by the bearing itself, whose zone spreads all round the other). A line from fix
        /// to fix is the less sure the looser the shape holds its ends: the middle of a zone isn't where the fix has the
        /// island (a bearing has already trimmed the zones it joins, so it isn't loosened).
        /// <paramref name="worst"/> is how far, after the turn, the worst bearing is off its own half-width (0 or less:
        /// within it), and <paramref name="bound"/> how far the mean itself may be off.
        /// </summary>
        private static double? BearingTurn(List<SolverLink> bearings, Dictionary<string, Zone> R, double[] cx, double[] cy, out double worst, out double bound)
        {
            worst = double.NegativeInfinity;
            bound = 0;
            double sx = 0, sy = 0, sw = 0;
            var read = new List<KeyValuePair<double, double>>();
            foreach (var l in bearings)
            {
                if (!R.TryGetValue(l.From, out var a) || !R.TryGetValue(l.To, out var b) || a.Cells.Length == 0 || b.Cells.Length == 0) continue;
                a.Measure(cx, cy, out var pa, out double ra);
                b.Measure(cx, cy, out var pb, out double rb);
                double dx = pb.Key - pa.Key, dy = pb.Value - pa.Value, d = Hyp(dx, dy);
                if (d < 1e-6 || ra > d || rb > d) continue;
                double half = Math.Max(1, l.BearingHalf);
                if (l.Heading.HasValue) half += Math.Atan(Hyp(ra, rb) / d) * 180 / Math.PI;
                double off = l.BearingCentre - Bearing(dx, dy), w = d / half;
                read.Add(new KeyValuePair<double, double>(off, half));
                double turn = off * Math.PI / 180;
                sx += w * Math.Sin(turn);
                sy += w * Math.Cos(turn);
                sw += w;
                bound += w * half;
            }
            if (sx == 0 && sy == 0) return null;
            bound /= sw;
            double t = Math.Atan2(sx, sy) * 180 / Math.PI;
            foreach (var r in read)
                worst = Math.Max(worst, AngleDiff(r.Key, t) - r.Value);
            return t;
        }

        /// <summary>Root-mean-square distance of a region's cells from its centre.</summary>
        private static double Spread(bool[] r, KeyValuePair<double, double> c, double[] cx, double[] cy)
        {
            double s = 0;
            int k = 0;
            for (int i = 0; i < r.Length; i++)
            {
                if (!r[i]) continue;
                double dx = cx[i] - c.Key, dy = cy[i] - c.Value;
                s += dx * dx + dy * dy;
                k++;
            }
            return k == 0 ? 0 : Math.Sqrt(s / k);
        }

        /// <summary>
        /// A region turned clockwise about (px, py): each cell is in when the point it came from is, by bilinear share.
        /// </summary>
        private static bool[] Turned(bool[] r, double px, double py, double cos, double sin, double x0, double y0, double C, int nx, int ny, double[] cx, double[] cy)
        {
            var o = new bool[r.Length];
            for (int i = 0; i < r.Length; i++)
            {
                double x = cx[i] - px, y = cy[i] - py;
                // Back, counter-clockwise, to where this cell was before the turn.
                double sx = px + x * cos - y * sin, sy = py + x * sin + y * cos;
                double fx = (sx - x0) / C - 0.5, fy = (sy - y0) / C - 0.5;
                int ix = (int)Math.Floor(fx), iy = (int)Math.Floor(fy);
                double wx = fx - ix, wy = fy - iy, w = 0;
                for (int dy = 0; dy <= 1; dy++)
                    for (int dx = 0; dx <= 1; dx++)
                    {
                        int jx = ix + dx, jy = iy + dy;
                        if (jx < 0 || jy < 0 || jx >= nx || jy >= ny || !r[jy * nx + jx]) continue;
                        w += (dx == 1 ? wx : 1 - wx) * (dy == 1 ? wy : 1 - wy);
                    }
                // Bilinear share of the source: about the same area as before the turn, and no holes.
                o[i] = w >= 0.5;
            }
            return o;
        }

        private static RegionSummary Summarise(string id, bool[] r, ChartSolverInput input, int nx, int ny, double[] cx, double[] cy)
        {
            if (r == null) return new RegionSummary { Kind = RegionKind.Unknown };
            if (input.Fixes.TryGetValue(id, out var f))
                return new RegionSummary { Kind = RegionKind.Fixed, X = f.X, Y = f.Y, Cells = CellsOf(r) };
            var cl = Clusters(r, nx, ny);
            if (cl.Count == 0)
            {
                bool linked = input.Links.Any(l => l.From == id || l.To == id) || input.Boxes.ContainsKey(id);
                return new RegionSummary { Kind = linked ? RegionKind.Off : RegionKind.Unknown };
            }
            var st = cl.Select(c => Stats(c, cx, cy)).ToList();
            if (cl.Count == 1 && st[0].Extent <= CompactMiles)
            {
                st[0].Kind = RegionKind.Estimate;
                st[0].Cells = cl[0];
                return st[0];
            }
            if (cl.Count == 2 && st[0].Extent <= CompactMiles && st[1].Extent <= CompactMiles)
                return new RegionSummary { Kind = RegionKind.Twin, A = st[0], B = st[1], Cells = cl[0].Concat(cl[1]).ToList(), X = (st[0].X + st[1].X) / 2, Y = (st[0].Y + st[1].Y) / 2 };
            var cells = CellsOf(r);
            var c0 = Centroid(r, cx, cy);
            return new RegionSummary { Kind = RegionKind.Area, Cells = cells, X = c0.Key, Y = c0.Value, Extent = st[0].Extent, Parts = cl.Count };
        }

        private static List<int> CellsOf(bool[] r)
        {
            var a = new List<int>();
            for (int i = 0; i < r.Length; i++) if (r[i]) a.Add(i);
            return a;
        }

        private static KeyValuePair<double, double> Centroid(bool[] r, double[] cx, double[] cy)
        {
            double sx = 0, sy = 0;
            int k = 0;
            for (int i = 0; i < r.Length; i++) if (r[i]) { sx += cx[i]; sy += cy[i]; k++; }
            return k == 0 ? new KeyValuePair<double, double>(0, 0) : new KeyValuePair<double, double>(sx / k, sy / k);
        }

        /// <summary>8-connected blobs of more than one cell, largest first.</summary>
        public static List<List<int>> Clusters(bool[] r, int nx, int ny)
        {
            var seen = new bool[r.Length];
            var outp = new List<List<int>>();
            var stack = new Stack<int>();
            for (int i = 0; i < r.Length; i++)
            {
                if (!r[i] || seen[i]) continue;
                var c = new List<int>();
                seen[i] = true;
                stack.Push(i);
                while (stack.Count > 0)
                {
                    int k = stack.Pop();
                    c.Add(k);
                    int kx = k % nx, ky = k / nx;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int x = kx + dx, y = ky + dy;
                            if (x < 0 || y < 0 || x >= nx || y >= ny) continue;
                            int j = y * nx + x;
                            if (r[j] && !seen[j]) { seen[j] = true; stack.Push(j); }
                        }
                }
                if (c.Count > 1) outp.Add(c);
            }
            outp.Sort((a, b) => b.Count.CompareTo(a.Count));
            return outp;
        }

        private static RegionSummary Stats(List<int> c, double[] cx, double[] cy)
        {
            double sx = 0, sy = 0;
            foreach (int i in c) { sx += cx[i]; sy += cy[i]; }
            double mx = sx / c.Count, my = sy / c.Count, a = 0, b = 0, d = 0, ext = 0;
            foreach (int i in c)
            {
                double x = cx[i] - mx, y = cy[i] - my;
                a += x * x; b += x * y; d += y * y;
                ext = Math.Max(ext, Hyp(x, y));
            }
            a /= c.Count; b /= c.Count; d /= c.Count;
            double tr = (a + d) / 2, q = Math.Sqrt(Math.Max(0, ((a - d) / 2) * ((a - d) / 2) + b * b));
            double l1 = tr + q, l2 = Math.Max(0, tr - q);
            double th = b == 0 && a >= d ? 0 : Math.Atan2(l1 - a, b == 0 ? 1e-9 : b);
            return new RegionSummary { X = mx, Y = my, R1 = 2 * Math.Sqrt(l1) + 2, R2 = 2 * Math.Sqrt(l2) + 2, Theta = th, Extent = ext };
        }

        public static double Bearing(double dx, double dy)
        {
            double b = Math.Atan2(dx, dy) * 180 / Math.PI;
            return b < 0 ? b + 360 : b;
        }

        private static double AngleDiff(double a, double b)
        {
            double d = Math.Abs(a - b) % 360;
            return d > 180 ? 360 - d : d;
        }

        private static double Hyp(double x, double y) => Math.Sqrt(x * x + y * y);

        // ------------------------------------------------------------------ guesses

        /// <summary>What the solution says of island <paramref name="to"/> from the port <paramref name="here"/>.</summary>
        public static IslandGuessInput GuessFrom(ChartSolution sol, ChartSolverInput input, string here, string to)
        {
            var g = new IslandGuessInput
            {
                Same = here == to, NorthKnown = sol.NorthKnown, HandednessKnown = sol.HandednessKnown, Fixes = sol.FixCount,
            };
            // The board here first, else the other port's; quoted as the board showed it.
            var link = input.Links.FirstOrDefault(l => l.Miles.HasValue && l.From == here && l.To == to)
                ?? input.Links.FirstOrDefault(l => l.Miles.HasValue && l.From == to && l.To == here);
            if (link != null) g.BoardMiles = link.DisplayMiles ?? link.Miles;
            if (g.Same) return g;
            if (sol.CantSolve.Contains(to)) { g.CantSolve = true; return g; }
            if (!sol.Regions.TryGetValue(to, out var x) || x.Kind == RegionKind.Unknown) return g;
            if (x.Kind == RegionKind.Off) { g.OffSheet = true; return g; }
            if (!sol.Regions.TryGetValue(here, out var h) || (h.Kind != RegionKind.Fixed && h.Kind != RegionKind.Estimate))
            {
                g.HereUnknown = true;
                g.Offsets.Add(new KeyValuePair<double, double>(0, 0));
                return g;
            }
            g.Compact = x.Kind == RegionKind.Fixed || x.Kind == RegionKind.Estimate || x.Kind == RegionKind.Twin;
            if (x.Kind == RegionKind.Fixed || x.Kind == RegionKind.Estimate) g.Offsets.Add(new KeyValuePair<double, double>(x.X - h.X, x.Y - h.Y));
            else if (x.Kind == RegionKind.Twin)
            {
                g.Offsets.Add(new KeyValuePair<double, double>(x.A.X - h.X, x.A.Y - h.Y));
                g.Offsets.Add(new KeyValuePair<double, double>(x.B.X - h.X, x.B.Y - h.Y));
            }
            else if (x.Cells != null)
                foreach (int i in x.Cells) g.Offsets.Add(new KeyValuePair<double, double>(sol.CellX(i) - h.X, sol.CellY(i) - h.Y));
            if (sol.HasAxis) g.MirrorAxis = new KeyValuePair<double, double>(sol.AxisUx, sol.AxisUy);
            return g;
        }
    }
}
