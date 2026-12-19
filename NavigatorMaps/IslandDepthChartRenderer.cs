using System;
using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using UnityEngine;
using R = SailwindVirtualCrew.NavigatorMapRenderer;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Draws a Single Island Depth Chart (docs/NavigatorMaps.md 12.5) in the navigator's house style, on the paper that
    /// <see cref="NavigatorMapRenderer"/> lays and inside the frame it rules. The water takes a sea-green wash in 2 m
    /// bands, light in the shallows and deepening to 10 m and beyond; light red, hatched, where this vessel touches bottom
    /// in an ordinary wave trough, ochre where the worst trough would ground her; tan land with an inked coast at the
    /// chosen tide; faint 25 m land contours and 2 m bottom lines (10 m dashed); the town; port trader, shipyard and tavern
    /// marks; the summit. The cartouche, the key (the hull to scale and the two hazard swatches) and the rose with its
    /// scale of miles sit in the emptiest corners.
    /// </summary>
    internal static class IslandDepthChartRenderer
    {
        // Colours as the face shows them (sRGB); the raster and ink are stored linear, which the face lifts back.
        private static readonly Color32 SeaShown = new Color32(110, 165, 180, 255);
        private static readonly Color32 RedShown = new Color32(196, 92, 70, 255);
        private static readonly Color32 OchreShown = new Color32(232, 190, 40, 255);
        private static readonly Color32 OchreHatchShown = new Color32(176, 128, 20, 255);
        private static readonly Color32 QuayShown = new Color32(178, 160, 128, 255);
        private static readonly Color32 BuildingShown = new Color32(112, 92, 70, 255);
        /// <summary>Wash strength by 2 m band (0-2 m … 8-10 m, then deeper): each a clear step darker, all light.</summary>
        private static readonly float[] BandAlpha = { 0.05f, 0.14f, 0.23f, 0.32f, 0.40f, 0.44f };
        private const float LandAlpha = 0.92f, OchreAlpha = 0.50f, RedAlpha = 0.30f, HatchAlpha = 0.55f;
        /// <summary>How far a cavern's water is tinted towards the land over it.</summary>
        private const float CavernTint = 0.32f;
        private const float QuayAlpha = 0.90f, BuildingAlpha = 0.95f;

        private static readonly Color DepthLine = Shown(70, 105, 110, 0.6f);
        private static readonly Color ContourInk = new Color(R.Ink.r, R.Ink.g, R.Ink.b, 0.30f);

        /// <summary>A game mile in metres: 9000 m a degree, 140 miles a degree.</summary>
        private const float MileMetres = 9000f / NavigatorMapRules.MilesPerDegree;

        // Palette indices: water bands, then each band ochre, ochre under its hatch, red, red under its hatch; then land, quay,
        // building.
        private const int Bands = DepthChartRules.DeepBand + 1;
        private const int Ochre = Bands, OchreHatch = 2 * Bands, Red = 3 * Bands, RedHatch = 4 * Bands, LandIndex = 5 * Bands, QuayIndex = LandIndex + 1, BuildingIndex = LandIndex + 2;

        private const int MaxTexture = 2560;

        private static Material _textureMaterial;
        private static Texture2D _texture;
        private static string _textureKey;
        private static Color32[] _palette;
        /// <summary>Per texel of the raster: 1 land or town, 2 a hazard, 0 water; for placing the furniture.</summary>
        private static byte[] _busy;

        /// <summary>The cartouche's second line: the island, the tide and the wind.</summary>
        internal static string Subtitle(NavigatorMapSaveData map)
        {
            var survey = SurveyOf(map);
            bool tides = survey != null && SimpleTidesBridge.For(survey.Meta).On;
            return IslandName(map, survey) + ", " + DepthChartRules.TideLabel(map.settings.tide, tides) + ", " + DepthChartRules.WindLabel(map.settings.wind);
        }

        private static IslandSurvey SurveyOf(NavigatorMapSaveData map) =>
            map?.depth == null ? null : NavigatorMapService.Instance?.Survey(map.depth.islandKey);

        private static string IslandName(NavigatorMapSaveData map, IslandSurvey survey)
        {
            if (!string.IsNullOrEmpty(map.depth?.islandName)) return map.depth.islandName;
            if (!string.IsNullOrEmpty(survey?.Meta.name)) return survey.Meta.name;
            return "the island";
        }

        private static Color Shown(int r, int g, int b, float a)
        {
            var c = new Color(r / 255f, g / 255f, b / 255f, 1f).linear;
            c.a = a;
            return c;
        }

        /// <summary>Everything inside the frame: the caller has laid the paper and rules the border after.</summary>
        internal static void DrawBody(NavigatorMapSaveData map, float w, float h, int paperSeed, List<R.TextDraw> texts, int rasterWidth = 0)
        {
            float m = R.Margin;
            var frame = new Rect(m, m, w - 2f * m, h - 2f * m);
            var survey = SurveyOf(map);
            if (survey == null || survey.Nx < 2 || survey.Nz < 2)
            {
                texts.Add(new R.TextDraw { Text = "The soundings for this island are lost.", Font = R.LabelFont, Size = 26, X = w * 0.5f, Y = h * 0.5f, Color = R.Ink, Align = 0.5f });
                R.DrawCartouche(map, texts, null);
                return;
            }
            var meta = survey.Meta;
            // The tides as they are now, whatever was installed at the survey. The level is drawn in the survey's own
            // heights: an island since set lower has the sea that much higher up it.
            var tides = SimpleTidesBridge.For(meta);
            float tideLevel = DepthChartRules.Datum(map.settings.tide, tides.On, tides.Magnitude, tides.Offset);
            float datum = tideLevel + tides.GroundLowered;
            float draft = map.depth?.draft ?? 0f;
            float paperScale = h / 1024f;

            // The island's grid fills the frame, a little room inside it, north up, metres the same both ways.
            float x0 = survey.X0, z0 = survey.Z0, x1 = x0 + (survey.Nx - 1) * survey.Cell, z1 = z0 + (survey.Nz - 1) * survey.Cell;
            float ppm, ox, oy;
            var subject = map.depth;
            if (subject != null && subject.frameHeight > 0f)
            {
                // Framed by the Captain: that many metres top to bottom, about that point.
                ppm = frame.height / subject.frameHeight;
                ox = frame.center.x - (subject.frameX - x0) * ppm;
                oy = frame.center.y - (subject.frameZ - z0) * ppm;
            }
            else
            {
                ppm = Mathf.Min(frame.width / (x1 - x0), frame.height / (z1 - z0)) * DepthChartRules.FitRoom;
                ox = frame.xMin + (frame.width - (x1 - x0) * ppm) * 0.5f;
                oy = frame.yMin + (frame.height - (z1 - z0) * ppm) * 0.5f;
            }
            Func<float, float, Vector2> toPx = (x, z) => new Vector2(ox + (x - x0) * ppm, oy + (z - z0) * ppm);
            Func<float, float, Vector2> toWorld = (px, py) => new Vector2(x0 + (px - ox) / ppm, z0 + (py - oy) / ppm);

            // What the sea reaches at this tide: sunk ground it can't reach is drawn as land.
            // Caverns are drawn with their roofs off, where the vessel's masts clear them.
            var field = OpenWaterField(survey, datum, subject?.mastHeight ?? 0f, out var cavern);
            DrawRaster(survey, field, cavern, map, frame, datum, draft, paperScale, paperSeed, ppm, ox, oy, toWorld, rasterWidth);
            // The paper's darkened edges again, over the raster (its stains are soft ones of its own).
            for (int ring = 0; ring < 10; ring++)
                R.RectOutline(0f, 0f, w, h, 6f + ring * 5f, new Color(R.PaperDark.r, R.PaperDark.g, R.PaperDark.b, 0.045f));

            var smooth = Smoothed(survey, field);
            // The hill over a cavern has no contours: the chart shows what lies under it.
            var hills = cavern == null ? smooth : Smoothed(survey, HillsOver(survey, field));
            Func<int, bool> overCavern = null;
            if (cavern != null) overCavern = i => !float.IsNaN(survey.Roof[i]);
            Func<int, bool> unsounded = i => float.IsNaN(cavern != null && cavern[i] ? survey.Under[i] : survey.Heights[i]);
            // Only the grid cells inside the frame (a framed chart may show a small part of the island).
            var lo = toWorld(frame.xMin, frame.yMin);
            var hi = toWorld(frame.xMax, frame.yMax);
            var cells = new RectInt(
                Mathf.Clamp(Mathf.FloorToInt((lo.x - x0) / survey.Cell) - 1, 0, survey.Nx - 1),
                Mathf.Clamp(Mathf.FloorToInt((lo.y - z0) / survey.Cell) - 1, 0, survey.Nz - 1), 0, 0);
            cells.xMax = Mathf.Clamp(Mathf.CeilToInt((hi.x - x0) / survey.Cell) + 1, 0, survey.Nx - 1);
            cells.yMax = Mathf.Clamp(Mathf.CeilToInt((hi.y - z0) / survey.Cell) + 1, 0, survey.Nz - 1);
            using (var ink = new LineBatch())
            {
                float top = meta.summit != null && meta.summit.Length >= 3 ? meta.summit[2] : 0f;
                for (int level = 25; level <= top; level += 25)
                    Contour(survey, hills, cells, level, overCavern, ink, toPx, level % 100 == 0 ? 1.6f : 1f, ContourInk, false);
                float[] depths = { 10f, 8f, 6f, 4f, 2f };
                float[] widths = { 1.3f, 1.1f, 1.1f, 1.2f, 1.4f };
                for (int i = 0; i < depths.Length; i++)
                    Contour(survey, smooth, cells, datum - depths[i], unsounded, ink, toPx, widths[i], DepthLine, depths[i] >= 10f);
                Contour(survey, smooth, cells, datum, null, ink, toPx, 2f, R.Ink, false);
                // A cavern's mouth: the edge of the rock overhead, across the water.
                if (cavern != null)
                {
                    var roofed = new float[cavern.Length];
                    for (int i = 0; i < roofed.Length; i++) roofed[i] = cavern[i] ? 1f : 0f;
                    Contour(survey, Smoothed(survey, roofed), cells, 0.5f, i => smooth[i] >= datum, ink, toPx, 2f, R.Ink, true);
                }
            }

            // Marks off a framed chart are left out (their lettering would land on the margin).
            var inside = new Rect(frame.xMin + 16f, frame.yMin + 16f, frame.width - 32f, frame.height - 32f);
            DrawSummit(survey, cavern, datum, toPx, inside, texts);
            DrawIcon(survey, "port_trader", "P", toPx, inside, texts);
            DrawIcon(survey, "shipyard_npc", "S", toPx, inside, texts);
            DrawIcon(survey, "tavern", "T", toPx, inside, texts);

            DrawFurniture(map, survey, cavern != null, frame, w, h, tides.On, tideLevel, draft, ppm, texts);
        }

        // ------------------------------------------------------------------ raster

        /// <summary>
        /// Soft stains over the whole raster, as a brightness factor per texel: blotches a little darker (most) or
        /// lighter, fading out from their centres, worked out coarse and smoothed up.
        /// </summary>
        private static float[] Stains(int tw, int th, float sheetPerTexel, float paperScale, int seed)
        {
            const int step = 8;
            int cw = tw / step + 2, ch = th / step + 2;
            var coarse = new float[cw * ch];
            var rng = new System.Random(seed * 7919 + 17);
            int count = Mathf.RoundToInt(70f * paperScale * paperScale);
            for (int k = 0; k < count; k++)
            {
                float cx = (float)rng.NextDouble() * cw, cy = (float)rng.NextDouble() * ch;
                float r = (20f + (float)rng.NextDouble() * 110f * paperScale) / sheetPerTexel / step;
                float amount = rng.NextDouble() < 0.7 ? -0.035f : 0.03f;
                int x0 = Mathf.Max(0, Mathf.FloorToInt(cx - r)), x1 = Mathf.Min(cw - 1, Mathf.CeilToInt(cx + r));
                int y0 = Mathf.Max(0, Mathf.FloorToInt(cy - r)), y1 = Mathf.Min(ch - 1, Mathf.CeilToInt(cy + r));
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        float d = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) / r;
                        if (d >= 1f) continue;
                        float fall = 1f - d * d;
                        coarse[y * cw + x] += amount * fall * fall;
                    }
            }
            var field = new float[tw * th];
            for (int py = 0; py < th; py++)
            {
                float fy = (float)py / step;
                int y = Mathf.Min((int)fy, ch - 2);
                float ty = fy - y;
                for (int px = 0; px < tw; px++)
                {
                    float fx = (float)px / step;
                    int x = Mathf.Min((int)fx, cw - 2);
                    float tx = fx - x;
                    float a = coarse[y * cw + x], b = coarse[y * cw + x + 1], c = coarse[(y + 1) * cw + x], d = coarse[(y + 1) * cw + x + 1];
                    field[py * tw + px] = 1f + (a * (1 - tx) + b * tx) * (1 - ty) + (c * (1 - tx) + d * tx) * ty;
                }
            }
            return field;
        }

        private static Color32 Stained(Color32 c, float f) =>
            new Color32((byte)Mathf.Min(255f, c.r * f), (byte)Mathf.Min(255f, c.g * f), (byte)Mathf.Min(255f, c.b * f), 255);

        private static void DrawRaster(IslandSurvey s, float[] field, bool[] cavern, NavigatorMapSaveData map, Rect frame, float datum, float draft, float paperScale, int paperSeed,
            float ppm, float ox, float oy, Func<float, float, Vector2> toWorld, int rasterWidth)
        {
            int tw = Mathf.Clamp(Mathf.RoundToInt(frame.width), 2, rasterWidth > 0 ? Mathf.Min(rasterWidth, MaxTexture) : MaxTexture);
            int th = Mathf.Clamp(Mathf.RoundToInt(frame.height * tw / frame.width), 2, MaxTexture);
            // The same chart drawn again (a redraw's progress, a face refreshed): the raster is as it was.
            string key = map.instanceId + "|" + paperSeed + "|" + s.GetHashCode() + "|" + datum + "|" + draft + "|" + (map.depth?.mastHeight ?? 0f) + "|" + map.settings.wind + "|" + tw + "x" + th + "|" + ppm + "," + ox + "," + oy;
            if (_texture && key == _textureKey)
            {
                Blit(frame);
                return;
            }
            _textureKey = key;
            if (!_texture || _texture.width != tw || _texture.height != th)
            {
                if (_texture) UnityEngine.Object.Destroy(_texture);
                // Linear: the colours reach the face as the GL colours do.
                _texture = new Texture2D(tw, th, TextureFormat.RGBA32, false, true) { name = "VC_DepthChart", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            }
            var palette = Palette();
            var pixels = new Color32[tw * th];
            _busy = new byte[tw * th];
            float sheetPerTexel = frame.width / tw;
            var stains = Stains(tw, th, sheetPerTexel, paperScale, paperSeed);
            // The old chartmaker's hatch over the red, so it reads even in a dim cabin.
            float hatchPeriod = 9f * Mathf.Max(1f, paperScale * 0.75f);
            // At least a texel wide, or a coarse raster (the framing preview's) would break the hatch up.
            float hatchWidth = Mathf.Max(1.6f, sheetPerTexel);
            for (int py = 0; py < th; py++)
            {
                float sy = frame.yMin + (py + 0.5f) * sheetPerTexel;
                for (int px = 0; px < tw; px++)
                {
                    float sx = frame.xMin + (px + 0.5f) * sheetPerTexel;
                    var world = toWorld(sx, sy);
                    int i = py * tw + px;
                    byte town = s.TownAt(world.x, world.y);
                    int index;
                    bool roofed = false;
                    if (town == 2) { index = BuildingIndex; _busy[i] = 1; }
                    else if (town == 1) { index = QuayIndex; _busy[i] = 1; }
                    else
                    {
                        switch (DepthChartRules.Shade(Sample(s, field, world.x, world.y), datum, draft, map.settings.wind, out int band))
                        {
                            case DepthChartShade.Land: index = LandIndex; _busy[i] = 1; break;
                            case DepthChartShade.Aground:
                                float d = (sx - sy) % hatchPeriod;
                                if (d < 0f) d += hatchPeriod;
                                index = (d < hatchWidth ? RedHatch : Red) + band;
                                _busy[i] = 2;
                                break;
                            case DepthChartShade.LikelyAground:
                                // Its hatch runs square to the red's.
                                float e = (sx + sy) % hatchPeriod;
                                index = (e < hatchWidth ? OchreHatch : Ochre) + band;
                                _busy[i] = 2;
                                break;
                            default: index = band; break;
                        }
                        roofed = cavern != null && index != LandIndex && InCavern(s, cavern, world.x, world.y);
                    }
                    pixels[i] = Stained(roofed ? UnderRock(palette[index]) : palette[index], stains[i]);
                }
            }
            _texture.SetPixels32(pixels);
            _texture.Apply(false);
            Blit(frame);
        }

        /// <summary>Every colour the raster uses, mixed as the face shows them over the paper, then stored linear.</summary>
        private static Color32[] Palette()
        {
            if (_palette != null) return _palette;
            Color paper = R.Paper.gamma, land = R.Land.gamma;
            Color sea = SeaShown, red = RedShown, ochre = OchreShown, ochreHatch = OchreHatchShown;
            var p = new Color32[BuildingIndex + 1];
            for (int b = 0; b < Bands; b++)
            {
                var water = Color.Lerp(paper, sea, BandAlpha[b]);
                var reddened = Color.Lerp(water, red, RedAlpha);
                p[b] = Store(water);
                var yellowed = Color.Lerp(water, ochre, OchreAlpha);
                p[Ochre + b] = Store(yellowed);
                p[OchreHatch + b] = Store(Color.Lerp(yellowed, ochreHatch, HatchAlpha));
                p[Red + b] = Store(reddened);
                p[RedHatch + b] = Store(Color.Lerp(reddened, red, HatchAlpha));
            }
            p[LandIndex] = Store(Color.Lerp(paper, land, LandAlpha));
            p[QuayIndex] = Store(Color.Lerp(paper, QuayShown, QuayAlpha));
            p[BuildingIndex] = Store(Color.Lerp(paper, BuildingShown, BuildingAlpha));
            return _palette = p;
        }

        private static Color32 UnderRock(Color32 c) => Color32.Lerp(c, Palette()[LandIndex], CavernTint);

        // Is the water at a point a cavern's? Of the four grid points round it, cavern water outweighs open water (the rest
        // may be wall).
        private static bool InCavern(IslandSurvey s, bool[] cavern, float x, float z)
        {
            float fx = (x - s.X0) / s.Cell, fz = (z - s.Z0) / s.Cell;
            int ix = Mathf.FloorToInt(fx), iz = Mathf.FloorToInt(fz);
            if (ix < 0 || iz < 0 || ix + 1 >= s.Nx || iz + 1 >= s.Nz) return false;
            float covered = 0f, open = 0f;
            for (int k = 0; k < 4; k++)
            {
                int i = (iz + (k >> 1)) * s.Nx + ix + (k & 1);
                float weight = ((k & 1) == 0 ? ix + 1 - fx : fx - ix) * ((k >> 1) == 0 ? iz + 1 - fz : fz - iz);
                if (cavern[i]) covered += weight;
                else if (float.IsNaN(s.Heights[i]) || s.Heights[i] < 0f) open += weight;
            }
            return covered > open;
        }

        private static Color32 Store(Color shown)
        {
            var c = shown.linear;
            c.a = 1f;
            return c;
        }

        private static Color PaletteColour(int index)
        {
            Color c = Palette()[index];
            return c;
        }

        private static void Blit(Rect frame)
        {
            var mat = TextureMaterial;
            if (!mat)
                return;
            mat.mainTexture = _texture;
            mat.SetPass(0);
            GL.Begin(GL.QUADS);
            GL.Color(Color.white);
            GL.TexCoord2(0f, 0f); GL.Vertex3(frame.xMin, frame.yMin, 0f);
            GL.TexCoord2(0f, 1f); GL.Vertex3(frame.xMin, frame.yMax, 0f);
            GL.TexCoord2(1f, 1f); GL.Vertex3(frame.xMax, frame.yMax, 0f);
            GL.TexCoord2(1f, 0f); GL.Vertex3(frame.xMax, frame.yMin, 0f);
            GL.End();
            // Back to the ink.
            R.LineMaterial.SetPass(0);
        }

        private static Material TextureMaterial
        {
            get
            {
                if (_textureMaterial)
                    return _textureMaterial;
                foreach (string name in new[] { "Sprites/Default", "UI/Default", "Unlit/Texture" })
                {
                    var shader = Shader.Find(name);
                    if (shader == null) continue;
                    _textureMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, name = "VC_DepthChartRaster" };
                    break;
                }
                if (!_textureMaterial)
                    CrewDebugLog.Warn("NavigatorMaps", "No shader to draw the depth chart's raster.");
                return _textureMaterial;
            }
        }

        // ------------------------------------------------------------------ lines

        /// <summary>Line segments as quads in one GL block (thousands of contour pieces).</summary>
        private sealed class LineBatch : IDisposable
        {
            private Color _colour;
            public LineBatch() { GL.Begin(GL.QUADS); }

            public void Add(Vector2 a, Vector2 b, float width, Color c)
            {
                Vector2 d = b - a;
                if (d.sqrMagnitude < 1e-6f) return;
                if (c != _colour) { GL.Color(c); _colour = c; }
                Vector2 n = new Vector2(-d.y, d.x).normalized * (width * 0.5f);
                // A touch longer each way so the pieces of a contour meet without gaps.
                Vector2 e = d.normalized * (width * 0.35f);
                a -= e; b += e;
                GL.Vertex3(a.x + n.x, a.y + n.y, 0f); GL.Vertex3(b.x + n.x, b.y + n.y, 0f);
                GL.Vertex3(b.x - n.x, b.y - n.y, 0f); GL.Vertex3(a.x - n.x, a.y - n.y, 0f);
            }

            public void Dispose() { GL.End(); }
        }

        /// <summary>The height field (unknown as the floor) under a 3×3 box, edges as they are: contours without stair-steps.</summary>
        private static IslandSurvey _fieldSurvey;
        private static float _fieldDatum, _fieldMast;
        private static float[] _field;
        private static bool[] _fieldCavern;

        /// <summary>
        /// The survey's heights (unknown as the floor) with the roofs off its caverns and ground the sea can't reach at this
        /// datum raised to land; <paramref name="cavern"/> marks the cavern water the sea reaches, null when there's none.
        /// </summary>
        private static float[] OpenWaterField(IslandSurvey s, float datum, float mastHeight, out bool[] cavern)
        {
            if (_field == null || !ReferenceEquals(_fieldSurvey, s) || _fieldDatum != datum || _fieldMast != mastHeight)
            {
                var lifted = CoveredWater.LiftRoofs(s, datum, mastHeight, out _fieldCavern);
                _field = DepthChartRules.OpenWater(lifted, s.Nx, s.Nz, datum);
                if (_fieldCavern != null)
                {
                    bool any = false;
                    for (int i = 0; i < _fieldCavern.Length; i++)
                        any |= _fieldCavern[i] &= _field[i] < datum;
                    if (!any) _fieldCavern = null;
                }
                _fieldSurvey = s;
                _fieldDatum = datum;
                _fieldMast = mastHeight;
            }
            cavern = _fieldCavern;
            return _field;
        }

        // The ground seen from above again, where the field has a cavern's floor or its walls cut down.
        private static float[] HillsOver(IslandSurvey s, float[] field)
        {
            var hills = new float[field.Length];
            for (int i = 0; i < hills.Length; i++)
                hills[i] = float.IsNaN(s.Heights[i]) ? field[i] : Mathf.Max(field[i], s.Heights[i]);
            return hills;
        }

        /// <summary>Bilinear height from <paramref name="field"/> at island metres; outside the grid, the floor.</summary>
        private static float Sample(IslandSurvey s, float[] field, float x, float z)
        {
            float fx = (x - s.X0) / s.Cell, fz = (z - s.Z0) / s.Cell;
            if (fx < 0f || fz < 0f || fx > s.Nx - 1 || fz > s.Nz - 1) return s.Meta.seabed_floor;
            int ix = Math.Min((int)fx, s.Nx - 2), iz = Math.Min((int)fz, s.Nz - 2);
            float tx = fx - ix, tz = fz - iz;
            int i = iz * s.Nx + ix;
            float a = field[i], b = field[i + 1], c = field[i + s.Nx], d = field[i + s.Nx + 1];
            return (a * (1 - tx) + b * tx) * (1 - tz) + (c * (1 - tx) + d * tx) * tz;
        }

        private static float[] Smoothed(IslandSurvey s, float[] field)
        {
            int nx = s.Nx, nz = s.Nz;
            var raw = new float[nx * nz];
            for (int iz = 0; iz < nz; iz++)
                for (int ix = 0; ix < nx; ix++)
                    raw[iz * nx + ix] = field[iz * nx + ix];
            var rows = new float[nx * nz];
            for (int iz = 0; iz < nz; iz++)
                for (int ix = 0; ix < nx; ix++)
                {
                    int i = iz * nx + ix;
                    rows[i] = ix == 0 || ix == nx - 1 ? raw[i] : (raw[i - 1] + raw[i] + raw[i + 1]) / 3f;
                }
            var outField = new float[nx * nz];
            for (int iz = 0; iz < nz; iz++)
                for (int ix = 0; ix < nx; ix++)
                {
                    int i = iz * nx + ix;
                    bool edge = ix == 0 || ix == nx - 1 || iz == 0 || iz == nz - 1;
                    outField[i] = edge ? raw[i] : (rows[i - nx] + rows[i] + rows[i + nx]) / 3f;
                }
            return outField;
        }

        /// <summary>
        /// One level's contour by marching squares; squares with a corner <paramref name="skip"/> picks are left
        /// out (bottom lines don't wander into the unsounded deep). A dashed line drops the pieces on alternate squares of a
        /// checkerboard, which dashes it whichever way it runs.
        /// </summary>
        private static void Contour(IslandSurvey s, float[] field, RectInt cells, float level, Func<int, bool> skip, LineBatch ink, Func<float, float, Vector2> toPx,
            float width, Color colour, bool dashed)
        {
            int nx = s.Nx, nz = s.Nz;
            var pts = new Vector2[4];
            for (int iz = cells.yMin; iz + 1 < nz && iz < cells.yMax; iz++)
                for (int ix = cells.xMin; ix + 1 < nx && ix < cells.xMax; ix++)
                {
                    int i = iz * nx + ix;
                    float a = field[i] - level, b = field[i + 1] - level, c = field[i + nx + 1] - level, d = field[i + nx] - level;
                    int idx = (a > 0 ? 1 : 0) | (b > 0 ? 2 : 0) | (c > 0 ? 4 : 0) | (d > 0 ? 8 : 0);
                    if (idx == 0 || idx == 15) continue;
                    if (skip != null && (skip(i) || skip(i + 1) || skip(i + nx) || skip(i + nx + 1)))
                        continue;
                    int n = 0;
                    Cross(pts, ref n, a, b, ix, iz, ix + 1, iz, s, toPx);
                    Cross(pts, ref n, b, c, ix + 1, iz, ix + 1, iz + 1, s, toPx);
                    Cross(pts, ref n, c, d, ix + 1, iz + 1, ix, iz + 1, s, toPx);
                    Cross(pts, ref n, d, a, ix, iz + 1, ix, iz, s, toPx);
                    for (int k = 0; k + 1 < n; k += 2)
                    {
                        if (dashed)
                        {
                            var mid = (pts[k] + pts[k + 1]) * 0.5f;
                            if (((Mathf.FloorToInt(mid.x / 6f) + Mathf.FloorToInt(mid.y / 6f)) & 1) == 1) continue;
                        }
                        ink.Add(pts[k], pts[k + 1], width, colour);
                    }
                }
        }

        private static void Cross(Vector2[] pts, ref int n, float v1, float v2, int ix1, int iz1, int ix2, int iz2, IslandSurvey s, Func<float, float, Vector2> toPx)
        {
            if ((v1 > 0) == (v2 > 0) || n >= 4) return;
            float t = v1 / (v1 - v2);
            float x = s.X0 + (ix1 + (ix2 - ix1) * t) * s.Cell, z = s.Z0 + (iz1 + (iz2 - iz1) * t) * s.Cell;
            pts[n++] = toPx(x, z);
        }

        // ------------------------------------------------------------------ marks

        private static void DrawSummit(IslandSurvey s, bool[] cavern, float datum, Func<float, float, Vector2> toPx, Rect inside, List<R.TextDraw> texts)
        {
            var top = s.Meta.summit;
            if (top == null || top.Length < 3 || top[2] <= datum) return;
            // Over a cavern it would stand in the water.
            if (cavern != null && InCavern(s, cavern, top[0], top[1])) return;
            var p = toPx(top[0], top[1]);
            if (!inside.Contains(p)) return;
            GL.Begin(GL.TRIANGLES);
            GL.Color(R.Ink);
            GL.Vertex3(p.x, p.y + 9f, 0f); GL.Vertex3(p.x + 8f, p.y - 5f, 0f); GL.Vertex3(p.x - 8f, p.y - 5f, 0f);
            GL.End();
            texts.Add(new R.TextDraw { Text = (top[2] - datum).ToString("0"), Font = R.LabelFont, Size = 20, X = p.x + 13f, Y = p.y - 6f, Color = R.Ink, Align = 0f });
        }

        private static void DrawIcon(IslandSurvey s, string kind, string letter, Func<float, float, Vector2> toPx, Rect inside, List<R.TextDraw> texts)
        {
            if (!s.TryPoi(kind, out float x, out float z)) return;
            var p = toPx(x, z);
            if (!inside.Contains(p)) return;
            GL.Begin(GL.TRIANGLES);
            R.FanUnclosed(p, 13f, R.Paper, 24);
            GL.End();
            R.Circle(p, 13f, 2f, R.Ink);
            texts.Add(new R.TextDraw { Text = letter, Font = R.LabelFont, Size = 19, X = p.x, Y = p.y - 7f, Color = R.Ink, Align = 0.5f });
        }

        // ------------------------------------------------------------------ furniture

        /// <summary>
        /// The cartouche, the key and the rose with its scale, biggest first, each in the corner with the least land and
        /// danger under it.
        /// </summary>
        private static void DrawFurniture(NavigatorMapSaveData map, IslandSurvey survey, bool caverns, Rect frame, float w, float h, bool tides, float tideLevel, float draft, float ppm, List<R.TextDraw> texts)
        {
            var meta = survey.Meta;
            string name = IslandName(map, survey);
            string by = string.IsNullOrEmpty(map.drawnBy) ? "the Navigator" : map.drawnBy;
            int day = (int)Math.Floor(map.drawnHours / 24.0);
            string titleLine = name;
            string byLine = "Depths & dangers, chart by " + by;
            // The tide only with Simple Tides; without it the chart is at the one sea level there is, and says nothing.
            string tideLine = (tides ? TideWord(map.settings.tide) + " Tide " + tideLevel.ToString("+0.0;-0.0;0.0") + " m - " : "") + "Day " + day;
            float cartW = Mathf.Max(420f, Mathf.Max(R.Measure(R.TitleFont, titleLine, 36), Mathf.Max(R.Measure(R.LabelFont, byLine, 20), R.Measure(R.LabelFont, tideLine, 18))) + 36f);

            DepthChartRules.Troughs(map.settings.wind, out float typical, out float worst);
            string redLabel = "Grounding certain (under " + (draft + typical).ToString("0.0") + "m)";
            string ochreLabel = "Grounding likely (under " + (draft + worst).ToString("0.0") + "m)";
            string windLine = Capitalise(DepthChartRules.WindLabel(map.settings.wind)) + " - depth in 2m bands";
            float mast = map.depth?.mastHeight ?? 0f;
            string cavernLabel = !caverns ? null : mast > 0f ? "Under rock, clear of our masts (" + mast.ToString("0") + "m)" : "Under rock";
            float legendW = Mathf.Max(430f, Mathf.Max(Mathf.Max(R.Measure(R.LabelFont, redLabel, 18), Mathf.Max(R.Measure(R.LabelFont, ochreLabel, 18), caverns ? R.Measure(R.LabelFont, cavernLabel, 18) : 0f)) + 80f, Mathf.Max(R.Measure(R.LabelFont, windLine, 17) + 40f, HullRowWidth(map, ppm, draft) + 22f)));

            float inset = R.Margin + 14f;
            var sizes = new[] { new Vector2(cartW, 120f), new Vector2(legendW, caverns ? 172f : 142f), new Vector2(160f, 175f) };
            var used = new List<int>();
            var boxes = new Rect[3];
            for (int k = 0; k < 3; k++)
            {
                float bw = sizes[k].x, bh = sizes[k].y;
                // Top left, top right, bottom left, bottom right (y up).
                var corners = new[]
                {
                    new Rect(inset, h - inset - bh, bw, bh), new Rect(w - inset - bw, h - inset - bh, bw, bh),
                    new Rect(inset, inset, bw, bh), new Rect(w - inset - bw, inset, bw, bh),
                };
                int best = -1;
                float bestScore = float.MaxValue;
                for (int pass = 0; pass < 2 && best < 0; pass++)
                for (int c = 0; c < 4; c++)
                {
                    if (used.Contains(c)) continue;
                    // A corner whose box would run into one already placed (a narrow sheet), only when nothing else is left.
                    bool clashes = false;
                    for (int j = 0; j < k; j++)
                        clashes |= boxes[j].Overlaps(corners[c]);
                    if (clashes && pass == 0) continue;
                    float score = Busy(corners[c], frame);
                    if (score < bestScore) { bestScore = score; best = c; }
                }
                used.Add(best);
                boxes[k] = corners[best];
            }

            DrawCartouche(boxes[0], titleLine, byLine, tideLine, texts);
            DrawKey(map, boxes[1], ppm, draft, redLabel, ochreLabel, cavernLabel, windLine, texts);
            DrawRoseAndScale(boxes[2], ppm, texts);
        }

        private static string TideWord(DepthChartTide tide) => tide == DepthChartTide.Low ? "Low" : tide == DepthChartTide.Mid ? "Mid" : "High";

        private static string Capitalise(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

        /// <summary>How much of a box is land or town, with danger counted double; sampled from the raster's mask.</summary>
        private static float Busy(Rect box, Rect frame)
        {
            if (_busy == null || !_texture) return 0f;
            int tw = _texture.width, th = _texture.height;
            float perSheet = tw / frame.width;
            int c0 = Mathf.Clamp(Mathf.FloorToInt((box.xMin - frame.xMin) * perSheet), 0, tw), c1 = Mathf.Clamp(Mathf.CeilToInt((box.xMax - frame.xMin) * perSheet), 0, tw);
            int r0 = Mathf.Clamp(Mathf.FloorToInt((box.yMin - frame.yMin) * perSheet), 0, th), r1 = Mathf.Clamp(Mathf.CeilToInt((box.yMax - frame.yMin) * perSheet), 0, th);
            if (c1 <= c0 || r1 <= r0) return 1f;
            float sum = 0f;
            int count = 0;
            for (int r = r0; r < r1; r += 3)
                for (int c = c0; c < c1; c += 3)
                {
                    byte b = _busy[r * tw + c];
                    sum += b == 2 ? 2f : b;
                    count++;
                }
            return count == 0 ? 1f : sum / count;
        }

        private static void Panel(Rect box)
        {
            R.Rect(box.x, box.y, box.width, box.height, new Color(R.Paper.r, R.Paper.g, R.Paper.b, 0.94f));
            R.RectOutline(box.x, box.y, box.width, box.height, 2f, R.Ink);
        }

        /// <summary>The island's name in the title hand, then who drew it, then the tide and the day.</summary>
        private static void DrawCartouche(Rect box, string title, string by, string tide, List<R.TextDraw> texts)
        {
            Panel(box);
            float top = box.yMax;
            texts.Add(new R.TextDraw { Text = title, Font = R.TitleFont, Size = 36, X = box.x + 16f, Y = top - 46f, Color = R.Ink, Align = 0f });
            texts.Add(new R.TextDraw { Text = by, Font = R.LabelFont, Size = 20, X = box.x + 18f, Y = top - 78f, Color = R.Ink, Align = 0f });
            texts.Add(new R.TextDraw { Text = tide, Font = R.LabelFont, Size = 18, X = box.x + 18f, Y = top - 106f, Color = R.Graphite, Align = 0f });
        }

        /// <summary>
        /// The key's first row: the hull's outline bounds (boat metres) and the scale it's drawn at, always the chart's own
        /// so it can be laid against a channel, and its label. False when the chart has no outline.
        /// </summary>
        private static bool HullRow(NavigatorMapSaveData map, float ppm, float draft, out float[] bounds, out float hullScale, out string label)
        {
            var outline = map.depth?.hullOutline;
            string vessel = string.IsNullOrEmpty(map.depth?.vesselName) ? "Our vessel" : map.depth.vesselName;
            bounds = null;
            hullScale = ppm;
            if (outline == null || outline.Length < 6)
            {
                label = vessel + ", " + draft.ToString("0.0") + "m draft";
                return false;
            }
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            for (int i = 0; i + 1 < outline.Length; i += 2)
            {
                minX = Mathf.Min(minX, outline[i]); maxX = Mathf.Max(maxX, outline[i]);
                minZ = Mathf.Min(minZ, outline[i + 1]); maxZ = Mathf.Max(maxZ, outline[i + 1]);
            }
            float length = maxZ - minZ;
            hullScale = ppm;
            bounds = new[] { minX, maxX, minZ, maxZ };
            label = vessel + ", " + draft.ToString("0.0") + "m draft";
            return true;
        }

        /// <summary>The width the key's first row needs, from the panel's left edge.</summary>
        private static float HullRowWidth(NavigatorMapSaveData map, float ppm, float draft)
        {
            bool drawn = HullRow(map, ppm, draft, out var b, out float scale, out string label);
            return 18f + (drawn ? (b[3] - b[2]) * scale + 12f : 0f) + R.Measure(R.LabelFont, label, 18);
        }

        /// <summary>The vessel at the chart's scale with its draft, the two hazard swatches, and the wind allowed for.</summary>
        private static void DrawKey(NavigatorMapSaveData map, Rect box, float ppm, float draft, string redLabel, string ochreLabel, string cavernLabel, string windLine, List<R.TextDraw> texts)
        {
            Panel(box);
            float top = box.yMax;
            float hx = box.x + 18f, hy = top - 30f;
            if (HullRow(map, ppm, draft, out var b, out float hullScale, out string label))
            {
                var outline = map.depth.hullOutline;
                // Lying along the page, bow to the right, starboard down.
                var pts = new Vector2[outline.Length / 2];
                for (int i = 0; i < pts.Length; i++)
                    pts[i] = new Vector2(hx + (outline[2 * i + 1] - b[2]) * hullScale, hy - (outline[2 * i] - (b[0] + b[1]) * 0.5f) * hullScale);
                R.FillPolygon(pts, R.Ink);
                hx += (b[3] - b[2]) * hullScale + 12f;
            }
            texts.Add(new R.TextDraw { Text = label, Font = R.LabelFont, Size = 18, X = hx, Y = hy - 6f, Color = R.Ink, Align = 0f });

            Swatch(box, top - 58f, PaletteColour(Red), PaletteColour(RedHatch), false, redLabel, texts);
            Swatch(box, top - 88f, PaletteColour(Ochre + 1), PaletteColour(OchreHatch + 1), true, ochreLabel, texts);
            if (cavernLabel != null)
            {
                Color rock = UnderRock(Palette()[DepthChartRules.DeepBand]);
                Swatch(box, top - 118f, rock, rock, false, cavernLabel, texts);
            }
            texts.Add(new R.TextDraw { Text = windLine, Font = R.LabelFont, Size = 17, X = box.x + 18f, Y = top - (cavernLabel == null ? 124f : 154f), Color = R.Graphite, Align = 0f });
        }

        /// <summary>
        /// A swatch in the colours the chart uses (over the band each usually lies on), hatched as the chart is: the red's
        /// lines rising to the right, the ochre's (<paramref name="flipped"/>) square to them.
        /// </summary>
        private static void Swatch(Rect box, float baseline, Color colour, Color hatch, bool flipped, string label, List<R.TextDraw> texts)
        {
            float x = box.x + 18f, y = baseline - 4f, sw = 34f, sh = 18f;
            R.Rect(x, y, sw, sh, colour);
            // Diagonals u - v = k across the swatch (v up, or down when flipped), clipped to it.
            for (float k = -sh; k < sw; k += 7f)
            {
                float ax = Mathf.Max(0f, k), bx = Mathf.Min(sw, k + sh);
                if (bx <= ax) continue;
                float ay = ax - k, by = bx - k;
                if (flipped) { ay = sh - ay; by = sh - by; }
                R.Line(new Vector2(x + ax, y + ay), new Vector2(x + bx, y + by), 1.6f, hatch);
            }
            R.RectOutline(x, y, sw, sh, 1f, R.Ink);
            texts.Add(new R.TextDraw { Text = label, Font = R.LabelFont, Size = 18, X = box.x + 62f, Y = baseline, Color = R.Ink, Align = 0f });
        }

        /// <summary>
        /// The eight-point star with its red north, and under it a round scale of the game's miles, with no panel: each
        /// stroke and letter has a thin paper halo, so it reads over land or shading and takes little of the chart.
        /// </summary>
        private static void DrawRoseAndScale(Rect box, float ppm, List<R.TextDraw> texts)
        {
            var c = new Vector2(box.center.x, box.center.y + 8f);
            const float r = 52f, halo = 2.5f;
            var paper = R.Paper;
            Rose(c, r, halo, paper);
            Rose(c, r, 0f, null);
            HaloText(texts, new R.TextDraw { Text = "N", Font = R.TitleFont, Size = 24, X = c.x, Y = c.y + r + 9f, Color = R.Ink, Align = 0.5f });

            float[] options = { 20f, 10f, 5f, 2f, 1f, 0.5f, 0.25f, 0.1f };
            float miles = options[options.Length - 1];
            foreach (float o in options)
                if (o * MileMetres * ppm <= 150f) { miles = o; break; }
            float len = miles * MileMetres * ppm;
            float y = box.yMin + 12f;
            var start = new Vector2(c.x - len * 0.5f, y);
            for (int pass = 0; pass < 2; pass++)
            {
                float grow = pass == 0 ? 2f * halo : 0f;
                Color ink = pass == 0 ? paper : R.Ink;
                var e = new Vector2(pass == 0 ? halo : 0f, 0f);
                R.Line(start - e, start + new Vector2(len, 0f) + e, 3f + grow, ink);
                R.Line(start + new Vector2(0f, -7f - e.x), start + new Vector2(0f, 7f + e.x), 2f + grow, ink);
                R.Line(start + new Vector2(len, -7f - e.x), start + new Vector2(len, 7f + e.x), 2f + grow, ink);
                R.Line(new Vector2(c.x, y - 5f - e.x), new Vector2(c.x, y + 5f + e.x), 1.5f + grow, ink);
            }
            string label = miles == 0.5f ? "half a mile" : miles == 0.25f ? "quarter mile" : miles == 0.1f ? "tenth of a mile" : miles.ToString("0") + (miles == 1f ? " mile" : " miles");
            HaloText(texts, new R.TextDraw { Text = label, Font = R.LabelFont, Size = 19, X = c.x, Y = y + 14f, Color = R.Ink, Align = 0.5f });
        }

        /// <summary>
        /// The house rose (as <see cref="NavigatorMapRenderer.DrawCompassRose"/> draws it) grown by <paramref name="grow"/>
        /// px all round in one colour, for its halo; with no colour, the rose itself.
        /// </summary>
        private static void Rose(Vector2 c, float r, float grow, Color? colour)
        {
            if (colour == null)
            {
                R.DrawCompassRose(c, r, true, true, null);
                return;
            }
            var col = colour.Value;
            R.Circle(c, r * 0.62f, 1.5f + 2f * grow, col);
            R.Circle(c, r * 0.68f, 1f + 2f * grow, col);
            for (int i = 0; i < 8; i++)
            {
                float angle = i * 45f * Mathf.Deg2Rad;
                float len = (i % 2 == 0 ? r : r * 0.55f) + grow * 1.6f;
                var dir = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
                var side = new Vector2(-dir.y, dir.x) * ((i % 2 == 0 ? 7f : 5f) + grow);
                var back = -dir * grow;
                GL.Begin(GL.TRIANGLES);
                GL.Color(col);
                GL.Vertex3(c.x + dir.x * len, c.y + dir.y * len, 0f);
                GL.Vertex3(c.x + back.x + side.x, c.y + back.y + side.y, 0f);
                GL.Vertex3(c.x + back.x - side.x, c.y + back.y - side.y, 0f);
                GL.End();
            }
        }

        /// <summary>Letters with a thin paper halo: the same text in paper, nudged round it, then the text.</summary>
        private static void HaloText(List<R.TextDraw> texts, R.TextDraw t)
        {
            const float d = 2f;
            var halo = t;
            halo.Color = R.Paper;
            for (int k = 0; k < 8; k++)
            {
                float a = k * Mathf.PI / 4f;
                halo.X = t.X + Mathf.Cos(a) * d;
                halo.Y = t.Y + Mathf.Sin(a) * d;
                texts.Add(halo);
            }
            texts.Add(t);
        }
    }
}
