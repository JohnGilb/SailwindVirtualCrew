using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Layered stowing: while the player could still get over the cargo, a hold is filled a layer at a time, lowest
    /// first, rather than packed tight from one end. Only once a layer would leave too little headroom does the solver
    /// switch to tight packing from the starting end (the Cargo Load Direction), which uses the rest of the space.
    ///
    /// A spot is walkable when its top leaves <see cref="WalkClearance"/> under the structure above it and above the
    /// columns just around it (the player crossing it passes under those too: a deck's edge at a hatch), or nothing but
    /// sky is above all of them. Open spots (a top deck) are always layered; spots under a deck only with the Supercargo's
    /// "Layer cargo in closed holds" setting (SupercargoSettings.LayerEnclosedHolds).
    ///
    /// The clearance was measured in the game (2026-12-17): crouching only lowers the camera, and the player's capsule
    /// (1.1m tall) passes under an overhead edge (a beam, the deck's edge at a hatch) at 1.33m and not at 1.32m.
    ///
    /// Each candidate spot gets a stage: within a level (see CargoArea.GetLevel), the walkable layers in order, then
    /// tight packing. Candidates are sorted by stage, and a spot in a later stage never beats one in an earlier stage.
    /// </summary>
    internal static class CargoStowLayers
    {
        /// <summary>Headroom left above the item's top for the player to cross it: 1.33m measured, plus a margin.</summary>
        internal const float WalkClearance = 1.35f;

        private const int StagesPerLevel = 1000;
        private const int TightStage = StagesPerLevel - 1;

        // Resting this much of its own height above the floor still counts as the layer below (a crate on a low
        // pallet, or on a sloping floor, isn't a layer up).
        private const float LayerSlack = 0.3f;

        // A spot within this of the walkable limit still counts as walkable (estimates and rest heights are rounded).
        private const float WalkTolerance = 0.01f;

        /// <summary>
        /// The candidate's stage: within <paramref name="level"/>, its layer when layered, else tight packing after
        /// every layer.
        /// </summary>
        internal static int Stage(int level, bool layered, int layer)
        {
            return level * StagesPerLevel + (layered ? Mathf.Clamp(layer, 0, TightStage - 1) : TightStage);
        }

        internal static bool IsTight(int stage)
        {
            return stage % StagesPerLevel == TightStage;
        }

        internal static int LevelOf(int stage)
        {
            return stage / StagesPerLevel;
        }

        /// <summary>For the log: "layer N" or "tight".</summary>
        internal static string Describe(int stage)
        {
            return IsTight(stage) ? "tight" : "layer " + stage % StagesPerLevel;
        }

        /// <summary>
        /// Which layer an item rests in: how many of its own heights its underside is above the lowest floor of its
        /// level (CargoArea.GetLevelFloor), so a crate on top of one like it is a layer up, and a raised deck or the
        /// curve of a hull's side counts as higher.
        /// </summary>
        internal static int Layer(float restAboveFloor, float itemHeight)
        {
            if (itemHeight < 0.01f)
                return 0;
            return Mathf.Max(0, Mathf.FloorToInt(restAboveFloor / itemHeight + LayerSlack));
        }

        /// <summary>
        /// Whether a spot is layered.
        /// </summary>
        /// <param name="preferredPose">The item lies flat (a box; on the floor, as tall as it fits when the first layer
        /// stands on end, see CargoFirstLayer) or stands on end (a barrel); other poses only go
        /// where tight packing puts them.</param>
        /// <param name="roofed">Some of the spot is under structure rather than open to the sky.</param>
        /// <param name="layerRoofed">The setting: layer spots under a deck too.</param>
        /// <param name="rest">The height the item's origin rests at.</param>
        /// <param name="walkLimit">The highest its origin may rest and leave <see cref="WalkClearance"/> under every
        /// structure above it (infinity when open to the sky).</param>
        internal static bool IsLayered(bool preferredPose, bool roofed, bool layerRoofed, float rest, float walkLimit)
        {
            if (!preferredPose || (roofed && !layerRoofed))
                return false;
            return rest <= walkLimit + WalkTolerance;
        }
    }
}
