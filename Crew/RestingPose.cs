using SailwindVirtualCrew.Api;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Where a body rests on something that moves on its own (Api.CrewRestFrame), taken once in the space of the part that
    /// moves: from then on it is only a matter of reading that transform.
    /// </summary>
    internal sealed class RestingPose
    {
        private readonly Transform _moving;
        private readonly Vector3 _point, _along, _up;

        /// <param name="point">The head or the hips, in the world as it is now.</param>
        /// <param name="along">Toward the feet, or the way a seated body faces.</param>
        internal RestingPose(CrewRestFrame frame, Vector3 point, Vector3 along)
        {
            _moving = frame.Moving;
            _point = _moving.InverseTransformPoint(point);
            _along = _moving.InverseTransformDirection(along);
            _up = frame.Up.sqrMagnitude > 1e-6f ? frame.Up.normalized : Vector3.up;
        }

        /// <summary>False once the object is gone.</summary>
        internal bool Exists => _moving;
        internal Vector3 Point => _moving.TransformPoint(_point);
        internal Vector3 Along => _moving.TransformDirection(_along);
        internal Vector3 Up => _moving.TransformDirection(_up);
    }
}
