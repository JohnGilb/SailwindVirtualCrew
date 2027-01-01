using BepInEx.Bootstrap;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEngine;

namespace SailwindVirtualCrew
{
    internal static class ModIntegrations
    {
        internal static void Initialize(Harmony harmony)
        {
            // Not a crew-gated feature: lateen trim support follows the mod being installed.
            BreathingLateens.Initialize(harmony);
            MoreSails.Initialize();
            TraderSailTrim.Initialize(harmony);
            try
            {
                LetShipsUnderOrdersTurn.KeepNandFixesOff(harmony);
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("Integrations", "NAND Fixes' hold on ships while in a shipyard could not be kept off ships under orders: " + e.Message);
            }

            if (!ShouldManageExternalModFeatures())
            {
                CrewDebugLog.Info("Integrations", "Profit Percent and Cargo Controller integration gates disabled by config.");
                return;
            }

            TryGateCargoController(harmony);
            TryGateProfitPercent(harmony);
        }

        internal static bool ShouldManageExternalModFeatures()
        {
            return Plugin.RequireCrewForExternalModFeatures == null
                || Plugin.RequireCrewForExternalModFeatures.Value;
        }

        private static void TryGateCargoController(Harmony harmony)
        {
            if (!Chainloader.PluginInfos.ContainsKey("com.jakeinaboat.cargocontroller"))
                return;

            try
            {
                var uiType = AccessTools.TypeByName("CargoController.CargoControllerUI");
                if (uiType == null)
                {
                    CrewDebugLog.Warn("Integrations", "CargoController found but CargoControllerUI type not located.");
                    return;
                }

                var setVisible = uiType.GetMethod("SetVisible", new[] { typeof(bool) });
                if (setVisible == null)
                {
                    CrewDebugLog.Warn("Integrations", "CargoControllerUI.SetVisible not found.");
                    return;
                }

                harmony.Patch(setVisible, prefix: new HarmonyMethod(
                    typeof(CargoControllerGate), nameof(CargoControllerGate.SetVisiblePrefix)));

                var pickupGood = AccessTools.Method(uiType, "PickupGood");
                var doGoodsUi = AccessTools.Method(uiType, "DoGoodsUI");
                if (pickupGood != null && doGoodsUi != null)
                {
                    harmony.Patch(pickupGood, prefix: new HarmonyMethod(
                        typeof(CargoControllerBoatGoodsSellHook), nameof(CargoControllerBoatGoodsSellHook.PickupGoodPrefix)));
                    harmony.Patch(doGoodsUi, transpiler: new HarmonyMethod(
                        typeof(CargoControllerBoatGoodsSellHook), nameof(CargoControllerBoatGoodsSellHook.DoGoodsUiTranspiler)));
                    CrewDebugLog.Info("Integrations", "CargoController goods right-click Supercargo sales enabled.");
                }
                else
                {
                    CrewDebugLog.Warn("Integrations", "CargoController goods right-click setup skipped: expected UI methods were not found.");
                }

                CrewDebugLog.Info("Integrations", "CargoController gated: awake Supercargo required.");
            }
            catch (Exception ex)
            {
                CrewDebugLog.Warn("Integrations", $"CargoController gate setup failed: {ex.Message}");
            }
        }

