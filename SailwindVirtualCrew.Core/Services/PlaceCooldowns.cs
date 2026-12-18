using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// A cooldown that holds only near where it was started: a warning for one reef says nothing of another a kilometre
    /// on. Places are in metres, in any frame that doesn't move against the ground.
    /// </summary>
    public sealed class PlaceCooldowns
    {
        private struct Place
        {
            public float X, Z, Started;
        }

        private readonly List<Place> _places = new List<Place>();
        private readonly float _radius, _seconds;

        public PlaceCooldowns(float radiusMetres, float seconds)
        {
            _radius = radiusMetres;
            _seconds = seconds;
        }

        /// <summary>Seconds left of the latest cooldown started within the radius of a place; 0 when there is none.</summary>
        public float Remaining(float x, float z, float now)
        {
            float remaining = 0f;
            foreach (var p in _places)
            {
                float dx = p.X - x, dz = p.Z - z;
                if (dx * dx + dz * dz <= _radius * _radius)
                    remaining = Math.Max(remaining, _seconds - (now - p.Started));
            }
            return remaining;
        }

        public void Start(float x, float z, float now)
        {
            _places.RemoveAll(p => now - p.Started >= _seconds);
            _places.Add(new Place { X = x, Z = z, Started = now });
        }

        public void Clear() => _places.Clear();
    }
}
