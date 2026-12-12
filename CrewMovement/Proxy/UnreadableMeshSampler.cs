using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Rebuilds the walk colliders whose meshes are not CPU-readable (some modded boats: the Caelanor's hull and decks),
    /// which the NavMesh builder leaves out. Physics can still raycast them, so each is sampled on a grid from above and
    /// from the sides, and every hit becomes a small quad lying in the surface it hit. The quads keep the slope and stay
    /// as thin as the original, so decks above one another, stairs and bulkheads all bake as a readable mesh would.
    /// </summary>
    internal sealed class UnreadableMeshSampler
    {
        // The bake's own voxel size (a third of the agent radius). Coarser grids are quicker, but quads reach up to half
        // a cell past an edge: 0.25 m walls shut stairways, and 0.08 m moved work spots on the brig.
        private const float Step = 0.06f;
        private const int MaxCellsPerSweep = 150000;
        private const int MaxHitsPerRay = 24;
        private const float Margin = 0.5f;
        private const float Skin = 0.005f;
        // A sweep keeps surfaces facing it this squarely; steeper ones belong to another sweep (and a quad in a
        // surface nearly parallel to the ray would be stretched far past its cell).
        private const float MinFacing = 0.5f;

        private readonly Transform _root;
        private readonly List<Vector3> _vertices = new List<Vector3>();
        private readonly List<int> _triangles = new List<int>();

        internal int Rays { get; private set; }
        internal int Quads => _vertices.Count / 4;
        internal long ElapsedMilliseconds { get; private set; }

        internal UnreadableMeshSampler(Transform root)
        {
            _root = root;
        }

        internal void Sample(IEnumerable<MeshCollider> colliders)
        {
            var timer = Stopwatch.StartNew();
            foreach (var collider in colliders)
            {
                if (!collider)
                    continue;
                Sweep(collider, Vector3.down);
                Sweep(collider, Vector3.left);
                Sweep(collider, Vector3.right);
                Sweep(collider, Vector3.back);
                Sweep(collider, Vector3.forward);
            }
            ElapsedMilliseconds = timer.ElapsedMilliseconds;
        }

        /// <summary>The sampled surfaces in the proxy root's space, or null when nothing was hit. The caller destroys it.</summary>
        internal Mesh BuildMesh()
        {
            if (_triangles.Count == 0)
                return null;
            var mesh = new Mesh { name = "VC_SampledWalkSurfaces", indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(_vertices);
            mesh.SetTriangles(_triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        // Parallel rays along one axis over the collider's bounds. The proxy is axis-aligned, so world axes are boat axes.
        private void Sweep(MeshCollider collider, Vector3 direction)
        {
            float step = Step;
            int axis = direction.y != 0f ? 1 : direction.x != 0f ? 0 : 2;
            int u = (axis + 1) % 3, v = (axis + 2) % 3;
            Bounds b = collider.bounds;
            float sizeU = b.size[u], sizeV = b.size[v];
            float cells = Mathf.Max(1f, sizeU / step) * Mathf.Max(1f, sizeV / step);
            if (cells > MaxCellsPerSweep)
                step *= Mathf.Sqrt(cells / MaxCellsPerSweep);
            int nu = Mathf.Max(1, Mathf.CeilToInt(sizeU / step));
            int nv = Mathf.Max(1, Mathf.CeilToInt(sizeV / step));

            float sign = direction[axis];
            float start = (sign < 0f ? b.max[axis] : b.min[axis]) - sign * Margin;
            float length = b.size[axis] + Margin * 2f;
            for (int iu = 0; iu < nu; iu++)
            {
                for (int iv = 0; iv < nv; iv++)
                {
                    Vector3 origin = Vector3.zero;
                    origin[axis] = start;
                    origin[u] = b.min[u] + (iu + 0.5f) * sizeU / nu;
                    origin[v] = b.min[v] + (iv + 0.5f) * sizeV / nv;
                    float left = length;
                    for (int i = 0; i < MaxHitsPerRay && left > 0f; i++)
                    {
                        Rays++;
                        if (!collider.Raycast(new Ray(origin, direction), out var hit, left))
                            break;
                        if (Mathf.Abs(hit.normal[axis]) >= MinFacing)
                            AddQuad(hit.point, hit.normal, axis, u, v, sizeU / nu * 0.5f, sizeV / nv * 0.5f);
                        float advance = hit.distance + Skin;
                        origin += direction * advance;
                        left -= advance;
                    }
                }
            }
        }

        // The cell's square, laid onto the plane that was hit and wound to face the way the surface does.
        private void AddQuad(Vector3 point, Vector3 normal, int axis, int u, int v, float halfU, float halfV)
        {
            Vector3 alongU = Vector3.zero, alongV = Vector3.zero;
            alongU[u] = halfU;
            alongU[axis] = -normal[u] * halfU / normal[axis];
            alongV[v] = halfV;
            alongV[axis] = -normal[v] * halfV / normal[axis];

            int first = _vertices.Count;
            _vertices.Add(_root.InverseTransformPoint(point - alongU - alongV));
            _vertices.Add(_root.InverseTransformPoint(point + alongU - alongV));
            _vertices.Add(_root.InverseTransformPoint(point + alongU + alongV));
            _vertices.Add(_root.InverseTransformPoint(point - alongU + alongV));
            // Unity's front faces have Cross(b - a, c - a) along the normal.
            bool forward = Vector3.Dot(Vector3.Cross(alongU, alongV), normal) > 0f;
            _triangles.Add(first);
            _triangles.Add(first + (forward ? 1 : 2));
            _triangles.Add(first + (forward ? 2 : 1));
            _triangles.Add(first);
            _triangles.Add(first + (forward ? 2 : 3));
            _triangles.Add(first + (forward ? 3 : 2));
        }
    }
}
