using System.Collections.Generic;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the developers' docking chart shows of one order to dock, the Captain's own ship's or another's (<see cref="RemoteCaptain"/>): the harbour as planned for, the route and those it
    /// replaced, and the way she really went. It is kept after the order has ended, until the next one is planned.
    /// Positions are metres from the island, x east and z north (as y).
    /// </summary>
    internal sealed class DockingChart
    {
        /// <summary>A point of the track every few metres; the oldest go when there are too many.</summary>
        private const float TrackStep = 3f;
        private const int MostTrack = 6000, MostEarlier = 8;

        internal readonly string Name;
        internal HarbourPicture Harbour { get; private set; }
        internal DockingRoute Route { get; private set; }
        /// <summary>Routes given up for a newer one, oldest first.</summary>
        internal readonly List<DockingRoute> Earlier = new List<DockingRoute>();
        internal readonly List<Vector2> Track = new List<Vector2>();
        /// <summary>The latest thing to happen: a plan, a refusal, how it ended.</summary>
        internal string News { get; private set; } = "";
        /// <summary>The order is over: the track ends here.</summary>
        internal bool Ended { get; private set; }
        internal int Plans { get; private set; }

        private readonly Transform _island, _ship;

        internal DockingChart(string name, Transform island, Transform ship)
        {
            Name = name;
            _island = island;
            _ship = ship;
        }

        /// <summary>A plan was made, with a route or without.</summary>
        internal void Planned(HarbourPicture harbour, DockingRoute route, string news)
        {
            Plans++;
            if (harbour != null) Harbour = harbour;
            if (route != null)
            {
                if (Route != null) Earlier.Add(Route);
                if (Earlier.Count > MostEarlier) Earlier.RemoveAt(0);
                Route = route;
            }
            News = news;
        }

        internal void Tell(string news) => News = news;

        internal void End(string news)
        {
            Ended = true;
            News = news;
        }

        /// <summary>Her place and heading now; false when she or the island is gone.</summary>
        internal bool TryShip(out Vector2 position, out float heading)
        {
            position = default(Vector2);
            heading = 0f;
            if (!_island || !_ship) return false;
            var at = _ship.position - _island.position;
            position = new Vector2(at.x, at.z);
            heading = _ship.eulerAngles.y;
            return true;
        }

        /// <summary>Every frame while the order stands: keeps the track.</summary>
        internal void Follow()
        {
            if (Ended || !TryShip(out var at, out _)) return;
            if (Track.Count > 0 && (Track[Track.Count - 1] - at).sqrMagnitude < TrackStep * TrackStep) return;
            if (Track.Count >= MostTrack) Track.RemoveRange(0, MostTrack / 10);
            Track.Add(at);
        }
    }
}
