using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Whether the player's view ray falls on a crewman's body as it is posed now (standing, seated, lying), and
    /// what may hide a crewman from the player. Crew bodies have no colliders, so the ray is tested against the
    /// posed skeleton: eye to hips, hips to each knee, each knee to its foot.
    /// </summary>
    internal static class CrewLookTargeting
    {
        // Skeleton layout, as ICrewBodyAnimator.GetSkeleton fills it.
        internal const int Eye = 0, Hips = 1, KneeL = 2, FootL = 3, KneeR = 4, FootR = 5;
        internal const int SkeletonPoints = 6;

        /// <summary>Bone-to-bone pairs of the skeleton (indices into it), torso first.</summary>
        internal static readonly int[] Segments = { Eye, Hips, Hips, KneeL, KneeL, FootL, Hips, KneeR, KneeR, FootR };

        // The boat's hull capsule (layer "BoatCapsule"): an invisible volume for the water physics that fills the
        // hull up to about the rail. A seated or lying crewman's body is inside it, so it must not count as cover.
        private const string BoatCapsuleLayerName = "BoatCapsule";
        private const int BoatCapsuleLayerFallback = 13;
        private static int _sightMask;

        /// <summary>
        /// Layers that can hide a crewman from the player: the usual raycast layers (not "Ignore Raycast", where
        /// the game keeps helper colliders such as a fender set's) less the hull capsule.
        /// </summary>
        internal static int SightMask
        {
            get
            {
                if (_sightMask == 0)
                {
                    int layer = LayerMask.NameToLayer(BoatCapsuleLayerName);
                    _sightMask = Physics.DefaultRaycastLayers & ~(1 << (layer >= 0 ? layer : BoatCapsuleLayerFallback));
                }
                return _sightMask;
            }
        }

        /// <summary>
        /// Where the ray from <paramref name="eye"/> along <paramref name="forward"/> (unit) comes closest to the
        /// segment <paramref name="a"/>–<paramref name="b"/>: the point on the segment, how far along the ray it
        /// lies and how far off the ray. True when it is within <paramref name="radius"/> of the ray.
        /// </summary>
        internal static bool TryHitSegment(Vector3 eye, Vector3 forward, Vector3 a, Vector3 b, float radius,
            out float along, out Vector3 point)
        {
            // Across the ray, the segment is a 2D segment and the ray a point (the origin): find its nearest point.
            Vector3 w = Vector3.ProjectOnPlane(a - eye, forward);
            Vector3 u = Vector3.ProjectOnPlane(b - a, forward);
            float uu = u.sqrMagnitude;
            float t = uu > 1e-8f ? Mathf.Clamp01(-Vector3.Dot(w, u) / uu) : 0f;
            point = a + (b - a) * t;
            along = Vector3.Dot(point - eye, forward);
            return (w + u * t).magnitude <= radius;
        }

        /// <summary>
        /// The nearest place along the ray, between <paramref name="minAlong"/> and <paramref name="maxAlong"/>,
        /// where it falls on the skeleton (<see cref="Segments"/>) and <paramref name="visible"/> holds for that
        /// point. False when it falls on none.
        /// </summary>
        internal static bool TryHitSkeleton(Vector3 eye, Vector3 forward, Vector3[] skeleton, float radius,
            float minAlong, float maxAlong, System.Func<Vector3, bool> visible, out float bestAlong)
        {
            bestAlong = maxAlong;
            bool found = false;
            for (int i = 0; i + 1 < Segments.Length; i += 2)
            {
                if (!TryHitSegment(eye, forward, skeleton[Segments[i]], skeleton[Segments[i + 1]], radius, out float along, out Vector3 point))
                    continue;
                if (along < minAlong || along >= bestAlong || (visible != null && !visible(point)))
                    continue;
                bestAlong = along;
                found = true;
            }
            return found;
        }

        /// <summary>
        /// A standing stand-in skeleton for a crewman without an animated body to ask: a column from just above the
        /// feet to the top of the head, every point of it the same.
        /// </summary>
        internal static void StandingSkeleton(Vector3 feet, Vector3 up, Vector3[] into)
        {
            Vector3 low = feet + up * 0.3f, high = feet + up * 1.6f;
            into[Eye] = high;
            into[Hips] = into[KneeL] = into[FootL] = into[KneeR] = into[FootR] = low;
        }
    }
}
