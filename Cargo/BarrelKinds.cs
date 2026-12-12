using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What a barrel is made for. Each kind of barrel (water, rum, beer...) is a prefab of its own, sold full of its
    /// drink, and the prefab index is saved: emptying a barrel clears its contents, not its kind. The game's shops and
    /// markets also price a full barrel by its kind, whatever is in it, so a refill must match the kind.
    /// </summary>
    internal static class BarrelKinds
    {
        /// <summary>
        /// The liquid (a Liquids index) <paramref name="bottle"/> is sold holding, or 0 when it is sold empty or its
        /// prefab can't be found.
        /// </summary>
        internal static int MadeFor(ShipItemBottle bottle)
        {
            var saveable = bottle ? bottle.GetComponent<SaveablePrefab>() : null;
            var directory = PrefabsDirectory.instance ? PrefabsDirectory.instance.directory : null;
            if (!saveable || directory == null || saveable.prefabIndex < 0 || saveable.prefabIndex >= directory.Length)
                return 0;
            var prefab = directory[saveable.prefabIndex];
            var sold = prefab ? prefab.GetComponent<ShipItemBottle>() : null;
            return sold ? Mathf.RoundToInt(sold.amount) : 0;
        }

        /// <summary>Whether <paramref name="liquid"/> belongs in <paramref name="bottle"/>: one sold empty takes any.</summary>
        internal static bool Takes(ShipItemBottle bottle, int liquid)
        {
            int kind = MadeFor(bottle);
            return kind == 0 || kind == liquid;
        }
    }
}
