using System.Collections.Generic;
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
        private static int _frame = -1, _views, _main;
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
                    return !(i == _main && IsHidden(root, middle)) && ((middle - _eye).sqrMagnitude < NearMeters * NearMeters || body.Visible);
            return false;
        }

        // Below deck, say. Looked into a few times a second, and only where the player's own eye is concerned.
        private static bool IsHidden(Transform root, Vector3 middle)
        {
            if (!Known.TryGetValue(root, out var last) || Time.unscaledTime >= last.Until)
            {
                if (Known.Count > 100)
                    Known.Clear();
                Vector3 up = root.up, ahead = root.forward * 0.6f;
                last.Hidden = IsBlocked(middle) && IsBlocked(middle + up * 0.7f) && IsBlocked(middle - up * 0.75f)
                    && IsBlocked(middle + ahead) && IsBlocked(middle - ahead);
                last.Until = Time.unscaledTime + Random.Range(0.15f, 0.25f);
                Known[root] = last;
            }
            return last.Hidden;
        }

        private static bool IsBlocked(Vector3 point)
        {
            Vector3 to = point - _eye;
            float far = to.magnitude;
            return far > 0.5f && Physics.Raycast(_eye, to / far, far - 0.3f, CrewLookTargeting.SightMask, QueryTriggerInteraction.Ignore);
        }

        private struct Glance
        {
            internal bool Hidden;
            internal float Until;
        }

        private static readonly Dictionary<Transform, Glance> Known = new Dictionary<Transform, Glance>();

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
            var main = Camera.main;
            _main = -1;
            for (int i = 0; i < count; i++)
            {
                var camera = _cameras[i];
                if ((camera.cullingMask & BodyMask) == 0)
                    continue;
                _headset |= camera.stereoEnabled;
                if (camera == main)
                    _main = _views;
                GeometryUtility.CalculateFrustumPlanes(camera, _planes[_views++]);
            }
            if (main)
                _eye = main.transform.position;
        }
    }
}
