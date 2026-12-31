using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>The middle of an island's zone (chart miles of the sheet), and how far from it the island may lie.</summary>
    public sealed class ZoneCentre
    {
        public double X, Y, Radius;
    }

    public static partial class ChartSolver
    {
        /// <summary>
        /// The islands a course can be set for by the solution alone: those it holds to one zone, in one piece, and the
        /// middle of it. Not those a fix gives already. Left out, though they may be drawn as one zone:
        /// <list type="bullet">
        /// <item>a ring, whose middle is the port the distance was measured from;</item>
        /// <item>a zone cut off by the edge of the sheet, whose middle says only how wide the sheet is;</item>
        /// <item>islands of a shape turned or mirrored by convention, not by anything known (<see cref="ChartSolution.RotatedBy"/>).</item>
        /// </list>
        /// </summary>
        public static Dictionary<string, ZoneCentre> ZoneCentres(ChartSolution sol, ChartSolverInput input)
        {
            var result = new Dictionary<string, ZoneCentre>();
            if (!sol.Absolute) return result;
            var guessed = TurnedByConvention(sol, input);
            foreach (var kv in sol.Regions)
            {
                var r = kv.Value;
                if (guessed.Contains(kv.Key) || sol.CantSolve.Contains(kv.Key)) continue;
                if (r.Kind != RegionKind.Estimate && !(r.Kind == RegionKind.Area && r.Parts == 1)) continue;
                if (!sol.Masks.TryGetValue(kv.Key, out var mask) || mask == null || !HoldsItsCentre(sol, mask, r.X, r.Y)) continue;
                double error = sol.Groups?.FirstOrDefault(g => g.Members.Contains(kv.Key))?.Error ?? sol.PlacementError;
                result[kv.Key] = new ZoneCentre { X = r.X, Y = r.Y, Radius = r.Extent + error };
            }
            return result;
        }

        /// <summary>The islands whose place on the sheet rests on a turn or a side picked by convention.</summary>
        private static HashSet<string> TurnedByConvention(ChartSolution sol, ChartSolverInput input)
        {
            var guessed = new HashSet<string>();
            if (sol.Groups == null) return guessed;
            var members = new HashSet<string>();
            foreach (var g in sol.Groups)
            {
                members.UnionWith(g.Members);
                var s = g.Shape;
                if ((s.RotatedBy != null && !s.NorthKnown) || s.MayBeMirrored)
                    guessed.UnionWith(g.Members.Where(id => id != g.Reference));
            }
            // Islands outside every shape are placed from those within, so they are no surer.
            for (bool grew = true; grew;)
            {
                grew = false;
                foreach (var l in input.Links)
                {
                    if (guessed.Contains(l.From) == guessed.Contains(l.To)) continue;
                    string other = guessed.Contains(l.From) ? l.To : l.From;
                    if (!members.Contains(other)) grew |= guessed.Add(other);
                }
            }
            return guessed;
        }

        /// <summary>
        /// The zone neither runs off the sheet nor goes all the way round its own centre. (A crescent's centre lies just
        /// outside it, in open water: that will do.)
        /// </summary>
        private static bool HoldsItsCentre(ChartSolution sol, bool[] mask, double x, double y)
        {
            int nx = sol.NX, ny = sol.NY, x0 = nx, x1 = -1, y0 = ny, y1 = -1;
            for (int i = 0; i < mask.Length; i++)
            {
                if (!mask[i]) continue;
                int cx = i % nx, cy = i / nx;
                x0 = Math.Min(x0, cx); x1 = Math.Max(x1, cx);
                y0 = Math.Min(y0, cy); y1 = Math.Max(y1, cy);
            }
            if (x1 < 0 || x0 == 0 || y0 == 0 || x1 == nx - 1 || y1 == ny - 1) return false;

            int a = (int)Math.Floor((x - sol.X0) / sol.Cell), b = (int)Math.Floor((y - sol.Y0) / sol.Cell);
            bool Beyond(int i, int j) => i < x0 || j < y0 || i > x1 || j > y1;
            if (Beyond(a, b) || mask[b * nx + a]) return true;
            var seen = new HashSet<int> { b * nx + a };
            var stack = new Stack<int>(seen);
            while (stack.Count > 0)
            {
                int k = stack.Pop(), i = k % nx, j = k / nx;
                foreach (var n in new[] { new[] { i - 1, j }, new[] { i + 1, j }, new[] { i, j - 1 }, new[] { i, j + 1 } })
                {
                    if (Beyond(n[0], n[1])) return true;
                    int next = n[1] * nx + n[0];
                    if (!mask[next] && seen.Add(next)) stack.Push(next);
                }
            }
            return false;
        }
    }
}
