using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew.UI
{
    /// <summary>Shapes and lines for the sail pictures, in the graphic's own units (y up).</summary>
    internal static class SailDrawing
    {
        internal static void Fill(VertexHelper vh, IList<Vector2> shape, Color32 colour)
        {
            int start = vh.currentVertCount;
            var centre = Vector2.zero;
            foreach (var p in shape) centre += p;
            vh.AddVert(centre / shape.Count, colour, Vector2.zero);
            foreach (var p in shape) vh.AddVert(p, colour, Vector2.zero);
            for (int i = 0; i < shape.Count; i++)
                vh.AddTriangle(start, start + 1 + i, start + 1 + (i + 1) % shape.Count);
        }

        internal static void Dot(VertexHelper vh, Vector2 at, float radius, Color32 colour)
        {
            var ring = new Vector2[10];
            for (int i = 0; i < ring.Length; i++)
            {
                float a = i * Mathf.PI * 2f / ring.Length;
                ring[i] = at + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius;
            }
            Fill(vh, ring, colour);
        }

        internal static void Line(VertexHelper vh, Vector2 a, Vector2 b, float width, Color32 colour) =>
            Stroke(vh, new[] { a, b }, width, colour, closed: false);

        /// <summary>A line through the points, each corner mitred, fading out over a pixel on both sides.</summary>
        internal static void Stroke(VertexHelper vh, IList<Vector2> points, float width, Color32 colour, bool closed)
        {
            int n = points.Count, start = vh.currentVertCount;
            if (n < 2)
                return;
            float half = Mathf.Max(0.5f, width / 2f - 0.5f);
            var clear = colour;
            clear.a = 0;
            for (int i = 0; i < n; i++)
            {
                var p = points[i];
                var before = i > 0 ? p - points[i - 1] : closed ? p - points[n - 1] : Vector2.zero;
                var after = i < n - 1 ? points[i + 1] - p : closed ? points[0] - p : Vector2.zero;
                before = before.normalized;
                after = after.normalized;
                if (before == Vector2.zero) before = after;
                if (after == Vector2.zero) after = before;
                var normal = new Vector2(-before.y - after.y, before.x + after.x).normalized;
                if (normal == Vector2.zero) normal = new Vector2(-before.y, before.x);
                // Longer at a corner, so the line keeps its width; not so long that a sharp one spikes.
                float mitre = 1f / Mathf.Max(0.5f, Vector2.Dot(normal, new Vector2(-before.y, before.x)));
                vh.AddVert(p + normal * (half + 1f) * mitre, clear, Vector2.zero);
                vh.AddVert(p + normal * half * mitre, colour, Vector2.zero);
                vh.AddVert(p - normal * half * mitre, colour, Vector2.zero);
                vh.AddVert(p - normal * (half + 1f) * mitre, clear, Vector2.zero);
            }
            for (int i = 0; i < (closed ? n : n - 1); i++)
            {
                int a = start + i * 4, b = start + (i + 1) % n * 4;
                for (int k = 0; k < 3; k++)
                {
                    vh.AddTriangle(a + k, a + k + 1, b + k + 1);
                    vh.AddTriangle(a + k, b + k + 1, b + k);
                }
            }
        }

        /// <summary>The same line, broken.</summary>
        internal static void Dashes(VertexHelper vh, IList<Vector2> points, float width, Color32 colour, bool closed = false)
        {
            const float dash = 4f, gap = 4f;
            float run = 0f;
            for (int i = 0; i < (closed ? points.Count : points.Count - 1); i++)
            {
                Vector2 a = points[i], b = points[(i + 1) % points.Count];
                float length = (b - a).magnitude, done = 0f;
                var along = length > 0.001f ? (b - a) / length : Vector2.zero;
                while (done < length)
                {
                    float phase = run % (dash + gap);
                    float step = Mathf.Min(length - done, Mathf.Max(0.01f, (phase < dash ? dash : dash + gap) - phase));
                    if (phase < dash && step > 0.3f)
                        Line(vh, a + along * done, a + along * (done + step), width, colour);
                    done += step;
                    run += step;
                }
            }
        }

        /// <summary>A bent line from one point to another.</summary>
        internal static List<Vector2> Curve(Vector2 from, Vector2 bend, Vector2 to)
        {
            const int segments = 12;
            var points = new List<Vector2>(segments + 1);
            for (int i = 0; i <= segments; i++)
            {
                float t = i / (float)segments, u = 1f - t;
                points.Add(u * u * from + 2f * u * t * bend + t * t * to);
            }
            return points;
        }

        // The few characters the pictures write, as strokes in a box 2 wide and 2 high (each pair is x, y).
        private static readonly Dictionary<char, float[][]> Glyphs = new Dictionary<char, float[][]>
        {
            { 'T', new[] { new[] { -1f, 1f, 1f, 1f }, new[] { 0f, 1f, 0f, -1f } } },
            { 'x', new[] { new[] { -1f, 1f, 1f, -1f }, new[] { -1f, -1f, 1f, 1f } } },
            { '2', new[] { new[] { -0.6f, 0.6f, 0f, 1f, 0.6f, 0.5f, -0.6f, -1f, 0.7f, -1f } } },
            { '3', new[] { new[] { -0.6f, 1f, 0.6f, 1f, 0f, 0.2f, 0.6f, -0.4f, 0f, -1f, -0.6f, -0.7f } } },
            { '4', new[] { new[] { 0.3f, -1f, 0.3f, 1f, -0.7f, -0.3f, 0.7f, -0.3f } } },
        };

        internal static void Glyph(VertexHelper vh, char c, Vector2 at, float height, Color32 colour)
        {
            if (!Glyphs.TryGetValue(c, out var strokes))
                return;
            foreach (var stroke in strokes)
            {
                var points = new List<Vector2>();
                for (int i = 0; i < stroke.Length; i += 2)
                    points.Add(at + new Vector2(stroke[i], stroke[i + 1]) * height / 2f);
                Stroke(vh, points, 1.8f, colour, closed: false);
            }
        }

        internal static void Block(VertexHelper vh, float x0, float y0, float x1, float y1, Color32 colour)
        {
            int k = vh.currentVertCount;
            vh.AddVert(new Vector3(x0, y0), colour, Vector2.zero);
            vh.AddVert(new Vector3(x0, y1), colour, Vector2.zero);
            vh.AddVert(new Vector3(x1, y1), colour, Vector2.zero);
            vh.AddVert(new Vector3(x1, y0), colour, Vector2.zero);
            vh.AddTriangle(k, k + 1, k + 2);
            vh.AddTriangle(k, k + 2, k + 3);
        }
    }
}
