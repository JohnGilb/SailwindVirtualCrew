using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>What a point of a depth chart is, for this vessel at this tide and wind.</summary>
    public enum DepthChartShade
    {
        Land,
        /// <summary>Aground in an ordinary wave trough.</summary>
        Aground,
        /// <summary>Aground in the worst troughs.</summary>
        LikelyAground,
        /// <summary>Safe water: see the depth band.</summary>
        Water,
    }

    /// <summary>Why an island can't be charted now (docs/NavigatorMaps.md 12.2).</summary>
    public enum DepthChartRefusal
    {
        None,
        /// <summary>No survey of it yet, and the vessel isn't moored or anchored there to take one.</summary>
        NotMooredThere,
    }

    /// <summary>The tides a chart is drawn at (<see cref="DepthChartRules.TidesNow"/>).</summary>
    public struct DepthChartTides
    {
        /// <summary>The sea has tides here; without them it stays at its default level.</summary>
        public bool On;
        public float Magnitude, Offset;
        /// <summary>How much lower the island lies now than when it was surveyed (metres).</summary>
        public float GroundLowered;
    }

    /// <summary>
    /// Rules for Single Island Depth Charts (docs/NavigatorMaps.md 12): which islands are offered and which can be
    /// drawn, the questions asked, the tide datum, the wave troughs per wind, and the shading of a point.
    /// </summary>
    public static class DepthChartRules
    {
        /// <summary>Depth bands: 0-2 m, 2-4, 4-6, 6-8, 8-10, then 10 m and more (band 5).</summary>
        public const float BandMetres = 2f;
        public const int DeepBand = 5;

        // ------------------------------------------------------------------ eligibility

        /// <summary>
        /// An island is listed when the crew have visited it (a port they traded at, land the Captain set foot on), the
        /// vessel lies there now, or a survey of it is already kept.
        /// </summary>
        public static bool Listed(bool visited, bool mooredThere, bool hasSurvey) => visited || mooredThere || hasSurvey;

        /// <summary>
        /// A listed island can be charted when its survey is kept (any later chart is drawn from it, anywhere), or the
        /// vessel is moored or anchored there so the navigator can take the survey.
        /// </summary>
        public static DepthChartRefusal Refusal(bool mooredThere, bool hasSurvey) =>
            mooredThere || hasSurvey ? DepthChartRefusal.None : DepthChartRefusal.NotMooredThere;

        public static bool CanChart(bool mooredThere, bool hasSurvey) => Refusal(mooredThere, hasSurvey) == DepthChartRefusal.None;

        /// <summary>
        /// A survey has to be taken first: the vessel lies there, and none is kept or the one kept is from before caverns
        /// were looked for (<paramref name="cavernsRead"/>). Elsewhere an older survey is drawn as it is.
        /// </summary>
        public static bool NeedsSurvey(bool mooredThere, bool hasSurvey, bool cavernsRead = true) => mooredThere && !(hasSurvey && cavernsRead);

        // ------------------------------------------------------------------ questions

        /// <summary>
        /// Whether the commission conversation asks <paramref name="questionId"/> for these settings: paper and kind
        /// always; island and wind on a depth chart, tide too when Simple Tides is installed; every navigation question
        /// (whose own conditions still apply) only on a navigation chart.
        /// </summary>
        public static bool Asks(NavigatorMapSettings settings, string questionId, bool tidesInstalled)
        {
            bool depth = settings != null && settings.kind == NavigatorMapKind.IslandDepth;
            switch (questionId)
            {
                case "paper":
                case "kind":
                    return true;
                case "island":
                case "wind":
                    return depth;
                case "tide":
                    return depth && tidesInstalled;
                default:
                    return !depth;
            }
        }

        // ------------------------------------------------------------------ tide and wind

        /// <summary>
        /// The chart's sea level above the default sea level: Simple Tides' region tide swings between offset - magnitude
        /// (low) and offset (high); without it the sea is at its default.
        /// </summary>
        public static float Datum(DepthChartTide tide, bool tidesMod, float magnitude, float offset)
        {
            if (!tidesMod) return 0f;
            switch (tide)
            {
                case DepthChartTide.Low: return offset - magnitude;
                case DepthChartTide.Mid: return offset - magnitude / 2f;
                default: return offset;
            }
        }

        /// <summary>
        /// The tides to chart a survey at, whatever was installed when it was taken. Simple Tides' tide at an island
        /// follows from the island's region, which the survey names, so the region's present limits are used
        /// (<paramref name="regionKnown"/>); failing those, what the survey noted. The mod also sets some islands up or
        /// down by a fixed amount: <paramref name="islandOffset"/> now (0 without it), against what it was at the survey
        /// (none without the mod; taken as unchanged when an older survey didn't note it).
        /// </summary>
        public static DepthChartTides TidesNow(IslandSurveyMeta meta, bool installed, bool regionKnown, float magnitude, float offset, float islandOffset)
        {
            float surveyed = meta.island_offset ?? (meta.tides_mod ? islandOffset : 0f);
            var tides = new DepthChartTides { GroundLowered = islandOffset - surveyed };
            if (!installed || !regionKnown && !meta.tides_mod)
                return tides;
            tides.On = true;
            tides.Magnitude = regionKnown ? magnitude : meta.tide_magnitude;
            tides.Offset = regionKnown ? offset : meta.tide_offset;
            return tides;
        }

        /// <summary>
        /// How far wave troughs fall below the tide in harbour for a wind class: an ordinary trough and the worst.
        /// Moderate was measured at Fire Fish Town (10.6 m/s), Strong checked at 18.3 m/s; the rest scale with the wind.
        /// </summary>
        public static void Troughs(DepthChartWind wind, out float typical, out float worst)
        {
            switch (wind)
            {
                case DepthChartWind.Light: typical = 0.35f; worst = 0.6f; break;
                case DepthChartWind.Strong: typical = 1.2f; worst = 2.0f; break;
                case DepthChartWind.Storm: typical = 1.75f; worst = 3.0f; break;
                default: typical = 0.7f; worst = 1.2f; break;
            }
        }

        public static string TideLabel(DepthChartTide tide, bool tidesMod) =>
            !tidesMod ? "mean sea level" : tide == DepthChartTide.Low ? "low tide" : tide == DepthChartTide.Mid ? "mid tide" : "high tide";

        public static string WindLabel(DepthChartWind wind) =>
            wind == DepthChartWind.Light ? "light wind" : wind == DepthChartWind.Strong ? "strong wind" : wind == DepthChartWind.Storm ? "storm-force wind" : "moderate wind";

        // ------------------------------------------------------------------ shading

        /// <summary>
        /// A point at <paramref name="height"/> (above the default sea) for a vessel of <paramref name="draft"/>: land
        /// above the datum; water shallower than draft + an ordinary trough is aground, than draft + the worst trough
        /// likely aground; deeper water gets its 2 m band (<paramref name="band"/>, 0 shallowest to <see cref="DeepBand"/>).
        /// </summary>
        public static DepthChartShade Shade(float height, float datum, float draft, DepthChartWind wind, out int band)
        {
            band = 0;
            float depth = datum - height;
            if (depth <= 0f) return DepthChartShade.Land;
            band = Math.Min(DeepBand, (int)Math.Floor(depth / BandMetres));
            Troughs(wind, out float typical, out float worst);
            if (depth < draft + typical) return DepthChartShade.Aground;
            if (depth < draft + worst) return DepthChartShade.LikelyAground;
            return DepthChartShade.Water;
        }

        // ------------------------------------------------------------------ open water

        /// <summary>
        /// The heights a chart draws (row-major, <paramref name="nx"/> by <paramref name="nz"/>): water is what the open
        /// sea reaches at <paramref name="datum"/>, flooding in from the grid's edge cell to cell (four ways). Ground below
        /// the datum that the sea can't reach (terrain sunk under a town's plaza, a pit inland) is raised to just above it,
        /// so it is drawn as land: no boat can get there, and it is mostly under a structure the survey can't see.
        /// </summary>
        public static float[] OpenWater(float[] heights, int nx, int nz, float datum)
        {
            var result = (float[])heights.Clone();
            if (nx < 1 || nz < 1 || heights.Length < nx * nz) return result;
            var sea = new bool[nx * nz];
            var queue = new Queue<int>();
            for (int ix = 0; ix < nx; ix++) { Seed(ix, 0); Seed(ix, nz - 1); }
            for (int iz = 0; iz < nz; iz++) { Seed(0, iz); Seed(nx - 1, iz); }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue(), x = i % nx, z = i / nx;
                if (x > 0) Seed(x - 1, z);
                if (x + 1 < nx) Seed(x + 1, z);
                if (z > 0) Seed(x, z - 1);
                if (z + 1 < nz) Seed(x, z + 1);
            }
            const float justAbove = 0.05f;
            for (int i = 0; i < result.Length && i < nx * nz; i++)
                if (!sea[i] && result[i] < datum)
                    result[i] = datum + justAbove;
            return result;

            void Seed(int x, int z)
            {
                int i = z * nx + x;
                if (sea[i] || !(heights[i] < datum)) return;
                sea[i] = true;
                queue.Enqueue(i);
            }
        }

        // ------------------------------------------------------------------ framing

        /// <summary>The share of the frame a whole-island chart fills (a little room round the survey).</summary>
        public const float FitRoom = 0.97f;

        /// <summary>The closest a chart may be framed: this many metres top to bottom (a harbour, a quay or two).</summary>
        public const float MinFrameMetres = 120f;

        /// <summary>
        /// The metres top to bottom of a frame <paramref name="frameAspect"/> wide to high that shows the whole survey
        /// (<paramref name="gridWidth"/> by <paramref name="gridHeight"/> metres) with a little room.
        /// </summary>
        public static float FitFrameHeight(float gridWidth, float gridHeight, float frameAspect) =>
            Math.Max(gridHeight, gridWidth / Math.Max(0.01f, frameAspect)) / FitRoom;

        /// <summary>A frame height kept between the closest framing and the whole survey.</summary>
        public static float ClampFrameHeight(float height, float fit) =>
            Math.Max(Math.Min(MinFrameMetres, fit), Math.Min(fit, height));

        /// <summary>A frame's centre kept over the survey (<paramref name="min"/> to <paramref name="max"/> on one axis).</summary>
        public static float ClampFrameCentre(float centre, float min, float max) => Math.Max(min, Math.Min(max, centre));

        // ------------------------------------------------------------------ hull

        /// <summary>
        /// A vessel's name for the key, from the game's object name: "BOAT dhow large (30)" is "Large dhow", "BOAT junk
        /// medium (80)" "Medium junk", "BOAT medi small (40)" "Small medi"; anything else as it is, tidied.
        /// </summary>
        public static string VesselLabel(string objectName)
        {
            if (string.IsNullOrEmpty(objectName)) return "Our vessel";
            string n = System.Text.RegularExpressions.Regex.Replace(objectName, @"\s*\(\d+\)\s*$", "");
            if (n.StartsWith("BOAT ", StringComparison.OrdinalIgnoreCase)) n = n.Substring(5);
            var words = n.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            foreach (string size in new[] { "small", "medium", "large" })
            {
                int i = words.FindIndex(w => w.Equals(size, StringComparison.OrdinalIgnoreCase));
                if (i > 0) { words.RemoveAt(i); words.Insert(0, size); break; }
            }
            if (words.Count == 0) return "Our vessel";
            n = string.Join(" ", words);
            return char.ToUpperInvariant(n[0]) + n.Substring(1);
        }

        /// <summary>The convex hull of 2D points (x, z pairs), counter-clockwise, as x, z pairs (monotone chain).</summary>
        public static float[] ConvexHull(IEnumerable<float[]> points)
        {
            var p = points.Where(q => q != null && q.Length >= 2)
                .Select(q => new KeyValuePair<double, double>(Math.Round(q[0], 3), Math.Round(q[1], 3)))
                .Distinct().OrderBy(q => q.Key).ThenBy(q => q.Value).ToList();
            if (p.Count < 3)
                return p.SelectMany(q => new[] { (float)q.Key, (float)q.Value }).ToArray();
            Func<KeyValuePair<double, double>, KeyValuePair<double, double>, KeyValuePair<double, double>, double> cross =
                (o, a, b) => (a.Key - o.Key) * (b.Value - o.Value) - (a.Value - o.Value) * (b.Key - o.Key);
            var hull = new List<KeyValuePair<double, double>>();
            foreach (var pass in new[] { p, Enumerable.Reverse(p).ToList() })
            {
                int start = hull.Count;
                foreach (var q in pass)
                {
                    while (hull.Count >= start + 2 && cross(hull[hull.Count - 2], hull[hull.Count - 1], q) <= 0)
                        hull.RemoveAt(hull.Count - 1);
                    hull.Add(q);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            return hull.SelectMany(q => new[] { (float)q.Key, (float)q.Value }).ToArray();
        }
    }
}
