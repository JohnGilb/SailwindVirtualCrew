using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// How many items an opened crate shows. The crate's window has a button for each of 30 slots but shows only as
    /// many as the crate's size has; anything past those stays hidden until others are taken out.
    /// </summary>
    internal static class CrateSlots
    {
        // CrateInventoryUI.GetCrateDimensions, by its containerMeshes: crate, big crate, very big crate, tobacco box.
        private static readonly int[] SlotsByMesh = { 4 * 3, 5 * 4, 6 * 5, 4 * 2 };
        private const int OtherCrates = 6 * 5;

        internal static int Visible(CrateInventory crate)
        {
            var ui = CrateInventoryUI.instance;
            var filter = crate ? crate.GetComponent<MeshFilter>() : null;
            if (!ui || !filter || ui.containerMeshes == null)
                return OtherCrates;
            var mesh = filter.sharedMesh;
            for (int i = 0; i < SlotsByMesh.Length && i < ui.containerMeshes.Length; i++)
                if (mesh == ui.containerMeshes[i])
                    return SlotsByMesh[i];
            return OtherCrates;
        }
    }
}
