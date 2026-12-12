using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace SailwindVirtualCrew.Tests
{
    public class BlueprintGeometryTests
    {
        [Test]
        public void KeepTrianglesDropsTrianglesWithACornerOutsideAndRenumbers()
        {
            var vertices = new[]
            {
                new Vector3(100, 0, 0), new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 0, 1), new Vector3(1, 0, 1),
            };
            // The first triangle uses the far vertex 0; the other two stay.
            var indices = new[] { 0, 1, 2, 1, 2, 3, 2, 4, 3 };
            BlueprintGeometry.KeepTriangles(vertices, indices, v => v.x < 50f, v => v + Vector3.up,
                out var outVertices, out var outIndices);

            Assert.That(outIndices, Is.EqualTo(new[] { 0, 1, 2, 1, 3, 2 }));
            Assert.That(outVertices.Count, Is.EqualTo(4));
            Assert.That(outVertices[0], Is.EqualTo(new Vector3(0, 1, 0)));
            Assert.That(outVertices[3], Is.EqualTo(new Vector3(1, 1, 1)));
        }

        [Test]
        public void KeepTrianglesIgnoresBadIndices()
        {
            var vertices = new[] { Vector3.zero, Vector3.right, Vector3.forward };
            BlueprintGeometry.KeepTriangles(vertices, new[] { 0, 1, 7, 0, 1, 2, 0 }, v => true, null, out var v2, out var i2);
            Assert.That(i2, Is.EqualTo(new[] { 0, 1, 2 }));
            Assert.That(v2.Count, Is.EqualTo(3));
        }

        [Test]
        public void FlatVectorsAndMatrixAreCompactJson()
        {
            Assert.That(BlueprintGeometry.FlatVectors(new[] { new Vector3(1.23456f, -2f, 0f), new Vector3(0.5f, 0f, 3f) }),
                Is.EqualTo("[1.235,-2,0,0.5,0,3]"));
            Assert.That(BlueprintGeometry.Matrix(Matrix4x4.identity), Is.EqualTo("[1,0,0,0,0,1,0,0,0,0,1,0]"));
        }

        [Test]
        public void HashIsStableAndShort()
        {
            string a = BlueprintGeometry.Hash("W|deck|BoxCollider");
            Assert.That(a, Has.Length.EqualTo(12));
            Assert.That(BlueprintGeometry.Hash("W|deck|BoxCollider"), Is.EqualTo(a));
            Assert.That(BlueprintGeometry.Hash("W|deck|MeshCollider"), Is.Not.EqualTo(a));
        }

        [Test]
        public void BoxHasEightCornersAndTwelveTriangles()
        {
            BlueprintGeometry.Box(Vector3.zero, new Vector3(2, 2, 2), Matrix4x4.identity, out var vertices, out var indices);
            Assert.That(vertices.Count, Is.EqualTo(8));
            Assert.That(indices.Count, Is.EqualTo(36));
            Assert.That(vertices[7], Is.EqualTo(new Vector3(1, 1, 1)));
        }

        [Test]
        public void ObjGroupsNumberVerticesAcrossGroups()
        {
            var sb = new StringBuilder();
            int first = 1;
            var tri = new[] { Vector3.zero, Vector3.right, Vector3.forward };
            BlueprintGeometry.AppendObjGroup(sb, "a", tri, new[] { 0, 1, 2 }, ref first);
            BlueprintGeometry.AppendObjGroup(sb, "b", tri, new[] { 0, 1, 2 }, ref first);
            string obj = sb.ToString();
            Assert.That(first, Is.EqualTo(7));
            // x is mirrored and the winding swapped to match.
            StringAssert.Contains("v -1 0 0\n", obj);
            StringAssert.Contains("f 1 3 2\n", obj);
            StringAssert.Contains("f 4 6 5\n", obj);
        }
    }
}
