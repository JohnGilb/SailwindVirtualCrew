namespace SailwindVirtualCrew.Core
{
    /// <summary>Name rules for the boat walk colliders the crew NavMesh is baked from.</summary>
    public static class WalkColliderRules
    {
        /// <summary>
        /// Whether a walk-collider object with this name is a hatch or trapdoor that moves, which would carve a stale
        /// hole or lid into the NavMesh. The game names the walk copy of each <c>GPButtonTrapdoor</c> "trapdoor"; other
        /// boats name a moving hatch "hatch". A deck that only has hatches in it ("deck_with_hatches" on the large dhow)
        /// is the deck itself: leaving it out loses the whole foredeck.
        /// </summary>
        public static bool IsMovingHatchName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            name = name.ToLowerInvariant();
            if (name.Contains("trapdoor"))
                return true;
            return name.Contains("hatch") && !name.Contains("hatches") && !name.Contains("deck");
        }
    }
}
