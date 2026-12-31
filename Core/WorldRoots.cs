using System.Collections.Generic;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What stands directly in the world, ships among it. The game puts it all under its shifting world; Sailwind
    /// Performance keeps the ships that are out sailing beside it instead, and what is far off: islands and laid-up ships (it
    /// looks for this class to know that we find them there). Those come from the ocean's scene.
    /// </summary>
    internal static class WorldRoots
    {
        /// <summary>Sailwind Performance looks for this before it takes far islands and laid-up ships out of the world.</summary>
        internal const bool FindsFarLand = true;

        /// <summary>Whether the game moves this along when it moves the world.</summary>
        internal static bool Shifts(Transform island)
        {
            var world = Refs.shiftingWorld;
            return world && (island.IsChildOf(world) || !island.parent && island.gameObject.scene == world.gameObject.scene);
        }

        /// <summary>Every island that is there. The game keeps a list, and going through the whole scene for them takes milliseconds.</summary>
        internal static List<IslandHorizon> Islands()
        {
            var tracker = IslandDistanceTracker.instance;
            if (!tracker || tracker.islands == null || tracker.islands.Count == 0)
                return new List<IslandHorizon>(Object.FindObjectsOfType<IslandHorizon>());
            var found = new List<IslandHorizon>(tracker.islands.Count);
            foreach (var island in tracker.islands)
                if (island && island.gameObject.activeInHierarchy)
                    found.Add(island);
            return found;
        }

        private static readonly List<GameObject> SceneRoots = new List<GameObject>();

        /// <summary>A new list, so the world may change while a caller goes through it.</summary>
        internal static List<Transform> All()
        {
            var found = new List<Transform>();
            var world = Refs.shiftingWorld;
            if (!world)
                return found;
            int count = world.childCount;
            found.Capacity = count + 4;
            for (int i = 0; i < count; i++)
                found.Add(world.GetChild(i));
            world.gameObject.scene.GetRootGameObjects(SceneRoots);
            foreach (var root in SceneRoots)
                if (root.GetComponent<BoatRefs>())
                    found.Add(root.transform);
            SceneRoots.Clear();
            return found;
        }
    }
}
