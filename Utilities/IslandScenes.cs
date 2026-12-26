using System.Collections.Generic;
using HarmonyLib;
using UnityEngine.SceneManagement;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The scene that holds an island's docks and buildings. The game's own islands use their index as the scene's build index.
    /// Islands added with Custom Island API (Huelva) have an index beyond the game's scenes, which Unity throws on, and load
    /// theirs by path.
    /// </summary>
    internal static class IslandScenes
    {
        private static Dictionary<int, string> _added;
        private static bool _looked;

        /// <summary>An invalid scene (isLoaded false) when the island has none or it isn't loaded.</summary>
        internal static Scene Of(IslandHorizon island)
        {
            int index = island ? island.islandIndex : 0;
            if (index <= 0)
                return default(Scene);
            if (Added != null && Added.TryGetValue(index, out string path))
                return SceneManager.GetSceneByPath(path);
            return index < SceneManager.sceneCountInBuildSettings ? SceneManager.GetSceneByBuildIndex(index) : default(Scene);
        }

        // Custom Island API's own list, which its islands join as they load.
        private static Dictionary<int, string> Added
        {
            get
            {
                if (!_looked)
                {
                    _looked = true;
                    var type = AccessTools.TypeByName("CustomIslandAPI.IslandManager");
                    _added = type == null ? null : AccessTools.Field(type, "sceneIndexes")?.GetValue(null) as Dictionary<int, string>;
                }
                return _added;
            }
        }
    }
}
