using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The current vessel as a depth chart draws it (docs/NavigatorMaps.md 12.4): the convex outline of its hull seen
    /// from above in boat-local metres (x starboard, z bow) and its draft now (mean sea level to the keel).
    ///
    /// The hull is read from the vessel's walk collider (a copy of the boat's solid geometry in the boat model's own
    /// frame, the way the crew's movement reads it), else the boat model's own non-trigger colliders: readable mesh
    /// colliders by their vertices, the rest by their local bounds' corners. The sea level is the ocean renderer's
    /// height (Simple Tides moves it with the tide), so waves don't enter the draft.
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

        internal static bool TryCapture(out NavigatorDepthChartSaveData vessel)
        {
            vessel = null;
            var context = CrewBoatContextResolver.Resolve();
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

            float keel = points.Min(p => p.y);
            // The sea level in the boat model's frame (the walk collider's frame matches it).
            float seaWorld = SeaLevel(boat.position.y);
            float seaLocal = boat.InverseTransformPoint(new Vector3(boat.position.x, seaWorld, boat.position.z)).y;
            float draft = Mathf.Max(0f, seaLocal - keel);
            // Bow and starboard as the vessel sails, in the model's frame (the walk collider's frame matches it).
            var sailing = context.TopBoat ? context.TopBoat : boat;
            Vector3 bow = boat.InverseTransformDirection(sailing.forward), starboard = boat.InverseTransformDirection(sailing.right);
            bow.y = starboard.y = 0f;
            bow = bow.sqrMagnitude > 1e-4f ? bow.normalized : Vector3.forward;
            starboard = starboard.sqrMagnitude > 1e-4f ? starboard.normalized : Vector3.right;
            var hull = points.Where(p => p.y <= seaLocal + HullAboveSea).ToList();
            if (hull.Count < 3)
                hull = points;
            var outline = DepthChartRules.ConvexHull(hull.Select(p => new[] { Vector3.Dot(p, starboard), Vector3.Dot(p, bow) }));
            vessel = new NavigatorDepthChartSaveData
            {
                vesselName = DepthChartRules.VesselLabel(context.TopBoat ? context.TopBoat.name : boat.name),
                draft = draft,
                hullOutline = outline,
            };
            CrewDebugLog.Debug(Phase, "Vessel for a depth chart: " + vessel.vesselName + ", " + (outline.Length / 2) + " outline points from "
                + frame.name + " (" + hull.Count + " of " + points.Count + " hull points), keel " + keel.ToString("0.00") + ", sea " + seaLocal.ToString("0.00") + ", draft " + draft.ToString("0.00") + " m.");
            return true;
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
                for (int k = 0; k < 8; k++)
                {
                    var corner = local.center + Vector3.Scale(local.extents, new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1));
                    points.Add(frame.InverseTransformPoint(t.TransformPoint(corner)));
                }
            }
        }

        /// <summary>The mean sea level now (the ocean renderer's height), else <paramref name="fallback"/>.</summary>
        private static float SeaLevel(float fallback)
        {
            try
            {
                var refs = RefsDirectory.instance;
                var ocean = refs != null ? AccessTools.Field(typeof(RefsDirectory), "oceanRenderer")?.GetValue(refs) as Component : null;
                if (ocean != null)
                    return ocean.transform.position.y;
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "No ocean height: " + e.Message);
            }
            return fallback;
        }
    }
}
