using UnityEngine;

namespace SailwindVirtualCrew
{
    internal static class CrewBoatContextResolver
    {
        private const string Phase = "BoatContext";

        /// <summary>
        /// Another of the Captain's ships the cargo code is working for just now (<see cref="For"/>); null, as nearly always:
        /// the active one.
        /// </summary>
        internal static CrewBoatContext Scope { get; private set; }

        /// <summary>
        /// Until disposed, <see cref="Resolve"/> gives <paramref name="boat"/> in place of the active ship (null: the active one
        /// again), so that stowing and selling work for her as they do for the flagship. Within one call only, never across
        /// frames. What asks which ship the Captain is on is not affected.
        /// </summary>
        internal static Working For(CrewBoatContext boat) => new Working(boat);

        internal struct Working : System.IDisposable
        {
            private readonly CrewBoatContext _before;

            internal Working(CrewBoatContext boat)
            {
                _before = Scope;
                Scope = boat;
            }

            public void Dispose() => Scope = _before;
        }

        internal static CrewBoatContext ResolveAndLog()
        {
            var context = Resolve();
            if (context == null)
                return null;

            LogContext(context);
            return context;
        }

        internal static CrewBoatContext Resolve()
        {
            if (Scope != null)
                return Scope.TopBoat && Scope.WorldBoat && Scope.WalkCol ? Scope : null;

            if (!TryResolveBoatTransforms(out var topBoat, out var worldBoat, out bool playerEmbarked))
            {
                //CrewDebugLog.Error(Phase, "No active vessel context; player may not have visited a boat yet.");
                return null;
            }

            var walkCol = ResolveWalkCol(topBoat, worldBoat, playerEmbarked);
            if (!walkCol)
            {
                CrewDebugLog.Error(Phase, "Could not resolve walk collider from BoatRefs or BoatEmbarkCollider.");
                return null;
            }

            var saveable = topBoat.GetComponent<SaveableObject>();
            int sceneIndex = saveable ? saveable.sceneIndex : -1;

            return new CrewBoatContext
            {
                TopBoat = topBoat,
                WorldBoat = worldBoat,
                WalkCol = walkCol,
                SaveSceneIndex = sceneIndex,
                PlayerEmbarked = playerEmbarked
            };
        }

        /// <summary>Any ship, the active one or not; null when she has no model or no walk collider.</summary>
        internal static CrewBoatContext ResolveFor(Transform topBoat)
        {
            var worldBoat = ResolveWorldBoatFromTopBoat(topBoat);
            var walkCol = worldBoat ? ResolveWalkCol(topBoat, worldBoat, playerEmbarked: false) : null;
            var saveable = topBoat ? topBoat.GetComponent<SaveableObject>() : null;
            return walkCol ? new CrewBoatContext { TopBoat = topBoat, WorldBoat = worldBoat, WalkCol = walkCol, SaveSceneIndex = saveable ? saveable.sceneIndex : -1 } : null;
        }

        internal static bool TryResolveBoatTransforms(out Transform topBoat, out Transform worldBoat)
        {
            if (Scope == null)
                return TryResolveBoatTransforms(out topBoat, out worldBoat, out _);
            topBoat = Scope.TopBoat;
            worldBoat = Scope.WorldBoat;
            return topBoat && worldBoat;
        }

        internal static Transform GetActiveTopBoat()
        {
            return TryResolveBoatTransforms(out var topBoat, out _, out _) ? topBoat : null;
        }

        internal static Transform GetActiveWorldBoat()
        {
            return TryResolveBoatTransforms(out _, out var worldBoat, out _) ? worldBoat : null;
        }

        internal static bool IsActiveTopBoat(Transform topBoat)
        {
            return topBoat && TryResolveBoatTransforms(out var activeTopBoat, out _, out _) && activeTopBoat == topBoat;
        }

        internal static string GetActiveVesselKey() => VesselIdentity.KeyFor(GetActiveTopBoat());

