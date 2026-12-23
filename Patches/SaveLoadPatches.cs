using HarmonyLib;
using ModSaveBackups;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew
{
    [HarmonyPatch(typeof(SaveLoadManager))]
    class SaveLoadPatches
    {
        [HarmonyPrefix]
        [HarmonyPatch("SaveGame")]
        static void BeforeSaveGame()
        {
            VirtualCrewManager.Instance.SettleHaulSellRequestsForSave();
            // A rescue line in the water would be saved out of place: parked aboard for the save, back out after.
            ManOverboardRescue.ParkForSave();
        }

        // SaveModData runs after the game has captured item positions, so carried cargo can go back on its way.
        [HarmonyPostfix]
        [HarmonyPatch("SaveModData")]
        static void ResumeHaulsAfterSave()
        {
            VirtualCrewManager.Instance.ResumeHaulSellRequestsAfterSave();
            ManOverboardRescue.ResumeAfterSave();
        }

        [HarmonyPostfix]
        [HarmonyPatch("SaveModData")]
        static void DoSave()
        {
            // JSON names no assembly, so a hot-reloaded generation saves like any other (step 8).
            ModSave.Save(Plugin.Instance.Info, ModSaveIO.ToJson(ModSaveIO.Capture()));
            // A checkpoint of this session's buffers, in case the game later closes without quitting.
            SessionArchive.Checkpoint();
        }

        [HarmonyPostfix]
        [HarmonyPatch("LoadModData")]
        static void DoLoad()
        {
            Api.ApiHooks.NewGame();
            FlotillaService.Reset();
            VesselIdentity.Remember(null);
            DispatchOffice.Restore(null);
            CrewRuntime.Current?.Core.Operations.Discard();   // kedging and mods' operations: not saved
            Api.CrewDeck.ClearReservations();   // mods' reserved deck spots: not saved either
            Api.CrewFigures.ClearAttachments();   // mods' hats and blades on crew figures: not saved either
            // Before the early return, so a save without mod data doesn't keep the previous game's painted areas.
            CargoAreaPainter.OnGameLoaded();
            CargoLoadPlanner.Clear();
            CargoLoadService.ClearBatch();
            VirtualCrewManager.Instance.CrateOwners.Restore(null);
            FrozenCargo.Clear();
            RemoteCargo.Clear();
            NavigatorMapService.Instance?.Clear();
            IslandLandings.Reset();
            // A save without mod data starts with no landings and no named islands, not the previous game's.
            VirtualCrewManager.Instance.StoreIslandLandings(null, null);
            if (!ModSave.Load<object>(Plugin.Instance.Info, out object stored))
                return;
            VirtualCrewSaveData data;
            string kind;
            try
            {
                data = ModSaveIO.FromStored(stored, out kind);
            }
            catch (System.Exception e)
            {
                CrewDebugLog.Error("Save", "Could not read the mod save: " + e.Message);
                return;
            }
            if (data == null)
            {
                CrewDebugLog.Warn("Save", "Mod save holds " + kind + "; nothing loaded.");
                return;
            }
            if (kind != "json")
                CrewDebugLog.Info("Save", "Loaded a " + kind + " save; the next save writes it as JSON.");
            ModSaveIO.Restore(data);
        }
    }
}
