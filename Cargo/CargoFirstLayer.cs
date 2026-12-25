using System.Collections.Generic;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The Supercargo's "Stand first layer on end" setting (SupercargoSettings.StandFirstLayer): box-like cargo resting
    /// straight on the painted floor stands as tall as it fits, and cargo on top of other cargo lies flat as usual.
    ///
    /// It is for Economy Overhaul, where cargo is only damaged by water deeper than a fraction of the cargo's height
    /// (14%, its Rules.DamagingImmersion), so a crate on end stays sound in bilge water that would spoil one lying down.
    ///
    /// The preference is made through pose tiers (see CargoPackingSolver.AssignTiers), given per spot rather than per
    /// pose: on the floor, the tallest pose with room left on that level comes first, then the next tallest. Heights with
    /// no room left don't count, so under a low deck, or once the tall spots are taken, the best remaining pose is the
    /// preferred one and the floor still fills before cargo is stacked. Barrels stand on end anyway and are left alone.
    /// </summary>
    internal sealed class CargoFirstLayer
    {
        // Resting this little above the painted floor is still on it (a sloping floor, a thin pallet).
        private const float FloorSlack = 0.15f;
        // Sides this close in length are the same height.
        private const float SameHeight = 0.01f;

        private readonly Dictionary<int, List<float>> heightsByLevel = new Dictionary<int, List<float>>();

        /// <summary>Whether an item resting at <paramref name="rest"/> stands on the floor rather than on cargo.</summary>
        internal static bool IsOnFloor(float rest, float floorRest)
        {
            return rest <= floorRest + FloorSlack;
        }

        /// <summary>A pose this tall may still have a spot on the level's floor.</summary>
        internal void AddRoom(int level, float height)
        {
            if (!heightsByLevel.TryGetValue(level, out var heights))
                heightsByLevel[level] = heights = new List<float>(3);
            foreach (float known in heights)
                if (System.Math.Abs(known - height) < SameHeight)
                    return;
            heights.Add(height);
        }

        /// <summary>
        /// The tier of a pose on the level's floor: 0 and 1 (lengthwise, across) for the tallest with room, 2 and 3 for
        /// the next, and so on. As for flat poses, tiers 0 and 1 are the preferred ones.
        /// </summary>
        internal int Tier(int level, float height, bool lengthwise)
        {
            int taller = 0;
            if (heightsByLevel.TryGetValue(level, out var heights))
                foreach (float other in heights)
                    if (other >= height + SameHeight)
                        taller++;
            return taller * 2 + (lengthwise ? 0 : 1);
        }
    }
}
