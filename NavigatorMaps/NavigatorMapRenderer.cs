using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Draws a navigator map's face into a render texture with GL immediate mode: parchment, gridlines, islands
    /// (coastlines or marks) and their names, the voyage track, a compass rose, a scale and the cartouche. Text uses
    /// one of the game's hand-lettered fonts. Nothing is put in the scene; the texture is the whole result.
    /// </summary>
    internal static class NavigatorMapRenderer
    {
        // Just room for the double frame: every gridline label sits inside it.
        internal const float Margin = 20f;

        internal static readonly Color Paper = new Color(0.86f, 0.79f, 0.63f, 1f);
        /// <summary>
        /// The chart's paper as a material colour, for the sheet around the face. The face's texture is sRGB and the
        /// drawing's colours land in it as linear, so the face shows them a gamma step lighter: the sheet takes that,
        /// a shade darker to meet the face's darkened edge.
        /// </summary>
        internal static Color PaperColour
        {
            get
            {
                var c = Paper.gamma * 0.98f;
                c.a = 1f;
                return c;
            }
        }
        internal static readonly Color PaperDark = new Color(0.62f, 0.50f, 0.33f, 1f);
        internal static readonly Color Ink = new Color(0.22f, 0.15f, 0.09f, 1f);
        internal static readonly Color InkFaint = new Color(0.22f, 0.15f, 0.09f, 0.28f);
        internal static readonly Color Land = new Color(0.74f, 0.62f, 0.40f, 1f);
        private static readonly Color Shallows = new Color(0.55f, 0.62f, 0.55f, 0.30f);
        internal static readonly Color TrackInk = new Color(0.55f, 0.13f, 0.08f, 1f);
        /// <summary>Dead reckoning (docs/DeadReckoning.md 4.2): dark blue, apart from the red of instrument fixes.</summary>
        private static readonly Color ReckonInk = new Color(0.10f, 0.18f, 0.45f, 1f);
        /// <summary>Half the length of the bar across a reckoning segment that marks each leg's end, in pixels.</summary>
        private const float LegMarkHalf = 4f;

        /// <summary>A name to letter near a point, placed after everything is drawn so names don't overlap.</summary>
        private struct Label
        {
            public string Text;
            public int Size;
            public Vector2 Anchor;
            /// <summary>The feature named (an island's outline, a mark): names go beside it.</summary>
            public Rect Box;
            /// <summary>The feature's own entries in the occupied list (a name may sit on its own land).</summary>
            public int OwnStart, OwnEnd;
            /// <summary>A day name on the track (kept clear of the track's dots, unlike island names).</summary>
            public bool IsTrack;
            public Color Color;
            /// <summary>Other points the name may go beside when there's no room by <see cref="Box"/> (a zone's far ends, outside a fix's ring or triangle).</summary>
            public Rect[] Alternates;
            /// <summary>Left off within this many pixels of the day name lettered before it; 0: never.</summary>
            public float Spacing;
        }

        private static readonly List<Label> _labels = new List<Label>();
        private static readonly List<Rect> _occupied = new List<Rect>();
        private static readonly List<Rect> _trackOccupied = new List<Rect>();

        private static Material _lineMaterial;
        private static Font _labelFont, _titleFont;

        internal struct TextDraw
        {
            public string Text;
            public Font Font;
            public int Size;
            public float X, Y;
            public Color Color;
            /// <summary>0 left, 0.5 centre, 1 right.</summary>
            public float Align;
        }

        internal static Material LineMaterial
        {
            get
            {
                if (_lineMaterial)
                    return _lineMaterial;
                var shader = Shader.Find("Hidden/Internal-Colored");
                _lineMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, name = "VC_NavigatorMapInk" };
                _lineMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                _lineMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                _lineMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                _lineMaterial.SetInt("_ZWrite", 0);
                _lineMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
                return _lineMaterial;
            }
        }

        private static Material _alphaMaterial;

        // Blended ink and stains lower the texture's alpha, and the map's material cuts or fades by it: add black at
        // full alpha (One, One) so the colours stay and alpha saturates to 1 everywhere.
        internal static void OpaqueAlpha()
        {
            if (!_alphaMaterial)
            {
                _alphaMaterial = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave, name = "VC_NavigatorMapAlpha" };
                _alphaMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.One);
                _alphaMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);
                _alphaMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                _alphaMaterial.SetInt("_ZWrite", 0);
                _alphaMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
            }
            _alphaMaterial.SetPass(0);
            GL.Begin(GL.QUADS);
            GL.Color(new Color(0f, 0f, 0f, 1f));
            GL.Vertex3(0f, 0f, 0f); GL.Vertex3(0f, _h, 0f); GL.Vertex3(_w, _h, 0f); GL.Vertex3(_w, 0f, 0f);
            GL.End();
        }

        private static Font FindFont(params string[] names)
        {
            var fonts = Resources.FindObjectsOfTypeAll<Font>();
            foreach (string n in names)
                foreach (var f in fonts)
                    if (f && f.name == n && f.dynamic)
                        return f;
            return Resources.GetBuiltinResource<Font>("Arial.ttf");
        }

        internal static Font LabelFont => _labelFont ? _labelFont : (_labelFont = FindFont("ArchitectsDaughter", "Callimundial", "Arial"));
        internal static Font TitleFont => _titleFont ? _titleFont : (_titleFont = FindFont("KaushanScript-Regular", "AlexBrush-Regular", "ArchitectsDaughter", "Arial"));

        /// <summary>
        /// A chart of boards alone (no fix, nothing inked) is a sketch about its reference island, drawn at the centre;
        /// <paramref name="reference"/> is that island's key.
        /// </summary>
        // Something inked says where the chart lies. A lone coordinate marked at the edge doesn't.
        private static bool HasInk(NavigatorMapSaveData map) => map.islands.Count > 0 || map.fixes.Any(f => !f.atEdge);

        internal static bool IsSketch(NavigatorMapSaveData map, out string reference)
        {
            reference = null;
            var pencil = map?.settings != null && map.settings.speculative ? ScrambledSeasCharting.Pencil(map) : null;
            bool sketch = pencil != null && !pencil.Placed && pencil.Solution?.Reference != null
                && !HasInk(map);
            if (sketch)
                reference = pencil.Solution.Reference;
            return sketch;
        }

        // The face being drawn, in pixels: wider than tall by NavigatorMapRules.Aspect (an older square texture: as it is).
        private static float _w, _h;

        /// <summary>Draws <paramref name="map"/> into <paramref name="target"/>; <paramref name="reveal"/> (0..1) of its islands, fixes and reckoning.
        /// A depth chart's raster is at most <paramref name="rasterWidth"/> texels wide (0: as fine as the sheet); all else is unchanged by it.</summary>
        internal static void Draw(NavigatorMapSaveData map, RenderTexture target, float reveal, int rasterWidth = 0)
        {
            if (map == null || !target)
                return;
            var previous = RenderTexture.active;
            RenderTexture.active = target;
            GL.PushMatrix();
            try
            {
                _w = target.width;
                _h = target.height;
                GL.LoadPixelMatrix(0f, _w, 0f, _h);
                GL.Clear(true, true, Paper);
                LineMaterial.SetPass(0);
                var texts = new List<TextDraw>();
                _labels.Clear();
                _occupied.Clear();
                _trackOccupied.Clear();
                int paperSeed = map.instanceId != 0 ? map.instanceId : 12345;
                var rng = new System.Random(paperSeed);

                DrawPaper(rng);
                // A Single Island Depth Chart has a renderer of its own (docs/NavigatorMaps.md 12.5), cartouche and
                // all; the paper and frame are shared.
                if (NavigatorMapRules.IsDepthChart(map))
                {
                    IslandDepthChartRenderer.DrawBody(map, _w, _h, paperSeed, texts, rasterWidth);
                    DrawBorder();
                    DrawTexts(texts);
                    OpaqueAlpha();
                    return;
                }
                if (NavigatorMapRules.IsDockingChart(map))
                {
                    DockingChartRenderer.DrawBody(map, _w, _h, reveal, texts);
                    DrawBorder();
                    DrawTexts(texts);
                    OpaqueAlpha();
                    return;
                }
                // Pixels a degree are the same both ways: the frame's height holds the span, its width span × aspect.
                float inner = _h - 2f * Margin;
                float innerW = _w - 2f * Margin;
                Func<float, float, Vector2> toPx = (lat, lon) =>
                {
                    NavigatorMapRules.Project(map, lat, lon, out float u, out float v);
                    return new Vector2(Margin + u * innerW, Margin + v * inner);
                };

                // The pencil first: a chart of boards alone (no fix, nothing inked) is a sketch, with no graticule.
                var pencil = map.settings != null && map.settings.speculative ? ScrambledSeasCharting.Pencil(map) : null;
                bool sketch = pencil != null && !pencil.Placed && pencil.Solution?.Reference != null
                    && !HasInk(map);
                if (!sketch)
                    DrawGrid(map, toPx, texts);

                // Islands, then the track, then the reckoning, in the order they were drawn; a redraw in progress shows
                // the first part.
                var reckoning = map.reckoning ?? new List<NavigatorMapDrawnReckoning>();
                int total = map.islands.Count + map.fixes.Count + reckoning.Count;
                int shown = reveal >= 1f ? total : Mathf.Clamp(Mathf.CeilToInt(total * Mathf.Clamp01(reveal)), 0, total);
                int islandsShown = Math.Min(shown, map.islands.Count);
                int fixesShown = Math.Min(map.fixes.Count, Math.Max(0, shown - map.islands.Count));
                int reckoningShown = Math.Max(0, shown - map.islands.Count - map.fixes.Count);
                // The track and the reckoning under the islands, so marks and coasts stay readable.
                DrawReckoning(map, reckoning, reckoningShown, sketch, toPx, inner);
                if (!sketch)
                    DrawTrack(map, fixesShown, ReckonedHours(reckoning, reckoningShown, sketch), toPx, texts);
                for (int i = 0; i < islandsShown; i++)
                    DrawIsland(map, map.islands[i], toPx, inner, texts);

                // The pencil over the ink: islands known only from the boards (a finished drawing only).
                if (reveal >= 1f && pencil != null && (pencil.Placed || sketch))
                    DrawPencil(map, pencil, inner, texts);

                DrawBorder();
                var sol = pencil?.Solution;
                bool northKnown = !sketch || sol.NorthKnown;
                bool handednessKnown = !sketch || !sol.MayBeMirrored;
                DrawCompassRose(new Vector2(_w - Margin - 70f, _h - Margin - 70f), 46f, northKnown, handednessKnown, texts);
                _occupied.Add(new Rect(_w - Margin - 125f, _h - Margin - 125f, 110f, 110f));
                // A sketch that can't yet be set true, with reckoning on it: a second, blue rose with a true north for
                // the blue lines (docs/DeadReckoning.md 5). It goes once north and the mirror are settled.
                if (sketch && (!northKnown || !handednessKnown) && reckoning.Take(reckoningShown).Any(r => r != null && r.sketch))
                {
                    DrawReckoningRose(new Vector2(_w - Margin - 185f, _h - Margin - 70f), 40f, texts);
                    _occupied.Add(new Rect(_w - Margin - 235f, _h - Margin - 125f, 100f, 110f));
                }
                DrawScale(map, inner, texts);
                DrawCartouche(map, texts, sketch ? SketchNote(pencil) : pencil?.Note);
                if (pencil != null)
                    DrawCantSolve(pencil, texts);

                PlaceLabels(texts);
                DrawTexts(texts);
                OpaqueAlpha();
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("NavigatorMaps", "Map drawing failed: " + e);
            }
            finally
            {
                GL.PopMatrix();
                RenderTexture.active = previous;
            }
        }

        // ------------------------------------------------------------------ paper

        internal static void DrawPaper(System.Random rng)
        {
            // Stains and grain: soft blotches, a little darker or lighter than the paper.
            GL.Begin(GL.TRIANGLES);
            for (int i = 0; i < 70; i++)
            {
                float x = (float)rng.NextDouble() * _w, y = (float)rng.NextDouble() * _h;
                float r = 20f + (float)rng.NextDouble() * 110f;
                bool dark = rng.NextDouble() < 0.7;
                var c = dark ? new Color(PaperDark.r, PaperDark.g, PaperDark.b, 0.035f) : new Color(1f, 0.97f, 0.88f, 0.05f);
                FanUnclosed(new Vector2(x, y), r, c, 18);
            }
            GL.End();
            // Darker towards the edges.
            for (int ring = 0; ring < 10; ring++)
            {
                float w = 6f + ring * 5f;
                var c = new Color(PaperDark.r, PaperDark.g, PaperDark.b, 0.045f);
                RectOutline(0f, 0f, _w, _h, w, c);
            }
        }

        internal static void DrawBorder()
        {
            // The margin band covers anything drawn past the frame.
            var band = Paper;
            Rect(0f, 0f, _w, Margin, band);
            Rect(0f, _h - Margin, _w, Margin, band);
            Rect(0f, 0f, Margin, _h, band);
            Rect(_w - Margin, 0f, Margin, _h, band);
            for (int ring = 0; ring < 6; ring++)
                RectOutline(0f, 0f, _w, _h, 4f + ring * 5f, new Color(PaperDark.r, PaperDark.g, PaperDark.b, 0.05f));
            RectOutline(Margin, Margin, _w - 2 * Margin, _h - 2 * Margin, 3f, Ink);
            RectOutline(Margin - 10f, Margin - 10f, _w - 2 * Margin + 20f, _h - 2 * Margin + 20f, 1.5f, Ink);
        }

        // ------------------------------------------------------------------ grid

        private static void DrawGrid(NavigatorMapSaveData map, Func<float, float, Vector2> toPx, List<TextDraw> texts)
        {
            float step;
            switch (map.settings.grid)
            {
                case NavigatorMapGrid.OneDegree: step = 1f; break;
                case NavigatorMapGrid.QuarterDegree: step = 0.25f; break;
                default: return;
            }
            float half = map.spanDegrees * 0.5f;
            float halfLon = NavigatorMapRules.LongitudeSpan(map) * 0.5f;
            // Never more than ~40 lines a side: a quarter-degree grid on a wide map thins to whole degrees.
            while (map.spanDegrees / step > 40f)
                step *= 2f;
            int labelEvery = Math.Max(1, Mathf.CeilToInt(map.spanDegrees / step / 8f));

            int n = 0;
            for (float lat = Mathf.Ceil((map.centerLatitude - half) / step) * step; lat <= map.centerLatitude + half + 1e-4f; lat += step, n++)
            {
                float y = toPx(lat, map.centerLongitude).y;
                bool whole = Mathf.Abs(lat - Mathf.Round(lat)) < 1e-3f;
                Line(new Vector2(Margin, y), new Vector2(_w - Margin, y), whole ? 1.6f : 1f, whole ? InkFaint : new Color(Ink.r, Ink.g, Ink.b, 0.14f));
                // Inside the frame's left edge, just above its line; not up in the top row, where longitude is lettered.
                if (n % labelEvery == 0 && y < _h - Margin - LonLabelBand)
                {
                    texts.Add(new TextDraw { Text = GridLabel(lat, true, step), Font = LabelFont, Size = 18, X = Margin + 8f, Y = y + 4f, Color = Ink, Align = 0f });
                    _occupied.Add(new Rect(Margin + 4f, y, 70f, 22f));
                }
            }
            n = 0;
            for (float lon = Mathf.Ceil((map.centerLongitude - halfLon) / step) * step; lon <= map.centerLongitude + halfLon + 1e-4f; lon += step, n++)
            {
                float x = toPx(map.centerLatitude, lon).x;
                bool whole = Mathf.Abs(lon - Mathf.Round(lon)) < 1e-3f;
                Line(new Vector2(x, Margin), new Vector2(x, _h - Margin), whole ? 1.6f : 1f, whole ? InkFaint : new Color(Ink.r, Ink.g, Ink.b, 0.14f));
                // Inside the frame's top edge, just right of its line; clear of the latitude column on the left and
                // the compass rose in the top right corner.
                if (n % labelEvery == 0 && x > Margin + 60f && x < _w - Margin - 210f)
                {
                    texts.Add(new TextDraw { Text = GridLabel(lon, false, step), Font = LabelFont, Size = 18, X = x + 6f, Y = _h - Margin - 24f, Color = Ink, Align = 0f });
                    _occupied.Add(new Rect(x + 2f, _h - Margin - LonLabelBand, 76f, LonLabelBand));
                }
            }
        }

        /// <summary>The strip along the top of the frame that holds the longitude labels.</summary>
        private const float LonLabelBand = 28f;

        private static string GridLabel(float value, bool latitude, float step)
        {
            string hemi = latitude ? (value >= 0 ? "N" : "S") : (value >= 0 ? "E" : "W");
            float a = Mathf.Abs(value);
            if (step >= 1f || Mathf.Abs(a - Mathf.Round(a)) < 1e-3f)
                return Mathf.RoundToInt(a) + "°" + hemi;
            int minutes = Mathf.RoundToInt(a * 60f);
            return (minutes / 60) + "°" + (minutes % 60).ToString("00") + "'";
        }

        // ------------------------------------------------------------------ islands

        private static void DrawIsland(NavigatorMapSaveData map, NavigatorMapDrawnIsland island, Func<float, float, Vector2> toPx, float inner, List<TextDraw> texts)
        {
            Vector2 at = toPx(island.latitude, island.longitude);
            float pxPerDegree = inner / Mathf.Max(1e-3f, map.spanDegrees);
            var box = new Rect(at.x - 9f, at.y - 9f, 18f, 18f);
            int ownStart = _occupied.Count;
            var shape = island.outline ? Coastlines.Get(island.islandIndex) : null;
            if (shape != null && shape.Polygons.Count > 0)
            {
                float extent = 0f, biggest = 0f;
                foreach (var poly in shape.Polygons)
                {
                    var pts = new Vector2[poly.Length];
                    float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
                    for (int i = 0; i < poly.Length; i++)
                    {
                        // Polygons are degrees east (x) and north (y) of the island's anchor.
                        pts[i] = at + new Vector2(poly[i].x, poly[i].y) * pxPerDegree;
                        extent = Mathf.Max(extent, (pts[i] - at).magnitude);
                        minX = Mathf.Min(minX, pts[i].x); maxX = Mathf.Max(maxX, pts[i].x);
                        minY = Mathf.Min(minY, pts[i].y); maxY = Mathf.Max(maxY, pts[i].y);
                    }
                    if (pts.Length < 3)
                        continue;
                    // Shallows, the land, then the coast in ink.
                    Polyline(pts, true, 7f, Shallows);
                    FillPolygon(pts, Land);
                    Polyline(pts, true, 2f, Ink);
                    var polyBox = UnityEngine.Rect.MinMaxRect(minX - 3f, minY - 3f, maxX + 3f, maxY + 3f);
                    _occupied.Add(polyBox);
                    // The name goes by the biggest landmass.
                    if (polyBox.width * polyBox.height > biggest)
                    {
                        biggest = polyBox.width * polyBox.height;
                        box = polyBox;
                    }
                }
                if (extent < 3f || box.width < 18f)
                {
                    Mark(at); // too small at this scale to see: a mark too
                    box = new Rect(at.x - 9f, at.y - 9f, 18f, 18f);
                    _occupied.Add(box);
                }
            }
            else
            {
                Mark(at);
                _occupied.Add(box);
            }
            if (!string.IsNullOrEmpty(island.label))
                _labels.Add(new Label { Text = island.label, Size = 26, Anchor = at, Box = box, Color = Ink, OwnStart = ownStart, OwnEnd = _occupied.Count });
        }

        private static void Mark(Vector2 at)
        {
            GL.Begin(GL.TRIANGLES);
            FanUnclosed(at, 8f, Land, 16);
            GL.End();
            Circle(at, 8f, 2f, Ink);
        }

        // ------------------------------------------------------------------ track

        /// <summary>A course line between two track days is left out when the blue reckoning shows this many readings between them.</summary>
        private const int ReckonedLegPoints = 3;

        /// <summary>When each reckoning point drawn on the chart was reckoned to, sorted.</summary>
        private static List<double> ReckonedHours(List<NavigatorMapDrawnReckoning> reckoning, int count, bool sketch)
        {
            var hours = new List<double>();
            for (int c = 0; c < count && c < reckoning.Count; c++)
            {
                var r = reckoning[c];
                if (r?.points == null || r.points.Length < 2 || r.sketch != sketch || r.pointHours == null) continue;
                hours.AddRange(r.pointHours);
            }
            hours.Sort();
            return hours;
        }

        /// <summary>Half the length, in pixels, of a latitude or longitude alone.</summary>
        private const float LoneLineHalf = 20f;

        private static void DrawTrack(NavigatorMapSaveData map, int count, List<double> reckoned, Func<float, float, Vector2> toPx, List<TextDraw> texts)
        {
            if (count <= 0)
                return;
            // Fixes drawn before their time was kept: local noon of their day.
            double When(NavigatorMapDrawnFix f) => f.hours > 0 ? f.hours : f.localDay * 24.0 + 12.0;
            var fixes = map.fixes.Take(count).OrderBy(When).ToList();
            bool Reckoned(NavigatorMapDrawnFix a, NavigatorMapDrawnFix b)
            {
                double t0 = When(a), t1 = When(b);
                int n = 0;
                foreach (double h in reckoned)
                    if (h > t0 && h < t1 && ++n >= ReckonedLegPoints) return true;
                return false;
            }
            // A long track: smaller dots, fewer names.
            bool dense = fixes.Count > 30;
            float labelSpacing = dense ? 200f : 130f;
            Vector2? last = null;
            NavigatorMapDrawnFix before = null;
            for (int i = 0; i < fixes.Count; i++)
            {
                var f = fixes[i];
                if (f.kind != NavigatorMapFixKind.Position)
                    continue;
                Vector2 p = toPx(f.latitude, f.longitude);
                // Consecutive days joined by a dashed course line; a gap in the days leaves a gap, and so does a stretch
                // the blue reckoning already shows (three readings or more), which would only crowd it.
                if (last.HasValue && f.localDay - before.localDay <= 2 && !Reckoned(before, f))
                    DashedLine(last.Value, p, 2f, TrackInk, 10f, 7f);
                last = p;
                before = f;
            }
            // Their lines go under every dot.
            var extents = new Rect?[fixes.Count];
            for (int i = 0; i < fixes.Count; i++)
                extents[i] = DrawMarks(map, fixes[i], toPx);
            for (int i = 0; i < fixes.Count; i++)
            {
                var f = fixes[i];
                Vector2 p = toPx(f.latitude, f.longitude);
                Rect box;
                if (f.kind == NavigatorMapFixKind.Position)
                {
                    GL.Begin(GL.TRIANGLES);
                    FanUnclosed(p, dense ? 3.5f : 5f, TrackInk, 12);
                    GL.End();
                    if (!dense)
                        Circle(p, 8.5f, 1.5f, TrackInk);
                    box = new Rect(p.x - 9f, p.y - 9f, 18f, 18f);
                    // Names keep clear of the dots; island names may cross them.
                    _trackOccupied.Add(new Rect(p.x - 7f, p.y - 7f, 14f, 14f));
                }
                else if (f.kind == NavigatorMapFixKind.Lines)
                    box = new Rect(p.x - 9f, p.y - 9f, 18f, 18f);
                else
                {
                    // A latitude or longitude alone: a short line where the reckoning started again, else at the
                    // sheet's edge.
                    bool across = f.kind == NavigatorMapFixKind.Latitude;
                    if (f.atEdge && across) p.x = Margin + LoneLineHalf;
                    else if (f.atEdge) p.y = Margin + LoneLineHalf;
                    // On whole pixels: two wide wherever it falls (one, and it looks grey).
                    p = new Vector2(Mathf.Round(p.x), Mathf.Round(p.y));
                    Vector2 half = across ? new Vector2(LoneLineHalf, 0f) : new Vector2(0f, LoneLineHalf);
                    Line(p - half, p + half, 2f, TrackInk);
                    Vector2 around = half + new Vector2(3f, 3f);
                    box = new Rect(p - around, around * 2f);
                    _trackOccupied.Add(box);
                }
                bool lastOne = i == fixes.Count - 1;
                _labels.Add(new Label
                {
                    Text = f.name ?? "D" + f.localDay, Size = dense ? 16 : 18, Anchor = p, Box = box, Color = TrackInk, IsTrack = true,
                    Spacing = lastOne ? 0f : labelSpacing,
                    // No room by the dot, as inside its own ring or triangle: outside that.
                    Alternates = f.kind == NavigatorMapFixKind.Position && extents[i].HasValue ? new[] { extents[i].Value } : null,
                });
            }
        }

        // A fix's lines, as SightDrawing has them, as far as they lie on the sheet. Returns what they take up there; null: nothing.
        private static Rect? DrawMarks(NavigatorMapSaveData map, NavigatorMapDrawnFix fix, Func<float, float, Vector2> toPx)
        {
            if (fix.marks == null)
                return null;
            Rect? extent = null;
            float pxPerDegree = (_h - 2f * Margin) / Mathf.Max(1e-3f, map.spanDegrees);
            var drawing = SightDrawing.Of(fix, 1.0 / pxPerDegree);
            var frame = new Rect(Margin, Margin, _w - 2f * Margin, _h - 2f * Margin);
            void Segment(Vector2 a, Vector2 b)
            {
                Vector2 d = b - a;
                float t0 = 0f, t1 = 1f;
                if (!ClipTo(frame.xMin - a.x, frame.xMax - a.x, d.x, ref t0, ref t1) || !ClipTo(frame.yMin - a.y, frame.yMax - a.y, d.y, ref t0, ref t1))
                    return;
                b = a + d * t1;
                a += d * t0;
                // Along the grid, on whole pixels: two wide wherever it falls.
                if (Mathf.Abs(d.y) < 0.75f) a.y = b.y = Mathf.Round((a.y + b.y) * 0.5f);
                if (Mathf.Abs(d.x) < 0.75f) a.x = b.x = Mathf.Round((a.x + b.x) * 0.5f);
                Line(a, b, 2f, TrackInk);
                // With the same 3 pixels to spare as the boxes below.
                var box = UnityEngine.Rect.MinMaxRect(Mathf.Min(a.x, b.x) - 3f, Mathf.Min(a.y, b.y) - 3f, Mathf.Max(a.x, b.x) + 3f, Mathf.Max(a.y, b.y) + 3f);
                extent = extent.HasValue
                    ? UnityEngine.Rect.MinMaxRect(Mathf.Min(extent.Value.xMin, box.xMin), Mathf.Min(extent.Value.yMin, box.yMin), Mathf.Max(extent.Value.xMax, box.xMax), Mathf.Max(extent.Value.yMax, box.yMax))
                    : box;
                // Names keep clear of them.
                int steps = Mathf.CeilToInt((b - a).magnitude / 8f);
                for (int i = 0; i <= steps; i++)
                {
                    Vector2 at = Vector2.Lerp(a, b, i / (float)Mathf.Max(1, steps));
                    _trackOccupied.Add(new Rect(at.x - 3f, at.y - 3f, 6f, 6f));
                }
            }
            foreach (var line in drawing.Lines)
                for (int i = 0; i + 1 < line.Length; i++)
                    Segment(toPx((float)line[i].Latitude, (float)line[i].Longitude), toPx((float)line[i + 1].Latitude, (float)line[i + 1].Longitude));
            if (drawing.Ring > 0)
            {
                Vector2 centre = toPx(fix.latitude, fix.longitude), before = centre + new Vector2((float)drawing.Ring * pxPerDegree, 0f);
                int around = Mathf.Clamp(Mathf.CeilToInt((float)drawing.Ring * pxPerDegree * 2f * Mathf.PI / 5f), 24, 90);
                for (int i = 1; i <= around; i++)
                {
                    float angle = i * Mathf.PI * 2f / around;
                    Vector2 at = centre + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * ((float)drawing.Ring * pxPerDegree);
                    Segment(before, at);
                    before = at;
                }
            }
            return extent;
        }

        // ------------------------------------------------------------------ dead reckoning

        /// <summary>
        /// Each chain as dark blue segments from where it starts, a small arrowhead at the end of each (the way the ship
        /// went). On a sketch only chains from its reference island; elsewhere only those placed by latitude and longitude.
        /// </summary>
        private static void DrawReckoning(NavigatorMapSaveData map, List<NavigatorMapDrawnReckoning> reckoning, int count, bool sketch,
                                          Func<float, float, Vector2> toPx, float inner)
        {
            float pxPerDegree = inner / Mathf.Max(1e-3f, map.spanDegrees);
            for (int c = 0; c < count && c < reckoning.Count; c++)
            {
                var r = reckoning[c];
                if (r?.points == null || r.points.Length < 2 || r.sketch != sketch)
                    continue;
                NavigatorMapRules.Origin(map, r, out float lat0, out float lon0);
                Vector2 origin = toPx(lat0, lon0);
                Vector2 from = origin;
                // A small open ring where the reckoning starts.
                Circle(origin, 4f, 1.5f, ReckonInk);
                // Leg marks: only when the counts match the segments (chains inked before marks were kept have none).
                bool marks = r.ticks != null && r.tickCounts != null && r.tickCounts.Length == r.points.Length / 2
                             && r.tickCounts.Sum() * 2 == r.ticks.Length;
                int tick = 0;
                for (int i = 0; i + 1 < r.points.Length; i += 2)
                {
                    Vector2 to = origin + new Vector2(r.points[i], r.points[i + 1]) * pxPerDegree;
                    Vector2 d = to - from;
                    float len = d.magnitude;
                    int inSegment = marks ? r.tickCounts[i / 2] : 0;
                    if (len < 0.5f)
                    {
                        tick += inSegment;
                        continue;
                    }
                    Vector2 dir = d / len;
                    float head = Mathf.Min(11f, len * 0.6f);
                    Line(from, to - dir * head * 0.6f, 2.2f, ReckonInk);
                    // A short bar across the line at the end of each chip reading's leg inside the segment.
                    Vector2 across = new Vector2(-dir.y, dir.x) * LegMarkHalf;
                    for (int k = 0; k < inSegment; k++, tick++)
                    {
                        Vector2 at = origin + new Vector2(r.ticks[2 * tick], r.ticks[2 * tick + 1]) * pxPerDegree;
                        Line(at - across, at + across, 1.6f, ReckonInk);
                    }
                    Arrowhead(to, dir, head);
                    from = to;
                }
            }
        }

        private static void Arrowhead(Vector2 tip, Vector2 dir, float length)
        {
            Vector2 side = new Vector2(-dir.y, dir.x) * (length * 0.45f);
            Vector2 back = tip - dir * length;
            GL.Begin(GL.TRIANGLES);
            GL.Color(ReckonInk);
            GL.Vertex3(tip.x, tip.y, 0f);
            GL.Vertex3(back.x + side.x, back.y + side.y, 0f);
            GL.Vertex3(back.x - side.x, back.y - side.y, 0f);
            GL.End();
        }

        /// <summary>The blue rose for the reckoning on a sketch not yet set true: eight points, "N" at its head.</summary>
        private static void DrawReckoningRose(Vector2 c, float r, List<TextDraw> texts)
        {
            Circle(c, r * 0.62f, 1.5f, ReckonInk);
            for (int i = 0; i < 8; i++)
            {
                float angle = i * 45f * Mathf.Deg2Rad;
                float len = i % 2 == 0 ? r : r * 0.55f;
                Vector2 dir = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
                Vector2 side = new Vector2(-dir.y, dir.x) * (i % 2 == 0 ? 6f : 4f);
                GL.Begin(GL.TRIANGLES);
                GL.Color(ReckonInk);
                GL.Vertex3(c.x + dir.x * len, c.y + dir.y * len, 0f);
                GL.Vertex3(c.x + side.x, c.y + side.y, 0f);
                GL.Vertex3(c.x - side.x, c.y - side.y, 0f);
                GL.End();
            }
            texts.Add(new TextDraw { Text = "N", Font = TitleFont, Size = 26, X = c.x, Y = c.y + r + 4f, Color = ReckonInk, Align = 0.5f });
        }

        // ------------------------------------------------------------------ furniture

        /// <summary>
        /// The compass rose carries the grade (docs/ScrambledSeasCharting.md 7): a full rose when north is known; when
        /// it isn't, a plain rose with no north marked and a question mark at its head; "E ↔ W ?" beneath when the
        /// chart may be mirrored.
        /// </summary>
        internal static void DrawCompassRose(Vector2 c, float r, bool northKnown, bool handednessKnown, List<TextDraw> texts)
        {
            Circle(c, r * 0.62f, 1.5f, Ink);
            Circle(c, r * 0.68f, 1f, InkFaint);
            for (int i = 0; i < 8; i++)
            {
                if (!northKnown && i % 2 == 1)
                    continue; // only the four arms: no quarter points on a rose that can't be turned true
                float angle = i * 45f * Mathf.Deg2Rad;
                float len = i % 2 == 0 ? r : r * 0.55f;
                Vector2 dir = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
                Vector2 side = new Vector2(-dir.y, dir.x) * (i % 2 == 0 ? 7f : 5f);
                GL.Begin(GL.TRIANGLES);
                GL.Color(i == 0 && northKnown ? TrackInk : northKnown ? Ink : InkFaint);
                GL.Vertex3(c.x + dir.x * len, c.y + dir.y * len, 0f);
                GL.Vertex3(c.x + side.x, c.y + side.y, 0f);
                GL.Vertex3(c.x - side.x, c.y - side.y, 0f);
                GL.End();
            }
            if (!northKnown)
                texts.Add(new TextDraw { Text = "?", Font = TitleFont, Size = 34, X = c.x, Y = c.y - 12f, Color = Ink, Align = 0.5f });
            if (!handednessKnown)
                texts.Add(new TextDraw { Text = "E ↔ W ?", Font = LabelFont, Size = 18, X = c.x, Y = c.y - r - 26f, Color = Graphite, Align = 0.5f });
        }

        /// <summary>The cartouche's note on a chart of boards alone: a ring chart or a sketch (section 4).</summary>
        private static string SketchNote(ScrambledSeasCharting.PencilLayer pencil)
        {
            var sol = pencil.Solution;
            string reference = pencil.Names.TryGetValue(sol.Reference, out var n) && !string.IsNullOrEmpty(n) ? n : "our port";
            if (sol.RotatedBy == null)
                return sol.NorthByBearing ? "Distances from " + reference + ",\nand the lookout's bearings."
                    : "Distances from " + reference + " only.\nBearings unknown.";
            if (sol.NorthByBearing)
                return sol.HandednessKnown ? "Sketch about " + reference + ".\nSet true by the lookout's bearings."
                    : !sol.MayBeMirrored ? "Sketch about " + reference + ".\nNorth by the lookout's bearing."
                    : "Sketch about " + reference + ".\nNorth by the lookout's bearing; may be mirrored.";
            string mirror = sol.MayBeMirrored ? "may be mirrored." : null;
            return "Sketch about " + reference + "." + (!sol.NorthKnown ? "\nNorth unknown" + (mirror != null ? "; " + mirror : ".") : mirror != null ? "\nMay be mirrored." : "");
        }

        private static void DrawScale(NavigatorMapSaveData map, float inner, List<TextDraw> texts)
        {
            float pxPerDegree = inner / Mathf.Max(1e-3f, map.spanDegrees);
            // A round-numbered bar of miles, the largest that fits near a fifth of the map (spans run 21 to 5600 miles).
            float[] options = { 5f, 10f, 20f, 50f, 100f, 200f, 500f, 1000f };
            float want = inner * 0.2f;
            float miles = options[0];
            foreach (float o in options)
                if (o / NavigatorMapRules.MilesPerDegree * pxPerDegree <= want * 1.4f)
                    miles = o;
            float px = miles / NavigatorMapRules.MilesPerDegree * pxPerDegree;
            Vector2 start = new Vector2(_w - Margin - 24f - px, Margin + 28f);
            _occupied.Add(new Rect(start.x - 30f, start.y - 12f, px + 60f, 44f));
            Line(start, start + new Vector2(px, 0f), 3f, Ink);
            Line(start + new Vector2(0f, -7f), start + new Vector2(0f, 7f), 2f, Ink);
            Line(start + new Vector2(px, -7f), start + new Vector2(px, 7f), 2f, Ink);
            Line(start + new Vector2(px * 0.5f, -5f), start + new Vector2(px * 0.5f, 5f), 1.5f, Ink);
            texts.Add(new TextDraw { Text = miles.ToString("0") + " miles", Font = LabelFont, Size = 20, X = start.x + px * 0.5f, Y = start.y + 10f, Color = Ink, Align = 0.5f });
        }

        internal static void DrawCartouche(NavigatorMapSaveData map, List<TextDraw> texts, string note)
        {
            string by = string.IsNullOrEmpty(map.drawnBy) ? "the Navigator" : map.drawnBy;
            int day = (int)Math.Floor(map.drawnHours / 24.0);
            // A note on the pencil adds a line beneath, in graphite.
            var noteLines = string.IsNullOrEmpty(note) ? new string[0] : note.Split('\n');
            float extra = noteLines.Length * 22f + (noteLines.Length > 0 ? 2f : 0f);
            float width = 330f;
            string sub = NavigatorMapRules.IsDepthChart(map) ? "Day " + day + " - " + IslandDepthChartRenderer.Subtitle(map) : "Day " + day + (map.settings.track ? " - track " + NavigatorMapRules.HistoryLabel(map.settings.history) : "");
            foreach (var line in noteLines)
                width = Mathf.Max(width, Measure(LabelFont, line, 17) + 30f);
            width = Mathf.Max(width, Measure(LabelFont, sub, 19) + 30f);
            Rect(Margin + 14f, Margin + 14f, width, 74f + extra, new Color(Paper.r, Paper.g, Paper.b, 0.92f));
            _occupied.Add(new Rect(Margin + 10f, Margin + 10f, width + 8f, 82f + extra));
            RectOutline(Margin + 14f, Margin + 14f, width, 74f + extra, 2f, Ink);
            ClearTextsUnder(texts, new Rect(Margin + 14f, Margin + 14f, width, 74f + extra));
            texts.Add(new TextDraw { Text = "Chart by " + by, Font = TitleFont, Size = 30, X = Margin + 28f, Y = Margin + 48f + extra, Color = Ink, Align = 0f });
            texts.Add(new TextDraw { Text = sub, Font = LabelFont, Size = 19, X = Margin + 28f, Y = Margin + 22f + extra, Color = Ink, Align = 0f });
            for (int i = 0; i < noteLines.Length; i++)
                texts.Add(new TextDraw { Text = noteLines[i], Font = LabelFont, Size = 17, X = Margin + 28f, Y = Margin + 22f + (noteLines.Length - 1 - i) * 22f, Color = Graphite, Align = 0f });
        }

        /// <summary>Drops lettering already queued (gridline labels) that would show through a box drawn over it.</summary>
        private static void ClearTextsUnder(List<TextDraw> texts, Rect box) =>
            texts.RemoveAll(t =>
            {
                // The text's rough extent: a line of t.Size from its baseline (glyphs dip a little below), any alignment.
                float w = t.Text.Length * t.Size * 0.55f, left = t.X - w * t.Align;
                return new Rect(left, t.Y - t.Size * 0.25f, w, t.Size * 1.1f).Overlaps(box);
            });

        // ------------------------------------------------------------------ pencil (Scrambled Seas)

        internal static readonly Color Graphite = new Color(0.373f, 0.353f, 0.333f, 1f); // #5f5a55
        private static readonly Color GraphiteHatch = new Color(0.373f, 0.353f, 0.333f, 0.55f);
        private const float HatchSpacing = 9f;

        /// <summary>
        /// The islands known only from the boards, in pencil (docs/ScrambledSeasCharting.md 7): zones hatched and
        /// outlined, estimates as rings in dotted ellipses, twins joined by "or"; islands already inked are left alone.
        /// </summary>
        private static void DrawPencil(NavigatorMapSaveData map, ScrambledSeasCharting.PencilLayer pencil, float inner, List<TextDraw> texts)
        {
            var sol = pencil.Solution;
            float pxPerMile = inner / Mathf.Max(1e-3f, map.spanDegrees) / (float)BoardLedger.ChartMilesPerDegree;
            // The one solution's sheet, set on this chart: an absolute one by where its origin falls in the frame; a
            // sketch with its reference at the chart's centre.
            var centre = new Vector2(_w * 0.5f, _h * 0.5f);
            if (sol.Absolute)
                centre += new Vector2((float)((pencil.Lon0 - map.centerLongitude) * BoardLedger.ChartMilesPerDegree),
                    (float)((pencil.Lat0 - map.centerLatitude) * BoardLedger.ChartMilesPerDegree)) * pxPerMile;
            Func<double, double, Vector2> mpx = (x, y) => centre + new Vector2((float)x, (float)y) * pxPerMile;
            var frame = new Rect(Margin, Margin, _w - 2f * Margin, _h - 2f * Margin);
            var inked = new HashSet<string>(map.islands.Select(i => i.key));
            // On a sketch the reference sits at the centre by convention: an ink circle with a cross, named in ink.
            if (!sol.Absolute && sol.Reference != null && !inked.Contains(sol.Reference))
            {
                Vector2 at = centre;
                Circle(at, 9f, 2f, Ink);
                Line(at + new Vector2(-13f, 0f), at + new Vector2(13f, 0f), 1.6f, Ink);
                Line(at + new Vector2(0f, -13f), at + new Vector2(0f, 13f), 1.6f, Ink);
                var box = new Rect(at.x - 14f, at.y - 14f, 28f, 28f);
                int own = _occupied.Count;
                _occupied.Add(box);
                string refName = pencil.Names.TryGetValue(sol.Reference, out var rn) && !string.IsNullOrEmpty(rn) ? rn : "Here";
                _labels.Add(new Label { Text = refName, Size = 26, Anchor = at, Box = box, Color = Ink, OwnStart = own, OwnEnd = _occupied.Count });
                inked.Add(sol.Reference);
            }
            // Each shaded island on the chart has a hatching of its own, so a zone can be matched to its name.
            int hatch = 0;
            foreach (var kv in sol.Regions.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                string key = kv.Key;
                var r = kv.Value;
                if (inked.Contains(key) || sol.CantSolve.Contains(key))
                    continue;
                string name = pencil.Names.TryGetValue(key, out var n) && !string.IsNullOrEmpty(n) ? n : "Unknown";
                // "???": an island seen from port but never visited; it needs no more question marks.
                bool printed = pencil.Printed.Contains(key);
                if (!printed && !name.EndsWith("?", StringComparison.Ordinal)) name += "?";
                switch (r.Kind)
                {
                    // Our own fixes are inked; the world map's islands are not ours, but there is no doubt of them.
                    case RegionKind.Fixed when printed:
                    case RegionKind.Estimate:
                        PencilEstimate(r, name, mpx, pxPerMile, frame);
                        break;
                    case RegionKind.Twin:
                    {
                        Vector2 a = mpx(r.A.X, r.A.Y), b = mpx(r.B.X, r.B.Y);
                        PencilEstimate(r.A, name, mpx, pxPerMile, frame);
                        PencilEstimate(r.B, name, mpx, pxPerMile, frame);
                        if (frame.Contains(a) || frame.Contains(b))
                        {
                            DashedLine(a, b, 1.2f, Graphite, 5f, 6f);
                            Vector2 mid = (a + b) * 0.5f;
                            if (frame.Contains(mid))
                            {
                                texts.Add(new TextDraw { Text = "or", Font = LabelFont, Size = 18, X = mid.x, Y = mid.y + 4f, Color = Graphite, Align = 0.5f });
                                _occupied.Add(new Rect(mid.x - 12f, mid.y, 24f, 22f));
                            }
                        }
                        break;
                    }
                    case RegionKind.Area:
                        if (sol.Masks.TryGetValue(key, out var mask) && mask != null)
                            if (PencilZone(sol, mask, r, name, mpx, pxPerMile, centre, frame, hatch)) hatch++;
                        break;
                }
            }
        }

        private static void PencilEstimate(RegionSummary r, string name, Func<double, double, Vector2> mpx, float pxPerMile, Rect frame)
        {
            Vector2 at = mpx(r.X, r.Y);
            if (!frame.Contains(at))
                return;
            Circle(at, 6f, 1.6f, Graphite);
            // The 2-sigma ellipse, dotted.
            float r1 = (float)r.R1 * pxPerMile, r2 = (float)r.R2 * pxPerMile;
            if (r1 > 9f || r2 > 9f)
            {
                float c = Mathf.Cos((float)r.Theta), s = Mathf.Sin((float)r.Theta);
                const int steps = 48;
                Vector2 prev = Vector2.zero;
                for (int i = 0; i <= steps; i++)
                {
                    float t = i * Mathf.PI * 2f / steps;
                    float ex = r1 * Mathf.Cos(t), ey = r2 * Mathf.Sin(t);
                    var p = at + new Vector2(ex * c - ey * s, ex * s + ey * c);
                    if (i > 0 && (i & 1) == 1 && frame.Contains(p) && frame.Contains(prev))
                        Line(prev, p, 1.2f, Graphite);
                    prev = p;
                }
            }
            var box = new Rect(at.x - 8f, at.y - 8f, 16f, 16f);
            int own = _occupied.Count;
            _occupied.Add(box);
            _labels.Add(new Label { Text = name, Size = 22, Anchor = at, Box = box, Color = Graphite, OwnStart = own, OwnEnd = _occupied.Count });
        }

        /// <summary>
        /// A zone: single-direction hatching (<see cref="ChartHatch"/>) clipped to the region's cells, a marching-squares
        /// outline, the name at its heart. False when none of it is on the chart.
        /// </summary>
        private static bool PencilZone(ChartSolution sol, bool[] mask, RegionSummary r, string name, Func<double, double, Vector2> mpx,
            float pxPerMile, Vector2 centre, Rect frame, int hatch)
        {
            Func<int, int, bool> at = (i, j) => i >= 0 && j >= 0 && i < sol.NX && j < sol.NY && mask[j * sol.NX + i];
            Func<Vector2, bool> inside = p =>
            {
                if (!frame.Contains(p)) return false;
                double x = (p.x - centre.x) / pxPerMile, y = (p.y - centre.y) / pxPerMile;
                return at((int)Math.Floor((x - sol.X0) / sol.Cell), (int)Math.Floor((y - sol.Y0) / sol.Cell));
            };

            // The zone's extent in pixels, clipped to the frame.
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            bool seen = false;
            for (int k = 0; k < mask.Length; k++)
            {
                if (!mask[k]) continue;
                var p = mpx(sol.CellX(k), sol.CellY(k));
                seen |= frame.Contains(p);
                minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
                minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y);
            }
            float pad = (float)sol.Cell * pxPerMile;
            var ext = UnityEngine.Rect.MinMaxRect(Mathf.Max(frame.xMin, minX - pad), Mathf.Max(frame.yMin, minY - pad),
                Mathf.Min(frame.xMax, maxX + pad), Mathf.Min(frame.yMax, maxY + pad));
            if (!seen || ext.width <= 0f || ext.height <= 0f)
                return false;

            // Hatching: lines along dir, each a whole number of spaces along normal from the chart's corner.
            float angle = (float)ChartHatch.Angle(hatch) * Mathf.Deg2Rad, spacing = ChartHatch.Spacing(hatch, HatchSpacing);
            Vector2 dir = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)), normal = new Vector2(-dir.y, dir.x);
            Vector2 mid = ext.center;
            float across = Mathf.Abs(normal.x) * ext.width * 0.5f + Mathf.Abs(normal.y) * ext.height * 0.5f;
            float middle = Vector2.Dot(mid, normal);
            const float step = 2f;
            for (float cc = Mathf.Ceil((middle - across) / spacing) * spacing; cc <= middle + across; cc += spacing)
            {
                // The stretch of the line within the extent.
                Vector2 foot = mid + normal * (cc - middle);
                float t0 = float.MinValue, t1 = float.MaxValue;
                if (!ClipTo(ext.xMin - foot.x, ext.xMax - foot.x, dir.x, ref t0, ref t1) || !ClipTo(ext.yMin - foot.y, ext.yMax - foot.y, dir.y, ref t0, ref t1))
                    continue;
                bool inRun = false;
                Vector2 runStart = Vector2.zero, last = Vector2.zero;
                for (float t = t0; t <= t1 + 0.01f; t += step)
                {
                    var p = foot + dir * t;
                    bool inn = inside(p);
                    if (inn && !inRun) { runStart = p; inRun = true; }
                    else if (!inn && inRun) { Line(runStart, last, 1.1f, GraphiteHatch); inRun = false; }
                    last = p;
                }
                if (inRun) Line(runStart, last, 1.1f, GraphiteHatch);
            }

            // The outline: marching squares over the cell centres (outside the sheet counts as out).
            float half = (float)sol.Cell * 0.5f;
            // Only the squares within the zone's extent on the chart (the one sheet can be far wider than the frame).
            Func<float, float, int> col = (px, o) => (int)Math.Floor(((px - o) / pxPerMile - sol.X0) / sol.Cell);
            Func<float, float, int> row = (py, o) => (int)Math.Floor(((py - o) / pxPerMile - sol.Y0) / sol.Cell);
            int i0 = Math.Max(-1, col(ext.xMin, centre.x) - 1), i1 = Math.Min(sol.NX - 1, col(ext.xMax, centre.x) + 1);
            int j0 = Math.Max(-1, row(ext.yMin, centre.y) - 1), j1 = Math.Min(sol.NY - 1, row(ext.yMax, centre.y) + 1);
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    int idx = (at(i, j) ? 1 : 0) | (at(i + 1, j) ? 2 : 0) | (at(i + 1, j + 1) ? 4 : 0) | (at(i, j + 1) ? 8 : 0);
                    if (idx == 0 || idx == 15) continue;
                    double cx = sol.X0 + (i + 1) * sol.Cell, cy = sol.Y0 + (j + 1) * sol.Cell; // the square's centre
                    Vector2 B = mpx(cx, cy - half), R = mpx(cx + half, cy), T = mpx(cx, cy + half), L = mpx(cx - half, cy);
                    switch (idx)
                    {
                        case 1: case 14: Edge(L, B, frame); break;
                        case 2: case 13: Edge(B, R, frame); break;
                        case 3: case 12: Edge(L, R, frame); break;
                        case 4: case 11: Edge(R, T, frame); break;
                        case 6: case 9: Edge(B, T, frame); break;
                        case 7: case 8: Edge(L, T, frame); break;
                        case 5: Edge(L, T, frame); Edge(B, R, frame); break;
                        case 10: Edge(L, B, frame); Edge(R, T, frame); break;
                    }
                }

            // The name at the centre of mass when that lies in the zone, else at the zone cell nearest it. A zone whose
            // centre is off the chart is named at the middle of what shows, so no hatching goes unnamed.
            var com = mpx(r.X, r.Y);
            if (!frame.Contains(com))
            {
                Vector2 sum = Vector2.zero;
                int shown = 0;
                for (int k = 0; k < mask.Length; k++)
                {
                    if (!mask[k]) continue;
                    var p = mpx(sol.CellX(k), sol.CellY(k));
                    if (!frame.Contains(p)) continue;
                    sum += p;
                    shown++;
                }
                com = sum / shown;
            }
            Vector2 anchor = com;
            if (!inside(com))
            {
                float best = float.MaxValue;
                for (int k = 0; k < mask.Length; k++)
                {
                    if (!mask[k]) continue;
                    var p = mpx(sol.CellX(k), sol.CellY(k));
                    if (!frame.Contains(p)) continue;
                    float d = (p - com).sqrMagnitude;
                    if (d < best) { best = d; anchor = p; }
                }
                if (best == float.MaxValue)
                    return true;
            }
            // Fallbacks: the zone's top, bottom, left and right ends on the chart (an arc's tips).
            Vector2? top = null, bottom = null, left = null, right = null;
            for (int k = 0; k < mask.Length; k++)
            {
                if (!mask[k]) continue;
                var p = mpx(sol.CellX(k), sol.CellY(k));
                if (!frame.Contains(p)) continue;
                if (top == null || p.y > top.Value.y) top = p;
                if (bottom == null || p.y < bottom.Value.y) bottom = p;
                if (left == null || p.x < left.Value.x) left = p;
                if (right == null || p.x > right.Value.x) right = p;
            }
            var alternates = new[] { top, bottom, left, right }.Where(v => v != null)
                .Select(v => new Rect(v.Value.x - 4f, v.Value.y - 4f, 8f, 8f)).ToArray();
            var box = new Rect(anchor.x - 4f, anchor.y - 4f, 8f, 8f);
            _labels.Add(new Label { Text = name, Size = 22, Anchor = anchor, Box = box, Color = Graphite, OwnStart = _occupied.Count, OwnEnd = _occupied.Count, Alternates = alternates });
            return true;
        }

        /// <summary>Narrows t0..t1 to where t * d lies within lo..hi; false when nowhere does.</summary>
        private static bool ClipTo(float lo, float hi, float d, ref float t0, ref float t1)
        {
            if (Mathf.Abs(d) < 1e-5f)
                return lo <= 0f && hi >= 0f;
            float a = lo / d, b = hi / d;
            t0 = Mathf.Max(t0, Mathf.Min(a, b));
            t1 = Mathf.Min(t1, Mathf.Max(a, b));
            return t0 <= t1;
        }

        private static void Edge(Vector2 a, Vector2 b, Rect frame)
        {
            if (frame.Contains(a) && frame.Contains(b))
                Line(a, b, 1.6f, Graphite);
        }

        /// <summary>The ports the sums won't place: a double-ruled box in the top-left corner. It names, never explains.</summary>
        private static void DrawCantSolve(ScrambledSeasCharting.PencilLayer pencil, List<TextDraw> texts)
        {
            var names = pencil.Solution.CantSolve
                .Select(k => pencil.Names.TryGetValue(k, out var n) && !string.IsNullOrEmpty(n) ? n : k)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            if (names.Count == 0)
                return;
            var lines = names.Take(6).ToList();
            if (names.Count > 6)
                lines.Add("and " + (names.Count - 6) + " more");
            const string title = "Can't Solve";
            float w = Measure(TitleFont, title, 26);
            foreach (var l in lines)
                w = Mathf.Max(w, Measure(LabelFont, l, 19));
            w += 34f;
            // Text rows by their baseline: the title, then a row a name, inside the inner rule (5 px in).
            float h = 58f + lines.Count * 24f;
            float x = Margin + 14f, y = _h - Margin - 14f - h;
            Rect(x, y, w, h, new Color(Paper.r, Paper.g, Paper.b, 0.96f));
            RectOutline(x, y, w, h, 2f, Graphite);
            RectOutline(x + 5f, y + 5f, w - 10f, h - 10f, 1f, Graphite);
            _occupied.Add(new Rect(x - 4f, y - 4f, w + 8f, h + 8f));
            ClearTextsUnder(texts, new Rect(x, y, w, h));
            texts.Add(new TextDraw { Text = title, Font = TitleFont, Size = 26, X = x + 16f, Y = y + h - 38f, Color = Graphite, Align = 0f });
            for (int i = 0; i < lines.Count; i++)
                texts.Add(new TextDraw { Text = lines[i], Font = LabelFont, Size = 19, X = x + 18f, Y = y + h - 66f - i * 24f, Color = Graphite, Align = 0f });
        }

        // ------------------------------------------------------------------ text

        /// <summary>
        /// Letters each name at the first of a few spots round its point (right, left, above, below) that stays inside
        /// the frame and clear of marks, the furniture and names already lettered; a name with no such spot is left off.
        /// </summary>
        private static void PlaceLabels(List<TextDraw> texts)
        {
            var frame = new Rect(Margin + 4f, Margin + 4f, _w - 2f * Margin - 8f, _h - 2f * Margin - 8f);
            // The last day name lettered: one left off keeps no other away.
            Vector2? lastDay = null;
            // Island names first: day names take what space is left.
            foreach (var l in _labels.OrderBy(x => x.IsTrack ? 1 : 0))
            {
                if (!frame.Contains(l.Anchor))
                    continue;
                if (l.IsTrack && lastDay.HasValue && (l.Anchor - lastDay.Value).magnitude <= l.Spacing)
                    continue;
                var boxes = new List<Rect> { l.Box };
                if (l.Alternates != null)
                    boxes.AddRange(l.Alternates);
                foreach (var candidate in boxes)
                    if (TryPlace(l, candidate, frame, texts))
                    {
                        if (l.IsTrack) lastDay = l.Anchor;
                        break;
                    }
            }
        }

        private static bool TryPlace(Label l, Rect b, Rect frame, List<TextDraw> texts)
        {
            {
                float w = Measure(LabelFont, l.Text, l.Size), h = l.Size * 0.95f;
                // Text rects by their bottom-left: beside the feature (right, left, above, below, then the corners).
                // A big island is lettered across its land, as charts do.
                bool across = b.width > w + 16f && b.height > h + 16f;
                Vector2[] spots =
                {
                    across ? new Vector2(b.center.x - w * 0.5f, b.center.y - h * 0.5f) : new Vector2(b.xMax + 4f, b.center.y - h * 0.5f),
                    new Vector2(b.xMax + 4f, b.center.y - h * 0.5f),
                    new Vector2(b.xMin - 4f - w, b.center.y - h * 0.5f),
                    new Vector2(b.center.x - w * 0.5f, b.yMax + 3f),
                    new Vector2(b.center.x - w * 0.5f, b.yMin - 3f - h),
                    new Vector2(b.xMax + 2f, b.yMax),
                    new Vector2(b.xMax + 2f, b.yMin - h),
                    new Vector2(b.xMin - 2f - w, b.yMax),
                    new Vector2(b.xMin - 2f - w, b.yMin - h),
                };
                foreach (var spot in spots)
                {
                    var r = new Rect(spot.x, spot.y, w, h);
                    if (r.xMin < frame.xMin || r.xMax > frame.xMax || r.yMin < frame.yMin || r.yMax > frame.yMax)
                        continue;
                    bool clear = true;
                    for (int k = 0; k < _occupied.Count && clear; k++)
                        if ((k < l.OwnStart || k >= l.OwnEnd) && _occupied[k].Overlaps(r))
                            clear = false;
                    if (l.IsTrack)
                        foreach (var t in _trackOccupied)
                            if (t.Overlaps(r)) { clear = false; break; }
                    if (!clear)
                        continue;
                    _occupied.Add(new Rect(r.x - 3f, r.y - 2f, r.width + 6f, r.height + 4f));
                    texts.Add(new TextDraw { Text = l.Text, Font = LabelFont, Size = l.Size, X = r.x, Y = r.y + l.Size * 0.22f, Color = l.Color, Align = 0f });
                    return true;
                }
            }
            return false;
        }

        internal static float Measure(Font font, string text, int size)
        {
            font.RequestCharactersInTexture(text, size, FontStyle.Normal);
            float width = 0f;
            foreach (char ch in text)
                if (font.GetCharacterInfo(ch, out var info, size, FontStyle.Normal))
                    width += info.advance;
            return width;
        }

        internal static void DrawTexts(List<TextDraw> texts)
        {
            if (texts.Count == 0)
                return;
            // Request every glyph first: a request can rebuild the font texture and move earlier glyphs.
            foreach (var t in texts)
                t.Font.RequestCharactersInTexture(t.Text, t.Size, FontStyle.Normal);
            foreach (var group in texts.GroupBy(t => t.Font))
            {
                var font = group.Key;
                if (!font.material)
                    continue;
                font.material.SetPass(0);
                GL.Begin(GL.QUADS);
                foreach (var t in group)
                    Glyphs(t);
                GL.End();
            }
            LineMaterial.SetPass(0);
        }

        private static void Glyphs(TextDraw t)
        {
            float width = 0f;
            foreach (char ch in t.Text)
                if (t.Font.GetCharacterInfo(ch, out var info, t.Size, FontStyle.Normal))
                    width += info.advance;
            float x = t.X - width * t.Align;
            GL.Color(t.Color);
            foreach (char ch in t.Text)
            {
                if (!t.Font.GetCharacterInfo(ch, out var ci, t.Size, FontStyle.Normal))
                    continue;
                float x0 = x + ci.minX, x1 = x + ci.maxX, y0 = t.Y + ci.minY, y1 = t.Y + ci.maxY;
                GL.TexCoord(ci.uvBottomLeft); GL.Vertex3(x0, y0, 0f);
                GL.TexCoord(ci.uvTopLeft); GL.Vertex3(x0, y1, 0f);
                GL.TexCoord(ci.uvTopRight); GL.Vertex3(x1, y1, 0f);
                GL.TexCoord(ci.uvBottomRight); GL.Vertex3(x1, y0, 0f);
                x += ci.advance;
            }
        }

        // ------------------------------------------------------------------ primitives (pixels, y up)

        internal static void Rect(float x, float y, float w, float h, Color c)
        {
            GL.Begin(GL.QUADS);
            GL.Color(c);
            GL.Vertex3(x, y, 0f); GL.Vertex3(x, y + h, 0f); GL.Vertex3(x + w, y + h, 0f); GL.Vertex3(x + w, y, 0f);
            GL.End();
        }

        internal static void RectOutline(float x, float y, float w, float h, float t, Color c)
        {
            Rect(x, y, w, t, c);
            Rect(x, y + h - t, w, t, c);
            Rect(x, y + t, t, h - 2 * t, c);
            Rect(x + w - t, y + t, t, h - 2 * t, c);
        }

        internal static void Line(Vector2 a, Vector2 b, float width, Color c)
        {
            Vector2 d = b - a;
            if (d.sqrMagnitude < 1e-6f)
                return;
            Vector2 n = new Vector2(-d.y, d.x).normalized * (width * 0.5f);
            GL.Begin(GL.QUADS);
            GL.Color(c);
            GL.Vertex3(a.x + n.x, a.y + n.y, 0f); GL.Vertex3(b.x + n.x, b.y + n.y, 0f);
            GL.Vertex3(b.x - n.x, b.y - n.y, 0f); GL.Vertex3(a.x - n.x, a.y - n.y, 0f);
            GL.End();
        }

        internal static void DashedLine(Vector2 a, Vector2 b, float width, Color c, float dash, float gap)
        {
            float length = (b - a).magnitude;
            if (length < 1e-3f)
                return;
            Vector2 dir = (b - a) / length;
            for (float s = 0f; s < length; s += dash + gap)
                Line(a + dir * s, a + dir * Mathf.Min(length, s + dash), width, c);
        }

        internal static void Polyline(Vector2[] pts, bool closed, float width, Color c)
        {
            int n = pts.Length;
            for (int i = 0; i < (closed ? n : n - 1); i++)
                Line(pts[i], pts[(i + 1) % n], width, c);
            // Round the joins a little.
            if (width > 2.5f)
            {
                GL.Begin(GL.TRIANGLES);
                foreach (var p in pts)
                    FanUnclosed(p, width * 0.5f, c, 8);
                GL.End();
            }
        }

        internal static void Circle(Vector2 c, float r, float width, Color col)
        {
            const int segments = 28;
            Vector2 prev = c + new Vector2(r, 0f);
            for (int i = 1; i <= segments; i++)
            {
                float a = i * Mathf.PI * 2f / segments;
                Vector2 p = c + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r;
                Line(prev, p, width, col);
                prev = p;
            }
        }

        /// <summary>A filled disc as triangles (inside an open GL.TRIANGLES block).</summary>
        internal static void FanUnclosed(Vector2 c, float r, Color col, int segments)
        {
            GL.Color(col);
            for (int i = 0; i < segments; i++)
            {
                float a0 = i * Mathf.PI * 2f / segments, a1 = (i + 1) * Mathf.PI * 2f / segments;
                GL.Vertex3(c.x, c.y, 0f);
                GL.Vertex3(c.x + Mathf.Cos(a0) * r, c.y + Mathf.Sin(a0) * r, 0f);
                GL.Vertex3(c.x + Mathf.Cos(a1) * r, c.y + Mathf.Sin(a1) * r, 0f);
            }
        }

        /// <summary>Fills a simple polygon (any winding, concave allowed) by ear clipping.</summary>
        internal static void FillPolygon(Vector2[] pts, Color c)
        {
            var tris = Triangulate(pts);
            if (tris.Count == 0)
                return;
            GL.Begin(GL.TRIANGLES);
            GL.Color(c);
            foreach (int i in tris)
                GL.Vertex3(pts[i].x, pts[i].y, 0f);
            GL.End();
        }

        internal static List<int> Triangulate(Vector2[] pts)
        {
            var result = new List<int>();
            int n = pts.Length;
            if (n < 3)
                return result;
            var idx = new List<int>(n);
            float area = 0f;
            for (int i = 0; i < n; i++)
            {
                var a = pts[i]; var b = pts[(i + 1) % n];
                area += a.x * b.y - b.x * a.y;
            }
            // Counter-clockwise order.
            if (area > 0f) for (int i = 0; i < n; i++) idx.Add(i);
            else for (int i = n - 1; i >= 0; i--) idx.Add(i);

            int guard = n * n;
            while (idx.Count > 3 && guard-- > 0)
            {
                bool clipped = false;
                for (int i = 0; i < idx.Count; i++)
                {
                    int i0 = idx[(i + idx.Count - 1) % idx.Count], i1 = idx[i], i2 = idx[(i + 1) % idx.Count];
                    Vector2 a = pts[i0], b = pts[i1], c = pts[i2];
                    if (Cross(b - a, c - b) <= 0f)
                        continue; // reflex
                    bool inside = false;
                    for (int j = 0; j < idx.Count && !inside; j++)
                    {
                        int k = idx[j];
                        if (k == i0 || k == i1 || k == i2) continue;
                        inside = PointInTriangle(pts[k], a, b, c);
                    }
                    if (inside)
                        continue;
                    result.Add(i0); result.Add(i1); result.Add(i2);
                    idx.RemoveAt(i);
                    clipped = true;
                    break;
                }
                if (!clipped)
                    break; // degenerate: give up on the rest
            }
            if (idx.Count == 3)
            {
                result.Add(idx[0]); result.Add(idx[1]); result.Add(idx[2]);
            }
            return result;
        }

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = Cross(b - a, p - a), d2 = Cross(c - b, p - b), d3 = Cross(a - c, p - c);
            return d1 >= 0f && d2 >= 0f && d3 >= 0f;
        }
    }
}
