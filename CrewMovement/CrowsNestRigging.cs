using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The rigging a crewman climbs to reach a crow's nest. Sailwind marks climbable rigging with colliders tagged
    /// "Ratlines" on the boat's walk-col copy (the dhow's crow's nest has its own, running from the rail up through a
    /// hole in the nest floor). Points are boat-local, which is the same frame for the walk col and the drawn boat.
    /// </summary>
    internal struct RiggingClimb
    {
        // Where the rigging meets the rail and where it ends under the nest, on the rigging itself.
        internal Vector3 BottomLocal;
        internal Vector3 TopLocal;
        // Level, pointing off the face the climber hangs on (away from the mast).
        internal Vector3 OutwardLocal;
        internal string Name;

        /// <summary>Feet position at a share of the way up, standing just off the rigging.</summary>
        internal Vector3 FeetAt(float along)
        {
            return Vector3.Lerp(BottomLocal, TopLocal, along) + OutwardLocal * CrowsNestRigging.ClimberStandOff;
        }

        /// <summary>The share of the way up at which the rigging is at a given height.</summary>
        internal float AlongAtHeight(float localY)
        {
            return Mathf.Clamp01(Mathf.InverseLerp(BottomLocal.y, TopLocal.y, localY));
        }

        /// <summary>Facing the rigging, upright.</summary>
        internal Quaternion FacingLocal => Quaternion.LookRotation(-OutwardLocal, Vector3.up);
    }

    internal static class CrowsNestRigging
    {
        internal const float ClimberStandOff = 0.3f;
        private const string RatlinesTag = "Ratlines";
        // The rigging's top must end near the station: below it by no more than this, above it by no more than
        // MaxTopAbove, and within MaxTopHorizontal across the deck.
        private const float MaxTopBelow = 3.5f;
        private const float MaxTopAbove = 1.5f;
        private const float MaxTopHorizontal = 3.5f;
        private const float MinRiggingHeight = 3f;
        // Vertices this close to the rigging's lowest or highest point make up its ends.
        private const float EndSliceHeight = 0.3f;

        /// <summary>
        /// Finds the rigging that leads up to a station high on the boat: the ratlines whose top ends closest to
        /// it. False when the walk col has none that reach it.
        /// </summary>
        internal static bool TryFind(Transform walkCol, Vector3 stationLocal, out RiggingClimb climb)
        {
            climb = default(RiggingClimb);
            if (!walkCol)
                return false;

            float best = float.MaxValue;
            foreach (var collider in walkCol.GetComponentsInChildren<Collider>(true))
            {
                if (!collider || !collider.enabled || !collider.gameObject.activeInHierarchy || !collider.CompareTag(RatlinesTag))
                    continue;

                if (!TryMeasure(walkCol, collider, out var bottom, out var top))
                    continue;

                if (top.y - bottom.y < MinRiggingHeight)
                    continue;

                if (top.y < stationLocal.y - MaxTopBelow || top.y > stationLocal.y + MaxTopAbove)
                    continue;

                float horizontal = Horizontal(top - stationLocal).magnitude;
                if (horizontal > MaxTopHorizontal)
                    continue;

                float score = horizontal + Mathf.Abs(top.y - stationLocal.y) * 0.5f;
                if (score >= best)
                    continue;

                if (!TryGetOutward(bottom, top, stationLocal, out var outward))
                    continue;

                best = score;
                climb = new RiggingClimb
                {
                    BottomLocal = bottom,
                    TopLocal = top,
                    OutwardLocal = outward,
                    Name = collider.name,
                };
            }

            return best < float.MaxValue;
        }

        private static bool TryMeasure(Transform walkCol, Collider collider, out Vector3 bottom, out Vector3 top)
        {
            bottom = top = Vector3.zero;
            var meshCollider = collider as MeshCollider;
            var mesh = meshCollider ? meshCollider.sharedMesh : null;
            if (!mesh || !mesh.isReadable)
                return TryMeasureBounds(walkCol, collider, out bottom, out top);

            var vertices = mesh.vertices;
            if (vertices == null || vertices.Length == 0)
                return false;

            var local = new Vector3[vertices.Length];
            float minY = float.MaxValue, maxY = float.MinValue;
            for (int i = 0; i < vertices.Length; i++)
            {
                local[i] = walkCol.InverseTransformPoint(collider.transform.TransformPoint(vertices[i]));
                minY = Mathf.Min(minY, local[i].y);
                maxY = Mathf.Max(maxY, local[i].y);
            }

            Vector3 bottomSum = Vector3.zero, topSum = Vector3.zero;
            int bottomCount = 0, topCount = 0;
            foreach (var p in local)
            {
                if (p.y <= minY + EndSliceHeight) { bottomSum += p; bottomCount++; }
                if (p.y >= maxY - EndSliceHeight) { topSum += p; topCount++; }
            }

            bottom = bottomSum / Mathf.Max(1, bottomCount);
            top = topSum / Mathf.Max(1, topCount);
            return true;
        }

        // Without readable vertices only the box is known: the line runs up its middle.
        private static bool TryMeasureBounds(Transform walkCol, Collider collider, out Vector3 bottom, out Vector3 top)
        {
            var bounds = collider.bounds;
            bottom = walkCol.InverseTransformPoint(new Vector3(bounds.center.x, bounds.min.y, bounds.center.z));
            top = walkCol.InverseTransformPoint(new Vector3(bounds.center.x, bounds.max.y, bounds.center.z));
            return true;
        }

        // Rigging leans in toward the mast from the rail; the climber goes up its outer face. The station sits up
        // by the mast, so away from it is outward even when the rigging runs almost straight up.
        private static bool TryGetOutward(Vector3 bottom, Vector3 top, Vector3 stationLocal, out Vector3 outward)
        {
            outward = Horizontal(bottom - stationLocal);
            if (outward.sqrMagnitude < 0.04f)
                outward = Horizontal(bottom - top);
            if (outward.sqrMagnitude < 0.0025f)
                return false;

            outward.Normalize();
            return true;
        }

        private static Vector3 Horizontal(Vector3 v)
        {
            v.y = 0f;
            return v;
        }
    }
}
