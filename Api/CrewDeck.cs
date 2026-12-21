using System;
using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// The crew's deck, for other mods (docs/CrewApi.md, Deck spots and routes): find a clear spot, keep spots clear of
    /// resting crew, and route over the deck. The crew's boat only: no other ship has a walkable mesh.
    /// </summary>
    public static class CrewDeck
    {
        private static readonly DeckReservationSet Reserved = new DeckReservationSet();

        /// <summary>
        /// A clear spot on the crew's deck near <paramref name="nearWorld"/>: level, with <paramref name="headroom"/>
        /// metres overhead, nobody standing or resting within <paramref name="clearRadius"/>, and not reserved. The
        /// nearest found, searching out to <paramref name="searchRadius"/>; null when there is none (or no crew's boat).
        /// For a passenger to stand, a prisoner to sit, a pirate to wait.
        /// </summary>
        /// <remarks>Cost: expensive. Up to a few hundred NavMesh queries and a physics raycast per candidate. Call it
        /// once when you place something, never per frame.</remarks>
        public static Vector3? FindSpot(Vector3 nearWorld, float searchRadius = 3f, float clearRadius = 0.4f, float headroom = 1.9f)
        {
            var nav = CrewNavigationCoordinator.Instance;
            var boat = nav?.DeckBoat;
            if (!boat)
                return null;
            Vector3 near = boat.InverseTransformPoint(nearWorld);
            var crew = new List<Vector3>();
            nav.CollectCrewSpotsLocal(crew);
            const float step = 0.5f;
            for (float r = 0f; r <= searchRadius + 1e-3f; r += step)
            {
                int around = r <= 0f ? 1 : Mathf.Max(6, Mathf.RoundToInt(2f * Mathf.PI * r / step));
                for (int i = 0; i < around; i++)
                {
                    float angle = i * 360f / around;
                    Vector3 candidate = near + Quaternion.Euler(0f, angle, 0f) * Vector3.forward * r;
                    if (TryClearSpot(nav, boat, candidate, clearRadius, headroom, crew, out var spot))
                        return boat.TransformPoint(spot);
                }
            }
            return null;
        }

        private static bool TryClearSpot(CrewNavigationCoordinator nav, Transform boat, Vector3 candidate, float clearRadius, float headroom,
            List<Vector3> crew, out Vector3 spot)
        {
            if (!nav.TryProjectLocalToNavMeshQuiet(candidate, 1f, out spot) || Flat(spot - candidate) > 0.3f)
                return false;
            if (IsReservedLocal(spot, clearRadius))
                return false;
            foreach (var c in crew)
                if (Flat(c - spot) < clearRadius + 0.3f && Mathf.Abs(c.y - spot.y) < 1.2f)
                    return false;
            // Level, and deck all round: four points at the edge of the circle land close by, at the same height.
            for (int i = 0; i < 4; i++)
            {
                Vector3 edge = spot + Quaternion.Euler(0f, i * 90f, 0f) * Vector3.forward * clearRadius;
                if (!nav.TryProjectLocalToNavMeshQuiet(edge, 0.3f, out var onDeck) || Flat(onDeck - edge) > 0.1f || Mathf.Abs(onDeck.y - spot.y) > 0.15f)
                    return false;
            }
            Vector3 up = boat.up;
            Vector3 world = boat.TransformPoint(spot);
            return !Physics.Raycast(world + up * 0.2f, up, Mathf.Max(0.1f, headroom - 0.2f), Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        }

        /// <summary>
        /// Keeps a circle of deck clear of crew choosing where to rest, wander or stand about (a passenger's spot, a
        /// prisoner's). They may still walk through it, as they don't avoid people either. Not saved: a loaded game
        /// starts with none. Dispose the reservation, or <see cref="ReleaseAll"/>, to free it.
        /// </summary>
        /// <remarks>Cost: cheap. Each reservation adds a little to every spot the crew pick.</remarks>
        public static DeckReservation Reserve(string owner, Vector3 world, float radius)
        {
            var boat = CrewNavigationCoordinator.Instance?.DeckBoat;
            if (!boat)
                return null;
            Vector3 local = boat.InverseTransformPoint(world);
            long id = Reserved.Add(owner, local.x, local.y, local.z, radius);
            return new DeckReservation(id);
        }

        /// <summary>Frees every spot <paramref name="owner"/> reserved; how many.</summary>
        public static int ReleaseAll(string owner) => Reserved.RemoveAll(owner);

        /// <summary>Whether crew would keep off this point (world).</summary>
        public static bool IsReserved(Vector3 world)
        {
            var boat = CrewNavigationCoordinator.Instance?.DeckBoat;
            return boat && IsReservedLocal(boat.InverseTransformPoint(world), 0f);
        }

        /// <summary>
        /// A walking route over the crew's deck from one point to another (world), as points where it turns; null when
        /// there is no way (another deck with no ladder, or either end off the deck). The mod walks its own figures
        /// along it: round the masts rather than through them.
        /// </summary>
        /// <remarks>Cost: moderate, a NavMesh path query. Once per walk, not per frame.</remarks>
        public static IReadOnlyList<Vector3> Route(Vector3 fromWorld, Vector3 toWorld)
        {
            var nav = CrewNavigationCoordinator.Instance;
            var boat = nav?.DeckBoat;
            if (!boat)
                return null;
            var corners = new List<Vector3>();
            if (!nav.TryDeckRouteLocal(boat.InverseTransformPoint(fromWorld), boat.InverseTransformPoint(toWorld), corners, out bool complete) || !complete)
                return null;
            for (int i = 0; i < corners.Count; i++)
                corners[i] = boat.TransformPoint(corners[i]);
            return corners;
        }

        internal static bool IsReservedLocal(Vector3 local, float margin) =>
            Reserved.Count > 0 && Reserved.IsReserved(local.x, local.y, local.z, margin);

        internal static void Release(long id) => Reserved.Remove(id);

        internal static void ClearReservations() => Reserved.Clear();

        private static float Flat(Vector3 v) => new Vector3(v.x, 0f, v.z).magnitude;
    }

    /// <summary>A spot kept clear of the crew (<see cref="CrewDeck.Reserve"/>). Dispose to free it.</summary>
    public sealed class DeckReservation : IDisposable
    {
        private long _id;

        internal DeckReservation(long id) { _id = id; }

        public bool IsReleased => _id == 0;

        public void Dispose()
        {
            if (_id == 0)
                return;
            CrewDeck.Release(_id);
            _id = 0;
        }
    }
}