        /// <summary>The active vessel's top boat and whether the player is aboard it (no walk collider needed).</summary>
        internal static bool TryGetActiveVessel(out Transform topBoat, out bool playerEmbarked) =>
            TryResolveBoatTransforms(out topBoat, out _, out playerEmbarked);

        internal static bool TryGetActiveVessel(out Transform topBoat, out Transform worldBoat, out bool playerEmbarked) =>
            TryResolveBoatTransforms(out topBoat, out worldBoat, out playerEmbarked);

        /// <summary>
        /// The active vessel: the boat the player is aboard when it is theirs, otherwise the last of theirs they
        /// were aboard (the game's <c>GameState.lastOwnedBoat</c>, or <see cref="VesselIdentity.StandInForLastOwned"/>
        /// when a load has emptied it; ashore after a load, the one the save names). Boarding a boat that is not theirs (one for sale)
        /// leaves the crew where they are. Only reads the game's fields, never sets them.
        /// </summary>
        private static bool TryResolveBoatTransforms(out Transform topBoat, out Transform worldBoat, out bool playerEmbarked)
        {
            // Asked hundreds of times a frame: the same answer while the game's own fields stand.
            Transform current = GameState.currentBoat, last = GameState.lastBoat, owned = GameState.lastOwnedBoat;
            if (_askedFrame == Time.frameCount && ReferenceEquals(current, _askedCurrent) && ReferenceEquals(last, _askedLast) && ReferenceEquals(owned, _askedOwned)
                && _topBoat && _worldBoat)
            {
                topBoat = _topBoat;
                worldBoat = _worldBoat;
                playerEmbarked = _embarked;
                return true;
            }
            bool found = FindBoatTransforms(out topBoat, out worldBoat, out playerEmbarked);
            _askedFrame = found ? Time.frameCount : -1;
            _askedCurrent = current;
            _askedLast = last;
            _askedOwned = owned;
            _topBoat = topBoat;
            _worldBoat = worldBoat;
            _embarked = playerEmbarked;
            return found;
        }

        private static int _askedFrame = -1;
        private static Transform _askedCurrent, _askedLast, _askedOwned, _topBoat, _worldBoat;
        private static bool _embarked;

        private static bool FindBoatTransforms(out Transform topBoat, out Transform worldBoat, out bool playerEmbarked)
        {
            topBoat = null;
            worldBoat = null;
            playerEmbarked = false;

            Transform current = GameState.currentBoat;
            Transform currentTop = current ? (current.parent ? current.parent : GameState.lastBoat) : null;
            if (current && VesselIdentity.IsOwned(currentTop))
            {
                worldBoat = current;
                topBoat = currentTop;
                playerEmbarked = true;
            }
            else
            {
                if (GameState.lastOwnedBoat)
                    topBoat = GameState.lastOwnedBoat;
                else if (GameState.lastBoat && VesselIdentity.IsOwned(GameState.lastBoat))
                    topBoat = GameState.lastBoat;
                else if (GameState.lastBoat)
                {
                    topBoat = VesselIdentity.StandInForLastOwned(out bool ownsAny);
                    if (!topBoat && ownsAny)
                        return false; // theirs are all away under orders, and this boat is someone else's
                }
                else
                    topBoat = VesselIdentity.Remembered(); // loaded ashore, and aboard nothing since

                if (topBoat)
                    worldBoat = ResolveWorldBoatFromTopBoat(topBoat);
                else if (current)
                {
                    // The game knows of no boat of the player's (a modded boat without the flag, or a save still
                    // loading): the boat the player is on.
                    worldBoat = current;
                    topBoat = currentTop;
                    playerEmbarked = GameState.lastBoat && topBoat == GameState.lastBoat;
                }
                else if (GameState.lastBoat)
                {
                    topBoat = GameState.lastBoat;
                    worldBoat = ResolveWorldBoatFromTopBoat(topBoat);
                }
            }

            if (!topBoat && worldBoat && worldBoat.parent)
                topBoat = worldBoat.parent;

            if (!worldBoat && topBoat)
                worldBoat = ResolveWorldBoatFromTopBoat(topBoat);

            if (!topBoat || !worldBoat)
                return false;

            if (worldBoat.parent && worldBoat.parent != topBoat)
            {
                CrewDebugLog.Debug(Phase,
                    "Resolved world boat parent differs from top boat. world='"
                    + worldBoat.name + "' parent='" + worldBoat.parent.name
                    + "' top='" + topBoat.name + "'");
            }

            return true;
        }

