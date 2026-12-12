using UnityEngine;

namespace SailwindVirtualCrew
{
    internal sealed class CrewSpaceMapper
    {
        private readonly CrewBoatContext _context;

        internal CrewSpaceMapper(CrewBoatContext context)
        {
            _context = context;
        }

        internal Vector3 WorldBoatLocalFromWorld(Vector3 worldPosition)
        {
            return _context.WorldBoat.InverseTransformPoint(worldPosition);
        }

        internal Quaternion WorldBoatLocalRotationFromWorld(Quaternion worldRotation)
        {
            return Quaternion.Inverse(_context.WorldBoat.rotation) * worldRotation;
        }

        /// <summary>
        /// A boat-local rotation reduced to a facing on the deck: yaw about the boat's up, no pitch or roll. A
        /// player's (or anything world-upright's) rotation carries the hull's heel at that moment once made
        /// boat-local, and a crewman standing at it would lean by that much against the deck for good.
        /// </summary>
        internal static Quaternion DeckFacing(Quaternion worldBoatLocalRotation)
        {
            Vector3 forward = worldBoatLocalRotation * Vector3.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.001f)
            {
                // Facing straight up or down: the body's up still says which way it was turned.
                forward = worldBoatLocalRotation * Vector3.up;
                forward.y = 0f;
            }
            return forward.sqrMagnitude < 0.001f ? Quaternion.identity : Quaternion.LookRotation(forward.normalized, Vector3.up);
        }

        internal Vector3 RealWorldFromWorldBoatLocal(Vector3 worldBoatLocalPosition)
        {
            return _context.WorldBoat.TransformPoint(worldBoatLocalPosition);
        }

        internal Quaternion RealWorldRotationFromWorldBoatLocal(Quaternion worldBoatLocalRotation)
        {
            return _context.WorldBoat.rotation * worldBoatLocalRotation;
        }

        internal Vector3 WalkWorldFromWorldBoatLocal(Vector3 worldBoatLocalPosition)
        {
            return _context.WalkCol.TransformPoint(worldBoatLocalPosition);
        }

        internal Quaternion WalkWorldRotationFromWorldBoatLocal(Quaternion worldBoatLocalRotation)
        {
            return _context.WalkCol.rotation * worldBoatLocalRotation;
        }

        internal Vector3 WorldBoatLocalFromWalkWorld(Vector3 walkWorldPosition)
        {
            return _context.WalkCol.InverseTransformPoint(walkWorldPosition);
        }
    }
}
