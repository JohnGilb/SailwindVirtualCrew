using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The plain-data parts of the vessel blueprint: trimming a triangle list to the vertices that matter, writing
    /// numbers compactly, the blueprint hash and the OBJ preview. No Unity objects, so the unit tests reach it.
    /// </summary>
    internal static class BlueprintGeometry
    {
        /// <summary>
        /// The triangles whose three corners all pass <paramref name="keep"/>, with the vertices they use renumbered
        /// from 0 (in first-use order) and mapped by <paramref name="map"/>.
        /// </summary>
        internal static void KeepTriangles(Vector3[] vertices, int[] indices, Func<Vector3, bool> keep, Func<Vector3, Vector3> map,
            out List<Vector3> outVertices, out List<int> outIndices)
        {
            outVertices = new List<Vector3>();
            outIndices = new List<int>();
            if (vertices == null || indices == null)
                return;

            var renumber = new Dictionary<int, int>();
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                int a = indices[t], b = indices[t + 1], c = indices[t + 2];
                if (a < 0 || b < 0 || c < 0 || a >= vertices.Length || b >= vertices.Length || c >= vertices.Length)
                    continue;
                if (!keep(vertices[a]) || !keep(vertices[b]) || !keep(vertices[c]))
                    continue;
                outIndices.Add(Renumber(a, vertices, map, renumber, outVertices));
                outIndices.Add(Renumber(b, vertices, map, renumber, outVertices));
                outIndices.Add(Renumber(c, vertices, map, renumber, outVertices));
            }
        }

        private static int Renumber(int index, Vector3[] vertices, Func<Vector3, Vector3> map, Dictionary<int, int> renumber, List<Vector3> outVertices)
        {
            if (renumber.TryGetValue(index, out int n))
                return n;
            n = outVertices.Count;
            outVertices.Add(map != null ? map(vertices[index]) : vertices[index]);
            renumber[index] = n;
            return n;
        }

        /// <summary>A JSON array of x,y,z triples, flattened, to millimetres.</summary>
        internal static string FlatVectors(IList<Vector3> vectors)
        {
            var sb = new StringBuilder(vectors.Count * 20 + 2).Append('[');
            for (int i = 0; i < vectors.Count; i++)
            {
                if (i > 0) sb.Append(',');
                AppendNum(sb, vectors[i].x).Append(',');
                AppendNum(sb, vectors[i].y).Append(',');
                AppendNum(sb, vectors[i].z);
            }
            return sb.Append(']').ToString();
        }

        internal static string Ints(IList<int> values)
        {
            var sb = new StringBuilder(values.Count * 5 + 2).Append('[');
            for (int i = 0; i < values.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(values[i].ToString(CultureInfo.InvariantCulture));
            }
            return sb.Append(']').ToString();
        }

        internal static string Vec(Vector3 v) => "[" + Num(v.x) + "," + Num(v.y) + "," + Num(v.z) + "]";

        internal static string Quat(Quaternion q) => "[" + Num(q.x, 4) + "," + Num(q.y, 4) + "," + Num(q.z, 4) + "," + Num(q.w, 4) + "]";

        /// <summary>A transform as the 12 numbers of a 3x4 matrix, row by row.</summary>
        internal static string Matrix(Matrix4x4 m)
        {
            var sb = new StringBuilder(96).Append('[');
            for (int row = 0; row < 3; row++)
                for (int col = 0; col < 4; col++)
                {
                    if (row + col > 0) sb.Append(',');
                    AppendNum(sb, m[row, col], col == 3 ? 3 : 4);
                }
            return sb.Append(']').ToString();
        }

        internal static string Num(double value, int decimals = 3)
        {
            var sb = new StringBuilder(12);
            AppendNum(sb, value, decimals);
            return sb.ToString();
        }

        private static StringBuilder AppendNum(StringBuilder sb, double value, int decimals = 3)
        {
            DiagJson.AppendNumber(sb, value, decimals);
            return sb;
        }

        /// <summary>A short hash of the blueprint's content, the same for the same boat whenever it is taken.</summary>
        internal static string Hash(string body)
        {
            using (var sha = SHA1.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(body ?? ""));
                var sb = new StringBuilder(12);
                for (int i = 0; i < 6; i++)
                    sb.Append(bytes[i].ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>One object group of an OBJ file. <paramref name="firstVertex"/> is the 1-based number of its first vertex.</summary>
        internal static void AppendObjGroup(StringBuilder sb, string name, IList<Vector3> vertices, IList<int> indices, ref int firstVertex)
        {
            sb.Append("o ").Append(name).Append('\n');
            foreach (var v in vertices)
                // OBJ is right-handed: mirror x so the preview isn't flipped left to right.
                sb.Append("v ").Append(Num(-v.x)).Append(' ').Append(Num(v.y)).Append(' ').Append(Num(v.z)).Append('\n');
            for (int i = 0; i + 2 < indices.Count; i += 3)
                // Mirroring reverses the winding; swap two corners to keep faces pointing out.
                sb.Append("f ").Append(indices[i] + firstVertex).Append(' ').Append(indices[i + 2] + firstVertex)
                  .Append(' ').Append(indices[i + 1] + firstVertex).Append('\n');
            firstVertex += vertices.Count;
        }

        /// <summary>The 8 corners and 12 triangles of a box, through <paramref name="toRoot"/>.</summary>
        internal static void Box(Vector3 center, Vector3 size, Matrix4x4 toRoot, out List<Vector3> vertices, out List<int> indices)
        {
            vertices = new List<Vector3>(8);
            Vector3 h = size * 0.5f;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? -h.x : h.x, (i & 2) == 0 ? -h.y : h.y, (i & 4) == 0 ? -h.z : h.z);
                vertices.Add(toRoot.MultiplyPoint3x4(center + corner));
            }
            indices = new List<int>
            {
                0, 2, 1, 1, 2, 3,   4, 5, 6, 5, 7, 6,   // -z, +z
                0, 1, 4, 1, 5, 4,   2, 6, 3, 3, 6, 7,   // -y, +y
                0, 4, 2, 2, 4, 6,   1, 3, 5, 3, 7, 5,   // -x, +x
            };
        }
    }
}
