using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The Captain's ships as the flotilla sees them (docs/Flotilla.md): which is which by key, whether one is near enough
    /// to take on crew, how big she is and what crew she is short of.
    /// </summary>
    internal static class FlotillaShips
    {
        internal sealed class HireChoice
        {
            internal string Key;
            internal string Name;
            internal bool IsFlagship;
            /// <summary>What she is short of ("a pilot and two deckhands"); null: nothing.</summary>
            internal string Needs;
            /// <summary>Why they can't be hired for her; null: they can.</summary>
            internal string Refusal;
            internal string Label => Name + (IsFlagship ? " (this ship)" : "")
                + (Refusal != null ? "  -  " + Refusal : Needs != null ? "  -  needs " + Needs : "");
        }

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        internal static Transform Find(string key) =>
            string.IsNullOrEmpty(key) ? null : VesselIdentity.OwnedVessels().FirstOrDefault(t => VesselIdentity.KeyFor(t) == key);

        private static List<string> Keys() =>
            VesselIdentity.OwnedVessels().Select(VesselIdentity.KeyFor).Where(k => !string.IsNullOrEmpty(k)).Distinct().ToList();

        /// <summary>The ship is the active one, or within <see cref="FlotillaCrewRules.ReachMetres"/> of the Captain.</summary>
        internal static bool InReach(string key)
        {
            if (string.IsNullOrEmpty(key))
                return false;
            if (key == Manager.CurrentVesselKey)
                return true;
            var ship = Find(key);
            // The camera: aboard, the player's controller stands on the boat's walk copy, elsewhere in the scene.
            var captain = Camera.main;
            return ship && captain && Vector3.Distance(ship.position, captain.transform.position) <= FlotillaCrewRules.ReachMetres;
        }

        /// <summary>The hour of the day where she lies, which far to the east or west is not the Captain's.</summary>
        internal static float HourAt(Transform ship)
        {
            var captain = Camera.main;
            return Sun.sun ? DispatchRules.LocalHour(Sun.sun.localTime, ship && captain ? ship.position.x - captain.transform.position.x : 0f) : 12f;
        }

        internal static ShipSize SizeOf(string key)
        {
            var ship = Find(key);
            var body = ship ? ship.GetComponent<Rigidbody>() : null;
            return FlotillaCrewRules.SizeOf(ship ? ship.name : null, body ? body.mass : 0f);
        }

        internal static List<Crewman> PostedTo(string key) =>
            Manager.Roster.All.Where(c => Manager.Vessels.PostedVessel(c.Id) == key).ToList();

        // The flagship is also worked by the crew with the Captain, so they count for her.
        private static IEnumerable<Crewman> WorkingOn(string key) =>
            key == Manager.CurrentVesselKey ? Manager.Crew : (IEnumerable<Crewman>)PostedTo(key);

        /// <summary>What the ship is short of to sail on her own; null when crewed.</summary>
        internal static string Needs(string key)
        {
            var missing = FlotillaCrewRules.Missing(SizeOf(key), WorkingOn(key).Select(c => c.Role));
            return missing.Count == 0 ? null : FlotillaCrewRules.Describe(missing);
        }

        /// <summary>A new hand is asked "Where will I be working?": another of the Captain's ships is in reach.</summary>
        internal static bool AsksWhere => Keys().Any(k => k != Manager.CurrentVesselKey && InReach(k));

        /// <summary>The ships a recruit of the role could be hired for, the flagship first.</summary>
        internal static List<HireChoice> HireChoices(ShipRole role)
        {
            string flagship = Manager.CurrentVesselKey;
            return Keys().OrderByDescending(k => k == flagship).Select(k =>
            {
                string refusal = null;
                if (!InReach(k))
                    refusal = "too far away";
                else if (!Manager.Roster.CanJoin(role, k, out _))
                    refusal = "has two First Officers";
                return new HireChoice
                {
                    Key = k, Name = Manager.Vessels.DisplayName(k), IsFlagship = k == flagship, Needs = Needs(k), Refusal = refusal,
                };
            }).ToList();
        }
    }
}
