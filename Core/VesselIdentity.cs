using System.Collections.Generic;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Which vessels are the player's and what the crew call them. A vessel is keyed by its <see cref="SaveableObject"/>
    /// save index (the game keeps those unique, so two boats of one model get their own records); records saved
    /// before that were keyed by the boat model's name and are adopted the first time a vessel's key is asked for.
    /// A vessel is the player's when the game counts it so: its save flag is set (what <c>PurchasableBoat.isPurchased</c>
    /// reads, and what the game checks before setting <c>GameState.lastOwnedBoat</c>), or it is that last owned boat
    /// (the starter boat is set as it without being bought). Houses are bought the same way but are not vessels.
    /// </summary>
    internal static class VesselIdentity
    {
        private const string KeyPrefix = "vessel#";

        /// <summary>The vessel's key from its top boat (the transform with the SaveableObject and BoatRefs).</summary>
        internal static string KeyFor(Transform topBoat)
        {
            if (!topBoat)
                return null;
            string legacy = ModelName(topBoat);
            var saveable = topBoat.GetComponent<SaveableObject>();
            string key = saveable && saveable.sceneIndex != 0 ? KeyPrefix + saveable.sceneIndex : legacy;
            if (string.IsNullOrEmpty(key))
                return null;

            var vessels = VirtualCrewManager.Instance.Vessels;
            vessels.AdoptLegacy(key, legacy);
            vessels.SetModelName(key, legacy);
            return key;
        }

        /// <summary>The boat model's name, which was the vessel's key before save indexes ("dhow").</summary>
        internal static string ModelName(Transform topBoat)
        {
            var world = CrewBoatContextResolver.ResolveWorldBoatFromTopBoat(topBoat);
            return Clean(world ? world.name : topBoat ? topBoat.name : null);
        }

        internal static string Clean(string name) =>
            string.IsNullOrEmpty(name) ? null : name.Replace("(Clone)", "").Trim();

        /// <summary>Whether the top boat is one of the player's vessels.</summary>
        internal static bool IsOwned(Transform topBoat)
        {
            if (!topBoat)
                return false;
            var purchasable = topBoat.GetComponent<PurchasableBoat>();
            if (purchasable && purchasable.isHouse)
                return false;
            if (GameState.lastOwnedBoat && GameState.lastOwnedBoat == topBoat)
                return true;
            var saveable = topBoat.GetComponent<SaveableObject>();
            return saveable && saveable.extraSetting;
        }

        /// <summary>The name the Captain gave one of their vessels; null for an unnamed one or someone else's.</summary>
        internal static string GivenName(Transform topBoat)
        {
            if (!IsOwned(topBoat))
                return null;
            var saveable = topBoat.GetComponent<SaveableObject>();
            return saveable && VirtualCrewManager.Instance.Vessels.All.TryGetValue(KeyPrefix + saveable.sceneIndex, out var record)
                && !string.IsNullOrEmpty(record.friendlyName) ? record.friendlyName : null;
        }

        /// <summary>The top boat of a world boat (the boat model the player stands in): its parent.</summary>
        internal static Transform TopBoatOf(Transform worldBoat) => worldBoat ? worldBoat.parent : null;

        private static float _nextOwnedScan;
        private static List<Transform> _owned = new List<Transform>();
        private static Transform _standIn;
        private static string _rememberedKey;

        /// <summary>
        /// The active vessel a save names (null: none, as in older saves). She is active again until the player boards one of
        /// theirs: the game does not save its last owned boat.
        /// </summary>
        internal static void Remember(string key)
        {
            _rememberedKey = string.IsNullOrEmpty(key) ? null : key;
            _standIn = null;
            InvalidateOwned();
        }

        /// <summary>The active vessel's key to save. Just after a load she may not be found yet: then the one loaded.</summary>
        internal static string ActiveKeyForSave() => CrewBoatContextResolver.GetActiveVesselKey() ?? _rememberedKey;

        /// <summary>The vessel <see cref="Remember"/> was given; null when there is none, she is no longer the player's, or the load isn't over.</summary>
        internal static Transform Remembered()
        {
            if (_rememberedKey == null || StillLoading)
                return null;
            if (_standIn && IsOwned(_standIn))
                return _standIn;
            ScanOwned();
            foreach (var top in _owned)
                if (IsOwned(top) && KeyFor(top) == _rememberedKey)
                    return _standIn = top;
            return null;
        }

        // Until then the player is still being put aboard, and a boat's sails may not all be in place to scan.
        private static bool StillLoading => !GameState.playing || GameState.currentlyLoading || GameState.justStarted;

        /// <summary>
        /// The player's vessels in the scene, in save index order. Looked up at most once every few seconds (it
        /// searches the scene); the active vessel is always included.
        /// </summary>
        internal static IReadOnlyList<Transform> OwnedVessels()
        {
            ScanOwned();
            var active = CrewBoatContextResolver.GetActiveTopBoat();
            if (active && !_owned.Contains(active))
                _owned.Insert(0, active);
            return _owned;
        }

        /// <summary>
        /// The player's ship when the game has no last owned boat: it isn't saved, so after a load it is empty until they
        /// step aboard one of theirs. The one our own save names (<see cref="Remembered"/>), else the nearest, as the game's own recovery chooses, and the same one from then on. Never
        /// a ship under flotilla orders, which would lose them by becoming the flagship. Null when there is none;
        /// <paramref name="ownsAny"/> then tells whether the player has ships at all.
        /// </summary>
        internal static Transform StandInForLastOwned(out bool ownsAny)
        {
            ownsAny = true;
            if (_standIn && IsOwned(_standIn))
                return _standIn;
            _standIn = null;
            if (_rememberedKey != null && StillLoading)
                return null; // known in a moment: don't settle on another
            if (Remembered())
                return _standIn;
            ownsAny = false;
            if (!GameState.playing || GameState.currentlyLoading || !Refs.observerMirror)
                return null;
            ScanOwned();
            Vector3 captain = Refs.observerMirror.transform.position;
            float nearest = float.MaxValue;
            foreach (var top in _owned)
            {
                if (!IsOwned(top))
                    continue;
                ownsAny = true;
                float distance = Vector3.Distance(top.position, captain);
                if (distance >= nearest || FlotillaService.OrderOf(KeyFor(top)) != null)
                    continue;
                nearest = distance;
                _standIn = top;
            }
            return _standIn;
        }

        // Must not ask for the active vessel, which may be asking for this.
        private static void ScanOwned()
        {
            if (Time.unscaledTime >= _nextOwnedScan)
            {
                _nextOwnedScan = Time.unscaledTime + 3f;
                _owned = new List<Transform>(); // a caller may be going through the old one
                foreach (var root in WorldRoots.All())
                    if (root.gameObject.activeSelf && root.GetComponent<BoatRefs>())
                        Own(root);
                // The game switches ships off beyond 10 km, and those aren't found above.
                var saved = SaveLoadManager.instance ? SaveLoadManager.instance.GetCurrentObjects() : null;
                if (saved != null)
                    foreach (var saveable in saved)
                        if (saveable && saveable.GetComponent<BoatRefs>())
                            Own(saveable.transform);
                _owned.Sort((a, b) => SceneIndex(a).CompareTo(SceneIndex(b)));
            }
            _owned.RemoveAll(t => !t);
        }

        private static void Own(Transform top)
        {
            if (top && top.GetComponent<SaveableObject>() && IsOwned(top) && !_owned.Contains(top))
                _owned.Add(top);
        }

        /// <summary>Forget the cached list (a boat was just bought).</summary>
        internal static void InvalidateOwned() => _nextOwnedScan = 0f;

        private static int SceneIndex(Transform top)
        {
            var saveable = top ? top.GetComponent<SaveableObject>() : null;
            return saveable ? saveable.sceneIndex : int.MaxValue;
        }
    }
}
