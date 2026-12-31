using System.Collections.Generic;
using UnityEngine;

namespace SailwindVirtualCrew
{
    internal sealed class CrewStationScanner
    {
        private const string Phase = "Stations";
        private readonly CrewBoatContext _context;
        private readonly ProxyNavMeshNavigationProvider _navMesh;

        internal CrewStationScanner(CrewBoatContext context, ProxyNavMeshNavigationProvider navMesh)
        {
            _context = context;
            _navMesh = navMesh;
        }

        internal List<CrewStation> Scan()
        {
            var stations = new List<CrewStation>();
            AddControls(stations, _context.WorldBoat.GetComponentsInChildren<GPButtonSteeringWheel>(true), "helm", 1.15f);
            AddControls(stations, _context.WorldBoat.GetComponentsInChildren<GPButtonRopeWinch>(true), "rope", 0.85f);
            AddControls(stations, _context.WorldBoat.GetComponentsInChildren<BilgePump>(true), "bilge", 0.9f);

            CrewDebugLog.Debug(Phase, "Scanned stations count=" + stations.Count);
            return stations;
        }

        /// <summary>Every control the scan looks at on <paramref name="worldBoat"/>, with its station type, live or not.</summary>
        internal static List<KeyValuePair<Component, string>> Candidates(Transform worldBoat)
        {
            var list = new List<KeyValuePair<Component, string>>();
            foreach (var c in worldBoat.GetComponentsInChildren<GPButtonSteeringWheel>(true))
                list.Add(new KeyValuePair<Component, string>(c, "helm"));
            foreach (var c in worldBoat.GetComponentsInChildren<GPButtonRopeWinch>(true))
                list.Add(new KeyValuePair<Component, string>(c, "rope"));
            foreach (var c in worldBoat.GetComponentsInChildren<BilgePump>(true))
                list.Add(new KeyValuePair<Component, string>(c, "bilge"));
            return list;
        }

        private void AddControls<T>(List<CrewStation> stations, T[] controls, string typeName, float standDistance) where T : Component
        {
            int index = 0;
            int skipped = 0;
            foreach (var control in controls)
            {
                if (!IsLiveControl(control))
                {
                    skipped++;
                    continue;
                }

                var station = BuildStation(control, typeName, index++, standDistance);
                stations.Add(station);
                LogStation(station);
            }

            if (skipped > 0)
                CrewDebugLog.Debug(Phase, "Skipped inactive/unrendered controls type='" + typeName + "' count=" + skipped);
        }

        private static bool IsLiveControl(Component control) => RejectReason(control) == null;

        /// <summary>Why the scan leaves this control out, or null when it becomes a station.</summary>
        internal static string RejectReason(Component control)
        {
            if (!control)
                return "destroyed";
            if (!control.gameObject.activeInHierarchy)
                return "inactive";

            // Sailwind Performance disables a winch nobody is using until somebody does. One the game leaves out has its
            // collider and renderer off instead, which is looked at below.
            var behaviour = control as Behaviour;
            if (behaviour != null && !behaviour.enabled && !(control is GPButtonRopeWinch))
                return "disabled";

            bool hasEnabledCollider = false;
            var colliders = control.GetComponentsInChildren<Collider>(false);
            foreach (var collider in colliders)
            {
                if (collider && collider.enabled && !collider.isTrigger)
                {
                    hasEnabledCollider = true;
                    break;
                }
            }

            bool hasEnabledRenderer = false;
            var renderers = control.GetComponentsInChildren<Renderer>(false);
            foreach (var renderer in renderers)
            {
                if (renderer && renderer.enabled)
                {
                    hasEnabledRenderer = true;
                    break;
                }
            }

            return hasEnabledCollider || hasEnabledRenderer ? null : "no enabled collider or renderer";
        }

        private CrewStation BuildStation(Component control, string typeName, int index, float standDistance)
        {
            Transform t = control.transform;
            Vector3 anchorWorld = GetStationAnchorWorld(control, typeName);
            Vector3 standWorld = anchorWorld + GetStandDirection(t, typeName, _context.WorldBoat) * standDistance;
            Vector3 requestedLocal = _context.WorldBoat.InverseTransformPoint(standWorld);
            Vector3 projectedLocal = requestedLocal;
            bool projected = false;

            Vector3 controlLocal = _context.WorldBoat.InverseTransformPoint(anchorWorld);
            if (TryProjectStation(typeName, requestedLocal, controlLocal.y, out var hitWorld))
            {
                projectedLocal = _navMesh.WorldToProxyLocal(hitWorld);
                projected = true;
            }

            Vector3 facing = controlLocal - projectedLocal;
            facing.y = 0f;
            if (facing.sqrMagnitude < 0.001f)
                facing = Vector3.forward;

            var station = new CrewStation
            {
                Id = typeName + "-" + index.ToString("00"),
                StableKey = StableKey(typeName, t, _context.WorldBoat),
                TypeName = typeName,
                TransformPath = GetPath(t, _context.WorldBoat),
                RequestedLocalStand = requestedLocal,
                ProjectedLocalStand = projectedLocal,
                LocalRotation = Quaternion.LookRotation(facing.normalized, Vector3.up),
                Projected = projected,
                Control = control
            };

            ApplyCustomLocation(station);
            return station;
        }

        private static void ApplyCustomLocation(CrewStation station)
        {
            if (!VirtualCrewManager.Instance.TryGetCustomWorkstationLocation(station.StableKey, out var localPosition, out var localRotation))
                return;

            station.ProjectedLocalStand = localPosition;
            station.LocalRotation = localRotation;
            station.Projected = true;
            station.HasCustomLocation = true;
        }

