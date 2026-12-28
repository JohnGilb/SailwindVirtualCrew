using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Beds kept for the player or for one of the crew (<see cref="BedReservationDialog"/>). The crew never claim a bed
    /// kept for someone else, and one with a bed of their own takes it first; the Steward tucks the player into the
    /// player's own by preference. Reservations are kept per vessel, keyed so they survive a reload:
    /// a bed that is an item (a bought bed, or modded furniture) by its save instance id, a bed built into the hull by
    /// its place in the boat's hierarchy.
    /// </summary>
    internal static class BedReservations
    {
        /// <summary>The bed a looked-at button belongs to, or null when it isn't one.</summary>
        internal static Component FindBed(GoPointerButton button)
        {
            if (!button)
                return null;
            var buttonBed = button.GetComponent<GPButtonBed>();
            if (buttonBed)
                return (Component)buttonBed.GetComponentInParent<ShipItemBed>() ?? buttonBed;
            var shipBed = button.GetComponentInParent<ShipItemBed>();
            if (shipBed)
                return shipBed;
            // Modded furniture: the item is looked at, its bed button sits beneath it.
            if (button is ShipItem)
            {
                var childBed = button.GetComponentInChildren<GPButtonBed>();
                if (childBed)
                    return childBed;
            }
            return null;
        }

        /// <summary>A key for the bed that is the same after a reload; null without one.</summary>
        internal static string GetBedKey(Component bed)
        {
            if (!bed)
                return null;

            var item = bed.GetComponentInParent<ShipItem>();
            var saveable = item ? item.GetComponent<SaveablePrefab>() : null;
            if (saveable && saveable.instanceId > 0)
                return "item:" + saveable.instanceId;

            // Built into the hull: its path from the world by the boat, each step "name#n" for the n-th sibling of that
            // name (items placed aboard are parented after the hull's own children, so the count stays put). The boat
            // herself counts as standing in the world, since Sailwind Performance takes her out of it while she sails.
            var steps = new List<string>();
            for (Transform t = bed.transform; t != null; t = t.parent)
            {
                if (t.GetComponent<BoatRefs>() && (t.parent == null || t.parent == Refs.shiftingWorld))
                {
                    steps.Add(t.name + "#0");
                    steps.Add("_shifting world#0");
                    break;
                }
                int sameNamed = 0;
                if (t.parent != null)
                {
                    for (int i = 0; i < t.GetSiblingIndex(); i++)
                        if (t.parent.GetChild(i).name == t.name)
                            sameNamed++;
                }
                steps.Add(t.name + "#" + sameNamed);
            }
            steps.Reverse();
            var path = new StringBuilder("path:");
            path.Append(string.Join("/", steps.ToArray()));
            return path.ToString();
        }

        internal static bool IsReserved(Component bed) =>
            VirtualCrewManager.Instance != null && VirtualCrewManager.Instance.IsBedReserved(bed);

        /// <summary>The beds aboard the crew may sleep in, and whose each is, looked up once.</summary>
        internal sealed class CrewBeds
        {
            private readonly List<KeyValuePair<Component, string>> _beds;

            internal CrewBeds(IEnumerable<Component> beds)
            {
                _beds = beds.Select(b => new KeyValuePair<Component, string>(b, VirtualCrewManager.Instance?.BedCrew(b))).ToList();
            }

            /// <summary>The ones this crewman may take: their own first, then those that are anyone's.</summary>
            internal List<Component> For(Crewman crewman) =>
                _beds.Where(b => b.Value == null || b.Value == crewman?.Id).OrderByDescending(b => b.Value != null).Select(b => b.Key).ToList();
        }

        internal static CrewBeds FindCrewBeds(float maxAge = 0f) => new CrewBeds(FindCrewBedsOnBoat(maxAge));

        /// <summary>
        /// Beds aboard the current vessel the crew may sleep in: not the Captain's, and not the one the player is in.
        /// Some may be kept for one of them (<see cref="CrewBeds"/>).
        /// </summary>
        internal static List<Component> FindCrewBedsOnBoat(float maxAge = 0f)
        {
            var beds = LocatorUtils.FindBedsOnBoat(maxAge);
            beds.RemoveAll(b => IsReserved(b) || IsPlayerInBed(b));
            return beds;
        }

        /// <summary>
        /// Whether the player is lying in <paramref name="bed"/>. The game's GameState.inBed is the transform it was
        /// entered by (a ShipItemBed, or a GPButtonBed), which need not be the component the bed scan kept for the same
        /// bed (it keeps one per sleeping spot), so the two are also matched by hierarchy and by sleeping spot.
        /// </summary>
        internal static bool IsPlayerInBed(Component bed)
        {
            Transform inBed = GameState.inBed;
            if (!inBed || !bed)
                return false;
            Transform t = bed.transform;
            if (inBed == t || inBed.IsChildOf(t) || t.IsChildOf(inBed))
                return true;
            Transform mine = LocatorUtils.GetBedSleepTransform(bed);
            Transform theirs = inBed.childCount > 0 ? inBed.GetChild(0) : inBed;
            var playerBed = inBed.GetComponent<ShipItemBed>();
            if (playerBed && playerBed.sleepPos)
                theirs = playerBed.sleepPos;
            var playerButton = inBed.GetComponent<GPButtonBed>();
            if (playerButton && playerButton.sleepPos)
                theirs = playerButton.sleepPos;
            return mine && theirs && (mine.position - theirs.position).sqrMagnitude <= SameSpotTolerance * SameSpotTolerance;
        }

        private const float SameSpotTolerance = 0.25f;

        internal static bool CanToggle(Component bed) => bed && LocatorUtils.IsBedStillOnBoat(bed);

        /// <summary>
        /// Keeps the bed for the Captain (<paramref name="forCaptain"/>) or one of the crew, or opens it to everyone
        /// (neither). False if it isn't a bed aboard.
        /// </summary>
        internal static bool Reserve(Component bed, Crewman crewman, bool forCaptain)
        {
            var manager = VirtualCrewManager.Instance;
            if (manager == null || !CanToggle(bed))
                return false;

            if (crewman != null)
                manager.SetBedCrew(bed, crewman);
            else
                manager.SetBedReserved(bed, forCaptain);
            string message = crewman != null ? "Bed reserved for " + crewman.Name : forCaptain ? "Bed reserved for you" : "Bed open to the crew";
            var sleeper = crewman != null || forCaptain ? manager.SleepTasks.FirstOrDefault(s => s.AssignedBed == bed)?.AssignedCrewman : null;
            if (sleeper != null && sleeper != crewman)
                message += " (" + sleeper.Name + " keeps it until they wake)";
            NotificationUi.instance?.ShowNotification(message);
            CrewDebugLog.Debug("Beds", message + ": '" + bed.name + "' key=" + GetBedKey(bed));
            return true;
        }
    }
}