        internal static Transform ResolveWorldBoatFromTopBoat(Transform topBoat)
        {
            if (!topBoat)
                return null;

            var refs = topBoat.GetComponent<BoatRefs>();
            if (refs && refs.boatModel)
                return refs.boatModel;

            var embarkColliders = topBoat.GetComponentsInChildren<BoatEmbarkCollider>(true);
            foreach (var embarkCollider in embarkColliders)
                if (embarkCollider && embarkCollider.transform.parent)
                    return embarkCollider.transform.parent;

            return null;
        }

        private static Transform ResolveWalkCol(Transform topBoat, Transform worldBoat, bool playerEmbarked)
        {
            // The player's walk collider is the vessel's only while they are aboard it (not aboard a boat that
            // isn't theirs, which is not the active vessel).
            var playerWalkCol = playerEmbarked ? ResolvePlayerWalkCol() : null;
            if (playerWalkCol)
                return playerWalkCol;

            var refs = topBoat.GetComponent<BoatRefs>();
            if (refs && refs.walkCol)
                return refs.walkCol;

            var embarkColliders = topBoat.GetComponentsInChildren<BoatEmbarkCollider>(true);
            foreach (var embarkCollider in embarkColliders)
            {
                if (embarkCollider && embarkCollider.walkCollider)
                    return embarkCollider.walkCollider;
            }

            embarkColliders = worldBoat.GetComponentsInChildren<BoatEmbarkCollider>(true);
            foreach (var embarkCollider in embarkColliders)
            {
                if (embarkCollider && embarkCollider.walkCollider)
                    return embarkCollider.walkCollider;
            }

            return null;
        }

        private static Transform ResolvePlayerWalkCol()
        {
            if (Refs.charController == null || Refs.charController.transform == null)
                return null;

            var parent = Refs.charController.transform.parent;
            if (!parent)
                return null;

            if (parent.CompareTag("WalkColBoat") || parent.name.ToLowerInvariant().Contains("walk"))
                return parent;

            return null;
        }

        private static void LogContext(CrewBoatContext context)
        {
            CrewDebugLog.Debug(Phase,
                "worldBoat='" + context.WorldBoat.name
                + "', playerEmbarked=" + context.PlayerEmbarked);

            var saveable = context.Saveable;
            var rigidbody = context.Rigidbody;
            var boatMass = context.BoatMass;
            CrewDebugLog.Debug(Phase,
                "topBoat='" + context.TopBoat.name
                + "', has SaveableObject=" + (saveable != null)
                + ", has Rigidbody=" + (rigidbody != null)
                + ", has BoatMass=" + (boatMass != null));

            CrewDebugLog.Debug(Phase,
                "walkCol='" + context.WalkCol.name
                + "', tag='" + context.WalkCol.tag
                + "', layer=" + context.WalkCol.gameObject.layer);

            if (saveable)
                CrewDebugLog.Debug(Phase, "sceneIndex=" + context.SaveSceneIndex);
            else
                CrewDebugLog.Debug(Phase, "Top boat has no SaveableObject; sceneIndex unavailable.");

            CrewDebugLog.Debug(Phase,
                "Resolved boat context: top='" + context.TopBoat.name
                + "', world='" + context.WorldBoat.name
                + "', walkCol='" + context.WalkCol.name
                + "', sceneIndex=" + context.SaveSceneIndex);
        }
    }
}
