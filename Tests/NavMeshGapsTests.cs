using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Patches of NavMesh with a narrow gap between them (a seam between planks) are found and joined.</summary>
    public class NavMeshGapsTests
    {
        private sealed class Mesh
        {
            private readonly List<float> _vertices = new List<float>();
            private readonly List<int> _triangles = new List<int>();

            // A level rectangle, two triangles with vertices of their own.
            public Mesh Quad(float x0, float z0, float x1, float z1, float y = 1f)
            {
                int n = _vertices.Count / 3;
                _vertices.AddRange(new[] { x0, y, z0, x1, y, z0, x1, y, z1, x0, y, z1 });
                _triangles.AddRange(new[] { n, n + 1, n + 2, n, n + 2, n + 3 });
                return this;
            }

            public float[] Vertices => _vertices.ToArray();
            public int[] Triangles => _triangles.ToArray();
            public int PatchCount => NavMeshGaps.Patches(Vertices, Triangles).Distinct().Count();
            public List<NavMeshGaps.Crossing> Crossings(Func<NavMeshGaps.Crossing, bool> isClear = null) =>
                NavMeshGaps.Choose(NavMeshGaps.Find(Vertices, Triangles), isClear ?? (_ => true));
        }

        [Test]
        public void SharedEdgeIsOnePatch()
        {
            var mesh = new Mesh().Quad(0, 0, 5, 5).Quad(5, 0, 10, 5);
            Assert.That(mesh.PatchCount, Is.EqualTo(1));
            Assert.That(mesh.Crossings(), Is.Empty);
        }

        [Test]
        public void TilesMeetingAlongPartOfAnEdgeAreOnePatch()
        {
            Assert.That(new Mesh().Quad(0, 0, 5, 5).Quad(5, 2, 10, 9, 1.2f).PatchCount, Is.EqualTo(1));
        }

        [Test]
        public void PatchesTouchingOnlyAtACornerAreApart()
        {
            Assert.That(new Mesh().Quad(0, 0, 5, 5).Quad(5, 5, 10, 10).PatchCount, Is.EqualTo(2));
        }

        [Test]
        public void NarrowGapIsCrossed()
        {
            var crossings = new Mesh().Quad(0, 0, 5, 1).Quad(5.9f, 0, 10, 1).Crossings();
            Assert.That(crossings, Has.Count.EqualTo(1));
            Assert.That(crossings[0].Width, Is.EqualTo(0.9f).Within(0.001));
            Assert.That(new[] { crossings[0].Ax, crossings[0].Bx }, Is.EquivalentTo(new[] { 5f, 5.9f }));
        }

        [Test]
        public void WideGapIsNot() => Assert.That(new Mesh().Quad(0, 0, 5, 1).Quad(6.3f, 0, 10, 1).Crossings(), Is.Empty);

        [Test]
        public void DropIsNot() => Assert.That(new Mesh().Quad(0, 0, 5, 1).Quad(5.9f, 0, 10, 1, 1.5f).Crossings(), Is.Empty);

        [Test]
        public void LongSeamHasSpacedCrossings()
        {
            var crossings = new Mesh().Quad(0, 0, 5, 9).Quad(5.9f, 0, 10, 9).Crossings();
            Assert.That(crossings.Count, Is.InRange(3, 5));
            var z = crossings.Select(c => c.Az).OrderBy(v => v).ToList();
            for (int i = 1; i < z.Count; i++)
                Assert.That(z[i] - z[i - 1], Is.GreaterThanOrEqualTo(2f));
        }

        [Test]
        public void BlockedStretchLeavesTheRestOfTheSeam()
        {
            var crossings = new Mesh().Quad(0, 0, 5, 9).Quad(5.9f, 0, 10, 9).Crossings(c => c.Az > 7f);
            Assert.That(crossings, Has.Count.EqualTo(1));
            Assert.That(crossings[0].Az, Is.GreaterThan(7f));
        }

        /// <summary>A real shore bake, dumped from the game ("v x y z", "t a b c", "L x y z" the landing): set NAVMESH_DUMP to its path.</summary>
        [Test, Explicit]
        public void RealShore()
        {
            string path = Environment.GetEnvironmentVariable("NAVMESH_DUMP");
            Assume.That(path, Is.Not.Null);
            var v = new List<float>();
            var t = new List<int>();
            float[] landing = null;
            foreach (var line in File.ReadLines(path))
            {
                var p = line.Split(' ');
                if (p[0] == "t")
                    t.AddRange(p.Skip(1).Select(int.Parse));
                else if (p[0] == "v")
                    v.AddRange(p.Skip(1).Select(s => float.Parse(s, CultureInfo.InvariantCulture)));
                else
                    landing = p.Skip(1).Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            }
            float[] vertices = v.ToArray();
            int[] triangles = t.ToArray();
            var patches = NavMeshGaps.Patches(vertices, triangles);
            var watch = Stopwatch.StartNew();
            var candidates = NavMeshGaps.Find(vertices, triangles);
            var crossings = NavMeshGaps.Choose(candidates, _ => true);
            TestContext.WriteLine(watch.ElapsedMilliseconds + " ms, " + candidates.Count + " candidates, " + crossings.Count + " crossings");

            var area = new Dictionary<int, double>();
            int home = -1;
            double best = double.MaxValue;
            for (int i = 0; i < patches.Length; i++)
            {
                double[] X(int k) => Enumerable.Range(0, 3).Select(a => (double)vertices[triangles[i * 3 + k] * 3 + a]).ToArray();
                double[] a0 = X(0), b0 = X(1), c0 = X(2);
                area.TryGetValue(patches[i], out double had);
                area[patches[i]] = had + Math.Abs((b0[0] - a0[0]) * (c0[2] - a0[2]) - (b0[2] - a0[2]) * (c0[0] - a0[0])) / 2;
                foreach (var q in new[] { a0, b0, c0 })
                {
                    double d = Math.Pow(q[0] - landing[0], 2) + Math.Pow(q[1] - landing[1], 2) + Math.Pow(q[2] - landing[2], 2);
                    if (d < best) { best = d; home = patches[i]; }
                }
            }
            TestContext.WriteLine(area.Count + " patches; largest " + string.Join(", ", area.OrderByDescending(a => a.Value).Take(8).Select(a => a.Key + ": " + a.Value.ToString("0") + " m2")));
            var reached = new HashSet<int> { home };
            while (crossings.Any(c => reached.Contains(c.PatchA) != reached.Contains(c.PatchB)))
                foreach (var c in crossings.Where(c => reached.Contains(c.PatchA) || reached.Contains(c.PatchB)))
                {
                    reached.Add(c.PatchA);
                    reached.Add(c.PatchB);
                }
            TestContext.WriteLine("landing patch " + home + " " + area[home].ToString("0") + " m2; with crossings " + reached.Sum(r => area[r]).ToString("0") + " m2");
            foreach (var c in crossings.Where(c => c.PatchA == home || c.PatchB == home))
                TestContext.WriteLine("  " + c.PatchA + "-" + c.PatchB + " width " + c.Width.ToString("0.00") + " at " + c.Ax.ToString("0.0") + ", " + c.Ay.ToString("0.0") + ", " + c.Az.ToString("0.0"));
            Assert.That(reached.Sum(r => area[r]), Is.GreaterThan(area[home] * 10));
        }
    }
}
