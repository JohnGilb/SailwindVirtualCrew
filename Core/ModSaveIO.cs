using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Json;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Builds the mod's save data from live state and restores live state from it. Used by the game's save and
    /// load (SaveLoadPatches) and by hot reload, which hands one generation's state to the next in memory.
    ///
    /// The save is JSON (architecture step 8): a versioned envelope around <see cref="VirtualCrewSaveData"/>, written
    /// with the core's <see cref="JsonData"/> and stored by ModSaveBackups as a string. Since version 2 (step 6) the
    /// data is in one section per service (<see cref="SectionLayout"/>); version 1 held the members flat. Saves from
    /// before step 8 hold the BinaryFormatter object itself. All of them still load, and the next save writes the
    /// current version. Sections this build does not know are kept and written back.
    /// </summary>
    internal static class ModSaveIO
    {
        internal const string SaveFormat = "SailwindVirtualCrew";
        /// <summary>Raise when a change needs converting old saves; <see cref="FromJson"/> is where that goes.</summary>
        internal const int SaveVersion = 2;

        /// <summary>Each service's section of the save and the members it holds (version 2).</summary>
        internal static readonly Dictionary<string, string[]> SectionLayout = new Dictionary<string, string[]>
        {
            { "settings", new[]
                {
                    "firstOfficerSettingsVersion", "firstOfficerAutoTrimEnabled", "firstOfficerStandingOrdersEnabled",
                    "firstOfficerStandingOrdersStoodDown",
                    "firstOfficerDestinationWindPoints", "firstOfficerDestinationWear", "firstOfficerMaxHeelDegrees", "flotillaFormation", "flotillaKeepTogether",
                    "stewardSettingsVersion", "stewardThirstLimitPercent", "stewardHungerLimitPercent", "stewardTuckInEnabled",
                    "stewardSoupEnabled", "stewardHailMask", "stewardRouseEnabled", "stewardRouseHour", "stewardThrowOutRotten",
                    "stewardColdPillowEnabled", "stewardWakeUpCallEnabled",
                    "supercargoLoadDirection", "supercargoHireDockhands", "supercargoLayerEnclosedHolds", "supercargoStandFirstLayer",
                    "supercargoTradeWeightLimit", "supercargoTradeHoldShare", "supercargoTradeNote",
                    "supercargoTradeOrder", "supercargoTradeAutomatic", "supercargoSellAutomatic", "supercargoSalaryReserveDays",
                    "pilotWindResponsePoints", "pilotStaysOffHelm", "lookoutRingBellForShips", "lookoutLeaveShipsOut", "lookoutNearestOnly", "lookoutSightingPolicies", "navigatorDisallowedInstruments", "navigatorDisallowedInstrumentIds",
                    "maintenanceSettingsVersion", "maintenanceBailOneDeckhandThresholdPercent",
                    "maintenanceBailTwoDeckhandsThresholdPercent", "maintenanceBailAllDeckhandsThresholdPercent",
                    "maintenanceLanternAutoEnabled", "maintenanceLanternRefillEnabled",
                    "maintenanceLanternLightHour", "maintenanceLanternExtinguishHour",
                    "maintenanceCaulkEnabled", "maintenanceCaulkStartDamagePercent",
                }
            },
            { "roster", new[] { "shipCrew", "panicRemainingSeconds" } },
            { "ports", new[] { "portCrewPools", "portCrewHolds", "lastPortCrewRefreshDay" } },
            { "payroll", new[] { "totalSalaryPay", "totalSalaryPayByCurrency", "totalSharePayByCurrency", "cargoPayRecords", "payUnpaidDays", "payLastShareDay" } },
            { "lookout", new[] { "lookoutCertainties", "lookoutIdentifiedNames", "lookoutIgnoredUntil" } },
            { "navigator", new[] { "visitedPorts", "landedIslands", "givenIslandNames", "navigatorToolScan", "navigatorIslandMap", "navigatorWorldMapSeen", "navigatorVoyageTrack", "navigatorLastPort", "navigatorBoardLedger", "navigatorReckoning", "navigatorSessions" } },
            { "navigatorMaps", new[] { "navigatorMaps", "islandSurveys", "scrollCases", "coastlines" } },
            { "quartermaster", new[] { "quartermasterWaterRefillNextAllowedDay", "crateOwners", "quartermasterSettingsVersion", "quartermasterKeptMask", "quartermasterFoodDays", "quartermasterFirewood", "quartermasterHooks", "quartermasterModStores", "quartermasterAutomatic", "quartermasterResupplyNextAllowedMinute" } },
            { "trade", new[] { "tradePriceBook" } },
            { "vessels", new[] { "vessels", "activeVessel" } },
            { "piloting", new[] { "piloting" } },
            { "windows", new[] { "windowPositions", "windowVisibility" } },
            { "mooring", new[] { "tendedMooringLines" } },
            { "shoreLeave", new[] { "shoreLeave" } },
            { "flotilla", new[] { "dispatches" } },
        };

        public sealed class SaveEnvelope
        {
            public string format;
            public int version;
            /// <summary>Version 2: sections by name; version 1: the save's members, flat.</summary>
            public object data;
        }

        // Sections a newer version or another mod wrote, kept from the last load so the next save writes them back.
        private static Dictionary<string, object> _unknownSections;

        internal static string ToJson(VirtualCrewSaveData data)
        {
            var sections = SaveSections.Split(JsonData.Members(data), SectionLayout, _unknownSections);
            return JsonData.Serialize(new SaveEnvelope { format = SaveFormat, version = SaveVersion, data = sections });
        }

        internal static VirtualCrewSaveData FromJson(string json)
        {
            var envelope = JsonData.Deserialize<SaveEnvelope>(json);
            if (envelope == null || envelope.format != SaveFormat)
                throw new FormatException("not a Virtual Crew save");
            if (envelope.version > SaveVersion)
                CrewDebugLog.Warn("Save", "Save version " + envelope.version + " is newer than this mod (" + SaveVersion + "); loading what it understands.");
            if (!(envelope.data is Dictionary<string, object> tree))
                return null;

            var flat = tree;
            _unknownSections = null;
            if (envelope.version >= 2)
            {
                flat = SaveSections.Merge(tree, SectionLayout, out var unknown);
                _unknownSections = unknown.Count > 0 ? unknown : null;
            }
            return (VirtualCrewSaveData)JsonData.FromTree(flat, typeof(VirtualCrewSaveData));
        }

        /// <summary>
        /// What ModSaveBackups handed back: a JSON string (since step 8) or a pre-step-8 BinaryFormatter object.
        /// Null when it is neither.
        /// </summary>
        internal static VirtualCrewSaveData FromStored(object stored, out string kind)
        {
            switch (stored)
            {
                case string json:
                    kind = "json";
                    return FromJson(json);
                case VirtualCrewSaveData legacy:
                    kind = "legacy binary";
                    return legacy;
                default:
                    kind = stored?.GetType().FullName ?? "nothing";
                    return null;
            }
        }

        private static Dictionary<string, float[]> _loadedWindowPositions;
        private static Dictionary<string, bool> _loadedWindowVisibility;

        internal static VirtualCrewSaveData Capture()
        {
            var runtime = CrewRuntime.Current;
            var mgr = VirtualCrewManager.Instance;

            mgr.AdoptCrewAddedDirectly();
            // Sync the current vessel's user-created groups into AllVesselsData before serialising.
            mgr.StoreCurrentSailGroups();

            CargoAreaPainter.WriteToSaveData(mgr.AllVesselsData);

            var windows = UI.WindowLayoutStore.Read();

            var data = new VirtualCrewSaveData
            {
                firstOfficerSettingsVersion = 1,
                firstOfficerAutoTrimEnabled = mgr.FirstOfficerAutoTrimEnabled,
                firstOfficerStandingOrdersEnabled = mgr.FirstOfficerStandingOrdersEnabled,
                firstOfficerStandingOrdersStoodDown = mgr.FirstOfficerStandingOrdersEnabled && mgr.Settings.FirstOfficer.StandingOrdersStoodDown,
                firstOfficerDestinationWear = mgr.FirstOfficerDestinationWear,
                firstOfficerMaxHeelDegrees = mgr.FirstOfficerMaxHeelDegrees,
                flotillaFormation = (int)mgr.Settings.Flotilla.Formation,
                flotillaKeepTogether = mgr.Settings.Flotilla.KeepTogether,
                stewardSettingsVersion = StewardSettings.CurrentVersion,
                stewardSoupEnabled = mgr.Settings.Steward.PreferSoup,
                stewardHailMask = mgr.Settings.Steward.HailMask,
                stewardRouseEnabled = mgr.Settings.Steward.RouseEnabled,
                stewardRouseHour = mgr.Settings.Steward.RouseHour,
                stewardThrowOutRotten = mgr.Settings.Steward.ThrowOutRotten,
                stewardColdPillowEnabled = mgr.Settings.Steward.ColdPillowEnabled,
                stewardWakeUpCallEnabled = mgr.Settings.Steward.WakeUpCallEnabled,
                supercargoLoadDirection = (int)mgr.Settings.Supercargo.LoadDirection,
                supercargoHireDockhands = mgr.Settings.Supercargo.HireDockhands,
                supercargoLayerEnclosedHolds = mgr.Settings.Supercargo.LayerEnclosedHolds,
                supercargoStandFirstLayer = mgr.Settings.Supercargo.StandFirstLayer,
                supercargoTradeWeightLimit = mgr.Settings.Supercargo.TradeWeightLimit,
                supercargoTradeHoldShare = mgr.Settings.Supercargo.TradeHoldShare,
                supercargoTradeNote = mgr.Settings.Supercargo.TradeNote,
                supercargoTradeOrder = mgr.Settings.Supercargo.TradeOrder,
                supercargoTradeAutomatic = mgr.Settings.Supercargo.TradeAutomatic,
                supercargoSellAutomatic = mgr.Settings.Supercargo.SellAutomatic,
                supercargoSalaryReserveDays = mgr.Settings.Supercargo.SalaryReserveDays,
                tradePriceBook = mgr.PriceBook.Snapshot(),
                pilotWindResponsePoints = mgr.PilotWindResponsePoints,
                pilotStaysOffHelm = !mgr.Settings.Pilot.TakesHelmBack,
                lookoutRingBellForShips = mgr.Settings.Lookout.RingBellForShips,
                lookoutLeaveShipsOut = mgr.Settings.Lookout.LeaveShipsOut,
                lookoutNearestOnly = mgr.Settings.Lookout.NearestOnly,
                lookoutSightingPolicies = mgr.Settings.Lookout.SaveSightingPolicies(),
                navigatorDisallowedInstrumentIds = mgr.Settings.Navigator.SaveDisallowed(),
                navigatorDisallowedInstruments = mgr.Settings.Navigator.DisallowedMask,
                quartermasterSettingsVersion = QuartermasterSettings.CurrentVersion,
                quartermasterKeptMask = mgr.Settings.Quartermaster.KeptMask,
                quartermasterModStores = mgr.Settings.Quartermaster.SaveModAmounts(),
                quartermasterFoodDays = mgr.Settings.Quartermaster.Amount(SupplyAmount.Food),
                quartermasterFirewood = mgr.Settings.Quartermaster.Amount(SupplyAmount.Firewood),
                quartermasterHooks = mgr.Settings.Quartermaster.Amount(SupplyAmount.Hooks),
                quartermasterAutomatic = mgr.Settings.Quartermaster.Automatic,
                quartermasterResupplyNextAllowedMinute = mgr.Resupplies.Snapshot(),
                stewardThirstLimitPercent = mgr.StewardThirstLimitPercent,
                stewardHungerLimitPercent = mgr.StewardHungerLimitPercent,
                stewardTuckInEnabled = mgr.StewardTuckInEnabled,
                maintenanceSettingsVersion = MaintenanceSettings.CurrentVersion,
                maintenanceBailOneDeckhandThresholdPercent = mgr.MaintenanceBailOneDeckhandThresholdPercent,
                maintenanceBailTwoDeckhandsThresholdPercent = mgr.MaintenanceBailTwoDeckhandsThresholdPercent,
                maintenanceBailAllDeckhandsThresholdPercent = mgr.MaintenanceBailAllDeckhandsThresholdPercent,
                maintenanceLanternAutoEnabled = mgr.MaintenanceLanternAutoEnabled,
                maintenanceLanternRefillEnabled = mgr.MaintenanceLanternRefillEnabled,
                maintenanceLanternLightHour = mgr.MaintenanceLanternLightHour,
                maintenanceLanternExtinguishHour = mgr.MaintenanceLanternExtinguishHour,
                maintenanceCaulkEnabled = mgr.MaintenanceCaulkEnabled,
                maintenanceCaulkStartDamagePercent = mgr.MaintenanceCaulkStartDamagePercent,
                vessels      = new Dictionary<string, VesselSaveData>(mgr.AllVesselsData),
                shipCrew     = mgr.Roster.All.Select(c => c.ToSaveData()).ToList(),
                activeVessel = VesselIdentity.ActiveKeyForSave(),
                portCrewPools = mgr.PortCrewPools.ToDictionary(
                    kv => kv.Key,
                    kv => kv.Value.Select(c => c.ToSaveData()).ToList()),
                portCrewHolds = mgr.PortPools.Holds.ToDictionary(kv => kv.Key, kv => kv.Value),
                // Without windows (-vcNoWindows) keep what was loaded rather than saving an empty layout.
                windowPositions = runtime.HasWindows ? windows.positions : _loadedWindowPositions,
                windowVisibility = runtime.HasWindows ? windows.open : _loadedWindowVisibility,
                // Older builds read only totalSalaryPay, which was always Al'Ankh Lions.
                totalSalaryPay = mgr.TotalSalaryPayByCurrency[0],
                totalSalaryPayByCurrency = mgr.TotalSalaryPayByCurrency.ToArray(),
                totalSharePayByCurrency = mgr.TotalSharePayByCurrency != null
                    ? mgr.TotalSharePayByCurrency.ToArray()
                    : new int[4],
                cargoPayRecords = mgr.GetCargoPayRecordsSnapshot(),
                payUnpaidDays = mgr.Payroll.UnpaidDays,
                payLastShareDay = mgr.Payroll.LastShareDay,
                lastPortCrewRefreshDay = mgr.LastPortCrewRefreshDay,
                lookoutCertainties = mgr.GetLookoutCertaintySnapshot(),
                lookoutIdentifiedNames = mgr.GetLookoutIdentifiedNamesSnapshot(),
                lookoutIgnoredUntil = mgr.GetLookoutIgnoredUntilSnapshot(),
                visitedPorts = mgr.GetVisitedPortsSnapshot(),
                landedIslands = mgr.NavigatorLog.LandedIslandsSnapshot(),
                givenIslandNames = mgr.NavigatorLog.GivenNamesSnapshot(),
                quartermasterWaterRefillNextAllowedDay = mgr.GetQuartermasterWaterRefillSnapshot(),
                crateOwners = mgr.CrateOwners.Snapshot(),
                navigatorToolScan = runtime.NavigatorTools.GetSaveData(),
                navigatorIslandMap = mgr.GetNavigatorIslandMapSnapshot(),
                navigatorWorldMapSeen = mgr.NavigatorLog.WorldMapSeen,
                piloting = runtime.Autopilot.GetPilotingSaveData(),
                panicRemainingSeconds = (float)(mgr.Alerts?.Remaining(VirtualCrewManager.AllHandsAlertId) ?? 0),
                tendedMooringLines = MooringLineTender.Capture(),
                shoreLeave = ShoreLeave.CaptureSave(),
                dispatches = DispatchOffice.Capture(),
                navigatorBoardLedger = ScrambledSeasCharting.Ledger.Snapshot(),
            };
            runtime.NavigatorMaps.Capture(data);
            return data;
        }

        internal static void Restore(VirtualCrewSaveData data)
        {
            var runtime = CrewRuntime.Current;
            if (data.vessels != null)
                VirtualCrewManager.Instance.AllVesselsData = data.vessels;
            VesselIdentity.Remember(data.activeVessel);
            VirtualCrewManager.Instance.RestoreShipCrew(data.shipCrew);
            VirtualCrewManager.Instance.RestorePanic(data.panicRemainingSeconds);
            // Holds aren't saved: a mod takes its holds again in the game it finds itself in.
            runtime?.Core.Controls.Clear();
            // Nor are triggers' conditions: "grappled" in the last game says nothing of this one.
            runtime?.Core.Triggers.ClearConditions();
            VirtualCrewManager.Instance.RestorePortPools(data.portCrewPools);
            VirtualCrewManager.Instance.PortPools.RestoreHolds(data.portCrewHolds);
            VirtualCrewManager.Instance.RestorePortCrewRefreshDay(data.lastPortCrewRefreshDay);
            VirtualCrewManager.Instance.RestorePayData(data.totalSalaryPay, data.totalSalaryPayByCurrency, data.totalSharePayByCurrency, data.cargoPayRecords,
                data.payUnpaidDays, data.payLastShareDay);
            VirtualCrewManager.Instance.RestoreFirstOfficerSettings(
                data.firstOfficerSettingsVersion,
                data.firstOfficerAutoTrimEnabled,
                data.firstOfficerStandingOrdersEnabled,
                data.firstOfficerStandingOrdersStoodDown,
                data.firstOfficerDestinationWear);
            VirtualCrewManager.Instance.RestoreFirstOfficerMaxHeel(data.firstOfficerMaxHeelDegrees);
            VirtualCrewManager.Instance.Settings.Flotilla.Formation = FormationRules.FromSaved(data.flotillaFormation);
            VirtualCrewManager.Instance.Settings.Flotilla.KeepTogether = data.flotillaKeepTogether;
            VirtualCrewManager.Instance.RestoreStewardSettings(data.stewardSettingsVersion, data.stewardThirstLimitPercent, data.stewardHungerLimitPercent,
                data.stewardTuckInEnabled);
            VirtualCrewManager.Instance.Settings.Steward.RestorePolicies(data.stewardSettingsVersion, data.stewardSoupEnabled,
                data.stewardHailMask < 0 ? StewardSettings.DefaultHailMask : data.stewardHailMask);
            VirtualCrewManager.Instance.Settings.Steward.RestoreRouse(data.stewardSettingsVersion, data.stewardRouseEnabled,
                data.stewardRouseHour);
            VirtualCrewManager.Instance.Settings.Steward.RestoreThrowOutRotten(data.stewardSettingsVersion, data.stewardThrowOutRotten);
            VirtualCrewManager.Instance.Settings.Steward.ColdPillowEnabled = data.stewardColdPillowEnabled;
            VirtualCrewManager.Instance.Settings.Steward.WakeUpCallEnabled = data.stewardWakeUpCallEnabled;
            VirtualCrewManager.Instance.Settings.Supercargo.RestorePolicies(data.supercargoLoadDirection);
            VirtualCrewManager.Instance.Settings.Supercargo.HireDockhands = data.supercargoHireDockhands;
            VirtualCrewManager.Instance.Settings.Supercargo.LayerEnclosedHolds = data.supercargoLayerEnclosedHolds;
            VirtualCrewManager.Instance.Settings.Supercargo.StandFirstLayer = data.supercargoStandFirstLayer;
            VirtualCrewManager.Instance.Settings.Supercargo.RestoreTrade(data.supercargoTradeWeightLimit, data.supercargoTradeHoldShare, data.supercargoTradeNote,
                data.supercargoTradeOrder, data.supercargoTradeAutomatic);
            VirtualCrewManager.Instance.Settings.Supercargo.SellAutomatic = data.supercargoSellAutomatic;
            VirtualCrewManager.Instance.Settings.Supercargo.SalaryReserveDays = data.supercargoSalaryReserveDays;
            TradeErrand.Clear();
            VirtualCrewManager.Instance.PriceBook.Restore(data.tradePriceBook);
            VirtualCrewManager.Instance.Settings.Pilot.RestorePolicies(data.pilotWindResponsePoints, data.firstOfficerDestinationWindPoints);
            VirtualCrewManager.Instance.Settings.Pilot.TakesHelmBack = !data.pilotStaysOffHelm;
            VirtualCrewManager.Instance.Settings.Lookout.RingBellForShips = data.lookoutRingBellForShips;
            VirtualCrewManager.Instance.Settings.Lookout.LeaveShipsOut = data.lookoutLeaveShipsOut;
            VirtualCrewManager.Instance.Settings.Lookout.NearestOnly = data.lookoutNearestOnly;
            VirtualCrewManager.Instance.Settings.Lookout.RestoreSightingPolicies(data.lookoutSightingPolicies);
            VirtualCrewManager.Instance.Settings.Navigator.RestorePolicies(data.navigatorDisallowedInstrumentIds, data.navigatorDisallowedInstruments);
            VirtualCrewManager.Instance.Settings.Quartermaster.Restore(data.quartermasterSettingsVersion, data.quartermasterKeptMask,
                data.quartermasterFoodDays, data.quartermasterFirewood, data.quartermasterHooks, data.quartermasterAutomatic);
            VirtualCrewManager.Instance.Settings.Quartermaster.RestoreModAmounts(data.quartermasterModStores);
            VirtualCrewManager.Instance.Resupplies.Restore(data.quartermasterResupplyNextAllowedMinute);
            VirtualCrewManager.Instance.RestoreMaintenanceSettings(
                data.maintenanceSettingsVersion,
                data.maintenanceBailOneDeckhandThresholdPercent,
                data.maintenanceBailTwoDeckhandsThresholdPercent,
                data.maintenanceBailAllDeckhandsThresholdPercent,
                data.maintenanceLanternAutoEnabled,
                data.maintenanceLanternRefillEnabled,
                data.maintenanceLanternLightHour,
                data.maintenanceLanternExtinguishHour,
                data.maintenanceCaulkEnabled,
                data.maintenanceCaulkStartDamagePercent);
            VirtualCrewManager.Instance.StoreLookoutCertainties(WithoutSharedKey(data.lookoutCertainties));
            VirtualCrewManager.Instance.StoreLookoutIdentifiedNames(WithoutSharedKey(data.lookoutIdentifiedNames));
            VirtualCrewManager.Instance.StoreLookoutIgnoredUntil(WithoutSharedKey(data.lookoutIgnoredUntil));
            VirtualCrewManager.Instance.StoreVisitedPorts(data.visitedPorts);
            VirtualCrewManager.Instance.StoreIslandLandings(data.landedIslands, data.givenIslandNames);
            VirtualCrewManager.Instance.StoreQuartermasterWaterRefills(data.quartermasterWaterRefillNextAllowedDay);
            VirtualCrewManager.Instance.CrateOwners.Restore(data.crateOwners);
            VirtualCrewManager.Instance.StoreNavigatorIslandMap(WithoutSharedKey(data.navigatorIslandMap));
            VirtualCrewManager.Instance.NavigatorLog.WorldMapSeen = data.navigatorWorldMapSeen;
            runtime.NavigatorTools.RestoreSaveData(data.navigatorToolScan);
            runtime.Autopilot.RestorePilotingSaveData(data.piloting);
            runtime.NavigatorMaps.Restore(data);
            MooringLineTender.Restore(data.tendedMooringLines);
            ShoreLeave.RestoreSave(data.shoreLeave);
            DispatchOffice.Restore(data.dispatches);
            ScrambledSeasCharting.Ledger.Restore(data.navigatorBoardLedger);
            ScrambledSeasCharting.ForgetChecks();
            _loadedWindowPositions = WindowKeys.Current(data.windowPositions);
            _loadedWindowVisibility = WindowKeys.Current(data.windowVisibility);
            UI.WindowLayoutStore.OnSaveLoaded(_loadedWindowPositions, _loadedWindowVisibility);
        }

        /// <summary>
        /// Without "scene:0", which every Terra Incognita island shared before they got keys of their own: what was
        /// recorded under it belongs to no one island, so it is dropped.
        /// </summary>
        private static Dictionary<string, T> WithoutSharedKey<T>(Dictionary<string, T> byIslandKey)
        {
            if (byIslandKey == null || !byIslandKey.ContainsKey(IslandNames.RetiredSharedKey))
                return byIslandKey;
            var copy = new Dictionary<string, T>(byIslandKey);
            copy.Remove(IslandNames.RetiredSharedKey);
            return copy;
        }

        // ------------------------------------------------------------------ hot reload hand-over

        /// <summary>Serialises this generation's state for the next one (called by the harness through reflection).</summary>
        internal static byte[] CaptureForReload()
        {
            VirtualCrewManager.Instance.SettleHaulSellRequestsForSave();
            return Encoding.UTF8.GetBytes(ToJson(Capture()));
        }

        /// <summary>
        /// Restores state captured by another generation. The hand-over is the save's JSON, which names no
        /// assembly, so it reads the same whatever each generation's assembly is called.
        /// </summary>
        internal static void RestoreAfterReload(byte[] bytes)
        {
            Restore(FromJson(Encoding.UTF8.GetString(bytes)));
            CrewRuntime.Current?.RequestEmbarkedVesselScan();
        }
    }
}
