using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// How many items an opened crate shows. The crate's window has a button for each of 30 slots but shows only as
    /// many as the crate's size has; anything past those stays hidden until others are taken out.
    /// </summary>
    internal static class CrateSlots
    {
        // The game's own answer, as other mods patch it to size their furniture (Kemy's Furniture's 16 slot sea chest).
        private static readonly MethodInfo Dimensions = AccessTools.Method(typeof(CrateInventoryUI), "GetCrateDimensions");
        private static bool _failureLogged;

        // Should that fail: the sizes by its containerMeshes: crate, big crate, very big crate, tobacco box.
        private static readonly int[] SlotsByMesh = { 4 * 3, 5 * 4, 6 * 5, 4 * 2 };
        private const int OtherCrates = 6 * 5;

        internal static int Visible(CrateInventory crate)
        {
            var ui = CrateInventoryUI.instance;
            var filter = crate ? crate.GetComponent<MeshFilter>() : null;
            if (!ui || !filter || ui.containerMeshes == null)
                return OtherCrates;
            int slots = AskGame(ui, crate) ?? ByMesh(ui, filter.sharedMesh);
            return Mathf.Clamp(slots, 0, ui.buttons != null ? ui.buttons.Length : OtherCrates);
        }

        // The game measures only the crate its window is on, so that is this one for the length of the call.
        private static int? AskGame(CrateInventoryUI ui, CrateInventory crate)
        {
            if (Dimensions == null)
                return null;
            var was = ui.currentCrate;
            try
            {
                ui.currentCrate = crate;
                var size = (Vector2)Dimensions.Invoke(ui, null);
                return (int)size.x * (int)size.y;
            }
            catch (Exception e)
            {
                if (!_failureLogged)
                    CrewDebugLog.Warn("Supplies", "Couldn't ask the game for a crate's size: " + (e.InnerException ?? e));
                _failureLogged = true;
                return null;
            }
            finally
            {
                ui.currentCrate = was;
            }
        }

        private static int ByMesh(CrateInventoryUI ui, Mesh mesh)
        {
            for (int i = 0; i < SlotsByMesh.Length && i < ui.containerMeshes.Length; i++)
                if (mesh == ui.containerMeshes[i])
                    return SlotsByMesh[i];
            return OtherCrates;
        }
    }
}
