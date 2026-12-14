using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>One ship drawn in the world, as a sweep of the lookout's finds her.</summary>
    public sealed class ShipFix
    {
        public int Id;
        /// <summary>Her place, metres, in a frame that doesn't move with the game's floating origin.</summary>
        public double X, Z;
        public double Distance;
        /// <summary>How far off the lookout can make her out (<see cref="ShipSightings.VisibleRange"/>).</summary>
        public double Range;
        /// <summary>Land stands between her and the lookout.</summary>
        public bool Hidden;
        /// <summary>She is under sail though the game doesn't move her (its own boats stand still beyond 1 km).</summary>
        public bool Sailing;
    }

    /// <summary>
    /// The ships the lookout knows of, from one sweep to the next: which are in sight, which are under way, and which are
    /// new. A contact is held by object id, but Economy Overhaul gives a hidden ship's object to another ship, so one that
    /// stops being drawn, or is suddenly elsewhere, is forgotten and is a new ship when next seen.
    /// </summary>
    public sealed class ShipContacts
    {
        public const double UnderWaySpeed = 0.5;
        /// <summary>No ship is this fast, m/s; with <see cref="JumpSlack"/>, farther between sweeps is another ship.</summary>
        public const double FastestShip = 30, JumpSlack = 50;
        /// <summary>A ship in sight stays in sight a little past the range she was sighted at.</summary>
        public const double LoseFactor = 1.15;
        /// <summary>Game hours out of sight before the same ship is news again.</summary>
        public const double ForgetHours = 6;

        private sealed class Contact
        {
            public double X, Z;
            public bool Judged, UnderWay, InSight, Known;
            public double SeenHours;
        }

        private readonly Dictionary<int, Contact> _contacts = new Dictionary<int, Contact>();

        public int Count => _contacts.Count;

        public bool InSight(int id) => _contacts.TryGetValue(id, out var c) && c.InSight;

        /// <summary>Under way, or not yet watched long enough to tell.</summary>
        public bool UnderWay(int id) => _contacts.TryGetValue(id, out var c) && (c.UnderWay || !c.Judged);

        public void Clear() => _contacts.Clear();

        /// <summary>
        /// A sweep <paramref name="seconds"/> after the last one. Returns the ids of the new ships under way, nearest
        /// first. <paramref name="quiet"/>: the watch has just begun, so whatever is in sight is no news.
        /// </summary>
        public List<int> Update(IReadOnlyList<ShipFix> drawn, double seconds, double gameHours, bool quiet)
        {
            var ids = new HashSet<int>(drawn.Select(f => f.Id));
            foreach (int gone in _contacts.Keys.Where(id => !ids.Contains(id)).ToList())
                _contacts.Remove(gone);

            var news = new List<int>();
            foreach (var f in drawn.OrderBy(f => f.Distance))
            {
                _contacts.TryGetValue(f.Id, out var c);
                double moved = c == null ? 0 : Math.Sqrt((f.X - c.X) * (f.X - c.X) + (f.Z - c.Z) * (f.Z - c.Z));
                if (c == null || moved > FastestShip * seconds + JumpSlack)
                    _contacts[f.Id] = c = new Contact();
                else if (seconds > 0)
                {
                    c.Judged = true;
                    c.UnderWay = f.Sailing || moved / seconds > UnderWaySpeed;
                }
                c.X = f.X;
                c.Z = f.Z;

                c.InSight = !f.Hidden && f.Distance <= f.Range * (c.InSight ? LoseFactor : 1);
                if (!c.InSight)
                    continue;
                if (c.Known && gameHours - c.SeenHours >= ForgetHours)
                    c.Known = false;
                c.SeenHours = gameHours;
                if (c.Known || !c.Judged)
                    continue;
                c.Known = true;
                if (!quiet && c.UnderWay)
                    news.Add(f.Id);
            }
            return news;
        }
    }

    /// <summary>When the lookout rings the bell for a ship (the Captain's Ship Bell policy).</summary>
    public static class ShipBellRules
    {
        /// <summary>Game hours between ship bells, so busy water doesn't keep waking the Captain.</summary>
        public const double SpacingHours = 1;

        public static bool Rings(bool wanted, bool moored, double hoursSinceLast) => wanted && !moored && hoursSinceLast >= SpacingHours;
    }
}
