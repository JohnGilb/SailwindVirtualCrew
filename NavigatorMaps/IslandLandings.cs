using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Notices the Captain setting foot on an island, once a second: off any boat, out of the water, with island ground
    /// (or a dock) under the camera. The first time, the island is recorded as landed on (<see cref="NavigatorLog.Land"/>),
    /// so land without a port gets its name: the lookout can name it from then on, and the navigator charts it by it.
    /// Land from Terra Incognita has no name to get: the lookout yells that nobody has heard of it, the navigator that it
    /// is uncharted and could be named, and the Captain may then name it (<see cref="NameIslandDialog"/>).
    /// </summary>
    internal static class IslandLandings
    {
        private const string Phase = "Landing";
        private const float CheckSeconds = 1f;
        // The camera is about 1.7 m above the feet; a little more for slopes and steps.
        private const float GroundRayMeters = 2.6f;
        // The navigator answers the lookout's call after this long (alone, at once).
        private const float NavigatorAfterLookoutSeconds = 4f;

        private static float _nextCheck;
        private static float _navigatorAt = -1f;
        private static string _navigatorType;

        internal static void Tick()
        {
            float now = Time.unscaledTime;
            if (now < _nextCheck)
                return;
            _nextCheck = now + CheckSeconds;
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null || !GameState.playing || GameState.currentlyLoading || GameState.recovering)
                return;

            if (_navigatorAt >= 0f && now >= _navigatorAt)
            {
                _navigatorAt = -1f;
                string type = _navigatorType;
                CrewReactions.QueueAlarm(() => SayUncharted(VirtualCrewManager.Instance?.Navigator, "bark.nav.uncharted", type));
            }

            var island = IslandUnderfoot();
            if (island == null || !mgr.RecordIslandLanding(island))
                return;
            CrewDebugLog.Info(Phase, "The Captain set foot on " + IslandNaming.DisplayName(island)
                + " (" + LookoutVisibility.GetIslandKey(island) + ") for the first time.");
            if (IslandNaming.IsTerraIncognita(island))
                AnnounceUncharted(island);
        }

        /// <summary>The island whose ground the Captain stands on, or null (aboard, swimming, or not over land).</summary>
        internal static IslandHorizon IslandUnderfoot()
        {
            if (GameState.currentBoat != null || PlayerSwimming.swimming || GameState.sleeping)
                return null;
            var cam = Camera.main;
            if (!cam)
                return null;
            var hits = Physics.RaycastAll(cam.transform.position, Vector3.down, GroundRayMeters, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            foreach (var hit in hits.OrderBy(h => h.distance))
            {
                // Anything that moves (items, boats, the Captain's own body) is not the ground.
                if (hit.collider == null || hit.collider.attachedRigidbody != null || hit.collider is CharacterController)
                    continue;
                return IslandOf(hit.collider);
            }
            return null;
        }

        /// <summary>The island a piece of ground belongs to: under its horizon (mods, distant scenery), or in its scene.</summary>
        private static IslandHorizon IslandOf(Collider ground)
        {
            var parent = ground.GetComponentInParent<IslandHorizon>();
            if (parent != null)
                return parent;
            // An island's own scene ("island 7 A Alchemists Hut": docks, buildings); never the ocean scene, whose index
            // could match an island's.
            var scene = ground.gameObject.scene;
            var tracker = IslandDistanceTracker.instance;
            if (scene.buildIndex <= 0 || scene.name == null || !scene.name.StartsWith("island", System.StringComparison.OrdinalIgnoreCase)
                || tracker == null || tracker.islands == null)
                return null;
            return tracker.islands.FirstOrDefault(i => i != null && i.islandIndex == scene.buildIndex);
        }

        private static void AnnounceUncharted(IslandHorizon island)
        {
            string type = IslandNames.TerraIncognitaType(island.gameObject.name);
            var lookout = VirtualCrewManager.Instance.Lookout;
            if (lookout != null)
                CrewReactions.QueueAlarm(() => SayUncharted(VirtualCrewManager.Instance?.Lookout, "bark.lookout.uncharted", type));
            _navigatorType = type;
            _navigatorAt = Time.unscaledTime + (lookout != null ? NavigatorAfterLookoutSeconds : 0f);
        }

        // Yelled for the Captain, who is ashore and likely far from the crew.
        private static void SayUncharted(Crewman crew, string key, string type)
        {
            if (crew == null)
                return;
            var ctx = new LineContext();
            if (!string.IsNullOrEmpty(type)) ctx.Set("type", type);
            string said = ChatterSystem.TrySay(crew, key, ctx, 1, null, 0, force: true, loud: true);
            CrewDebugLog.Debug(Phase, key + " " + crew.Name + ": " + said);
        }

        /// <summary>Forget a pending call (a new game was loaded).</summary>
        internal static void Reset()
        {
            _navigatorAt = -1f;
            _navigatorType = null;
        }
    }
}