        private bool TryProjectStation(string typeName, Vector3 requestedLocal, float anchorLocalY, out Vector3 hitWorld)
        {
            hitWorld = Vector3.zero;
            if (_navMesh == null || !_navMesh.IsBaked)
                return false;

            if (typeName == "helm" && TryProjectHelmToHighestDeck(requestedLocal, anchorLocalY, out hitWorld))
                return true;

            if (typeName == "helm")
                return _navMesh.TryGetWorldOnNavMeshQuiet(requestedLocal, 4f, out hitWorld);

            if (!StationSpots.TryFind(requestedLocal, anchorLocalY,
                    (local, distance) => _navMesh.TryGetWorldOnNavMeshQuiet(local, distance, out var world) ? _navMesh.WorldToProxyLocal(world) : (Vector3?)null,
                    _navMesh.IsOnDeck, out var spot))
                return false;
            hitWorld = _navMesh.Proxy.Root.transform.TransformPoint(spot);
            return true;
        }

        // Probes upward so a wheel on a raised quarterdeck lands on that deck rather than the main deck below, but
        // the helmsman's feet are never above the wheel's center: anything higher is overhead structure that the
        // bake left a navmesh island on (the dhow large's cabin awning ridge pole sits ~1.6 m above its helm).
        internal const float HelmStandMaxAboveAnchor = 0.25f;

        private bool TryProjectHelmToHighestDeck(Vector3 requestedLocal, float anchorLocalY, out Vector3 hitWorld)
        {
            hitWorld = Vector3.zero;
            Vector3 bestWorld = Vector3.zero;
            Vector3 bestLocal = Vector3.zero;
            bool found = false;

            float[] yOffsets = { 0f, 1.5f, 3f, 4.5f, 6f, 8f, 10f };
            foreach (float yOffset in yOffsets)
            {
                Vector3 probeLocal = requestedLocal + Vector3.up * yOffset;
                if (!_navMesh.TryGetWorldOnNavMeshQuiet(probeLocal, 2.25f, out var candidateWorld))
                    continue;

                Vector3 candidateLocal = _navMesh.WorldToProxyLocal(candidateWorld);
                Vector2 requestedXZ = new Vector2(requestedLocal.x, requestedLocal.z);
                Vector2 candidateXZ = new Vector2(candidateLocal.x, candidateLocal.z);
                if (Vector2.Distance(requestedXZ, candidateXZ) > 2.25f)
                    continue;

                if (candidateLocal.y > anchorLocalY + HelmStandMaxAboveAnchor)
                    continue;

                if (!found || candidateLocal.y > bestLocal.y)
                {
                    found = true;
                    bestWorld = candidateWorld;
                    bestLocal = candidateLocal;
                }
            }

            if (!found)
                return false;

            hitWorld = bestWorld;
            CrewDebugLog.Debug(Phase, "Helm station projected to highest deck local=" + Format(bestLocal));
            return true;
        }

        // A steering wheel turns about its local X, so its forward lies in the plane of the rim. The handles of
        // every vanilla wheel sit on the -X side of the pivot, which is where the helmsman stands. Measured from
        // points so a mirrored transform keeps its sign. A tiller (axis near vertical) keeps the old direction.
        internal static Vector3 GetStandDirection(Transform t, string typeName, Transform worldBoat)
        {
            if (typeName != "helm")
                return t.forward;

            Vector3 up = worldBoat.up;
            Vector3 handleSide = t.position - t.TransformPoint(Vector3.right);
            if (handleSide.sqrMagnitude < 1e-8f)
                return t.forward;

            handleSide.Normalize();
            Vector3 flat = Vector3.ProjectOnPlane(handleSide, up);
            if (flat.sqrMagnitude < 0.25f)
                return t.forward;

            return flat.normalized;
        }

        internal static Vector3 GetStationAnchorWorld(Component control, string typeName)
        {
            if (typeName != "helm")
                return control.transform.position;

            var renderers = control.GetComponentsInChildren<Renderer>(false);
            bool hasBounds = false;
            Bounds bounds = new Bounds(control.transform.position, Vector3.zero);
            foreach (var renderer in renderers)
            {
                if (!renderer || !renderer.enabled)
                    continue;

                if (!hasBounds)
                {
                    bounds = renderer.bounds;
                    hasBounds = true;
                }
                else
                    bounds.Encapsulate(renderer.bounds);
            }

            return hasBounds ? bounds.center : control.transform.position;
        }

        private void LogStation(CrewStation station)
        {
            CrewDebugLog.Debug(Phase,
                "Found control type=" + station.Control.GetType().Name
                + " path='" + station.TransformPath + "'");

            string message = "station='" + station.Id
                + "' projected=" + station.Projected
                + " custom=" + station.HasCustomLocation
                + " localStand=" + Format(station.ProjectedLocalStand)
                + " requestedLocal=" + Format(station.RequestedLocalStand);

            if (station.Projected)
                CrewDebugLog.Debug(Phase, message);
            else
                CrewDebugLog.Debug(Phase, message + "; projection failed.");
        }

        /// <summary>The key a station's own place is saved under.</summary>
        internal static string StableKey(string typeName, Transform control, Transform worldBoat) => typeName + "|" + GetPath(control, worldBoat);

        internal static string GetPath(Transform transform, Transform root)
        {
            string path = transform.name;
            var current = transform.parent;
            while (current && current != root)
            {
                path = current.name + "/" + path;
                current = current.parent;
            }

            return path;
        }

        private static string Format(Vector3 value)
        {
            return "(" + value.x.ToString("0.000") + ", " + value.y.ToString("0.000") + ", " + value.z.ToString("0.000") + ")";
        }
    }
}
