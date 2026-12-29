using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Draws a docking chart's sketch (docs/DockingChart.md) on the paper <see cref="NavigatorMapRenderer"/> has laid: the shore as
    /// a line, the way in or out in red with its tacks, the ship at the quay, the wind, north and a scale.
    /// </summary>
    internal static class DockingChartRenderer
    {
        private const float Margin = NavigatorMapRenderer.Margin;
        private static readonly Color Ink = NavigatorMapRenderer.Ink, Way = NavigatorMapRenderer.TrackInk;
        private static readonly Color Shade = new Color(0.62f, 0.50f, 0.33f, 0.45f);
        private static readonly Color Panel = new Color(NavigatorMapRenderer.Paper.r, NavigatorMapRenderer.Paper.g, NavigatorMapRenderer.Paper.b, 0.92f);

        /// <summary>The shore first, then the way, then the rest: <paramref name="reveal"/> of it (0..1).</summary>
        internal static void DrawBody(NavigatorMapSaveData map, float w, float h, float reveal, List<NavigatorMapRenderer.TextDraw> texts)
        {
            var sketch = map.docking;
            if (sketch?.route == null || sketch.route.Length < 4 || sketch.frameHeight <= 0f)
            {
                texts.Add(Text("Docking Chart", 44, w / 2f, h / 2f + 6f, 0.5f, title: true));
                texts.Add(Text("The next way in or out goes here.", 22, w / 2f, h / 2f - 34f, 0.5f));
                return;
            }
            float inner = h - 2f * Margin, perMetre = inner / sketch.frameHeight;
            Vector2 At(float x, float z) => new Vector2(w / 2f + (x - sketch.frameX) * perMetre, h / 2f + (z - sketch.frameZ) * perMetre);

            float shore = Mathf.Clamp01(reveal / 0.5f), way = Mathf.Clamp01((reveal - 0.5f) / 0.4f);
            var coast = sketch.coast ?? new List<float[]>();
            var lines = coast.Take(Mathf.CeilToInt(coast.Count * shore)).Select(c => Points(c, At)).ToList();
            // Shaded on the land's side (to the left), then the line itself.
            foreach (var line in lines)
                for (int i = 0; i + 1 < line.Length; i++)
                {
                    Vector2 along = (line[i + 1] - line[i]).normalized, inland = new Vector2(-along.y, along.x) * 5f;
                    NavigatorMapRenderer.Line(line[i] + inland, line[i + 1] + inland, 10f, Shade);
                }
            foreach (var line in lines) NavigatorMapRenderer.Polyline(line, false, 3f, Ink);
            if (way <= 0f) return;

            var route = Points(sketch.route, At);
            Hull(sketch, At, perMetre);
            DrawWay(route, way);
            for (int i = 0; sketch.tacks != null && i + 1 < sketch.tacks.Length; i += 2)
            {
                var tack = At(sketch.tacks[i], sketch.tacks[i + 1]);
                NavigatorMapRenderer.Circle(tack, 9f, 2.5f, Way);
                texts.Add(Text("tack", 19, tack.x + 14f, tack.y + 6f, 0f, Way));
            }
            if (reveal < 0.95f) return;

            // What is lettered goes where there is least of the way under it.
            var free = new List<Vector2> { new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0f), new Vector2(0f, 1f) };
            string title = (sketch.outward ? "Out of " : "In to ") + (string.IsNullOrEmpty(sketch.islandName) ? "harbour" : sketch.islandName);
            string by = "Sketched by " + (string.IsNullOrEmpty(map.drawnBy) ? "the First Officer" : map.drawnBy) + ", day " + (int)Math.Floor(map.drawnHours / 24.0)
                + ", " + ((int)map.drawnHours % 24).ToString("00") + ":" + ((int)(map.drawnHours * 60.0) % 60).ToString("00");
            float width = Mathf.Max(NavigatorMapRenderer.Measure(NavigatorMapRenderer.TitleFont, title, 32), NavigatorMapRenderer.Measure(NavigatorMapRenderer.LabelFont, by, 19)) + 32f;
            var box = Corner(free, route, w, h, width, 82f);
            NavigatorMapRenderer.Rect(box.x, box.y, box.width, box.height, Panel);
            NavigatorMapRenderer.RectOutline(box.x, box.y, box.width, box.height, 2f, Ink);
            texts.Add(Text(title, 32, box.x + 16f, box.y + 42f, 0f, title: true));
            texts.Add(Text(by, 19, box.x + 16f, box.y + 16f, 0f));

            box = Corner(free, route, w, h, 230f, 170f);
            NavigatorMapRenderer.DrawCompassRose(new Vector2(box.x + 60f, box.y + 105f), 44f, true, true, texts);
            Wind(sketch, new Vector2(box.x + 168f, box.y + 105f), texts);
            Scale(box, perMetre, texts);
        }

        private static Vector2[] Points(float[] line, Func<float, float, Vector2> at)
        {
            var points = new Vector2[line.Length / 2];
            for (int i = 0; i < points.Length; i++) points[i] = at(line[2 * i], line[2 * i + 1]);
            return points;
        }

        // Of the corners left, the one with least of the way in it; it is taken.
        private static Rect Corner(List<Vector2> free, Vector2[] route, float w, float h, float width, float height)
        {
            const float Off = Margin + 14f;
            Rect In(Vector2 c) => new Rect(c.x > 0f ? w - Off - width : Off, c.y > 0f ? h - Off - height : Off, width, height);
            var best = free.OrderBy(c => Under(route, In(c))).First();
            free.Remove(best);
            return In(best);
        }

        private static float Under(Vector2[] route, Rect box)
        {
            float under = 0f;
            for (int i = 0; i + 1 < route.Length; i++)
            {
                float length = (route[i + 1] - route[i]).magnitude;
                for (float s = 0f; s < length; s += 8f)
                    if (box.Contains(Vector2.Lerp(route[i], route[i + 1], s / length))) under += 8f;
            }
            return under;
        }

        private static void DrawWay(Vector2[] route, float share)
        {
            const float Dash = 16f, Gap = 7f, ArrowEvery = 130f;
            float total = 0f;
            for (int i = 0; i + 1 < route.Length; i++) total += (route[i + 1] - route[i]).magnitude;
            float end = total * share, at = 0f, arrow = Mathf.Min(ArrowEvery, total) * 0.5f;
            for (int i = 0; i + 1 < route.Length && at < end; i++)
            {
                Vector2 a = route[i], b = route[i + 1];
                float length = (b - a).magnitude;
                if (length < 0.01f) continue;
                Vector2 along = (b - a) / length;
                // Dashes run on round the corners.
                for (float s = 0f; s < length && at + s < end;)
                {
                    float phase = (at + s) % (Dash + Gap), left = Mathf.Min(length - s, end - at - s, (phase < Dash ? Dash : Dash + Gap) - phase);
                    if (phase < Dash) NavigatorMapRenderer.Line(a + along * s, a + along * (s + left), 4f, Way);
                    s += Mathf.Max(left, 0.05f);
                }
                for (; arrow <= at + length && arrow <= end; arrow += ArrowEvery) Arrow(a + along * (arrow - at + 9f), along, 18f, Way);
                at += length;
            }
            if (share >= 1f) Arrow(route[route.Length - 1], (route[route.Length - 1] - route[route.Length - 2]).normalized, 22f, Way);
        }

        private static void Arrow(Vector2 tip, Vector2 along, float length, Color colour)
        {
            Vector2 back = tip - along * length, side = new Vector2(-along.y, along.x) * length * 0.42f;
            GL.Begin(GL.TRIANGLES);
            GL.Color(colour);
            GL.Vertex3(tip.x, tip.y, 0f); GL.Vertex3(back.x + side.x, back.y + side.y, 0f); GL.Vertex3(back.x - side.x, back.y - side.y, 0f);
            GL.End();
        }

        private static void Hull(DockingSketch sketch, Func<float, float, Vector2> at, float perMetre)
        {
            float heading = sketch.shipHeading * Mathf.Deg2Rad;
            Vector2 ahead = new Vector2(Mathf.Sin(heading), Mathf.Cos(heading)), right = new Vector2(ahead.y, -ahead.x);
            // To scale, but never too small to see which way she lies.
            float scale = perMetre * Mathf.Max(1f, 34f / Mathf.Max(1f, (sketch.bow + sketch.stern) * perMetre));
            Vector2 middle = at(sketch.shipX, sketch.shipZ);
            Vector2 P(float along, float aside) => middle + (ahead * along + right * aside) * scale;
            float b = sketch.bow, s = sketch.stern, half = sketch.halfBeam;
            var hull = new[] { P(b, 0f), P(b * 0.45f, half), P(-s * 0.6f, half), P(-s, half * 0.6f), P(-s, -half * 0.6f), P(-s * 0.6f, -half), P(b * 0.45f, -half) };
            NavigatorMapRenderer.FillPolygon(hull, Panel);
            NavigatorMapRenderer.Polyline(hull, true, 2.5f, Ink);
        }

        private static void Wind(DockingSketch sketch, Vector2 centre, List<NavigatorMapRenderer.TextDraw> texts)
        {
            float from = sketch.windFrom * Mathf.Deg2Rad;
            Vector2 to = -new Vector2(Mathf.Sin(from), Mathf.Cos(from));
            NavigatorMapRenderer.Line(centre - to * 34f, centre + to * 20f, 3f, Ink);
            Arrow(centre + to * 36f, to, 20f, Ink);
            texts.Add(Text("wind", 19, centre.x, centre.y - 58f, 0.5f));
        }

        private static void Scale(Rect box, float perMetre, List<NavigatorMapRenderer.TextDraw> texts)
        {
            float metres = new[] { 10f, 20f, 50f, 100f, 200f, 500f, 1000f }.LastOrDefault(m => m * perMetre <= 170f);
            if (metres <= 0f) return;
            float length = metres * perMetre;
            Vector2 a = new Vector2(box.x + (box.width - length) / 2f, box.y + 8f), b = a + new Vector2(length, 0f);
            NavigatorMapRenderer.Line(a, b, 3f, Ink);
            foreach (var end in new[] { a, b }) NavigatorMapRenderer.Line(end - new Vector2(0f, 6f), end + new Vector2(0f, 6f), 2f, Ink);
            texts.Add(Text(metres.ToString("0") + " m", 18, box.x + box.width / 2f, a.y + 9f, 0.5f));
        }

        private static NavigatorMapRenderer.TextDraw Text(string text, int size, float x, float y, float align, Color? colour = null, bool title = false) =>
            new NavigatorMapRenderer.TextDraw { Text = text, Font = title ? NavigatorMapRenderer.TitleFont : NavigatorMapRenderer.LabelFont, Size = size, X = x, Y = y, Align = align, Color = colour ?? Ink };
    }
}