        private static void TryGateProfitPercent(Harmony harmony)
        {
            if (!Chainloader.PluginInfos.ContainsKey("pr0skynesis.profitpercent"))
                return;

            try
            {
                var showGoodPage = AccessTools.Method(typeof(EconomyUI), "ShowGoodPage");
                if (showGoodPage == null)
                {
                    CrewDebugLog.Warn("Integrations", "ProfitPercent found but EconomyUI.ShowGoodPage not located.");
                    return;
                }

                // Postfix at Low priority so we run after ProfitPercent's Normal-priority postfix,
                // then clear the columns it populated if no Supercargo is awake.
                harmony.Patch(showGoodPage, postfix: new HarmonyMethod(
                    typeof(ProfitPercentGate), nameof(ProfitPercentGate.ShowGoodPagePostfix))
                { priority = Priority.Low });
                CrewDebugLog.Info("Integrations", "ProfitPercent gated: awake Supercargo required.");
            }
            catch (Exception ex)
            {
                CrewDebugLog.Warn("Integrations", $"ProfitPercent gate setup failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// NANDTweaks' Drunken Sleep (com.nandbrew.nandtweaks, Plugin.drunkenSleep): alcohol drains the sleep bar while
    /// asleep too. The steward offers a measured oblivion only with it on (docs/Galley.md).
    /// </summary>
    internal static class NandTweaksDrunkenSleep
    {
        private const string Guid = "com.nandbrew.nandtweaks";
        private static bool _looked;
        private static FieldInfo _field;

        /// <summary>Installed, and the setting is on (read each time: it can be changed in game).</summary>
        internal static bool On
        {
            get
            {
                if (!_looked)
                {
                    _looked = true;
                    if (Chainloader.PluginInfos.TryGetValue(Guid, out var info) && info.Instance != null)
                        _field = AccessTools.Field(info.Instance.GetType(), "drunkenSleep");
                    CrewDebugLog.Info("Integrations", _field != null ? "NANDTweaks Drunken Sleep found." : "NANDTweaks Drunken Sleep not found.");
                }
                try
                {
                    return _field?.GetValue(null) is BepInEx.Configuration.ConfigEntry<bool> entry && entry.Value;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }
    }

    internal static class CargoControllerBoatGoodsSellHook
    {
        private static bool rightClickRequested;

        public static IEnumerable<CodeInstruction> DoGoodsUiTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var target = AccessTools.Method(typeof(GUILayout), nameof(GUILayout.Button), new[] { typeof(string), typeof(GUILayoutOption[]) });
            var replacement = AccessTools.Method(typeof(CargoControllerBoatGoodsSellHook), nameof(GoodsRowButton));

            foreach (var instruction in instructions)
            {
                if (instruction.Calls(target))
                    yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Call, replacement);
                else
                    yield return instruction;
            }
        }

        public static bool GoodsRowButton(string text, params GUILayoutOption[] options)
        {
            var content = new GUIContent(text);
            Rect rect = GUILayoutUtility.GetRect(content, GUI.skin.button, options);
            var e = Event.current;
            if (e != null && e.type == EventType.MouseUp && e.button == 1 && rect.Contains(e.mousePosition))
            {
                rightClickRequested = true;
                e.Use();
                return true;
            }

            return GUI.Button(rect, content);
        }

        public static bool PickupGoodPrefix(Good good)
        {
            if (!rightClickRequested)
                return true;

            rightClickRequested = false;
            int queued = SupercargoTradeService.MarkCargoTypeForSale(good);
            if (queued > 0)
                CrewAnnounce.UnlessSpoken("bark.cargo.sell_order", "Queued " + queued + " cargo for port sale");
            else
                CargoLoadService.Announce("bark.cargo.nothing_to_sell", null, "No matching cargo available to sell");
            return false;
        }
    }

    internal static class CargoControllerGate
    {
        // Blocks CargoControllerUI.SetVisible(true) unless a Supercargo is awake.
        public static bool SetVisiblePrefix(bool visible)
        {
            if (!visible) return true; // always allow closing
            if (!ModIntegrations.ShouldManageExternalModFeatures()) return true;
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null) return true; // before save loaded
            return CanUseCargoController();
        }

        public static bool CanUseCargoController()
        {
            if (!ModIntegrations.ShouldManageExternalModFeatures()) return true;
            return CrewRoleAvailability.HasAwakeCrew(ShipRole.Supercargo);
        }
    }

    internal static class CargoControllerPortCargoHotkey
    {
        private static Type cargoControllerType;
        private static Type cargoControllerUiType;
        private static Type warehouseTrackerType;
        private static FieldInfo uiInstanceField;
        private static FieldInfo pointerField;
        private static FieldInfo nearestPortDistanceField;
        private static FieldInfo maximumPortDistanceField;
        private static FieldInfo missionGoodsField;
        private static FieldInfo nonMissionGoodsField;
        private static MethodInfo pickupGoodMethod;
        private static MethodInfo validateGoodMethod;
        private static FieldInfo itemsOnBoatField;
        private static PropertyInfo enabledProperty;
        private static bool initialized;
        private static bool failed;
        private static bool isLegacyVersion;

        // Works with the Supercargo requirement switched off too: CanUseCargoController answers for that setting.
        public static void Tick()
        {
            if (Plugin.CargoControllerGrabPortCargoKey == null
                || Plugin.CargoControllerGrabPortCargoKey.Value.MainKey == KeyCode.None
                || !Plugin.CargoControllerGrabPortCargoKey.Value.IsDown()
                || TextInputHotkeySuppressor.ShouldSuppressFavoriteActionHotkeys)
                return;

            TryPickupTopCargo();
        }

        // Aboard: grab the top port cargo. Ashore in port: mirror it and grab the top boat cargo.
        private static void TryPickupTopCargo()
        {
            if (!CargoControllerGate.CanUseCargoController())
                return;
            if (!EnsureInitialized())
                return;
            if (!IsCargoControllerEnabled())
                return;

            var ui = uiInstanceField.GetValue(null);
            if (ui == null)
                return;

            var pointer = pointerField.GetValue(null) as GoPointer;
            if (pointer == null || pointer.GetHeldItem() != null)
                return;
            if (!IsPortCargoListAvailable(ui))
                return;

            bool fromBoat = GameState.currentBoat == null;
            var good = fromBoat ? GetTopBoatGood(ui) : GetTopPortGood(ui);
            if (good == null)
                return;

            string source = fromBoat ? "boat" : "port";
            try
            {
                pickupGoodMethod.Invoke(ui, new object[] { good });
            }
            catch (TargetInvocationException ex)
            {
                CrewDebugLog.Warn("Integrations", $"CargoController {source} pickup failed: {ex.InnerException?.Message ?? ex.Message}");
            }
            catch (Exception ex)
            {
                CrewDebugLog.Warn("Integrations", $"CargoController {source} pickup failed: {ex.Message}");
            }
        }

        private static bool EnsureInitialized()
        {
            if (initialized)
                return true;
            if (failed)
                return false;
            if (!Chainloader.PluginInfos.ContainsKey("com.jakeinaboat.cargocontroller"))
                return FailQuietly();

            try
            {
                cargoControllerType = AccessTools.TypeByName("CargoController.CargoController");
                cargoControllerUiType = AccessTools.TypeByName("CargoController.CargoControllerUI");

                uiInstanceField = AccessTools.Field(cargoControllerUiType, "Instance");
                pointerField = AccessTools.Field(cargoControllerUiType, "pointer");
                nearestPortDistanceField = AccessTools.Field(cargoControllerUiType, "nearestPortDistance");
                maximumPortDistanceField = AccessTools.Field(cargoControllerUiType, "maximumPortDistance");
                pickupGoodMethod = AccessTools.Method(cargoControllerUiType, "PickupGood");
                enabledProperty = AccessTools.Property(cargoControllerType, "Enabled");
                // Boat-side pickup reuses CargoController's own filter (drops opened crates/bottles).
                validateGoodMethod = AccessTools.Method(cargoControllerUiType, "ValidateGood", new[] { typeof(Good) });
                itemsOnBoatField = AccessTools.Field(typeof(BoatMass), "itemsOnBoat");
                if (validateGoodMethod == null || itemsOnBoatField == null)
                    CrewDebugLog.Warn("Integrations", "CargoController boat cargo hotkey disabled: ValidateGood or BoatMass.itemsOnBoat not found.");

                if (cargoControllerType == null
                    || cargoControllerUiType == null
                    || uiInstanceField == null
                    || pointerField == null
                    || nearestPortDistanceField == null
                    || maximumPortDistanceField == null
                    || pickupGoodMethod == null
                    || enabledProperty == null)
                {
                    CrewDebugLog.Warn("Integrations", "CargoController hotkey setup failed: expected CargoController members were not found.");
                    failed = true;
                    return false;
                }

                // Support both old and new CargoController
                warehouseTrackerType = AccessTools.TypeByName("CargoController.IslandMarketWarehouseAreaTracker");
                if (warehouseTrackerType != null)
                {
                    isLegacyVersion = true;
                    missionGoodsField = AccessTools.Field(warehouseTrackerType, "missionGoodsInArea");
                    nonMissionGoodsField = AccessTools.Field(warehouseTrackerType, "nonMissionGoodsInArea");
                }
                else
                {
                    isLegacyVersion = false;
                    missionGoodsField = AccessTools.Field(cargoControllerUiType, "portMissionGoods");
                    nonMissionGoodsField = AccessTools.Field(cargoControllerUiType, "portNonMissionGoods");
                }

                if (missionGoodsField == null || nonMissionGoodsField == null)
                {
                    CrewDebugLog.Warn("Integrations", "CargoController hotkey setup failed: expected cargo lists were not found.");
                    failed = true;
                    return false;
                }

                initialized = true;
                CrewDebugLog.Info("Integrations", "CargoController port cargo hotkey enabled.");
                return true;
            }
            catch (Exception ex)
            {
                CrewDebugLog.Warn("Integrations", $"CargoController hotkey setup failed: {ex.Message}");
                failed = true;
                return false;
            }
        }

        private static bool FailQuietly()
        {
            failed = true;
            return false;
        }

        private static bool IsCargoControllerEnabled()
        {
            try
            {
                return (bool)enabledProperty.GetValue(null, null);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsPortCargoListAvailable(object ui)
        {
            var distance = (float)nearestPortDistanceField.GetValue(ui);
            var maximumDistance = (float)maximumPortDistanceField.GetValue(ui);
            return distance <= maximumDistance;
        }

        private static Good GetTopPortGood(object ui)
        {
            var missionGoods = GetGoods(missionGoodsField, ui);
            var nonMissionGoods = GetGoods(nonMissionGoodsField, ui);

            if (PlayerMissions.missions != null)
            {
                foreach (var mission in PlayerMissions.missions)
                {
                    if (mission == null)
                        continue;

                    var missionGood = missionGoods.FirstOrDefault(good =>
                        good != null && good.GetMissionIndex() == mission.missionIndex);
                    if (missionGood != null)
                        return missionGood;
                }
            }

            var firstNonMission = nonMissionGoods.FirstOrDefault(good =>
                good != null && good.GetMissionIndex() == -1);
            return firstNonMission;
        }

        // Mirrors CargoController's "Goods :: Boat" list (GameState.lastBoat, ValidateGood),
        // minus cargo the player keeps aboard (KEPT mark) and cargo nailed down.
        private static Good GetTopBoatGood(object ui)
        {
            if (validateGoodMethod == null || itemsOnBoatField == null)
                return null;
            var boat = GameState.lastBoat;
            if (boat == null)
                return null;
            var mass = boat.GetComponent<BoatMass>();
            if (mass == null || !(itemsOnBoatField.GetValue(mass) is List<ItemRigidbody> items))
                return null;

            var goods = new List<Good>();
            foreach (var body in items)
            {
                var item = body ? body.GetShipItem() : null;
                if (!item || item.nailed || item.held != null)
                    continue;
                var good = item.GetComponent<Good>();
                if (good == null || SupercargoTradeService.IsMarkedKeep(item))
                    continue;
                if (!(bool)validateGoodMethod.Invoke(ui, new object[] { good }))
                    continue;
                goods.Add(good);
            }

            if (PlayerMissions.missions != null)
            {
                foreach (var mission in PlayerMissions.missions)
                {
                    if (mission == null)
                        continue;
                    var missionGood = goods.FirstOrDefault(good => good.GetMissionIndex() == mission.missionIndex);
                    if (missionGood != null)
                        return missionGood;
                }
            }

            return goods.FirstOrDefault(good => good.GetMissionIndex() == -1);
        }

        private static List<Good> GetGoods(FieldInfo field, object ui)
        {
            var goods = field.GetValue(isLegacyVersion ? null : ui) as IEnumerable<Good>;
            if (goods == null)
                return new List<Good>();
            return goods.Where(good => good != null).ToList();
        }
    }

    internal static class ProfitPercentGate
    {
        private static readonly string[] ColumnNames =
        {
            "productionText", "percentText", "perPoundText",
            "bdBestDeals", "bdPercent", "bdPerPound", "bdAbsolute"
        };

        private static readonly FieldInfo textProfitField =
            AccessTools.Field(typeof(EconomyUI), "textProfit");

        // Runs after ProfitPercent's postfix on EconomyUI.ShowGoodPage.
        // Clears the mod columns and strips color tags from the base profit column.
        public static void ShowGoodPagePostfix()
        {
            if (!ModIntegrations.ShouldManageExternalModFeatures()) return;
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null) return;
            if (CrewRoleAvailability.HasAwakeCrew(ShipRole.Supercargo)) return;
            ClearProfitColumns();
            StripProfitColors();
        }

        private static void ClearProfitColumns()
        {
            if (EconomyUI.instance == null) return;
            var detailsUI = EconomyUI.instance.transform
                .Find("good details (right panel)")
                ?.Find("details UI");
            if (detailsUI == null) return;

            foreach (var name in ColumnNames)
            {
                var tm = detailsUI.Find(name)?.GetComponent<TextMesh>();
                if (tm != null) tm.text = "";
            }
            detailsUI.Find("highlightBar")?.gameObject.SetActive(false);
        }

        private static void StripProfitColors()
        {
            if (EconomyUI.instance == null) return;
            var tm = textProfitField?.GetValue(EconomyUI.instance) as TextMesh;
            if (tm == null) return;
            tm.text = Regex.Replace(tm.text, @"<[^>]+>", "");
        }
    }

    internal static class CrewRoleAvailability
    {
        internal static bool HasAwakeCrew(ShipRole role)
        {
            var mgr = VirtualCrewManager.Instance;
            return mgr != null && (CrewBoatContextResolver.Scope != null ? Has(role) : mgr.Crew.Any(c =>
                c.Role == role
                && !c.IsExhausted
                && !(c.CurrentTask?.IsRest ?? false)));
        }

        /// <summary>Anyone with the role on the ship being worked for (<see cref="CrewBoatContextResolver.For"/>).</summary>
        internal static bool Has(ShipRole role)
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null)
                return false;
            var other = CrewBoatContextResolver.Scope;
            var crew = other != null ? FlotillaShips.PostedTo(VesselIdentity.KeyFor(other.TopBoat)) : mgr.Crew;
            return crew.Any(c => c.Role == role);
        }
    }
}
