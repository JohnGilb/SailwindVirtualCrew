using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Whether the player's view takes in a crew body. Unity's own isVisible says yes as well for one behind the player
    /// whose shadow may show, which at sea is nearly everyone aboard.
    /// </summary>
    internal static class CrewSight
    {
        // Around the middle of the body: room for someone lying down, or with the arms out.
        private const float BodyRadius = 2f;
        private const float BodyMiddle = 1f;
        // Further off than this, someone in view may still be too small to be drawn.
        private const float NearMeters = 40f;
        // The layer the bodies are on.
        private const int BodyMask = 1;

        private static Camera[] _cameras = new Camera[8];
        private static Plane[][] _planes = new Plane[0][];
        private static int _frame = -1, _views;
        private static bool _headset;
        private static Vector3 _eye;

        internal static bool Sees(Transform root, ICrewBodyAnimator body)
        {
            if (_frame != Time.frameCount)
                Look();
            // A headset's two eyes see more than the camera's one view.
            if (_headset)
                return body.Visible;
            Vector3 middle = root.position + root.up * BodyMiddle;
            for (int i = 0; i < _views; i++)
                if (IsInside(_planes[i], middle))
                    return (middle - _eye).sqrMagnitude < NearMeters * NearMeters || body.Visible;
            return false;
        }

        private static bool IsInside(Plane[] planes, Vector3 middle)
        {
            foreach (var plane in planes)
                if (plane.GetDistanceToPoint(middle) < -BodyRadius)
                    return false;
            return true;
        }

        // Every camera that draws people, a spyglass or photo camera included.
        private static void Look()
        {
            _frame = Time.frameCount;
            _views = 0;
            _headset = false;
            if (_cameras.Length < Camera.allCamerasCount)
                _cameras = new Camera[Camera.allCamerasCount];
            int count = Camera.GetAllCameras(_cameras);
            if (_planes.Length < count)
            {
                _planes = new Plane[count][];
                for (int i = 0; i < count; i++)
                    _planes[i] = new Plane[6];
            }
            for (int i = 0; i < count; i++)
            {
                var camera = _cameras[i];
                if ((camera.cullingMask & BodyMask) == 0)
                    continue;
                _headset |= camera.stereoEnabled;
                GeometryUtility.CalculateFrustumPlanes(camera, _planes[_views++]);
            }
            var main = Camera.main;
            if (main)
                _eye = main.transform.position;
        }
    }
}
