using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The current vessel as a depth chart draws it (docs/NavigatorMaps.md 12.4): the convex outline of its hull seen
    /// from above in boat-local metres (x starboard, z bow) and its draft as loaded now (the still waterline to the deepest
    /// point that can touch the bottom).
    ///
    /// The hull is read from the vessel's walk collider (a copy of the boat's solid geometry in the boat model's own
    /// frame, the way the crew's movement reads it), else the boat model's own non-trigger colliders: readable mesh
    /// colliders by their vertices, the rest by their local bounds' corners. The waterline is
    /// worked out for flat water (<see cref="VesselFlotation"/>), so neither the waves nor her heave enter the draft.
    ///
    /// The draft is not the walk collider's: that copies the keel and trim the player sees, which nothing in the sea can
    /// touch (and, on the large junk, unreadable rigging whose bounds reach 7 m down). She grounds on the colliders of
    /// her own rigidbody, in the vanilla boats a capsule along the hull, so the draft is the deepest of those.
    ///
    /// The outline keeps the hull alone: points no higher than <see cref="HullAboveSea"/> over the sea, so masts,
    /// yards and the bowsprit don't widen or lengthen it. Boat models don't share an axis for the bow (the large dhow's
    /// runs along its model x), so bow and starboard are taken from the vessel's own forward and right (the top boat
    /// transform the game sails by) and each point measured along them.
    /// </summary>
    internal static class VesselHullOutline
    {
        private const string Phase = "NavigatorMaps";
        /// <summary>The highest a point may stand over the sea and still count as hull (deck edge and bulwarks).</summary>
        private const float HullAboveSea = 2f;
        /// <summary>The layer of the islands' ground, seabed included.</summary>
        private const int GroundLayer = 14;

        internal static bool TryCapture(out NavigatorDepthChartSaveData vessel) => TryCapture(CrewBoatContextResolver.Resolve(), out vessel);

        internal static bool TryCapture(CrewBoatContext context, out NavigatorDepthChartSaveData vessel)
        {
            vessel = null;
            var boat = context?.WorldBoat;
            if (!boat)
                return false;
            Transform frame = context.WalkCol ? context.WalkCol : boat;
            var points = new List<Vector3>();
            Collect(frame, points);
            if (points.Count < 3 && frame != boat)
            {
                frame = boat;
                Collect(frame, points);
            }
            if (points.Count < 3)
                return false;

            if (!VesselFlotation.TrySolve(boat, out var flotation))
                return false;
            // Each point's depth at rest (the walk collider's frame matches the boat model's).
            var depths = points.Select(p => flotation.Depth(boat.TransformPoint(p))).ToList();
            float draft = GroundingDepth(boat, flotation, out string deepest);
            if (float.IsNaN(draft))
            {
                draft = depths.Max();
                deepest = "the walk collider (no solid hull found)";
            }
            if (draft <= 0f)
            {
                CrewDebugLog.Warn(Phase, "The hull doesn't reach the water (" + draft.ToString("0.00") + " m), " + flotation.Summary + ": no draft.");
                return false;
            }
            // Bow and starboard as the vessel sails, in the model's frame (the walk collider's frame matches it).
            var sailing = context.TopBoat ? context.TopBoat : boat;
            Vector3 bow = boat.InverseTransformDirection(sailing.forward), starboard = boat.InverseTransformDirection(sailing.right);
            bow.y = starboard.y = 0f;
            bow = bow.sqrMagnitude > 1e-4f ? bow.normalized : Vector3.forward;
            starboard = starboard.sqrMagnitude > 1e-4f ? starboard.normalized : Vector3.right;
            var hull = points.Where((p, i) => depths[i] >= -HullAboveSea).ToList();
            if (hull.Count < 3)
                hull = points;
            var outline = DepthChartRules.ConvexHull(hull.Select(p => new[] { Vector3.Dot(p, starboard), Vector3.Dot(p, bow) }));
            vessel = new NavigatorDepthChartSaveData
            {
                vesselName = DepthChartRules.VesselLabel(context.TopBoat ? context.TopBoat.name : boat.name),
                draft = draft,
                mastHeight = Mathf.Max(0f, -depths.Min()),
                hullOutline = outline,
            };
            CrewDebugLog.Debug(Phase, "Vessel for a depth chart: " + vessel.vesselName + ", " + (outline.Length / 2) + " outline points from "
                + frame.name + " (" + hull.Count + " of " + points.Count + " hull points), " + flotation.Summary + ", draft " + draft.ToString("0.00")
                + " m, masthead " + vessel.mastHeight.ToString("0.0") + " m, by " + deepest + " (visible hull " + depths.Max().ToString("0.00") + " m).");
            return true;
        }

        /// <summary>How much water any ship needs to float, as loaded now; null when it can't be told.</summary>
        internal static float? Draught(Transform boat)
        {
            if (!VesselFlotation.TrySolve(boat, out var flotation))
                return null;
            float depth = GroundingDepth(boat, flotation, out _);
            return float.IsNaN(depth) || depth <= 0f ? (float?)null : depth;
        }

        /// <summary>
        /// How deep the boat's solid hull lies at rest: the deepest of her rigidbody's colliders that meet the seabed. NaN
        /// when she has none.
        /// </summary>
        private static float GroundingDepth(Transform boat, VesselFlotation flotation, out string deepest)
        {
            deepest = null;
            float depth = float.NaN;
            var body = boat.GetComponentInParent<Rigidbody>();
            if (!body)
                return depth;
            foreach (var col in body.GetComponentsInChildren<Collider>())
            {
                if (!col || col.isTrigger || !col.enabled || col.attachedRigidbody != body
                    || Physics.GetIgnoreLayerCollision(col.gameObject.layer, GroundLayer))
                    continue;
                float d = Depth(col, flotation);
                if (float.IsNaN(d) || d <= depth)
                    continue;
                depth = d;
                deepest = col.name + " (" + col.GetType().Name + ")";
            }
            return depth;
        }

        // The depth of a collider's deepest point. Round ones exactly (a sphere's bottom lies its radius under its centre,
        // however she leans); meshes by their vertices where readable; the rest by their bounds' corners.
        private static float Depth(Collider col, VesselFlotation flotation)
        {
            var t = col.transform;
            var scale = t.lossyScale;
            scale = new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
            switch (col)
            {
                case CapsuleCollider capsule:
                {
                    int axis = capsule.direction;
                    float radius = capsule.radius * Mathf.Max(scale[(axis + 1) % 3], scale[(axis + 2) % 3]);
                    float reach = Mathf.Max(0f, capsule.height * scale[axis] * 0.5f - radius);
                    var along = Vector3.zero;
                    along[axis] = 1f;
                    var centre = t.TransformPoint(capsule.center);
                    var end = t.TransformDirection(along) * reach;
                    return radius + Mathf.Max(flotation.Depth(centre + end), flotation.Depth(centre - end));
                }
                case SphereCollider sphere:
                    return sphere.radius * Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z)) + flotation.Depth(t.TransformPoint(sphere.center));
                case MeshCollider mesh when mesh.sharedMesh == null:
                    return float.NaN;
                case MeshCollider mesh when mesh.sharedMesh.isReadable:
                    return mesh.sharedMesh.vertices.Select(v => flotation.Depth(t.TransformPoint(v))).DefaultIfEmpty(float.NaN).Max();
                case MeshCollider mesh:
                    return Corners(mesh.sharedMesh.bounds).Max(c => flotation.Depth(t.TransformPoint(c)));
                case BoxCollider box:
                    return Corners(new Bounds(box.center, box.size)).Max(c => flotation.Depth(t.TransformPoint(c)));
                default:
                    return float.NaN;
            }
        }

        private static IEnumerable<Vector3> Corners(Bounds b)
        {
            for (int k = 0; k < 8; k++)
                yield return b.center + Vector3.Scale(b.extents, new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1));
        }

        private static void Collect(Transform frame, List<Vector3> points)
        {
            foreach (var col in frame.GetComponentsInChildren<Collider>(true))
            {
                if (!col || col.isTrigger || !col.enabled || !col.gameObject.activeInHierarchy)
                    continue;
                var t = col.transform;
                if (col is MeshCollider mc && mc.sharedMesh != null && mc.sharedMesh.isReadable)
                {
                    foreach (var v in mc.sharedMesh.vertices)
                        points.Add(frame.InverseTransformPoint(t.TransformPoint(v)));
                    continue;
                }
                Bounds local;
                switch (col)
                {
                    case BoxCollider box: local = new Bounds(box.center, box.size); break;
                    case SphereCollider sphere: local = new Bounds(sphere.center, Vector3.one * sphere.radius * 2f); break;
                    case CapsuleCollider capsule:
                    {
                        var size = Vector3.one * capsule.radius * 2f;
                        size[capsule.direction] = Mathf.Max(capsule.height, capsule.radius * 2f);
                        local = new Bounds(capsule.center, size);
                        break;
                    }
                    case MeshCollider mesh when mesh.sharedMesh != null: local = mesh.sharedMesh.bounds; break;
                    default: continue;
                }
                foreach (var corner in Corners(local))
                    points.Add(frame.InverseTransformPoint(t.TransformPoint(corner)));
            }
        }
    }
}
