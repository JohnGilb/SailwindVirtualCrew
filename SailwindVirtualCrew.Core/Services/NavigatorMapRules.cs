using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>An island the navigators know, as a map would draw it (resolved by the plugin from the chart).</summary>
    public sealed class KnownIsland
    {
        public string Key;
        /// <summary>The name to letter on a map with these settings, or null for none.</summary>
        public string Label;
        public float Latitude;
        public float Longitude;
        public int IslandIndex = -1;
        /// <summary>A coastline is known for it.</summary>
        public bool HasOutline;
    }

    /// <summary>
    /// What an update adds to a map: fixes and islands not on it yet, dead-reckoning chains new or grown since drawn
    /// (each one item, however long), and how far along the track it looked.
    /// </summary>
    public sealed class MapAdditions
    {
        public readonly List<NavigatorMapDrawnFix> Fixes = new List<NavigatorMapDrawnFix>();
        public readonly List<NavigatorMapDrawnIsland> Islands = new List<NavigatorMapDrawnIsland>();
        public readonly List<NavigatorMapDrawnReckoning> Reckonings = new List<NavigatorMapDrawnReckoning>();
        public int HandledThroughDay = int.MinValue;
        /// <summary>And the last session, by its newest reading's game hours.</summary>
        public double HandledThroughHours;
        public int Count => Fixes.Count + Islands.Count + Reckonings.Count;
    }

    /// <summary>
    /// Where a dead-reckoning chain starts on a map, resolved by the plugin: from a latitude and longitude, or from the
    /// sketch's reference island at the chart's centre. False when this map can't place it.
    /// </summary>
    public delegate bool ReckoningAnchor(DeadReckoningChainSaveData chain, out bool sketch, out float latitude, out float longitude);

    /// <summary>
    /// Rules for navigator maps and the navigator's fix reports (docs/NavigatorMaps.md): framing and projection, the
    /// history window, what an update adds and what a redraw keeps, how long drawing takes, and the words for a
    /// position, a direction and an age.
    /// </summary>
    public static class NavigatorMapRules
    {
        /// <summary>Seconds to ink one fix or island at Dexterity 3.</summary>
        public const float AppendSecondsAtDex3 = 5f;
        /// <summary>Seconds for a full redraw at Dexterity 3.</summary>
        public const float RedrawSecondsAtDex3 = 60f;
        /// <summary>
        /// Game miles to a degree, matching the mission board: a game mile is one knot held for one game hour
        /// (0.5144 m/s × 125 s = 64.3 m), and a degree is 9000 m, so 140 (139.96). Not the real-world 60 — see
        /// docs/GameDistancesAndSpeeds.md. Sailwind's world is flat: a degree of longitude is as long as one of latitude.
        /// </summary>
        public const float MilesPerDegree = 140f;
        public const float MinSpanDegrees = 0.15f;
        /// <summary>
        /// The chart's face, width over height, to suit the game's sheet (about 0.945 × 0.8): the span is its height
        /// in degrees of latitude, and it shows <see cref="LongitudeSpan"/> across.
        /// </summary>
        public const float Aspect = 1.18f;
        public const float MaxSpanDegrees = 40f;

        // ------------------------------------------------------------------ timing

        /// <summary>The time at Dexterity 3, scaled by 3 / Dex (Dex 6 halves it, Dex 1 triples it).</summary>
        public static float ScaleByDexterity(float secondsAtDex3, int dexterity) => secondsAtDex3 * 3f / Math.Max(1, dexterity);

        public static float AppendSeconds(int dexterity, int items) => ScaleByDexterity(AppendSecondsAtDex3, dexterity) * Math.Max(0, items);

        public static float RedrawSeconds(int dexterity) => ScaleByDexterity(RedrawSecondsAtDex3, dexterity);

        // ------------------------------------------------------------------ frame

        /// <summary>A position on the map face, 0..1 left to right (west to east) and bottom to top (south to north).</summary>
        /// <summary>Degrees of longitude from the face's left edge to its right (a degree is as long either way).</summary>
        public static float LongitudeSpan(NavigatorMapSaveData map) => map.spanDegrees * Aspect;

        public static void Project(NavigatorMapSaveData map, float latitude, float longitude, out float u, out float v)
        {
            float span = Math.Max(1e-4f, map.spanDegrees);
            u = 0.5f + (longitude - map.centerLongitude) / (span * Aspect);
            v = 0.5f + (latitude - map.centerLatitude) / span;
        }

        public static bool InFrame(NavigatorMapSaveData map, float latitude, float longitude, float margin = 0f)
        {
            Project(map, latitude, longitude, out float u, out float v);
            return u >= -margin && u <= 1f + margin && v >= -margin && v <= 1f + margin;
        }

        /// <summary>A Single Island Depth Chart (docs/NavigatorMaps.md 12): drawn from a survey, never updated.</summary>
        public static bool IsDepthChart(NavigatorMapSaveData map) =>
            map?.settings != null && map.settings.kind == NavigatorMapKind.IslandDepth;

        /// <summary>A docking chart (docs/DockingChart.md): the First Officer's to draw, not the navigators'.</summary>
        public static bool IsDockingChart(NavigatorMapSaveData map) =>
            map?.settings != null && map.settings.kind == NavigatorMapKind.Docking;

        /// <summary>What a map goes by: the Captain's name for it, else what kind of chart it is.</summary>
        public static string ChartName(NavigatorMapSaveData map) =>
            IslandNames.CleanGivenName(map?.name) ?? DefaultChartName(map);

        public static string DefaultChartName(NavigatorMapSaveData map)
        {
            if (IsDockingChart(map))
                return "Docking Chart";
            if (!IsDepthChart(map))
                return "Navigation Chart";
            string island = map.depth?.islandName;
            return string.IsNullOrEmpty(island) ? "Depth Chart" : island + " Depth Chart";
        }

        public static float ClampSpan(float span) => Math.Max(MinSpanDegrees, Math.Min(MaxSpanDegrees, span));

        /// <summary>
        /// How much wider and taller than the game's map sheet the paper is (the face's texture grows with it, so the
        /// ink keeps its size and the larger sheet holds more of it).
        /// </summary>
        public static float PaperScale(NavigatorMapPaper paper)
        {
            switch (paper)
            {
                case NavigatorMapPaper.Larger: return 1.5f;
                case NavigatorMapPaper.Huge: return 2f;
                case NavigatorMapPaper.Small: return 0.75f;
                case NavigatorMapPaper.Tiny: return 0.5f;
                default: return 1f;
            }
        }

        /// <summary>The paper sizes in the order they are offered, smallest first.</summary>
        public static readonly NavigatorMapPaper[] PaperSizes =
            { NavigatorMapPaper.Tiny, NavigatorMapPaper.Small, NavigatorMapPaper.Typical, NavigatorMapPaper.Larger, NavigatorMapPaper.Huge };

        /// <summary>
        /// The room for ink on a sheet of this scale, against the game's. A larger sheet holds as much more as it is
        /// larger. A smaller one would be all title and compass rose at that rate, so its ink is drawn smaller too.
        /// </summary>
        public static float InkScale(float paperScale) => paperScale < 1f ? (float)Math.Sqrt(paperScale) : paperScale;

        // ------------------------------------------------------------------ history

        /// <summary>The first track day a map with this history shows, given the newest day and the last port.</summary>
        public static bool InHistory(NavigatorShipLogEntrySaveData entry, NavigatorMapHistory history, int newestDay, double lastPortHours)
        {
            if (entry == null)
                return false;
            switch (history)
            {
                case NavigatorMapHistory.SinceLastPort:
                    // The day of the last port visit counts (the fix may have been taken at the dock).
                    return lastPortHours <= 0 || NavigationRules.FixHours(entry) >= Math.Floor(lastPortHours / 24.0) * 24.0;
                case NavigatorMapHistory.TenDays: return entry.localDay > newestDay - 10;
                case NavigatorMapHistory.ThirtyDays: return entry.localDay > newestDay - 30;
                default: return true;
            }
        }

        public static string HistoryLabel(NavigatorMapHistory history)
        {
            switch (history)
            {
                case NavigatorMapHistory.SinceLastPort: return "since last port";
                case NavigatorMapHistory.TenDays: return "10 days";
                case NavigatorMapHistory.ThirtyDays: return "30 days";
                default: return "all time";
            }
        }

        // ------------------------------------------------------------------ drawing

        /// <summary>
        /// Everything a full drawing (commission or redraw) puts on a map: every settled fix on the track in the
        /// history window inside the frame, and every known island inside it. Replaces what the map had.
        /// <paramref name="underWay"/> names a session whose readings are still coming in: it is left for the update
        /// when they are done.
        /// </summary>
        public static void DrawFully(NavigatorMapSaveData map, IReadOnlyList<NavigatorShipLogEntrySaveData> track,
                                     IEnumerable<KnownIsland> islands, double lastPortHours, string underWay = null,
                                     Func<NavigatorMapSaveData, IEnumerable<NavigatorMapDrawnReckoning>> reckoning = null)
        {
            if (IsDepthChart(map) || IsDockingChart(map))
            {
                // Drawn from its island's survey, or the First Officer's sketch, alone: no track, islands or reckoning.
                map.fixes.Clear();
                map.islands.Clear();
                map.reckoning = new List<NavigatorMapDrawnReckoning>();
                map.crowdedMentioned = false;
                return;
            }
            DrawFullyInner(map, track, islands, lastPortHours, underWay);
            // Last: where a chain can start may depend on what else is on the map (a sketch has no ink).
            map.reckoning = new List<NavigatorMapDrawnReckoning>();
            if (reckoning != null && map.settings.reckoning != NavigatorMapReckoning.None)
                map.reckoning.AddRange(reckoning(map).Where(r => r != null));
        }

        private static void DrawFullyInner(NavigatorMapSaveData map, IReadOnlyList<NavigatorShipLogEntrySaveData> track,
                                           IEnumerable<KnownIsland> islands, double lastPortHours, string underWay)
        {
            map.fixes.Clear();
            map.islands.Clear();
            map.crowdedMentioned = false;
            int newest = NewestDay(track);
            int handled = int.MinValue;
            double handledHours = 0;
            if (track != null)
                foreach (var e in track.OrderBy(t => t.localDay))
                {
                    if (!Drawable(e) || (underWay != null && e.name == underWay))
                        continue;
                    handled = Math.Max(handled, e.localDay);
                    handledHours = Math.Max(handledHours, NavigationRules.FixHours(e));
                    if (map.settings.track && InHistory(e, map.settings.history, newest, lastPortHours))
                    {
                        var fix = DrawnAs(e);
                        if (InFrame(map, fix))
                            map.fixes.Add(fix);
                    }
                }
            map.trackHandledThroughDay = handled;
            map.trackHandledThroughHours = handledHours;
            if (map.settings.islands && islands != null)
                foreach (var i in islands)
                    if (i != null && InFrame(map, i.Latitude, i.Longitude, 0.05f))
                        map.islands.Add(Drawn(map, i));
        }

        /// <summary>
        /// What an update would add: with the track on and kept current, the fixes since the last one handled that fall
        /// in the frame, and one drawn before if its session has had a reading since; with islands on, the known islands in the frame not yet drawn. Updates only add:
        /// islands already drawn are not moved, old track days are not removed.
        /// </summary>
        public static MapAdditions PendingAdditions(NavigatorMapSaveData map, IReadOnlyList<NavigatorShipLogEntrySaveData> track,
                                                    IEnumerable<KnownIsland> islands, string underWay = null,
                                                    IEnumerable<NavigatorMapDrawnReckoning> reckoning = null)
        {
            if (IsDepthChart(map) || IsDockingChart(map))
                return Handled(map); // never updated
            var add = PendingAdditionsInner(map, track, islands, underWay);
            if (reckoning != null && map.settings.reckoning != NavigatorMapReckoning.None && map.settings.keepCurrent)
                foreach (var r in reckoning)
                {
                    if (r == null) continue;
                    var drawn = map.reckoning?.FirstOrDefault(d => d != null && d.chainId == r.chainId);
                    // A chain inked before leg marks were kept (no mark counts) is inked again to gain them.
                    bool unmarked = drawn != null && (drawn.tickCounts == null || drawn.points == null || drawn.tickCounts.Length != drawn.points.Length / 2
                        || drawn.pointHours == null || drawn.pointHours.Length != drawn.points.Length / 2 + drawn.tickCounts.Sum());
                    if (drawn == null || drawn.sketch != r.sketch || drawn.throughHours < r.throughHours - 1e-6 || unmarked)
                        add.Reckonings.Add(r);
                }
            return add;
        }

        private static MapAdditions PendingAdditionsInner(NavigatorMapSaveData map, IReadOnlyList<NavigatorShipLogEntrySaveData> track,
                                                          IEnumerable<KnownIsland> islands, string underWay)
        {
            var add = Handled(map);
            if (map.settings.track && map.settings.keepCurrent && track != null)
            {
                foreach (var e in track.OrderBy(t => t.localDay))
                {
                    if (!Drawable(e) || (underWay != null && e.name == underWay))
                        continue;
                    // A day's entry from before sessions goes by its day, as when the map handled it.
                    double hours = NavigationRules.FixHours(e);
                    if (e.name == null ? e.localDay <= map.trackHandledThroughDay : hours <= map.trackHandledThroughHours + 1e-6)
                        continue;
                    var fix = DrawnAs(e);
                    if (InFrame(map, fix) || map.fixes.Any(f => SameFix(f, fix)))
                        add.Fixes.Add(fix);
                    add.HandledThroughDay = Math.Max(add.HandledThroughDay, e.localDay);
                    add.HandledThroughHours = Math.Max(add.HandledThroughHours, hours);
                }
            }
            if (map.settings.islands && islands != null)
            {
                var drawn = new HashSet<string>(map.islands.Select(i => i.key));
                foreach (var i in islands)
                    if (i != null && !drawn.Contains(i.Key) && InFrame(map, i.Latitude, i.Longitude, 0.05f))
                        add.Islands.Add(Drawn(map, i));
            }
            return add;
        }

        private static MapAdditions Handled(NavigatorMapSaveData map) =>
            new MapAdditions { HandledThroughDay = map.trackHandledThroughDay, HandledThroughHours = map.trackHandledThroughHours };

        // A lone latitude or longitude is drawn if it is a session's; before sessions it waited for the other.
        private static bool Drawable(NavigatorShipLogEntrySaveData e) =>
            e != null && (e.HasPosition || (e.name != null && (e.HasLatitude || e.HasLongitude || e.HasMarks)));

        private static NavigatorMapDrawnFix DrawnAs(NavigatorShipLogEntrySaveData e) => !e.HasPosition && e.HasMarks ? new NavigatorMapDrawnFix
        {
            localDay = e.localDay, name = e.name, hours = NavigationRules.FixHours(e), kind = NavigatorMapFixKind.Lines,
            latitude = e.marks[e.marks.Count - 1].latitude, longitude = e.marks[e.marks.Count - 1].longitude, marks = e.marks, shape = e.shape,
        }
        : new NavigatorMapDrawnFix
        {
            localDay = e.localDay, name = e.name, hours = NavigationRules.FixHours(e), marks = e.HasMarks ? e.marks : null, shape = e.shape,
            kind = e.HasPosition ? NavigatorMapFixKind.Position : e.HasLatitude ? NavigatorMapFixKind.Latitude : NavigatorMapFixKind.Longitude,
            atEdge = !e.HasPosition && !e.hasReckoned,
            latitude = e.HasLatitude ? e.Latitude : e.reckoned,
            longitude = e.HasLongitude ? e.Longitude : e.reckoned,
        };

        // At the edge the other coordinate isn't known, so only its own counts.
        private static bool InFrame(NavigatorMapSaveData map, NavigatorMapDrawnFix f) => InFrame(map,
            f.atEdge && f.kind == NavigatorMapFixKind.Longitude ? map.centerLatitude : f.latitude,
            f.atEdge && f.kind == NavigatorMapFixKind.Latitude ? map.centerLongitude : f.longitude, 0.02f);

        private static bool SameFix(NavigatorMapDrawnFix a, NavigatorMapDrawnFix b) =>
            a.name == b.name && a.localDay == b.localDay;

        /// <summary>Puts one addition on the map (as an update task inks it), in place of the same session's fix before.</summary>
        public static void Apply(NavigatorMapSaveData map, NavigatorMapDrawnFix fix)
        {
            if (fix == null)
                return;
            int at = map.fixes.FindIndex(f => SameFix(f, fix));
            if (at < 0)
                map.fixes.Add(fix);
            else if (fix.name != null)
                map.fixes[at] = fix;
        }

        public static void Apply(NavigatorMapSaveData map, NavigatorMapDrawnIsland island)
        {
            if (island != null && !map.islands.Any(i => i.key == island.key))
                map.islands.Add(island);
        }

        /// <summary>
        /// Moves an island already inked to its exact place (the world map's), which updates alone never do. True when
        /// it was drawn elsewhere.
        /// </summary>
        public static bool Correct(NavigatorMapSaveData map, string key, float latitude, float longitude)
        {
            if (map?.islands == null || IsDepthChart(map) || IsDockingChart(map)) return false;
            var drawn = map.islands.FirstOrDefault(i => i != null && i.key == key);
            if (drawn == null || (Math.Abs(drawn.latitude - latitude) < 1e-4f && Math.Abs(drawn.longitude - longitude) < 1e-4f)) return false;
            drawn.latitude = latitude;
            drawn.longitude = longitude;
            return true;
        }

        /// <summary>Inks a chain, replacing the shorter one drawn before.</summary>
        public static void Apply(NavigatorMapSaveData map, NavigatorMapDrawnReckoning reckoning)
        {
            if (reckoning == null) return;
            map.reckoning = map.reckoning ?? new List<NavigatorMapDrawnReckoning>();
            map.reckoning.RemoveAll(r => r == null || r.chainId == reckoning.chainId);
            map.reckoning.Add(reckoning);
        }

        // ------------------------------------------------------------------ dead reckoning

        /// <summary>
        /// The chains a map with these settings shows (docs/DeadReckoning.md 4.2), as it would draw them now: in its
        /// history window, with way made, placed by <paramref name="anchor"/>, and reaching into its frame.
        /// </summary>
        public static List<NavigatorMapDrawnReckoning> ReckoningFor(NavigatorMapSaveData map, IEnumerable<DeadReckoningChainSaveData> chains,
                                                                    double nowHours, ReckoningAnchor anchor)
        {
            var result = new List<NavigatorMapDrawnReckoning>();
            double keep = DeadReckoningRules.KeepHours(map.settings.reckoning);
            if (chains == null || anchor == null || keep <= 0) return result;
            foreach (var chain in chains)
            {
                if (!DeadReckoningRules.InWindow(chain, keep, nowHours)) continue;
                var points = DeadReckoningRules.Segments(chain, out float[] ticks, out int[] tickCounts);
                if (points.Length < 2) continue;
                if (!anchor(chain, out bool sketch, out float lat, out float lon)) continue;
                var drawn = new NavigatorMapDrawnReckoning
                {
                    chainId = chain.id, sketch = sketch, latitude = sketch ? 0f : lat, longitude = sketch ? 0f : lon,
                    points = points, ticks = ticks, tickCounts = tickCounts, throughHours = DeadReckoningRules.EndHours(chain),
                    pointHours = DeadReckoningRules.PointHours(chain),
                };
                if (Touches(map, drawn)) result.Add(drawn);
            }
            return result;
        }

        /// <summary>Where a drawn chain starts in the map's latitude and longitude (a sketch's at its centre).</summary>
        public static void Origin(NavigatorMapSaveData map, NavigatorMapDrawnReckoning r, out float latitude, out float longitude)
        {
            latitude = r.sketch ? map.centerLatitude : r.latitude;
            longitude = r.sketch ? map.centerLongitude : r.longitude;
        }

        /// <summary>Some of the chain (its start or a segment's end) falls inside the frame.</summary>
        public static bool Touches(NavigatorMapSaveData map, NavigatorMapDrawnReckoning r)
        {
            if (r?.points == null) return false;
            Origin(map, r, out float lat, out float lon);
            if (InFrame(map, lat, lon, 0.02f)) return true;
            for (int i = 0; i + 1 < r.points.Length; i += 2)
                if (InFrame(map, lat + r.points[i + 1], lon + r.points[i], 0.02f)) return true;
            return false;
        }

        /// <summary>Fixes on the map from before its history window: clutter only a redraw clears.</summary>
        public static int StaleFixes(NavigatorMapSaveData map, IReadOnlyList<NavigatorShipLogEntrySaveData> track, double lastPortHours)
        {
            int newest = NewestDay(track);
            int stale = 0;
            foreach (var f in map.fixes)
            {
                var probe = track?.FirstOrDefault(e => e != null && e.localDay == f.localDay && e.name == f.name)
                    ?? new NavigatorShipLogEntrySaveData { localDay = f.localDay };
                if (!InHistory(probe, map.settings.history, newest, lastPortHours))
                    stale++;
            }
            return stale;
        }

        private static NavigatorMapDrawnIsland Drawn(NavigatorMapSaveData map, KnownIsland i) => new NavigatorMapDrawnIsland
        {
            key = i.Key,
            label = i.Label,
            latitude = i.Latitude,
            longitude = i.Longitude,
            islandIndex = i.IslandIndex,
            outline = map.settings.coastlines && i.HasOutline,
        };

        public static int NewestDay(IReadOnlyList<NavigatorShipLogEntrySaveData> track)
        {
            int newest = int.MinValue;
            if (track != null)
                foreach (var e in track)
                    if (e != null && e.localDay > newest)
                        newest = e.localDay;
            return newest == int.MinValue ? 0 : newest;
        }

        // ------------------------------------------------------------------ words

        private static readonly string[] Points16 =
        {
            "north", "north-north-east", "north-east", "east-north-east",
            "east", "east-south-east", "south-east", "south-south-east",
            "south", "south-south-west", "south-west", "west-south-west",
            "west", "west-north-west", "north-west", "north-north-west",
        };

        /// <summary>Compass bearing in degrees (0 north, 90 east) from one position to another.</summary>
        public static double Bearing(float fromLat, float fromLon, float toLat, float toLon)
        {
            double deg = Math.Atan2(toLon - fromLon, toLat - fromLat) * 180.0 / Math.PI;
            return deg < 0 ? deg + 360.0 : deg;
        }

        /// <summary>The 16-point name of a bearing ("north-north-east").</summary>
        public static string Compass16(double bearing)
        {
            double b = ((bearing % 360.0) + 360.0) % 360.0;
            int i = (int)Math.Floor((b + 11.25) / 22.5) % 16;
            return Points16[i];
        }

        public static double DistanceMiles(float fromLat, float fromLon, float toLat, float toLon)
        {
            double dLat = toLat - fromLat, dLon = toLon - fromLon;
            return Math.Sqrt(dLat * dLat + dLon * dLon) * MilesPerDegree;
        }

        /// <summary>
        /// A coordinate as the navigator says it. <paramref name="errorDegrees"/> is how far off their readings can be
        /// (NavigationRules.MaxErrorDegrees): a degree or more gives whole degrees ("about 22 north"), less gives
        /// minutes to the nearest 15 ("22°15'N"), the quarter degree the rest of the mod reports fixes to. A finer
        /// <paramref name="dialMinutes"/> is a mod's instrument's, whose minutes are given however good the navigator is.
        /// </summary>
        public static string SayCoordinate(float value, bool latitude, float errorDegrees, int dialMinutes = 15)
        {
            string hemi = latitude ? (value >= 0 ? "N" : "S") : (value >= 0 ? "E" : "W");
            double a = Math.Abs((double)value);
            int step = dialMinutes > 0 ? dialMinutes : 15;
            if (errorDegrees >= 1f && step >= 15)
            {
                int whole = (int)Math.Round(a);
                string word = latitude ? (value >= 0 ? "north" : "south") : (value >= 0 ? "east" : "west");
                return "about " + whole.ToString(CultureInfo.InvariantCulture) + " " + word;
            }
            int minutes = (int)Math.Round(a * 60.0 / step) * step;
            int deg = minutes / 60, min = minutes % 60;
            return deg.ToString(CultureInfo.InvariantCulture) + "°" + min.ToString("00", CultureInfo.InvariantCulture) + "'" + hemi;
        }

        /// <summary>A coordinate for a map label: "22°14'N".</summary>
        public static string FormatCoordinate(float value, bool latitude)
        {
            string hemi = latitude ? (value >= 0 ? "N" : "S") : (value >= 0 ? "E" : "W");
            int minutes = (int)Math.Round(Math.Abs((double)value) * 60.0);
            return (minutes / 60).ToString(CultureInfo.InvariantCulture) + "°" + (minutes % 60).ToString("00", CultureInfo.InvariantCulture) + "'" + hemi;
        }

        /// <summary>How long ago, in words: "within the hour", "an hour ago", "three hours ago", "yesterday", "two days ago".</summary>
        public static string SayAge(double hoursAgo)
        {
            if (hoursAgo < 1.0) return "within the hour";
            if (hoursAgo < 1.75) return "an hour ago";
            if (hoursAgo < 20.0) return Number((int)Math.Round(hoursAgo)) + " hours ago";
            if (hoursAgo < 36.0) return "yesterday";
            return Number((int)Math.Round(hoursAgo / 24.0)) + " days ago";
        }

        /// <summary>A small whole number in words (up to twenty), else digits.</summary>
        public static string Number(int n)
        {
            string[] words = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
                               "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty" };
            return n >= 0 && n < words.Length ? words[n] : n.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Speed in knots as said: "about 3½ knots" style, rounded to the half.</summary>
        public static string SayKnots(double knots)
        {
            double half = Math.Round(knots * 2.0) / 2.0;
            if (half < 0.5) return "barely a knot";
            if (half < 1.0) return "about half a knot";
            int whole = (int)Math.Floor(half);
            bool plusHalf = half - whole >= 0.5;
            string s = (whole == 0 ? "" : whole.ToString(CultureInfo.InvariantCulture)) + (plusHalf ? "½" : "");
            return "about " + s + (half == 1.0 ? " knot" : " knots");
        }
    }
}
