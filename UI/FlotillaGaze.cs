using UnityEngine;

namespace SailwindVirtualCrew.UI
{
    /// <summary>Which of the Captain's other ships they are looking at, for the command wheel (docs/Flotilla.md).</summary>
    internal static class FlotillaGaze
    {
        /// <summary>
        /// Nearer than this the ray must meet a part of her or her cloth: the box round a ship alongside is mostly air, and
        /// would take the wheel from the Captain's own ship. Further off the whole box counts, masts and all (metres).
        /// </summary>
        private const float CloseMetres = 80f;
        /// <summary>How far off her the Captain may aim, as a share of her distance: about a degree.</summary>
        private const float Slack = 0.0175f;
        /// <summary>No part of a ship is further than this from her middle (metres).</summary>
        private const float ShipReach = 80f;

        /// <summary>The key of the nearest one along the view, in sight and closer than <paramref name="within"/>; or null.</summary>
        internal static string Find(float within)
        {
            var cam = Camera.main;
            var mgr = VirtualCrewManager.Instance;
            if (!cam || mgr == null)
                return null;
            var ray = new Ray(cam.transform.position, cam.transform.forward);
            string flagship = mgr.CurrentVesselKey, best = null;
            Transform bestShip = null;
            float bestDistance = within;
            foreach (var ship in VesselIdentity.OwnedVessels())
            {
                if (!ship || !ship.gameObject.activeInHierarchy)
                    continue;
                string key = VesselIdentity.KeyFor(ship);
                if (string.IsNullOrEmpty(key) || key == flagship || !FlotillaService.InSight(key))
                    continue;
                Vector3 to = ship.position - ray.origin;
                float along = Vector3.Dot(to, ray.direction);
                if (along < -ShipReach || (to - ray.direction * along).magnitude > ShipReach + to.magnitude * Slack)
                    continue;
                if (Hits(ship, ray, to.magnitude, out float distance) && distance < bestDistance)
                {
                    best = key;
                    bestShip = ship;
                    bestDistance = distance;
                }
            }
            return best != null && !Hidden(ray, bestShip, bestDistance) ? best : null;
        }

        // By what is drawn of her: a ship far off may have no colliders at work.
        private static bool Hits(Transform ship, Ray ray, float off, out float distance)
        {
            distance = float.PositiveInfinity;
            bool close = off < CloseMetres;
            Bounds? whole = null;
            foreach (var renderer in ship.GetComponentsInChildren<MeshRenderer>(false))
            {
                var filter = renderer.enabled ? renderer.GetComponent<MeshFilter>() : null;
                var mesh = filter ? filter.sharedMesh : null;
                if (!mesh)
                    continue;
                var t = renderer.transform;
                if (close)
                {
                    var local = new Ray(t.InverseTransformPoint(ray.origin), t.InverseTransformVector(ray.direction));
                    if (mesh.bounds.IntersectRay(local, out float at))
                        distance = Mathf.Min(distance, Vector3.Distance(ray.origin, t.TransformPoint(local.GetPoint(at))));
                    continue;
                }
                var toShip = ship.worldToLocalMatrix * t.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = mesh.bounds.center + Vector3.Scale(mesh.bounds.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1));
                    Vector3 p = toShip.MultiplyPoint3x4(corner);
                    if (whole.HasValue)
                    {
                        var grown = whole.Value;
                        grown.Encapsulate(p);
                        whole = grown;
                    }
                    else
                        whole = new Bounds(p, Vector3.zero);
                }
            }
            if (close)
            {
                foreach (var cloth in ship.GetComponentsInChildren<SkinnedMeshRenderer>(false))
                    if (cloth.enabled && cloth.sharedMesh && cloth.bounds.IntersectRay(ray)
                        && CommandWheelController.RayHitsSkinnedMesh(cloth, ray, distance, out float at))
                        distance = at;
            }
            else if (whole.HasValue)
            {
                var box = whole.Value;
                box.Expand(2f * Slack * off);
                var local = new Ray(ship.InverseTransformPoint(ray.origin), ship.InverseTransformVector(ray.direction));
                if (box.IntersectRay(local, out float at))
                    distance = Vector3.Distance(ray.origin, ship.TransformPoint(local.GetPoint(at)));
            }
            return !float.IsInfinity(distance);
        }

        // Land, a house or the Captain's own hull (from below, say) stands before her.
        private static bool Hidden(Ray ray, Transform ship, float distance) =>
            Physics.Raycast(ray, out RaycastHit hit, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
            && !hit.collider.transform.IsChildOf(ship);
    }
}
