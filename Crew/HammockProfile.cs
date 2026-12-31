using System.Collections.Generic;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The sag of a hammock's cloth, read from its mesh: the top of the cloth along its centre line, from one end of
    /// the cloth to the other. The game's sleep view floats well above the cloth (on the built-in dhow hammock the
    /// view is about half a metre over the low point), so a sleeper placed from the view alone hovers in the air;
    /// this lets them lie in the cloth instead, centred along it and bent to its curve.
    /// Positions are kept in the hammock's local space, so the curve rides with the boat.
    /// </summary>
    internal sealed class HammockProfile
    {
        // A bin of vertices counts as cloth (not the ropes at the ends) when it is at least this share of the
        // widest bin across.
        private const float ClothWidthShare = 0.25f;
        // Vertices this close to the centre line, across the cloth, give the height of the cloth there.
        private const float CentreBand = 0.15f;
        private const float BinSize = 0.05f;

        private readonly Transform _mesh;
        private readonly Vector3 _centreLocal;
        private readonly Vector3 _alongLocal;
        private readonly Vector3 _upLocal;
        private readonly Vector3 _sideLocal;
        // Samples along the cloth: position along it, height of the top of the cloth, and arc length measured from
        // the cloth's middle (positive toward the head end).
        private readonly float[] _u, _h, _s;

        private HammockProfile(Transform mesh, Vector3 centreLocal, Vector3 alongLocal, Vector3 upLocal, float[] u, float[] h)
        {
            _mesh = mesh;
            _centreLocal = centreLocal;
            _alongLocal = alongLocal;
            _upLocal = upLocal;
            _sideLocal = Vector3.Cross(upLocal, alongLocal);
            _u = u;
            _h = h;
            _s = new float[u.Length];
            for (int i = 1; i < u.Length; i++)
                _s[i] = _s[i - 1] + new Vector2(u[i] - u[i - 1], h[i] - h[i - 1]).magnitude;
            float mid = _s[_s.Length - 1] * 0.5f;
            for (int i = 0; i < _s.Length; i++)
                _s[i] -= mid;
        }

        internal bool IsValid => _mesh;
        /// <summary>Arc length of the cloth from end to end.</summary>
        internal float Length => _s[_s.Length - 1] - _s[0];
        internal string MeshName => _mesh ? _mesh.name : "(gone)";

        /// <summary>
        /// The profile of the hammock that <paramref name="bed"/> belongs to, or null when the bed is not a hammock
        /// (or its mesh can't be read). <paramref name="headDirectionWorld"/> says which end the head goes.
        /// </summary>
        internal static HammockProfile TryBuild(Component bed, Vector3 boatUp, Vector3 headDirectionWorld)
        {
            if (!bed)
                return null;
            var filter = FindHammockMesh(bed);
            if (!filter)
                return null;

            Mesh mesh = filter.sharedMesh;
            Transform t = filter.transform;
            Vector3 upLocal = NearestAxis(t.InverseTransformDirection(boatUp), Vector3.zero);
            Vector3 alongLocal = NearestAxis(t.InverseTransformDirection(headDirectionWorld), upLocal);
            if (upLocal == Vector3.zero || alongLocal == Vector3.zero)
                return null;
            Vector3 sideLocal = Vector3.Cross(upLocal, alongLocal);

            Vector3[] vertices = mesh.vertices;
            if (vertices.Length < 16)
                return null;
            float sideCentre = Vector3.Dot(mesh.bounds.center, sideLocal);

            // Bin the vertices along the hammock: how wide the mesh is there, and the highest vertex near the
            // centre line (the top of the cloth).
            var bins = new SortedDictionary<int, Bin>();
            foreach (var v in vertices)
            {
                int key = Mathf.RoundToInt(Vector3.Dot(v, alongLocal) / BinSize);
                if (!bins.TryGetValue(key, out var bin))
                    bins[key] = bin = new Bin();
                float side = Vector3.Dot(v, sideLocal) - sideCentre;
                float up = Vector3.Dot(v, upLocal);
                bin.MinSide = Mathf.Min(bin.MinSide, side);
                bin.MaxSide = Mathf.Max(bin.MaxSide, side);
                if (Mathf.Abs(side) <= CentreBand)
                {
                    bin.Top = Mathf.Max(bin.Top, up);
                    bin.HasCentre = true;
                }
            }

            float widest = 0f;
            foreach (var bin in bins.Values)
                widest = Mathf.Max(widest, bin.MaxSide - bin.MinSide);
            if (widest < 0.2f)
                return null;

            var u = new List<float>();
            var h = new List<float>();
            foreach (var pair in bins)
            {
                var bin = pair.Value;
                if (!bin.HasCentre || bin.MaxSide - bin.MinSide < widest * ClothWidthShare)
                    continue;
                u.Add(pair.Key * BinSize);
                h.Add(bin.Top);
            }
            if (u.Count < 3 || u[u.Count - 1] - u[0] < 1.2f)
                return null;

            // A hammock sags: its middle is lower than its ends. Anything else (a cot, a bunk) is left alone.
            float lowest = float.MaxValue;
            foreach (float height in h)
                lowest = Mathf.Min(lowest, height);
            if (Mathf.Min(h[0], h[h.Count - 1]) - lowest < 0.1f)
                return null;

            Vector3 centreLocal = sideLocal * sideCentre;
            return new HammockProfile(t, centreLocal, alongLocal, upLocal, u.ToArray(), h.ToArray());
        }

        private sealed class Bin
        {
            internal float MinSide = float.MaxValue, MaxSide = float.MinValue, Top = float.MinValue;
            internal bool HasCentre;
        }

        // The hammock cloth among the bed's own renderers, or those of the item it belongs to. Skips the ropes,
        // hooks, the rolled-up bundle and the hanging hammock's collision proxy.
        private static MeshFilter FindHammockMesh(Component bed)
        {
            Transform searchRoot = bed.transform;
            var item = bed.GetComponentInParent<ShipItem>();
            if (item)
                searchRoot = item.transform;

            MeshFilter best = null;
            foreach (var filter in searchRoot.GetComponentsInChildren<MeshFilter>())
            {
                Mesh mesh = filter.sharedMesh;
                if (!mesh || !mesh.isReadable || !filter.gameObject.activeInHierarchy)
                    continue;
                string name = (filter.name + " " + mesh.name).ToLowerInvariant();
                if (!name.Contains("hammock") || name.Contains("proxy") || name.Contains("rope")
                    || name.Contains("hook") || name.Contains("bundle"))
                    continue;
                var renderer = filter.GetComponent<Renderer>();
                if (!renderer || !renderer.enabled)
                    continue;
                if (!best || mesh.vertexCount > best.sharedMesh.vertexCount)
                    best = filter;
            }
            return best;
        }

        // The signed local axis closest to the direction, ignoring the axis given.
        private static Vector3 NearestAxis(Vector3 direction, Vector3 exclude)
        {
            Vector3 best = Vector3.zero;
            float bestDot = 0.3f;
            foreach (var axis in new[] { Vector3.right, Vector3.up, Vector3.forward })
            {
                if (exclude != Vector3.zero && Mathf.Abs(Vector3.Dot(axis, exclude)) > 0.5f)
                    continue;
                float dot = Vector3.Dot(direction, axis);
                if (Mathf.Abs(dot) > bestDot)
                {
                    bestDot = Mathf.Abs(dot);
                    best = dot > 0f ? axis : -axis;
                }
            }
            return best;
        }

        /// <summary>
        /// A point <paramref name="above"/> metres off the top of the cloth (square to it) and <paramref name="side"/>
        /// metres across, at arc length <paramref name="s"/> from the cloth's middle (positive toward the head end).
        /// Past the ends of the cloth the curve carries straight on.
        /// </summary>
        internal Vector3 PointAt(float s, float above, float side = 0f)
        {
            Sample(s, out float u, out float h, out Vector2 tangent);
            Vector3 local = _centreLocal + _alongLocal * u + _upLocal * h
                + (_upLocal * tangent.x - _alongLocal * tangent.y) * above
                + _sideLocal * side;
            return _mesh.TransformPoint(local);
        }

        /// <summary>World direction along the cloth toward the head end at <paramref name="s"/>.</summary>
        internal Vector3 TangentAt(float s)
        {
            Sample(s, out _, out _, out Vector2 tangent);
            return _mesh.TransformDirection(_alongLocal * tangent.x + _upLocal * tangent.y).normalized;
        }

        /// <summary>World direction off the top of the cloth (the hammock's up, square to the cloth) at <paramref name="s"/>.</summary>
        internal Vector3 NormalAt(float s)
        {
            Sample(s, out _, out _, out Vector2 tangent);
            return _mesh.TransformDirection(_upLocal * tangent.x - _alongLocal * tangent.y).normalized;
        }

        internal Vector3 SideWorld => _mesh.TransformDirection(_sideLocal).normalized;

        /// <summary>
        /// Walks the curve from <paramref name="s0"/> in direction <paramref name="sign"/> (+1 toward the head) until
        /// the curve point (lifted <paramref name="above"/>, shifted <paramref name="side"/>) is <paramref name="chord"/>
        /// metres in a straight line from <paramref name="from"/>, and returns that point (and its arc length in
        /// <paramref name="s"/>). <paramref name="s0"/> should be near <paramref name="from"/>.
        /// </summary>
        internal Vector3 PointAtChord(Vector3 from, float s0, float sign, float chord, float above, out float s, float side = 0f)
        {
            const float Step = 0.02f;
            // PointAt, with the cloth's axes asked of Unity once instead of at every step.
            Vector3 centre = _mesh.TransformPoint(_centreLocal + _sideLocal * side);
            Vector3 along = _mesh.TransformVector(_alongLocal), up = _mesh.TransformVector(_upLocal);
            int segment = 0;
            s = s0;
            Vector3 previous = Lifted(s, above, centre, along, up, ref segment);
            float previousDistance = Vector3.Distance(previous, from);
            for (int i = 0; i < 200; i++)
            {
                float next = s + sign * Step;
                Vector3 point = Lifted(next, above, centre, along, up, ref segment);
                float distance = Vector3.Distance(point, from);
                if (distance >= chord)
                {
                    float f = distance > previousDistance ? Mathf.Clamp01((chord - previousDistance) / (distance - previousDistance)) : 1f;
                    s = Mathf.Lerp(s, next, f);
                    return Vector3.Lerp(previous, point, f);
                }
                s = next;
                previous = point;
                previousDistance = distance;
            }
            return previous;
        }

        private Vector3 Lifted(float s, float above, Vector3 centre, Vector3 along, Vector3 up, ref int segment)
        {
            Sample(s, out float u, out float h, out Vector2 tangent, ref segment);
            return centre + along * (u - tangent.y * above) + up * (h + tangent.x * above);
        }

        private void Sample(float s, out float u, out float h, out Vector2 tangent)
        {
            int segment = 0;
            Sample(s, out u, out h, out tangent, ref segment);
        }

        // Height and unit tangent (along, up) at arc length s, carried straight on past either end. The search for the
        // piece of the curve begins at the given one.
        private void Sample(float s, out float u, out float h, out Vector2 tangent, ref int segment)
        {
            int last = _s.Length - 1;
            int i;
            if (s <= _s[0]) i = 0;
            else if (s >= _s[last]) i = last - 1;
            else
            {
                i = Mathf.Clamp(segment, 0, last - 1);
                while (i > 0 && _s[i] >= s)
                    i--;
                while (i < last - 1 && _s[i + 1] < s)
                    i++;
            }
            segment = i;
            float span = Mathf.Max(_s[i + 1] - _s[i], 1e-5f);
            float f = (s - _s[i]) / span;
            u = Mathf.LerpUnclamped(_u[i], _u[i + 1], f);
            h = Mathf.LerpUnclamped(_h[i], _h[i + 1], f);
            tangent = new Vector2(_u[i + 1] - _u[i], _h[i + 1] - _h[i]);
            tangent = tangent.sqrMagnitude > 1e-10f ? tangent.normalized : new Vector2(1f, 0f);
        }
    }
}
