using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew
{
    public sealed class VirtualCrewManager
    {
        public bool isCrewActive { get; set; }
        private List<ICommonSailActions> allSails;
        private List<SimpleSail> simpleSails;
        private List<DualSheetSail> dualSheetSails;
        private List<DualSheetSail> squareSails;
        public Dictionary<GPButtonRopeWinch, float> winchInstructions;

        public List<Crewman> Crew { get; private set; }
        public List<WorkRequest> WorkRequests { get; private set; }
        public List<SailStorageRequest> SailStorageRequests { get; private set; }
        public List<TrimRequest> TrimRequests { get; private set; }
        public List<JibTrimRequest> JibTrimRequests { get; private set; }
        public List<SquareTrimRequest> SquareTrimRequests { get; private set; }
        public List<NavigateRequest> NavigateRequests { get; private set; }
        public List<BailRequest>     BailRequests     { get; private set; }
        public List<SwabDecksRequest> SwabDecksRequests { get; private set; }
        public List<MooringRequest>  MooringRequests  { get; private set; }
        public List<HaulSellRequest> HaulSellRequests { get; private set; }
        public List<HaulLoadRequest> HaulLoadRequests { get; private set; }
        public List<SleepRequest>    SleepRequests    { get; private set; }
        public List<LanternRequest> LanternRequests { get; private set; }
        public List<LanternRefillRequest> LanternRefillRequests { get; private set; }
        public List<StewardWaterRequest> StewardWaterRequests { get; private set; }
        public List<StewardFoodRequest> StewardFoodRequests { get; private set; }
        public StewardPhilosophyRequest ActiveStewardPhilosophyRequest { get; private set; }
        public StewardTuckInRequest ActiveStewardTuckInRequest { get; private set; }
        public int ActiveSwabDecksRequestCount => SwabDecksRequests.Count(r => r.Status != WorkRequestStatus.Complete);
        public int SwabDecksRequestCapacity => Crew.Count(IsDeckhandCapable);
        public Dictionary<GPButtonRopeWinch, WinchTarget> crewWinchInstructions;

        private readonly System.Random rng = new System.Random();
        private const float NavigatorWakeStaminaRatio = 0.33f;
        private const float OffShiftSleepStaminaRatio = 0.8f;
        private const float FirstOfficerTrimIntervalHours = 2f;
        private const float FirstOfficerStandingOrderReturnDelayHours = 1f;
        // Special standing-order triggers must hold for this many consecutive ticks (seconds) so a
        // single wave roll doesn't fire them, and re-arm only once the reading drops past a margin.
        private const int StandingOrderSpecialTriggerSustainTicks = 3;
        private const float StandingOrderHeelRearmMarginDegrees = 5f;
        private const float StandingOrderWaterRearmMarginPercent = 5f;
        private const float DayShiftStartHour = 6f;
        private const float NightShiftStartHour = 18f;
        private const float ShiftSleepDelayHours = 5f / 60f;
        private const float NavigatorMapNoonWindowHours = 1f;
        private const float NavigatorMapIslandRangeMeters = 500f;
        private const float StewardSourceScanCooldownSeconds = 10f;
        private const float StewardTuckInEnergyPercent = 5f;
        private const float StewardTuckInSuppressGameMinutes = 10f;
        private const float LanternAutoScanIntervalSeconds = 30f;
        private const float LanternRefillScanIntervalGameHours = 1f;
        private const float DefaultLanternLightHour = 18f;
        private const float DefaultLanternExtinguishHour = 6f;
        private const int MaxNavigationResults = 3;
        private const int MaxFirstOfficers = 2;
        private float _lastFirstOfficerLocalTime = -1f;
        private float _lastFirstOfficerTrimGameHours = -1f;
        private StandingOrderWindState _lastStandingOrdersIssuedState = StandingOrderWindState.None;
        private StandingOrderWindState _previousStandingOrdersIssuedState = StandingOrderWindState.None;
        private StandingOrderWindState _pendingStandingOrdersReturnState = StandingOrderWindState.None;
        private StandingOrderWindState _lastStandingOrdersObservedState = StandingOrderWindState.None;
        private float _standingOrdersReturnStartedGameHours = -1f;
        private readonly Dictionary<StandingOrderWindState, int> _specialStandingOrderSustainTicks =
            new Dictionary<StandingOrderWindState, int>();
        private readonly HashSet<StandingOrderWindState> _firedSpecialStandingOrders =
            new HashSet<StandingOrderWindState>();
        private float _lastShiftLocalTime = -1f;
        private PilotTask _pilotShiftHandoffTask;
        private float _nextStewardWaterSourceScanRealtime;
        private float _nextStewardFoodSourceScanRealtime;
        private float _nextStewardTuckInBedScanRealtime;
        private float _stewardTuckInSuppressedUntilGameHours = -1f;
        private float _nextLanternAutoScanRealtime;
        private float _lastLanternRefillScanGameHours = -1f;
        private bool? _lastLanternWantedLit;
        private readonly Dictionary<NavigationMethod, float> navigationToolCooldownEnd = new Dictionary<NavigationMethod, float>();
        private readonly Dictionary<NavigationMethod, float> navigationToolCooldownTotal = new Dictionary<NavigationMethod, float>();
        private readonly List<string> recentNavigationResults = new List<string>();

        public Dictionary<string, VesselSaveData> AllVesselsData { get; set; }
        public string CurrentVesselKey { get; private set; }
        public Dictionary<string, float> LookoutCertainties { get; private set; }
        public Dictionary<string, string> LookoutIdentifiedNames { get; private set; }
        public Dictionary<string, float> LookoutIgnoredUntil { get; private set; }
        public Dictionary<string, bool> VisitedPorts { get; private set; }
        public Dictionary<string, NavigatorIslandMapEntrySaveData> NavigatorIslandMap { get; private set; }
        public float LookoutSpyglassZoom { get; private set; } = 1f;
        public bool LookoutSpyglassScanned { get; private set; }
        public bool FirstOfficerAutoTrimEnabled { get; private set; } = true;
        public bool FirstOfficerStandingOrdersEnabled { get; private set; }
        public float StewardThirstLimitPercent { get; private set; } = 50f;
        public float StewardHungerLimitPercent { get; private set; } = 50f;
        public bool StewardTuckInEnabled { get; private set; }
        public float MaintenanceBailOneDeckhandThresholdPercent { get; private set; } = 15f;
        public float MaintenanceBailTwoDeckhandsThresholdPercent { get; private set; } = 35f;
        public float MaintenanceBailAllDeckhandsThresholdPercent { get; private set; } = 66f;
        public bool MaintenanceLanternAutoEnabled { get; private set; } = true;
        // Local hours (0-24) at which automatic lantern service lights and extinguishes lanterns.
        public float MaintenanceLanternLightHour { get; private set; } = DefaultLanternLightHour;
        public float MaintenanceLanternExtinguishHour { get; private set; } = DefaultLanternExtinguishHour;
        public bool MaintenanceLanternRefillEnabled { get; private set; } = true;

        public List<SailGroup> SailGroups { get; private set; }
        public SailGroup AllSailsGroup { get; private set; }
        public SailGroup SelectedGroup { get; set; }

        public Port CurrentPort { get; private set; }
        public PortDude CurrentPortDude { get; private set; }
        public List<Crewman> AvailableAtPort { get; private set; } = new List<Crewman>();
        public Dictionary<string, List<Crewman>> PortCrewPools { get; private set; } = new Dictionary<string, List<Crewman>>();
        private Dictionary<string, bool> portIsHub = new Dictionary<string, bool>();
        public int LastPortCrewRefreshDay { get; private set; } = -1;
        private float _lastGlobalTime = -1f;
        private float _lastLookoutPassiveDecayGameHours = -1f;

        private const int SalaryCurrency = 0;
        private const int SalaryPerCrewPerDay = 10;
        private const int PortCrewRefreshIntervalDays = 7;
        private const int QuartermasterWaterRefillCooldownDays = 7;
        private const float PortDudeHireTriggerPadding = 5f;
        private const float PortDudeHireFallbackRange = 100f;
        private const float WaterLiquidIndex = 1f;
        private const float BarrelCapacityThreshold = 30f;
        private const float BailMugUnits = 3f;
        private const float BailBucketUnits = 10f;

        public int TotalSalaryPay { get; private set; }
        public int[] TotalSharePayByCurrency { get; private set; }
        public Dictionary<int, CargoPaySaveData> CargoPayRecords { get; private set; }
        public int DailySalaryPay => Crew.Count * SalaryPerCrewPerDay;
        public int CrewProfitSharePercent => Crew.Sum(c => GetProfitSharePercent(c.Role));
        private Dictionary<string, int> quartermasterWaterRefillNextAllowedDay;

        private static readonly string[] CrewNamePool =
        {
            "Tobias", "Margot", "Fletcher", "Isolde", "Crispin", "Rowena",
            "Aldric", "Sybil", "Oswin", "Heloise", "Gareth", "Mira",
            "Leofric", "Petra", "Hadwin", "Cecily", "Wulfric", "Aveline",
            "Godwin", "Elspeth", "Thurstan", "Mathilda", "Eadric", "Beatrix"
        };

        // The female names among the crew pool and the starting crew. A crewman with one gets a female body by
        // default (the player can change it in the appearance editor).
        private static readonly HashSet<string> FemaleCrewNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Margot", "Isolde", "Rowena", "Sybil", "Heloise", "Mira",
            "Petra", "Cecily", "Aveline", "Elspeth", "Mathilda", "Beatrix",
            "Margit"
        };

        // Matches any word of the name, so a renamed "FO Mathilda" still counts.
        internal static bool IsFemaleCrewName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;

            foreach (var word in name.Split(' ', '-', '\''))
            {
                if (FemaleCrewNames.Contains(word.Trim()))
                    return true;
            }
            return false;
        }

        public string CurrentVesselFriendlyName
        {
            get
            {
                if (CurrentVesselKey == null) return null;
                return AllVesselsData.TryGetValue(CurrentVesselKey, out var d) ? d.friendlyName : null;
            }
        }

        public List<GPButtonRopeWinch> AnchorWinches { get; private set; }

        public IReadOnlyList<ICommonSailActions> AllSails => allSails;

        private VirtualCrewManager()
        {
            AllVesselsData = new Dictionary<string, VesselSaveData>();
            LookoutCertainties = new Dictionary<string, float>();
            LookoutIdentifiedNames = new Dictionary<string, string>();
            LookoutIgnoredUntil = new Dictionary<string, float>();
            VisitedPorts = new Dictionary<string, bool>();
            NavigatorIslandMap = new Dictionary<string, NavigatorIslandMapEntrySaveData>();
            SailGroups = new List<SailGroup>();
            Crew = new List<Crewman>();
            TotalSharePayByCurrency = new int[4];
            CargoPayRecords = new Dictionary<int, CargoPaySaveData>();
            quartermasterWaterRefillNextAllowedDay = new Dictionary<string, int>();
            Reset();
            Sun.OnNewDay += OnNewDay;
        }

        private void OnNewDay()
        {
            PayDailySalaries();
            if (ShouldRefreshPortCrewPools())
                RefreshPortCrewPools();
        }

        private bool ShouldRefreshPortCrewPools()
        {
            if (LastPortCrewRefreshDay < 0)
            {
                LastPortCrewRefreshDay = GameState.day;
                return false;
            }

            return GameState.day - LastPortCrewRefreshDay >= PortCrewRefreshIntervalDays;
        }

        private void PayDailySalaries()
        {
            if (Crew.Count == 0 || PlayerGold.currency == null || PlayerGold.currency.Length <= SalaryCurrency)
                return;

            int totalPaid = 0;
            for (int i = 0; i < Crew.Count; i++)
            {
                if (PlayerGold.currency[SalaryCurrency] <= 0)
                    break;

                int paid = Math.Min(SalaryPerCrewPerDay, PlayerGold.currency[SalaryCurrency]);
                PlayerGold.currency[SalaryCurrency] -= paid;
                totalPaid += paid;
            }

            if (totalPaid <= 0)
                return;

            TotalSalaryPay += totalPaid;
            LogCrewPayment(-totalPaid, SalaryCurrency);
        }

        public void RefreshPortCrewPools()
        {
            var ports = GetKnownPortHubFlags();
            if (ports.Count == 0)
                return;

            foreach (var kv in ports)
            {
                string key = kv.Key;
                bool hub = kv.Value;
                int count = hub ? 5 : 1;
                var pool = new List<Crewman>();
                for (int i = 0; i < count; i++)
                    pool.Add(GenerateRandomCrewman(hub));
                PortCrewPools[key] = pool;
                portIsHub[key] = hub;
                EnsureLegendaryCrewAtPort(key);
            }

            LastPortCrewRefreshDay = GameState.day;
            if (CurrentPort != null && PortCrewPools.TryGetValue(CurrentPort.GetPortName(), out var current))
                AvailableAtPort = current;
        }

        public int GetPortCrewRefreshDaysRemaining()
        {
            if (LastPortCrewRefreshDay < 0)
                return PortCrewRefreshIntervalDays;

            float refreshAtHours = (LastPortCrewRefreshDay + PortCrewRefreshIntervalDays) * 24f;
            float hoursRemaining = refreshAtHours - GetCurrentGameHours();
            if (hoursRemaining <= 0f)
                return 0;

            return (int)Math.Ceiling(hoursRemaining / 24f);
        }

        private Dictionary<string, bool> GetKnownPortHubFlags()
        {
            var ports = new Dictionary<string, bool>();

            if (Port.ports != null)
            {
                foreach (var port in Port.ports)
                {
                    if (port == null) continue;
                    string name = port.GetPortName();
                    if (!string.IsNullOrEmpty(name))
                        ports[name] = port.hubPort;
                }
            }

            if (CurrentPort != null)
                ports[CurrentPort.GetPortName()] = CurrentPort.hubPort;

            foreach (var kv in portIsHub)
                if (!ports.ContainsKey(kv.Key))
                    ports[kv.Key] = kv.Value;

            foreach (var key in PortCrewPools.Keys.ToList())
                if (!ports.ContainsKey(key))
                    ports[key] = false;

            return ports;
        }

        public void SetCurrentVessel(string key)
        {
            if (string.IsNullOrEmpty(key))
                return;

            // Store even when rescanning the same vessel; otherwise groups made since the last save or
            // vessel switch are wiped by the reload below.
            if (CurrentVesselKey != null)
                StoreCurrentSailGroups();

            CurrentVesselKey = key;
            if (!AllVesselsData.ContainsKey(key))
                AllVesselsData[key] = new VesselSaveData();

            // Restore user-created groups for this vessel (AllSails is always rebuilt by Reset).
            SailGroups.RemoveAll(g => !g.IsAllSails);
            SelectedGroup = null;
            var vesselData = AllVesselsData[key];
            if (vesselData.sailGroups != null)
            {
                foreach (var gd in vesselData.sailGroups)
                {
                    var group = new SailGroup(gd.name, id: gd.id);
                    if (gd.memberIdentifiers != null)
                        foreach (var id in gd.memberIdentifiers)
                            group.AddIdentifier(id);
                    SailGroups.Add(group);
                }
            }
        }

        public SailGroup CreateSailGroup(string name)
        {
            var group = new SailGroup(name);
            SailGroups.Add(group);
            return group;
        }

        public void AddSailToGroup(SailGroup group, ICommonSailActions sail)
        {
            if (group == null || sail == null || group.IsAllSails || group.Contains(sail))
                return;

            InheritStandingOrdersForAddedGroupSail(group, sail);
            group.AddSail(sail);
        }

        public void RemoveSailFromGroup(SailGroup group, ICommonSailActions sail)
        {
            if (group == null || sail == null || group.IsAllSails || !group.Contains(sail))
                return;

            group.RemoveSail(sail);
            ClearStandingOrdersForSail(sail);
        }

        public void DeleteSailGroup(SailGroup group)
        {
            if (!group.IsAllSails)
            {
                foreach (var sail in group.GetMembers(AllSails).ToList())
                    ClearStandingOrdersForSail(sail);
                if (SelectedGroup == group) SelectedGroup = null;
                SailGroups.Remove(group);
                RemoveFavoriteActionsForGroup(group.Id);
            }
        }

        public void SetVesselFriendlyName(string name)
        {
            if (CurrentVesselKey == null) return;
            if (!AllVesselsData.ContainsKey(CurrentVesselKey))
                AllVesselsData[CurrentVesselKey] = new VesselSaveData();
            AllVesselsData[CurrentVesselKey].friendlyName = string.IsNullOrEmpty(name) ? null : name;
        }

        public void SetCrewRestLocation(Crewman crewman, Vector3 localPosition, Quaternion localRotation)
        {
            if (crewman == null) return;
            EnsureCurrentVesselKey();
            if (CurrentVesselKey == null) return;
            if (!AllVesselsData.ContainsKey(CurrentVesselKey))
                AllVesselsData[CurrentVesselKey] = new VesselSaveData();

            var dict = AllVesselsData[CurrentVesselKey].crewRestLocations
                ?? (AllVesselsData[CurrentVesselKey].crewRestLocations = new Dictionary<string, CrewRestLocationSaveData>());
            dict[crewman.Id] = new CrewRestLocationSaveData
            {
                localPosition = new[] { localPosition.x, localPosition.y, localPosition.z },
                localEulerAngles = new[] { localRotation.eulerAngles.x, localRotation.eulerAngles.y, localRotation.eulerAngles.z }
            };
        }

        public bool TryGetCrewRestLocation(Crewman crewman, out Vector3 localPosition, out Quaternion localRotation)
        {
            localPosition = Vector3.zero;
            localRotation = Quaternion.identity;
            EnsureCurrentVesselKey();
            if (crewman == null || CurrentVesselKey == null)
                return false;

            if (!AllVesselsData.TryGetValue(CurrentVesselKey, out var vesselData)
                || vesselData.crewRestLocations == null
                || !vesselData.crewRestLocations.TryGetValue(crewman.Id, out var saved)
                || saved.localPosition == null
                || saved.localPosition.Length < 3)
                return false;

            localPosition = new Vector3(saved.localPosition[0], saved.localPosition[1], saved.localPosition[2]);
            if (saved.localEulerAngles != null && saved.localEulerAngles.Length >= 3)
                localRotation = Quaternion.Euler(saved.localEulerAngles[0], saved.localEulerAngles[1], saved.localEulerAngles[2]);
            return true;
        }

        public void ClearCrewRestLocation(Crewman crewman)
        {
            if (crewman == null || CurrentVesselKey == null) return;
            if (AllVesselsData.TryGetValue(CurrentVesselKey, out var vesselData) && vesselData.crewRestLocations != null)
                vesselData.crewRestLocations.Remove(crewman.Id);
        }

        public void SetCustomWorkstationLocation(string workstationKey, Vector3 localPosition, Quaternion localRotation)
        {
            if (string.IsNullOrEmpty(workstationKey)) return;
            EnsureCurrentVesselKey();
            if (CurrentVesselKey == null) return;
            if (!AllVesselsData.ContainsKey(CurrentVesselKey))
                AllVesselsData[CurrentVesselKey] = new VesselSaveData();

            var dict = AllVesselsData[CurrentVesselKey].customWorkstationLocations
                ?? (AllVesselsData[CurrentVesselKey].customWorkstationLocations = new Dictionary<string, WorkstationLocationSaveData>());
            dict[workstationKey] = new WorkstationLocationSaveData
            {
                localPosition = new[] { localPosition.x, localPosition.y, localPosition.z },
                localEulerAngles = new[] { localRotation.eulerAngles.x, localRotation.eulerAngles.y, localRotation.eulerAngles.z }
            };
        }

        public bool TryGetCustomWorkstationLocation(string workstationKey, out Vector3 localPosition, out Quaternion localRotation)
        {
            localPosition = Vector3.zero;
            localRotation = Quaternion.identity;
            EnsureCurrentVesselKey();
            if (string.IsNullOrEmpty(workstationKey) || CurrentVesselKey == null)
                return false;

            if (!AllVesselsData.TryGetValue(CurrentVesselKey, out var vesselData)
                || vesselData.customWorkstationLocations == null
                || !vesselData.customWorkstationLocations.TryGetValue(workstationKey, out var saved)
                || saved.localPosition == null
                || saved.localPosition.Length < 3)
                return false;

            localPosition = new Vector3(saved.localPosition[0], saved.localPosition[1], saved.localPosition[2]);
            if (saved.localEulerAngles != null && saved.localEulerAngles.Length >= 3)
                localRotation = Quaternion.Euler(saved.localEulerAngles[0], saved.localEulerAngles[1], saved.localEulerAngles[2]);
            return true;
        }

        public bool HasCustomWorkstationLocation(string workstationKey)
        {
            return TryGetCustomWorkstationLocation(workstationKey, out _, out _);
        }

        public void ClearCustomWorkstationLocation(string workstationKey)
        {
            if (string.IsNullOrEmpty(workstationKey)) return;
            EnsureCurrentVesselKey();
            if (CurrentVesselKey == null) return;

            if (AllVesselsData.TryGetValue(CurrentVesselKey, out var vesselData) && vesselData.customWorkstationLocations != null)
                vesselData.customWorkstationLocations.Remove(workstationKey);
        }

        public void SetLookoutStation(Vector3 localPosition, Quaternion localRotation, bool isCrowsNest, Vector3 approachLocalPosition)
        {
            EnsureCurrentVesselKey();
            if (CurrentVesselKey == null) return;
            if (!AllVesselsData.ContainsKey(CurrentVesselKey))
                AllVesselsData[CurrentVesselKey] = new VesselSaveData();

            AllVesselsData[CurrentVesselKey].lookoutStation = new LookoutStationSaveData
            {
                localPosition = new[] { localPosition.x, localPosition.y, localPosition.z },
                localEulerAngles = new[] { localRotation.eulerAngles.x, localRotation.eulerAngles.y, localRotation.eulerAngles.z },
                isCrowsNest = isCrowsNest,
                approachLocalPosition = new[] { approachLocalPosition.x, approachLocalPosition.y, approachLocalPosition.z }
            };
        }

        public bool TryGetLookoutStation(out LookoutStationSaveData station)
        {
            station = null;
            EnsureCurrentVesselKey();
            if (CurrentVesselKey == null)
                return false;

            return AllVesselsData.TryGetValue(CurrentVesselKey, out var vesselData)
                && vesselData.lookoutStation != null
                && vesselData.lookoutStation.localPosition != null
                && vesselData.lookoutStation.localPosition.Length >= 3
                && vesselData.lookoutStation.localEulerAngles != null
                && vesselData.lookoutStation.localEulerAngles.Length >= 3
                && (!vesselData.lookoutStation.isCrowsNest
                    || (vesselData.lookoutStation.approachLocalPosition != null
                        && vesselData.lookoutStation.approachLocalPosition.Length >= 3))
                && ((station = vesselData.lookoutStation) != null);
        }

        public void ClearLookoutStation()
        {
            EnsureCurrentVesselKey();
            if (CurrentVesselKey == null) return;

            if (AllVesselsData.TryGetValue(CurrentVesselKey, out var vesselData))
                vesselData.lookoutStation = null;
        }

        public IReadOnlyList<FavoriteAction> FavoriteActions
        {
            get
            {
                var vesselData = GetCurrentVesselData();
                return vesselData?.favoriteActions ?? new List<FavoriteAction>();
            }
        }

        public void AddFavoriteAction(FavoriteAction action)
        {
            if (action == null) return;
            var vesselData = GetCurrentVesselData();
            if (vesselData == null) return;
            var list = vesselData.favoriteActions ?? (vesselData.favoriteActions = new List<FavoriteAction>());
            RefreshFavoriteActionGroupNames(action);
            list.Add(action);
            CrewDebugLog.Ok("Favorites", "Created favorite action '" + action.DisplayName + "'");
        }

        public FavoriteAction CreateFavoriteAction(string name)
        {
            var action = FavoriteAction.Custom(name);
            AddFavoriteAction(action);
            return action;
        }

        public void RemoveFavoriteAction(FavoriteAction action)
        {
            if (action == null) return;
            var vesselData = GetCurrentVesselData();
            if (vesselData?.favoriteActions == null) return;
            vesselData.favoriteActions.Remove(action);
        }

        public void SetFavoriteActionName(FavoriteAction action, string name)
        {
            if (action == null) return;
            action.name = string.IsNullOrEmpty(name) ? "New Favorite" : name.Trim();
        }

        public bool IsCargoMarkedKeep(ShipItem item)
        {
            if (!TryGetCargoInstanceId(item, out int instanceId))
                return false;

            var vesselData = GetCurrentVesselData();
            return vesselData != null
                && vesselData.keptCargoInstanceIds != null
                && vesselData.keptCargoInstanceIds.Contains(instanceId);
        }

        public void SetCargoKeepMark(ShipItem item, bool keepMarked)
        {
            if (!TryGetCargoInstanceId(item, out int instanceId))
                return;

            var vesselData = GetCurrentVesselData();
            if (vesselData == null)
                return;

            var keptCargo = vesselData.keptCargoInstanceIds ?? (vesselData.keptCargoInstanceIds = new List<int>());
            if (keepMarked)
            {
                if (!keptCargo.Contains(instanceId))
                    keptCargo.Add(instanceId);
            }
            else
            {
                keptCargo.Remove(instanceId);
            }
        }

        public void BeginVesselMapScan(string key)
        {
            SetCurrentVessel(key);
            simpleSails = new List<SimpleSail>();
            dualSheetSails = new List<DualSheetSail>();
            squareSails = new List<DualSheetSail>();
            allSails = new List<ICommonSailActions>();
            winchInstructions = new Dictionary<GPButtonRopeWinch, float>();
            AnchorWinches = new List<GPButtonRopeWinch>();
            RebuildAllSailsGroup();
        }

        public void FinishVesselMapScan()
        {
            AddStowedSailsForCurrentVessel();
            RebuildAllSailsGroup();
        }

        private void AddStowedSailsForCurrentVessel()
        {
            var vesselData = GetCurrentVesselData();
            if (vesselData?.stowedSails == null)
                return;

            foreach (var data in vesselData.stowedSails.ToList())
            {
                if (data == null || string.IsNullOrEmpty(data.sailIdentifier))
                    continue;

                if (allSails.Any(s => s.getDefaultIdentifier() == data.sailIdentifier))
                    continue;

                var stowed = new StowedSail(data);
                RestoreFriendlyName(stowed);
                allSails.Add(stowed);
            }
        }

        public bool HasAnyRestLocationOnCurrentVessel()
        {
            if (CurrentVesselKey == null)
                return false;

            return AllVesselsData.TryGetValue(CurrentVesselKey, out var vesselData)
                && vesselData.crewRestLocations != null
                && vesselData.crewRestLocations.Count > 0;
        }

        private void StoreCurrentSailGroups()
        {
            if (CurrentVesselKey == null)
                return;

            if (!AllVesselsData.ContainsKey(CurrentVesselKey))
                AllVesselsData[CurrentVesselKey] = new VesselSaveData();

            AllVesselsData[CurrentVesselKey].sailGroups = SailGroups
                .Where(g => !g.IsAllSails)
                .Select(g => new SailGroupSaveData
                {
                    id = g.Id,
                    name = g.Name,
                    memberIdentifiers = g.MemberIdentifiers.ToList()
                })
                .ToList();
        }

        public void RemoveFavoriteActionsForGroup(string groupId)
        {
            if (string.IsNullOrEmpty(groupId)) return;
            var vesselData = GetCurrentVesselData();
            if (vesselData?.favoriteActions == null) return;
            foreach (var action in vesselData.favoriteActions.ToList())
            {
                if (action.commands != null)
                    action.commands.RemoveAll(c => c.groupId == groupId);
            }

            vesselData.favoriteActions.RemoveAll(a =>
                a.groupId == groupId
                || (a.IsCustom && (a.commands == null || a.commands.Count == 0)));
        }

        public void SetFavoriteActionKey(FavoriteAction action, KeyCode key)
        {
            if (action == null) return;
            var vesselData = GetCurrentVesselData();
            if (vesselData?.favoriteActions == null) return;

            if (key != KeyCode.None)
            {
                foreach (var other in vesselData.favoriteActions)
                    if (other != action && other.keyCode == (int)key)
                        other.keyCode = (int)KeyCode.None;
            }

            action.keyCode = (int)key;
            CrewDebugLog.Ok("Favorites", "Set favorite action key '" + action.DisplayName + "' key=" + key);
        }

        public void InvokeFavoriteAction(FavoriteAction action)
        {
            if (action == null) return;
            using (DiagnosticRecorder.BeginOrder(OrderSource.Player, "Favorites", "Favorite: " + action.DisplayName))
                InvokeFavoriteActionCore(action);
        }

        private void InvokeFavoriteActionCore(FavoriteAction action)
        {
            RefreshFavoriteActionGroupNames(action);
            if (action.IsCustom)
            {
                InvokeCustomFavoriteAction(action);
                CrewDebugLog.Ok("Favorites", "Invoked favorite action '" + action.DisplayName + "'");
                return;
            }

            var group = GetFavoriteActionGroup(action);
            if (group == null)
            {
                CrewDebugLog.Warn("Favorites", "Favorite action group not found id='" + action.groupId + "' name='" + action.groupName + "'");
                return;
            }

            InvokeFavoriteAction(group, action);
            CrewDebugLog.Ok("Favorites", "Invoked favorite action '" + action.DisplayName + "'");
        }

        public void SetFavoriteActionHalyard(FavoriteAction action, SailGroup group, float target)
        {
            var command = GetOrCreateFavoriteActionCommand(action, group);
            if (command == null) return;
            command.hasHalyard = true;
            command.halyard = Mathf.Clamp01(target);
        }

        public void SetFavoriteActionSimpleSheet(FavoriteAction action, SailGroup group, float target)
        {
            var command = GetOrCreateFavoriteActionCommand(action, group);
            if (command == null) return;
            command.hasSimpleSheet = true;
            command.simpleSheet = Mathf.Clamp01(target);
        }

        public void SetFavoriteActionDualSheet(FavoriteAction action, SailGroup group,
                                               float portTarget, float starboardTarget)
        {
            var command = GetOrCreateFavoriteActionCommand(action, group);
            if (command == null) return;
            command.hasPortSheet = true;
            command.portSheet = Mathf.Clamp01(portTarget);
            command.hasStarboardSheet = true;
            command.starboardSheet = Mathf.Clamp01(starboardTarget);
        }

        public void SetFavoriteActionTrim(FavoriteAction action, SailGroup group)
        {
            var command = GetOrCreateFavoriteActionCommand(action, group);
            if (command == null) return;
            command.trim = true;
        }

        public void ClearFavoriteActionGroup(FavoriteAction action, SailGroup group)
        {
            if (action?.commands == null || group == null) return;
            action.commands.RemoveAll(c => c.groupId == group.Id);
        }

        public void SetFavoriteShipAction(FavoriteAction action, FavoriteShipAction actionKind, bool enabled)
        {
            if (action == null)
                return;

            action.kind = FavoriteActionKind.Custom;
            switch (actionKind)
            {
                case FavoriteShipAction.DropAnchor:
                    action.dropAnchor = enabled;
                    break;
                case FavoriteShipAction.RaiseAnchor:
                    action.raiseAnchor = enabled;
                    break;
                case FavoriteShipAction.MoorPort:
                    action.moorPort = enabled;
                    break;
                case FavoriteShipAction.MoorStarboard:
                    action.moorStarboard = enabled;
                    break;
            }
        }

        public bool TryGetFavoriteActionTargets(FavoriteAction action, SailGroup group,
                                                out StandingOrderTargets targets)
        {
            targets = null;
            if (action?.commands == null || group == null)
                return false;

            var command = action.commands.FirstOrDefault(c => c.groupId == group.Id)
                ?? action.commands.FirstOrDefault(c => c.groupName == group.Name);
            if (command == null)
                return false;

            targets = FavoriteCommandToTargets(command);
            return targets.HasAny;
        }

        private FavoriteActionGroupCommand GetOrCreateFavoriteActionCommand(FavoriteAction action, SailGroup group)
        {
            if (action == null || group == null)
                return null;

            action.kind = FavoriteActionKind.Custom;
            if (action.commands == null)
                action.commands = new List<FavoriteActionGroupCommand>();

            var command = action.commands.FirstOrDefault(c => c.groupId == group.Id);
            if (command == null)
            {
                command = new FavoriteActionGroupCommand
                {
                    groupId = group.Id,
                    groupName = group.Name
                };
                action.commands.Add(command);
            }

            command.groupName = group.Name;
            return command;
        }

        private void InvokeCustomFavoriteAction(FavoriteAction action)
        {
            InvokeFavoriteShipActions(action);

            if (action.commands == null)
                return;

            foreach (var command in action.commands.ToList())
            {
                var group = GetFavoriteActionGroup(command.groupId, command.groupName);
                if (group == null)
                    continue;

                InvokeFavoriteActionCommand(group, command);
            }
        }

        private void InvokeFavoriteShipActions(FavoriteAction action)
        {
            if (action.dropAnchor)
                AddAnchorWorkRequest("Drop Anchor", 1f);
            if (action.raiseAnchor)
                AddAnchorWorkRequest("Raise Anchor", 0f);
            if (action.moorPort)
                AddMooringOrUnmooringRequests(MooringSide.Port);
            if (action.moorStarboard)
                AddMooringOrUnmooringRequests(MooringSide.Starboard);
        }

        private void AddAnchorWorkRequest(string commandName, float target)
        {
            if (AnchorWinches == null || AnchorWinches.Count == 0)
                return;

            AddWorkRequest(new WorkRequest(null, commandName,
                AnchorWinches.Select(w => new WinchTarget(w, target)).ToArray()));
        }

        private void InvokeFavoriteActionCommand(SailGroup group, FavoriteActionGroupCommand command)
        {
            if (command.hasHalyard)
            {
                foreach (var sail in group.GetMembers(AllSails))
                {
                    if (!CanQueueLiveSailWork(sail) || sail.getHalyardWinch() == null)
                        continue;
                    AddWorkRequest(new WorkRequest(sail, "Halyard " + FormatFavoriteTarget(command.halyard),
                        new WinchTarget(sail.getHalyardWinch(), command.halyard)));
                }
            }

            if (command.hasSimpleSheet)
            {
                foreach (var sail in group.GetMembers(AllSails).OfType<SimpleSail>())
                {
                    if (!CanQueueLiveSailWork(sail) || sail.getSheetWinch() == null)
                        continue;
                    AddWorkRequest(new WorkRequest(sail, "Sheet " + FormatFavoriteTarget(command.simpleSheet),
                        new WinchTarget(sail.getSheetWinch(), command.simpleSheet)));
                }
            }

            if (command.hasPortSheet || command.hasStarboardSheet)
            {
                foreach (var sail in group.GetMembers(AllSails).OfType<DualSheetSail>())
                {
                    if (!CanQueueLiveSailWork(sail))
                        continue;
                    if (sail.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square
                        && command.hasPortSheet && command.hasStarboardSheet
                        && sail.getPortSheetWinch() != null && sail.getStarboardSheetWinch() != null)
                    {
                        AddWorkRequest(new WorkRequest(sail, "Square Sheet " + FormatFavoriteTarget(command.portSheet)
                            + "/" + FormatFavoriteTarget(command.starboardSheet),
                            new WinchTarget(sail.getPortSheetWinch(), command.portSheet),
                            new WinchTarget(sail.getStarboardSheetWinch(), command.starboardSheet))
                        {
                            RequiresTwoDeckhands = true
                        });
                        continue;
                    }
                    if (command.hasPortSheet && sail.getPortSheetWinch() != null)
                        AddWorkRequest(new WorkRequest(sail, "Port Sheet " + FormatFavoriteTarget(command.portSheet),
                            new WinchTarget(sail.getPortSheetWinch(), command.portSheet)));
                    if (command.hasStarboardSheet && sail.getStarboardSheetWinch() != null)
                        AddWorkRequest(new WorkRequest(sail, "Starboard Sheet " + FormatFavoriteTarget(command.starboardSheet),
                            new WinchTarget(sail.getStarboardSheetWinch(), command.starboardSheet)));
                }
            }

            if (command.trim)
                QueueFavoriteTrimRequests(group);
        }

        private void QueueFavoriteTrimRequests(SailGroup group)
        {
            foreach (var sail in group.GetMembers(AllSails))
            {
                if (sail is SimpleSail simple)
                    AddTrimRequest(new TrimRequest(simple));
                else if (sail is DualSheetSail dual)
                {
                    if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Jib)
                        AddJibTrimRequest(new JibTrimRequest(dual));
                    else if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
                        AddSquareTrimRequest(new SquareTrimRequest(dual));
                }
            }
        }

        private static StandingOrderTargets FavoriteCommandToTargets(FavoriteActionGroupCommand command)
        {
            return new StandingOrderTargets
            {
                HasHalyard = command.hasHalyard,
                Halyard = Mathf.Clamp01(command.halyard),
                HasSimpleSheet = command.hasSimpleSheet,
                SimpleSheet = Mathf.Clamp01(command.simpleSheet),
                HasPortSheet = command.hasPortSheet,
                PortSheet = Mathf.Clamp01(command.portSheet),
                HasStarboardSheet = command.hasStarboardSheet,
                StarboardSheet = Mathf.Clamp01(command.starboardSheet),
                HasTrim = command.trim
            };
        }

        private static string FormatFavoriteTarget(float target)
        {
            if (Mathf.Abs(target - 0.00f) <= 0.01f) return "0%";
            if (Mathf.Abs(target - 0.25f) <= 0.01f) return "1/4";
            if (Mathf.Abs(target - 0.50f) <= 0.01f) return "1/2";
            if (Mathf.Abs(target - 0.75f) <= 0.01f) return "3/4";
            if (Mathf.Abs(target - 1.00f) <= 0.01f) return "Full";
            return Mathf.RoundToInt(Mathf.Clamp01(target) * 100f) + "%";
        }

        private void InvokeFavoriteAction(SailGroup group, FavoriteAction action)
        {
            switch (action.kind)
            {
                case FavoriteActionKind.Halyard:
                    foreach (var sail in group.GetMembers(AllSails))
                    {
                        if (!CanQueueLiveSailWork(sail) || sail.getHalyardWinch() == null)
                            continue;
                        AddWorkRequest(new WorkRequest(sail, "Halyard " + action.label,
                            new WinchTarget(sail.getHalyardWinch(), action.target)));
                    }
                    break;

                case FavoriteActionKind.SimpleSheet:
                    foreach (var sail in group.GetMembers(AllSails).OfType<SimpleSail>())
                    {
                        if (!CanQueueLiveSailWork(sail) || sail.getSheetWinch() == null)
                            continue;
                        AddWorkRequest(new WorkRequest(sail, "Sheet " + action.label,
                            new WinchTarget(sail.getSheetWinch(), action.target)));
                    }
                    break;

                case FavoriteActionKind.RelativeSheet:
                    foreach (var sail in group.GetMembers(AllSails).OfType<SimpleSail>())
                    {
                        if (!CanQueueLiveSailWork(sail) || sail.getSheetWinch() == null || sail.getSheetWinch().rope == null)
                            continue;
                        var winch = sail.getSheetWinch();
                        float target = Mathf.Clamp01(winch.rope.currentLength + action.delta);
                        AddWorkRequest(new WorkRequest(sail, "Sheet " + action.label,
                            new WinchTarget(winch, target)));
                    }
                    break;

                case FavoriteActionKind.DualSheet:
                    foreach (var sail in group.GetMembers(AllSails).OfType<DualSheetSail>()
                                             .Where(s => s.getSubtype() == action.dualSheetSubtype))
                    {
                        if (!CanQueueLiveSailWork(sail))
                            continue;
                        if (sail.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square
                            && sail.getPortSheetWinch() != null && sail.getStarboardSheetWinch() != null)
                        {
                            AddWorkRequest(new WorkRequest(sail, "Square Sheet " + action.label,
                                new WinchTarget(sail.getPortSheetWinch(), action.portTarget),
                                new WinchTarget(sail.getStarboardSheetWinch(), action.starboardTarget))
                            {
                                RequiresTwoDeckhands = true
                            });
                            continue;
                        }
                        if (sail.getPortSheetWinch() != null)
                            AddWorkRequest(new WorkRequest(sail, "Port Sheet " + action.label,
                            new WinchTarget(sail.getPortSheetWinch(), action.portTarget)));
                        if (sail.getStarboardSheetWinch() != null)
                            AddWorkRequest(new WorkRequest(sail, "Starboard Sheet " + action.label,
                            new WinchTarget(sail.getStarboardSheetWinch(), action.starboardTarget)));
                    }
                    break;

                case FavoriteActionKind.Trim:
                    foreach (var sail in group.GetMembers(AllSails))
                    {
                        if (sail is SimpleSail simple)
                            AddTrimRequest(new TrimRequest(simple));
                        else if (sail is DualSheetSail dual)
                        {
                            if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Jib)
                                AddJibTrimRequest(new JibTrimRequest(dual));
                            else if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
                                AddSquareTrimRequest(new SquareTrimRequest(dual));
                        }
                    }
                    break;
            }
        }

        private SailGroup GetFavoriteActionGroup(FavoriteAction action)
        {
            return GetFavoriteActionGroup(action.groupId, action.groupName);
        }

        private SailGroup GetFavoriteActionGroup(string groupId, string groupName)
        {
            var group = SailGroups.FirstOrDefault(g => g.Id == groupId);
            if (group != null)
                return group;

            return SailGroups.FirstOrDefault(g => g.Name == groupName);
        }

        private void RefreshFavoriteActionGroupNames(FavoriteAction action)
        {
            if (action == null) return;

            var group = GetFavoriteActionGroup(action);
            if (group != null)
                action.groupName = group.Name;

            if (action.commands == null)
                return;

            foreach (var command in action.commands)
            {
                var commandGroup = GetFavoriteActionGroup(command.groupId, command.groupName);
                if (commandGroup != null)
                    command.groupName = commandGroup.Name;
            }
        }

        private VesselSaveData GetCurrentVesselData()
        {
            EnsureCurrentVesselKey();
            if (CurrentVesselKey == null)
                return null;
            if (!AllVesselsData.ContainsKey(CurrentVesselKey))
                AllVesselsData[CurrentVesselKey] = new VesselSaveData();

            var vesselData = AllVesselsData[CurrentVesselKey];
            if (vesselData.favoriteActions == null)
                vesselData.favoriteActions = new List<FavoriteAction>();
            if (vesselData.keptCargoInstanceIds == null)
                vesselData.keptCargoInstanceIds = new List<int>();
            if (vesselData.navigatorShipLog == null)
                vesselData.navigatorShipLog = new List<NavigatorShipLogEntrySaveData>();
            if (vesselData.standingOrders == null)
                vesselData.standingOrders = new List<StandingOrderConditionSaveData>();
            return vesselData;
        }

        public void SetStandingOrderHalyard(StandingOrderWindState state, SailGroup group, float target)
        {
            foreach (var sail in GetEditableStandingOrderMembers(group))
            {
                var targets = GetOrCreateStandingOrderTargets(state, sail);
                targets.HasHalyard = true;
                targets.Halyard = Mathf.Clamp01(target);
                SaveStandingOrderTargets(state, sail, targets);
            }
        }

        public void SetStandingOrderSimpleSheet(StandingOrderWindState state, SailGroup group, float target)
        {
            foreach (var sail in GetEditableStandingOrderMembers(group).OfType<SimpleSail>())
            {
                var targets = GetOrCreateStandingOrderTargets(state, sail);
                targets.HasSimpleSheet = true;
                targets.SimpleSheet = Mathf.Clamp01(target);
                SaveStandingOrderTargets(state, sail, targets);
            }
        }

        public void SetStandingOrderDualSheet(StandingOrderWindState state, SailGroup group,
                                              DualSheetSail.DualSheetSailSubtype subtype,
                                              float portTarget, float starboardTarget)
        {
            foreach (var sail in GetEditableStandingOrderMembers(group).OfType<DualSheetSail>()
                         .Where(s => s.getSubtype() == subtype))
            {
                var targets = GetOrCreateStandingOrderTargets(state, sail);
                targets.HasPortSheet = true;
                targets.PortSheet = Mathf.Clamp01(portTarget);
                targets.HasStarboardSheet = true;
                targets.StarboardSheet = Mathf.Clamp01(starboardTarget);
                SaveStandingOrderTargets(state, sail, targets);
            }
        }

        public void ClearStandingOrdersForGroup(StandingOrderWindState state, SailGroup group)
        {
            foreach (var sail in GetEditableStandingOrderMembers(group))
                ClearStandingOrderForSail(state, sail);
        }

        public bool TryGetStandingOrderTargets(StandingOrderWindState state, ICommonSailActions sail,
                                               out StandingOrderTargets targets)
        {
            targets = null;
            if (state == StandingOrderWindState.None || sail == null)
                return false;

            var vesselData = GetCurrentVesselData();
            var condition = GetStandingOrderCondition(vesselData, state, create: false);
            if (condition == null || condition.sails == null)
                return false;

            var saved = condition.sails.FirstOrDefault(s => s.sailIdentifier == sail.getDefaultIdentifier());
            if (saved == null)
                return false;

            targets = StandingOrderTargets.FromSaveData(saved);
            return targets.HasAny;
        }

        public void MirrorPortStandingOrdersToStarboard()
        {
            foreach (StandingOrderWindState portState in new[]
            {
                StandingOrderWindState.PortClose,
                StandingOrderWindState.PortBeam,
                StandingOrderWindState.PortBroad,
                StandingOrderWindState.PortRun
            })
            {
                if (!WindAngleUtils.TryGetMirroredStarboardState(portState, out StandingOrderWindState starboardState))
                    continue;

                CopyMirroredStandingOrders(portState, starboardState);
            }
        }

        private IEnumerable<ICommonSailActions> GetEditableStandingOrderMembers(SailGroup group)
        {
            if (group == null)
                return Enumerable.Empty<ICommonSailActions>();

            return group.GetMembers(AllSails);
        }

        private StandingOrderTargets GetOrCreateStandingOrderTargets(StandingOrderWindState state, ICommonSailActions sail)
        {
            if (TryGetStandingOrderTargets(state, sail, out StandingOrderTargets existing))
                return existing;

            return new StandingOrderTargets();
        }

        private void SaveStandingOrderTargets(StandingOrderWindState state, ICommonSailActions sail,
                                              StandingOrderTargets targets)
        {
            if (state == StandingOrderWindState.None || sail == null)
                return;

            var vesselData = GetCurrentVesselData();
            var condition = GetStandingOrderCondition(vesselData, state, create: true);
            var saved = GetStandingOrderSail(condition, sail.getDefaultIdentifier(), create: true);
            targets.ApplyTo(saved);
        }

        private void ClearStandingOrderForSail(StandingOrderWindState state, ICommonSailActions sail)
        {
            if (state == StandingOrderWindState.None || sail == null)
                return;

            var vesselData = GetCurrentVesselData();
            var condition = GetStandingOrderCondition(vesselData, state, create: false);
            if (condition?.sails == null)
                return;

            condition.sails.RemoveAll(s => s.sailIdentifier == sail.getDefaultIdentifier());
            PruneStandingOrderCondition(vesselData, condition);
        }

        private void ClearStandingOrdersForSail(ICommonSailActions sail)
        {
            if (sail == null)
                return;

            var vesselData = GetCurrentVesselData();
            if (vesselData?.standingOrders == null)
                return;

            string id = sail.getDefaultIdentifier();
            foreach (var condition in vesselData.standingOrders.ToList())
            {
                if (condition?.sails == null)
                    continue;

                condition.sails.RemoveAll(s => s.sailIdentifier == id);
                PruneStandingOrderCondition(vesselData, condition);
            }
        }

        private void InheritStandingOrdersForAddedGroupSail(SailGroup group, ICommonSailActions addedSail)
        {
            var vesselData = GetCurrentVesselData();
            if (vesselData?.standingOrders == null)
                return;

            foreach (var condition in vesselData.standingOrders.ToList())
            {
                if (condition == null || condition.windState == StandingOrderWindState.None)
                    continue;

                if (TryGetStandingOrderInheritanceSource(group, addedSail, condition.windState,
                    out StandingOrderTargets inherited))
                    SaveStandingOrderTargets(condition.windState, addedSail, inherited);
            }
        }

        private bool TryGetStandingOrderInheritanceSource(SailGroup group, ICommonSailActions addedSail,
                                                          StandingOrderWindState state,
                                                          out StandingOrderTargets inherited)
        {
            inherited = null;
            StandingOrderTargets halyardOnly = null;

            foreach (var member in group.GetMembers(AllSails))
            {
                if (member == addedSail)
                    continue;

                if (!TryGetStandingOrderTargets(state, member, out StandingOrderTargets targets))
                    continue;

                if (AreStandingOrderSheetCapabilitiesCompatible(member, addedSail))
                {
                    inherited = targets.Clone();
                    return true;
                }

                if (halyardOnly == null && targets.HasHalyard)
                {
                    halyardOnly = new StandingOrderTargets
                    {
                        HasHalyard = true,
                        Halyard = targets.Halyard
                    };
                }
            }

            inherited = halyardOnly;
            return inherited != null && inherited.HasAny;
        }

        private static bool AreStandingOrderSheetCapabilitiesCompatible(ICommonSailActions source,
                                                                        ICommonSailActions target)
        {
            if (source is SimpleSail && target is SimpleSail)
                return true;

            var sourceDual = source as DualSheetSail;
            var targetDual = target as DualSheetSail;
            return sourceDual != null
                && targetDual != null
                && sourceDual.getSubtype() == targetDual.getSubtype();
        }

        private void CopyMirroredStandingOrders(StandingOrderWindState sourceState, StandingOrderWindState targetState)
        {
            var vesselData = GetCurrentVesselData();
            if (vesselData == null)
                return;

            var source = GetStandingOrderCondition(vesselData, sourceState, create: false);
            var target = GetStandingOrderCondition(vesselData, targetState, create: true);
            target.sails.Clear();

            if (source?.sails == null)
            {
                PruneStandingOrderCondition(vesselData, target);
                return;
            }

            foreach (var sourceSail in source.sails)
            {
                if (sourceSail == null || string.IsNullOrEmpty(sourceSail.sailIdentifier))
                    continue;

                var sail = AllSails.FirstOrDefault(s => s.getDefaultIdentifier() == sourceSail.sailIdentifier);
                var mirrored = StandingOrderTargets.FromSaveData(sourceSail).MirroredFor(sail);
                var saved = new StandingOrderSailSaveData { sailIdentifier = sourceSail.sailIdentifier };
                mirrored.ApplyTo(saved);
                target.sails.Add(saved);
            }

            PruneStandingOrderCondition(vesselData, target);
        }

        private StandingOrderConditionSaveData GetStandingOrderCondition(VesselSaveData vesselData,
                                                                         StandingOrderWindState state,
                                                                         bool create)
        {
            if (vesselData == null || state == StandingOrderWindState.None)
                return null;

            if (vesselData.standingOrders == null)
                vesselData.standingOrders = new List<StandingOrderConditionSaveData>();

            var condition = vesselData.standingOrders.FirstOrDefault(c => c.windState == state);
            if (condition == null && create)
            {
                condition = new StandingOrderConditionSaveData { windState = state };
                vesselData.standingOrders.Add(condition);
            }

            if (condition != null && condition.sails == null)
                condition.sails = new List<StandingOrderSailSaveData>();

            return condition;
        }

        private static StandingOrderSailSaveData GetStandingOrderSail(StandingOrderConditionSaveData condition,
                                                                      string sailIdentifier,
                                                                      bool create)
        {
            if (condition == null || string.IsNullOrEmpty(sailIdentifier))
                return null;

            if (condition.sails == null)
                condition.sails = new List<StandingOrderSailSaveData>();

            var sail = condition.sails.FirstOrDefault(s => s.sailIdentifier == sailIdentifier);
            if (sail == null && create)
            {
                sail = new StandingOrderSailSaveData { sailIdentifier = sailIdentifier };
                condition.sails.Add(sail);
            }

            return sail;
        }

        private static void PruneStandingOrderCondition(VesselSaveData vesselData,
                                                        StandingOrderConditionSaveData condition)
        {
            if (vesselData?.standingOrders == null || condition == null)
                return;

            if (condition.sails == null || condition.sails.Count == 0)
                vesselData.standingOrders.Remove(condition);
        }

        private static bool TryGetCargoInstanceId(ShipItem item, out int instanceId)
        {
            instanceId = -1;
            var saveable = item != null ? item.GetComponent<SaveablePrefab>() : null;
            if (saveable == null || saveable.instanceId <= 0)
                return false;

            instanceId = saveable.instanceId;
            return true;
        }

        private void EnsureCurrentVesselKey()
        {
            if (CurrentVesselKey != null)
                return;

            string vesselKey = CrewBoatContextResolver.GetActiveVesselKey();
            if (!string.IsNullOrEmpty(vesselKey))
                SetCurrentVessel(vesselKey);
        }

        public void Reset()
        {
            CrewNavigationCoordinator.Instance.CancelAllActiveTasks();

            foreach (var c in Crew)
                c.CurrentTask = null;
            ActivePilotTask   = null;
            ActiveLookoutTask = null;
            ActiveSkullingRequest = null;
            _assignedNavigator = null;
            isCrewActive = false;
            simpleSails = new List<SimpleSail>();
            dualSheetSails = new List<DualSheetSail>();
            squareSails = new List<DualSheetSail>();
            allSails = new List<ICommonSailActions>();
            winchInstructions = new Dictionary<GPButtonRopeWinch, float>();
            SailStorageRequests = new List<SailStorageRequest>();
            WorkRequests = new List<WorkRequest>();
            TrimRequests = new List<TrimRequest>();
            JibTrimRequests = new List<JibTrimRequest>();
            SquareTrimRequests = new List<SquareTrimRequest>();
            NavigateRequests = new List<NavigateRequest>();
            BailRequests     = new List<BailRequest>();
            SwabDecksRequests = new List<SwabDecksRequest>();
            MooringRequests  = new List<MooringRequest>();
            HaulSellRequests = new List<HaulSellRequest>();
            // Loading requests may be holding an item; put it back where it came from before forgetting them.
            if (HaulLoadRequests != null)
                foreach (var load in HaulLoadRequests)
                    load.Abort("crew tasks were reset");
            HaulLoadRequests = new List<HaulLoadRequest>();
            SleepRequests    = new List<SleepRequest>();
            LanternRequests = new List<LanternRequest>();
            LanternRefillRequests = new List<LanternRefillRequest>();
            StewardWaterRequests = new List<StewardWaterRequest>();
            StewardFoodRequests = new List<StewardFoodRequest>();
            ActiveStewardPhilosophyRequest = null;
            ActiveStewardTuckInRequest?.Cancel();
            ActiveStewardTuckInRequest = null;
            _stewardTuckInSuppressedUntilGameHours = -1f;
            _nextStewardTuckInBedScanRealtime = 0f;
            crewWinchInstructions = new Dictionary<GPButtonRopeWinch, WinchTarget>();
            AnchorWinches = new List<GPButtonRopeWinch>();
            _lastGlobalTime = -1f;
            _lastLookoutPassiveDecayGameHours = -1f;
            _lastFirstOfficerLocalTime = -1f;
            _lastFirstOfficerTrimGameHours = -1f;
            ResetStandingOrdersRuntimeState();
            _lastShiftLocalTime = -1f;
            _pilotShiftHandoffTask = null;
            _nextStewardWaterSourceScanRealtime = 0f;
            _nextStewardFoodSourceScanRealtime = 0f;
            _nextLanternAutoScanRealtime = 0f;
            _lastLanternRefillScanGameHours = -1f;
            _lastLanternWantedLit = null;
            LookoutGroundingRisk.ResetRuntimeState();
            if (PlayerWaitingState.IsActive)
                PlayerWaitingState.Interrupt("crew reset");

            RebuildAllSailsGroup();
        }

        private void RebuildAllSailsGroup()
        {
            // Rebuild the AllSails group; keep user-created groups intact.
            AllSailsGroup = new SailGroup("All Sails", isAllSails: true);
            if (SailGroups.Count > 0 && SailGroups[0].IsAllSails)
                SailGroups[0] = AllSailsGroup;
            else
                SailGroups.Insert(0, AllSailsGroup);
        }

        public PilotTask   ActivePilotTask   { get; private set; }
        public LookoutTask ActiveLookoutTask { get; private set; }
        public SkullingRequest ActiveSkullingRequest { get; private set; }
        private Crewman _assignedNavigator;

        public Crewman Pilot     => ActivePilotTask?.AssignedCrewman;
        public Crewman Navigator => _assignedNavigator ?? Crew.FirstOrDefault(c => c.Role == ShipRole.Navigator);
        public Crewman Lookout   => ActiveLookoutTask?.AssignedCrewman;
        public Crewman Steward   => Crew.FirstOrDefault(c => c.Role == ShipRole.Steward);
        public Crewman FirstOfficer => Crew.FirstOrDefault(c => c.Role == ShipRole.ChiefOfficer);
        public IReadOnlyList<Crewman> FirstOfficers => Crew.Where(c => c.Role == ShipRole.ChiefOfficer).ToList().AsReadOnly();

        // The First Officer can send the Pilot to a Navigator-plotted island only with all three aboard.
        public bool CanSetFirstOfficerDestination =>
            Crew.Any(c => c.Role == ShipRole.ChiefOfficer)
            && Crew.Any(c => c.Role == ShipRole.Navigator)
            && Crew.Any(c => c.Role == ShipRole.Pilot);
        public int FirstOfficerCount => Crew.Count(c => c.Role == ShipRole.ChiefOfficer);
        public bool HasFirstOfficer => Crew.Any(c => c.Role == ShipRole.ChiefOfficer);
        public IReadOnlyList<string> RecentNavigationResults => recentNavigationResults.AsReadOnly();
        public IReadOnlyList<NavigatorShipLogEntrySaveData> NavigatorShipLog
        {
            get
            {
                var vesselData = GetCurrentVesselData();
                return vesselData?.navigatorShipLog ?? new List<NavigatorShipLogEntrySaveData>();
            }
        }

        // Returns the crew member of the given role with the highest stamina ratio.
        public Crewman FreshestCrewman(ShipRole role) =>
            Crew.Where(c => c.Role == role && IsCrewAssignable(c))
                .OrderByDescending(c => (float)c.CurrentStamina / c.MaxStamina)
                .FirstOrDefault();

        private Crewman FreshestContinuousDutyCrewman(ShipRole role) =>
            Crew.Where(c => c.Role == role && IsCrewAssignable(c) && IsCrewEligibleForContinuousDuty(c))
                .OrderByDescending(c => (float)c.CurrentStamina / c.MaxStamina)
                .FirstOrDefault();

        public bool IsCrewAvailable(Crewman crewman) =>
            crewman != null
            && Crew.Contains(crewman)
            && !crewman.IsExhausted
            && !(crewman.CurrentTask is SleepRequest);

        public bool IsCrewAssignable(Crewman crewman) =>
            IsCrewAvailable(crewman) && !crewman.IsOccupied;

        // ── Panic / All Hands on Deck ───────────────────────────────────────
        private const float PanicDurationSeconds = 300f;
        private float _panicEndRealtime = -1f;

        public bool IsPanicActive => _panicEndRealtime >= 0f;

        public float PanicRemainingSeconds =>
            IsPanicActive ? Mathf.Max(0f, _panicEndRealtime - Time.realtimeSinceStartup) : 0f;

        // Panic's stat, energy and speed boosts don't reach crew in an adrenaline crash.
        public bool IsPanicBoosted(Crewman crewman) =>
            IsPanicActive && crewman != null && !crewman.AdrenalineCrash;

        // Deckhand work orders normally go to deckhands only; during a panic every crewman is a candidate.
        internal bool IsDeckhandCapable(Crewman crewman) =>
            crewman != null && (crewman.Role == ShipRole.Deckhand || IsPanicActive);

        public void ActivatePanic()
        {
            if (IsPanicActive)
                return;

            _panicEndRealtime = Time.realtimeSinceStartup + PanicDurationSeconds;
            foreach (var sleep in SleepRequests.ToList())
                CancelSleepRequest(sleep);
            foreach (var crewman in Crew)
            {
                crewman.SetShiftSleepPending(false);
                if (!crewman.AdrenalineCrash)
                    crewman.SetStaminaToMax();
            }

            NotificationUi.instance?.ShowNotification("All hands on deck!");
            CrewNavigationCoordinator.Instance.ForceRingLookoutBell();
        }

        // A night at an inn leaves the whole crew fully rested, clearing any adrenaline crash. Crew still
        // asleep finish their SleepRequest on the next tick.
        public void RestAllCrewAtInn()
        {
            foreach (var crewman in Crew)
                crewman.SetStaminaToMax();
        }

        private void TickPanic()
        {
            if (!IsPanicActive || Time.realtimeSinceStartup < _panicEndRealtime)
                return;

            _panicEndRealtime = -1f;
            foreach (var crewman in Crew)
            {
                crewman.SetStaminaToZero();
                crewman.AdrenalineCrash = true;
            }

            NotificationUi.instance?.ShowNotification("The crew's adrenaline wears off.");
        }

        public void RestorePanic(float remainingSeconds)
        {
            _panicEndRealtime = remainingSeconds > 0f ? Time.realtimeSinceStartup + remainingSeconds : -1f;
        }

        private Crewman BestAvailableQuartermaster() =>
            Crew.Where(c => c.Role == ShipRole.Quartermaster && IsCrewAvailable(c))
                .OrderByDescending(c => c.Charisma)
                .FirstOrDefault();

        public int GetFirstOfficerStatModifier(Crewman target)
        {
            if (target == null || target.Role == ShipRole.ChiefOfficer || !Crew.Contains(target))
                return 0;

            var firstOfficers = Crew
                .Where(c => c.Role == ShipRole.ChiefOfficer && IsCrewAvailable(c))
                .ToList();
            if (firstOfficers.Count == 0)
                return 0;

            return firstOfficers.Min(c => c.BaseCharisma - 3);
        }

        public void StartPilot(Crewman crewman)
        {
            StartPilot(crewman, false);
        }

        private void StartPilot(Crewman crewman, bool shiftHandoff)
        {
            if (crewman == null || crewman.Role != ShipRole.Pilot || !IsCrewAssignable(crewman)) return;
            var previousTask = ActivePilotTask;
            StopPilot();
            ActivePilotTask = new PilotTask(crewman);
            if (shiftHandoff && previousTask != null)
                _pilotShiftHandoffTask = ActivePilotTask;
        }

        public void StopPilot()
        {
            ActivePilotTask?.Cancel();
            ActivePilotTask = null;
        }

        public bool StartSkulling(SkullingCommand command)
        {
            string reason;
            return StartSkulling(command, out reason);
        }

        public bool StartSkulling(SkullingCommand command, out string reason)
        {
            reason = "";
            if (command == SkullingCommand.Stop)
            {
                StopOrDismissSkulling();
                reason = ActiveSkullingRequest == null ? "Skulling dismissed." : "Skulling waiting.";
                return true;
            }

            if (ActiveSkullingRequest != null)
            {
                ActiveSkullingRequest.ChangeCommand(command);
                reason = "Skulling " + SkullingRequest.GetCommandLabel(command) + ".";
                return true;
            }

            if (!SkullingRequest.TryCreate(command, Crew, out var request, out reason))
                return false;

            ActiveSkullingRequest = request;
            return true;
        }

        public void StopOrDismissSkulling()
        {
            if (ActiveSkullingRequest == null)
                return;

            if (ActiveSkullingRequest.IsWaiting)
                CancelSkullingRequest();
            else
                ActiveSkullingRequest.Wait();
        }

        public void CancelSkullingRequest()
        {
            ActiveSkullingRequest?.Cancel();
            ActiveSkullingRequest = null;
        }

        public void StartLookout(Crewman crewman)
        {
            StartLookout(crewman, false);
        }

        private void StartLookout(Crewman crewman, bool suppressFirstLandBell)
        {
            if (crewman == null || crewman.Role != ShipRole.Lookout || !IsCrewAssignable(crewman)) return;
            StopLookout();
            ScanLookoutSpyglass();
            ActiveLookoutTask = new LookoutTask(crewman, suppressFirstLandBell);
        }

        public void StopLookout()
        {
            ActiveLookoutTask?.Cancel();
            ActiveLookoutTask = null;
        }

        public void ScanLookoutSpyglass()
        {
            LookoutSpyglassZoom = LocatorUtils.FindBestLookoutSpyglassZoomOnCurrentVessel();
            LookoutSpyglassScanned = true;
        }

        public bool ShouldPreservePilotOrderForShiftHandoff(PilotTask task)
        {
            return task != null && task == _pilotShiftHandoffTask;
        }

        public void ClearPilotShiftHandoff(PilotTask task)
        {
            if (task != null && task == _pilotShiftHandoffTask)
                _pilotShiftHandoffTask = null;
        }

        public float GetLookoutSpyglassZoom()
        {
            return LookoutSpyglassScanned ? Mathf.Max(1f, LookoutSpyglassZoom) : 1f;
        }

        public void AssignNavigator(Crewman crewman)
        {
            if (crewman == null || crewman.Role != ShipRole.Navigator) return;
            _assignedNavigator = crewman;
        }

        /// <summary>
        ///  Deprecated for now, since we have developer commands to add randomized crew
        /// </summary>
        private void InitializeDefaultCrew()
        {
            Crew.Add(new Crewman("Silas",    ShipRole.Pilot,     rng));
            Crew.Add(new Crewman("Edmund",   ShipRole.Navigator, rng));
            Crew.Add(new Crewman("Barnabas", ShipRole.Deckhand,  rng));
            Crew.Add(new Crewman("Gideon",   ShipRole.Deckhand,  rng));
            Crew.Add(new Crewman("Margit",   ShipRole.Deckhand,  rng));
        }

        private static VirtualCrewManager instance = null;
        public static VirtualCrewManager Instance
        {
            get
            {
                if (instance == null)
                    instance = new VirtualCrewManager();
                return instance;
            }
        }

        public void SetCurrentPort(Port port, PortDude portDude = null)
        {
            if (port == null)
                return;

            CurrentPort = port;
            CurrentPortDude = portDude != null ? portDude : port.GetDude();
            string key = port.GetPortName();
            portIsHub[key] = port.hubPort;
            if (!PortCrewPools.ContainsKey(key))
            {
                int count = port.hubPort ? 5 : 1;
                var pool = new List<Crewman>();
                for (int i = 0; i < count; i++)
                    pool.Add(GenerateRandomCrewman(port.hubPort));
                PortCrewPools[key] = pool;
            }
            EnsureLegendaryCrewAtPort(key);
            AvailableAtPort = PortCrewPools[key];
        }

        public void TryQuartermasterRefillWaterAtPort(Port port)
        {
            if (port == null)
                return;

            string portName = port.GetPortName();
            if (string.IsNullOrEmpty(portName) || !CanQuartermasterRefillWaterAtPort(portName))
                return;

            var quartermaster = BestAvailableQuartermaster();
            if (quartermaster == null)
                return;

            int refillLimit = Math.Max(0, quartermaster.Charisma);
            if (refillLimit <= 0)
                return;

            int refilled = RefillWaterBarrels(refillLimit);
            if (refilled <= 0)
                return;

            quartermasterWaterRefillNextAllowedDay[portName] =
                GameState.day + QuartermasterWaterRefillCooldownDays;

            NotificationUi.instance?.ShowNotification(
                $"{quartermaster.Name} refilled {refilled} water barrel{(refilled == 1 ? "" : "s")}.");
        }

        private bool CanQuartermasterRefillWaterAtPort(string portName)
        {
            if (string.IsNullOrEmpty(portName))
                return false;

            if (quartermasterWaterRefillNextAllowedDay == null)
                quartermasterWaterRefillNextAllowedDay = new Dictionary<string, int>();

            return !quartermasterWaterRefillNextAllowedDay.TryGetValue(portName, out int nextAllowedDay)
                || GameState.day >= nextAllowedDay;
        }

        private int RefillWaterBarrels(int limit)
        {
            int refilled = 0;
            foreach (var barrel in GameObject.FindObjectsOfType<ShipItemBottle>()
                .Where(IsRefillableWaterBarrelOnActiveVessel)
                .OrderByDescending(b => b.GetRemainingCapacity()))
            {
                barrel.amount = WaterLiquidIndex;
                barrel.health = barrel.GetCapacity();
                barrel.UpdateLookText();
                if (barrel.itemRigidbodyC != null)
                    barrel.itemRigidbodyC.UpdateMass();

                refilled++;
                if (refilled >= limit)
                    break;
            }

            return refilled;
        }

        public int FillAllWaterBarrelsOnActiveVessel()
        {
            return RefillWaterBarrels(int.MaxValue);
        }

        private static bool IsRefillableWaterBarrelOnActiveVessel(ShipItemBottle bottle)
        {
            if (bottle == null || !bottle.sold || bottle.GetCapacity() < BarrelCapacityThreshold)
                return false;

            if (bottle.health >= bottle.GetCapacity())
                return false;

            if (bottle.amount != 0f && Mathf.RoundToInt(bottle.amount) != Mathf.RoundToInt(WaterLiquidIndex))
                return false;

            var good = bottle.GetComponent<Good>();
            if (good != null && good.GetMissionIndex() > -1)
                return false;

            return IsItemOnActiveVessel(bottle);
        }

        private static bool IsItemOnActiveVessel(ShipItem item)
        {
            ActiveVesselItemContext context;
            return TryGetActiveVesselItemContext(out context)
                && IsItemOnActiveVessel(item, context);
        }

        private static bool TryGetActiveVesselItemContext(out ActiveVesselItemContext context)
        {
            context = default(ActiveVesselItemContext);
            Transform topBoat;
            Transform worldBoat;
            if (!CrewBoatContextResolver.TryResolveBoatTransforms(out topBoat, out worldBoat))
                return false;

            context = new ActiveVesselItemContext
            {
                TopBoat = topBoat,
                WorldBoat = worldBoat,
                VesselSaveable = topBoat != null ? topBoat.GetComponent<SaveableObject>() : null
            };
            return true;
        }

        private static bool IsItemOnActiveVessel(ShipItem item, ActiveVesselItemContext context)
        {
            if (item == null || !context.WorldBoat)
                return false;

            if (item.currentActualBoat != null && item.currentActualBoat == context.WorldBoat)
                return true;

            if (item.transform.IsChildOf(context.WorldBoat) || (context.TopBoat && item.transform.IsChildOf(context.TopBoat)))
                return true;

            var saveable = item.GetComponent<SaveablePrefab>();
            return saveable != null
                && context.VesselSaveable != null
                && saveable.GetParentObject() == context.VesselSaveable.sceneIndex;
        }

        private struct ActiveVesselItemContext
        {
            internal Transform TopBoat;
            internal Transform WorldBoat;
            internal SaveableObject VesselSaveable;
        }

        public void ClearCurrentPort()
        {
            CurrentPort = null;
            CurrentPortDude = null;
            AvailableAtPort = new List<Crewman>();
        }

        public void ClearCurrentPort(PortDude portDude)
        {
            if (portDude != null && CurrentPortDude != null && CurrentPortDude != portDude)
                return;

            ClearCurrentPort();
        }

        public bool ValidateCurrentPortDudeForHiring(out string reason)
        {
            reason = null;
            if (CurrentPort == null)
            {
                reason = "Visit a Port Trader to hire crew.";
                return false;
            }

            if (CurrentPortDude == null)
                CurrentPortDude = CurrentPort.GetDude();

            if (IsPlayerCloseToCurrentPortDude())
                return true;

            ClearCurrentPort();
            reason = "Visit a Port Trader to hire crew.";
            return false;
        }

        private bool IsPlayerCloseToCurrentPortDude()
        {
            if (CurrentPortDude == null || Refs.charController == null)
                return false;

            Transform playerTransform = Refs.charController.transform;
            if (playerTransform == null)
                return false;

            Vector3 playerPosition = playerTransform.position;
            Collider[] colliders = CurrentPortDude.GetComponentsInChildren<Collider>();
            bool foundCollider = false;
            float paddedRangeSqr = PortDudeHireTriggerPadding * PortDudeHireTriggerPadding;

            foreach (var collider in colliders)
            {
                if (collider == null || !collider.enabled || !collider.gameObject.activeInHierarchy)
                    continue;

                foundCollider = true;
                Vector3 closestPoint = collider.ClosestPoint(playerPosition);
                if ((closestPoint - playerPosition).sqrMagnitude <= paddedRangeSqr)
                    return true;

                Bounds paddedBounds = collider.bounds;
                paddedBounds.Expand(PortDudeHireTriggerPadding * 2f);
                if (paddedBounds.Contains(playerPosition))
                    return true;
            }

            if (foundCollider || CurrentPortDude.transform == null)
                return false;

            return Vector3.Distance(playerPosition, CurrentPortDude.transform.position) <= PortDudeHireFallbackRange;
        }



        // Weights × 2 so 2.5 % entries become integers; total = 200.
        private static readonly int[] SimpleWeights = { 145, 10, 10, 5, 5, 5, 5, 10, 5 };
        private static readonly int[] HubWeights    = { 100, 20, 20, 10, 10, 10, 10, 10, 10 };
        private static readonly ShipRole[] WeightedRoles =
        {
            ShipRole.Deckhand, ShipRole.Navigator, ShipRole.Pilot,
            ShipRole.ChiefOfficer, ShipRole.Chef, ShipRole.Quartermaster, ShipRole.Supercargo,
            ShipRole.Lookout, ShipRole.Steward
        };

        private Crewman GenerateRandomCrewman(bool hub)
        {
            string name = CrewNamePool[rng.Next(CrewNamePool.Length)];
            int[] weights = hub ? HubWeights : SimpleWeights;
            int roll = rng.Next(200);
            int cumulative = 0;
            ShipRole role = WeightedRoles[0];
            for (int i = 0; i < WeightedRoles.Length; i++)
            {
                cumulative += weights[i];
                if (roll < cumulative) { role = WeightedRoles[i]; break; }
            }
            return new Crewman(name, role, rng);
        }

        public Crewman CreateRandomCrewman(ShipRole role)
        {
            string name = CrewNamePool[rng.Next(CrewNamePool.Length)];
            return new Crewman(name, role, rng);
        }

        public IReadOnlyList<LegendaryCrewDefinition> LegendaryCrewDefinitions => LegendaryCrewCatalog.All;

        public bool IsLegendaryCrew(Crewman c)
        {
            return c != null && LegendaryCrewCatalog.IsLegendaryId(c.Id);
        }

        public bool IsLegendaryCrewOnShip(string id)
        {
            return Crew.Any(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        public bool CanAddLegendaryCrewToRoster(LegendaryCrewDefinition definition, out string reason)
        {
            reason = null;
            if (definition == null)
            {
                reason = "No legendary crew selected.";
                return false;
            }

            if (IsLegendaryCrewOnShip(definition.Id))
            {
                reason = definition.Name + " is already aboard.";
                return false;
            }

            if (definition.Role == ShipRole.ChiefOfficer && FirstOfficerCount >= MaxFirstOfficers)
            {
                reason = "No more than two First Officers may be aboard.";
                return false;
            }

            return true;
        }

        public bool AddLegendaryCrewToRoster(string id, out string reason)
        {
            reason = null;
            if (!LegendaryCrewCatalog.TryGet(id, out var definition))
            {
                reason = "Unknown legendary crew.";
                return false;
            }

            if (!CanAddLegendaryCrewToRoster(definition, out reason))
                return false;

            RemoveLegendaryCrewFromPortPools(definition.Id);
            Crew.Add(LegendaryCrewCatalog.Create(definition));
            if (CurrentPort != null && PortCrewPools.TryGetValue(CurrentPort.GetPortName(), out var current))
                AvailableAtPort = current;
            return true;
        }

        private void EnsureLegendaryCrewAtPort(string portName)
        {
            if (string.IsNullOrEmpty(portName))
                return;

            if (!PortCrewPools.ContainsKey(portName))
                PortCrewPools[portName] = new List<Crewman>();

            foreach (var definition in LegendaryCrewCatalog.ForPort(portName))
            {
                RemoveLegendaryCrewFromNonHomePortPools(definition);
                if (IsLegendaryCrewOnShip(definition.Id) || IsLegendaryCrewWaitingAtHome(definition))
                    continue;

                PortCrewPools[portName].Add(LegendaryCrewCatalog.Create(definition));
            }
        }

        private bool IsLegendaryCrewWaitingAtHome(LegendaryCrewDefinition definition)
        {
            if (definition == null)
                return false;

            foreach (var kv in PortCrewPools)
            {
                if (!LegendaryCrewCatalog.IsPortMatch(definition.HomePort, kv.Key))
                    continue;

                return kv.Value.Any(c => string.Equals(c.Id, definition.Id, StringComparison.OrdinalIgnoreCase));
            }

            return false;
        }

        private void RemoveLegendaryCrewFromNonHomePortPools(LegendaryCrewDefinition definition)
        {
            if (definition == null)
                return;

            foreach (var kv in PortCrewPools)
            {
                if (LegendaryCrewCatalog.IsPortMatch(definition.HomePort, kv.Key))
                    continue;

                kv.Value.RemoveAll(c => string.Equals(c.Id, definition.Id, StringComparison.OrdinalIgnoreCase));
            }
        }

        private void RemoveLegendaryCrewFromPortPools(string id)
        {
            foreach (var pool in PortCrewPools.Values)
                pool.RemoveAll(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        private void AddCrewToPortPool(string portName, Crewman crewman)
        {
            if (string.IsNullOrEmpty(portName) || crewman == null)
                return;

            if (!PortCrewPools.ContainsKey(portName))
                PortCrewPools[portName] = new List<Crewman>();

            if (!PortCrewPools[portName].Any(c => c.Id == crewman.Id))
                PortCrewPools[portName].Add(crewman);

            if (CurrentPort != null && LegendaryCrewCatalog.IsPortMatch(CurrentPort.GetPortName(), portName))
                AvailableAtPort = PortCrewPools[portName];
        }

        public bool CanHireCrew(Crewman c, out string reason)
        {
            reason = null;
            if (!ValidateCurrentPortDudeForHiring(out reason))
                return false;

            if (c == null)
            {
                reason = "No crew selected.";
                return false;
            }

            if (c.Role == ShipRole.ChiefOfficer && FirstOfficerCount >= MaxFirstOfficers)
            {
                reason = "No more than two First Officers may be aboard.";
                return false;
            }

            return true;
        }

        public void HireCrew(Crewman c)
        {
            if (!CanHireCrew(c, out _)) return;
            AvailableAtPort.Remove(c);
            Crew.Add(c);
        }

        public void FireCrew(Crewman c)
        {
            bool wasFirstOfficer = c != null && c.Role == ShipRole.ChiefOfficer;
            var navReq = NavigateRequests.FirstOrDefault(r => r.Navigator == c);
            if (navReq != null) CancelNavigateRequest(navReq);
            if (ActivePilotTask?.AssignedCrewman == c)   StopPilot();
            if (ActiveLookoutTask?.AssignedCrewman == c) StopLookout();
            if (ActiveSkullingRequest != null && ActiveSkullingRequest.HasCrew(c)) CancelSkullingRequest();
            if (ActiveStewardPhilosophyRequest?.AssignedCrewman == c) CancelStewardPhilosophy();
            if (ActiveStewardTuckInRequest?.AssignedCrewman == c) CancelStewardTuckIn(suppress: false);
            if (_assignedNavigator == c) _assignedNavigator = null;
            var sleepReq = SleepRequests.FirstOrDefault(r => r.AssignedCrewman == c);
            if (sleepReq != null) CancelSleepRequest(sleepReq);
            foreach (var request in LanternRequests.Where(r => r.AssignedCrewman == c).ToList())
                CancelLanternRequest(request);
            foreach (var request in LanternRefillRequests.Where(r => r.AssignedCrewman == c).ToList())
                CancelLanternRefillRequest(request);
            var swabReq = SwabDecksRequests.FirstOrDefault(r => r.AssignedCrewman == c);
            if (swabReq != null) CancelSwabDecksRequest(swabReq);
            foreach (var request in StewardFoodRequests.Where(r => r.AssignedCrewman == c).ToList())
                CancelStewardFoodRequest(request);
            foreach (var request in StewardWaterRequests.Where(r => r.AssignedCrewman == c).ToList())
                CancelStewardWaterRequest(request);
            c.CurrentTask = null;
            Crew.Remove(c);
            if (IsLegendaryCrew(c) && LegendaryCrewCatalog.TryGet(c.Id, out var legendary))
            {
                AddCrewToPortPool(legendary.HomePort, c);
            }
            else if (CurrentPort != null)
            {
                string key = CurrentPort.GetPortName();
                AddCrewToPortPool(key, c);
            }

            if (wasFirstOfficer && !HasFirstOfficer)
                ResetAllCrewShiftsToAdHoc();
        }

        public void RestoreShipCrew(List<CrewmanSaveData> saved)
        {
            _lastGlobalTime = -1f;
            _lastShiftLocalTime = -1f;
            Crew.Clear();
            if (saved == null || saved.Count == 0) { return; }
            foreach (var d in saved)
                Crew.Add(FromSaveData(d));
            EnsureFirstOfficerShiftAuthority();
        }

        public void RestorePortPools(Dictionary<string, List<CrewmanSaveData>> saved)
        {
            PortCrewPools.Clear();
            if (saved == null) return;
            foreach (var kv in saved)
            {
                PortCrewPools[kv.Key] = kv.Value.Select(FromSaveData).ToList();
                EnsureLegendaryCrewAtPort(kv.Key);
            }
        }

        public void RestorePortCrewRefreshDay(int day)
        {
            LastPortCrewRefreshDay = day;
        }

        public void SetCrewShift(Crewman crewman, CrewShift shift)
        {
            if (crewman == null)
                return;

            if (shift != CrewShift.AdHoc && !HasFirstOfficer)
                return;

            crewman.SetShift(shift);
            if (shift == CrewShift.AdHoc)
                crewman.SetShiftSleepPending(false);
        }

        public bool CanSetCrewShift(CrewShift shift)
        {
            return shift == CrewShift.AdHoc || HasFirstOfficer;
        }

        public void SetFirstOfficerAutoTrimEnabled(bool enabled)
        {
            FirstOfficerAutoTrimEnabled = enabled;
            if (!enabled)
                _lastFirstOfficerTrimGameHours = GetCurrentGameHours();
        }

        public void SetFirstOfficerStandingOrdersEnabled(bool enabled)
        {
            FirstOfficerStandingOrdersEnabled = enabled;
            if (!enabled)
                ResetStandingOrdersRuntimeState();
        }

        public void RestoreFirstOfficerSettings(int settingsVersion, bool autoTrimEnabled,
                                                bool standingOrdersEnabled)
        {
            FirstOfficerAutoTrimEnabled = settingsVersion <= 0 || autoTrimEnabled;
            FirstOfficerStandingOrdersEnabled = settingsVersion > 0 && standingOrdersEnabled;
            ResetStandingOrdersRuntimeState();
        }

        public void SetStewardThirstLimit(float percent)
        {
            StewardThirstLimitPercent = Mathf.Clamp(percent, 0f, 100f);
        }

        public void SetStewardHungerLimit(float percent)
        {
            StewardHungerLimitPercent = Mathf.Clamp(percent, 0f, 100f);
        }

        public void SetStewardTuckInEnabled(bool enabled)
        {
            StewardTuckInEnabled = enabled;
            if (!enabled)
                CancelStewardTuckIn(suppress: false);
        }

        public void RestoreStewardSettings(int settingsVersion, float thirstLimitPercent, float hungerLimitPercent,
                                           bool tuckInEnabled)
        {
            StewardThirstLimitPercent = settingsVersion <= 0 ? 50f : Mathf.Clamp(thirstLimitPercent, 0f, 100f);
            StewardHungerLimitPercent = settingsVersion <= 0 ? 50f : Mathf.Clamp(hungerLimitPercent, 0f, 100f);
            StewardTuckInEnabled = settingsVersion >= 2 && tuckInEnabled;
        }

        public void SetMaintenanceBailOneDeckhandThreshold(float percent)
        {
            MaintenanceBailOneDeckhandThresholdPercent = Mathf.Clamp(percent, 0f, 100f);
            if (MaintenanceBailTwoDeckhandsThresholdPercent < MaintenanceBailOneDeckhandThresholdPercent)
                MaintenanceBailTwoDeckhandsThresholdPercent = MaintenanceBailOneDeckhandThresholdPercent;
            if (MaintenanceBailAllDeckhandsThresholdPercent < MaintenanceBailTwoDeckhandsThresholdPercent)
                MaintenanceBailAllDeckhandsThresholdPercent = MaintenanceBailTwoDeckhandsThresholdPercent;
        }

        public void SetMaintenanceBailTwoDeckhandsThreshold(float percent)
        {
            MaintenanceBailTwoDeckhandsThresholdPercent = Mathf.Clamp(percent, 0f, 100f);
            if (MaintenanceBailOneDeckhandThresholdPercent > MaintenanceBailTwoDeckhandsThresholdPercent)
                MaintenanceBailOneDeckhandThresholdPercent = MaintenanceBailTwoDeckhandsThresholdPercent;
            if (MaintenanceBailAllDeckhandsThresholdPercent < MaintenanceBailTwoDeckhandsThresholdPercent)
                MaintenanceBailAllDeckhandsThresholdPercent = MaintenanceBailTwoDeckhandsThresholdPercent;
        }

        public void SetMaintenanceBailAllDeckhandsThreshold(float percent)
        {
            MaintenanceBailAllDeckhandsThresholdPercent = Mathf.Clamp(percent, 0f, 100f);
            if (MaintenanceBailTwoDeckhandsThresholdPercent > MaintenanceBailAllDeckhandsThresholdPercent)
                MaintenanceBailTwoDeckhandsThresholdPercent = MaintenanceBailAllDeckhandsThresholdPercent;
            if (MaintenanceBailOneDeckhandThresholdPercent > MaintenanceBailTwoDeckhandsThresholdPercent)
                MaintenanceBailOneDeckhandThresholdPercent = MaintenanceBailTwoDeckhandsThresholdPercent;
        }

        public void SetMaintenanceLanternAutoEnabled(bool enabled)
        {
            MaintenanceLanternAutoEnabled = enabled;
            _lastLanternWantedLit = null;
            _nextLanternAutoScanRealtime = 0f;
        }

        public void SetMaintenanceLanternLightHour(float hour)
        {
            MaintenanceLanternLightHour = ClampLanternHour(hour);
            _lastLanternWantedLit = null;
            _nextLanternAutoScanRealtime = 0f;
        }

        public void SetMaintenanceLanternExtinguishHour(float hour)
        {
            MaintenanceLanternExtinguishHour = ClampLanternHour(hour);
            _lastLanternWantedLit = null;
            _nextLanternAutoScanRealtime = 0f;
        }

        // Snap to 15-minute steps; 24:00 is the same as 00:00.
        private static float ClampLanternHour(float hour) =>
            NormalizeHour(Mathf.Round(Mathf.Clamp(hour, 0f, 24f) * 4f) / 4f);

        public void SetMaintenanceLanternRefillEnabled(bool enabled)
        {
            MaintenanceLanternRefillEnabled = enabled;
            _lastLanternRefillScanGameHours = -1f;
        }

        public void RestoreMaintenanceSettings(
            int settingsVersion,
            float oneDeckhandThresholdPercent,
            float twoDeckhandsThresholdPercent,
            float allDeckhandsThresholdPercent,
            bool lanternAutoEnabled = true,
            bool lanternRefillEnabled = true,
            float lanternLightHour = DefaultLanternLightHour,
            float lanternExtinguishHour = DefaultLanternExtinguishHour)
        {
            // Saves before version 3 predate adjustable lantern times.
            SetMaintenanceLanternLightHour(settingsVersion < 3 ? DefaultLanternLightHour : lanternLightHour);
            SetMaintenanceLanternExtinguishHour(settingsVersion < 3 ? DefaultLanternExtinguishHour : lanternExtinguishHour);

            if (settingsVersion <= 0)
            {
                MaintenanceBailOneDeckhandThresholdPercent = 15f;
                MaintenanceBailTwoDeckhandsThresholdPercent = 35f;
                MaintenanceBailAllDeckhandsThresholdPercent = 66f;
                MaintenanceLanternAutoEnabled = true;
                MaintenanceLanternRefillEnabled = true;
                return;
            }

            MaintenanceBailOneDeckhandThresholdPercent = Mathf.Clamp(oneDeckhandThresholdPercent, 0f, 100f);
            MaintenanceBailTwoDeckhandsThresholdPercent = Mathf.Clamp(twoDeckhandsThresholdPercent, 0f, 100f);
            MaintenanceBailAllDeckhandsThresholdPercent = Mathf.Clamp(allDeckhandsThresholdPercent, 0f, 100f);
            MaintenanceLanternAutoEnabled = settingsVersion < 2 || lanternAutoEnabled;
            MaintenanceLanternRefillEnabled = settingsVersion < 2 || lanternRefillEnabled;
            SetMaintenanceBailTwoDeckhandsThreshold(MaintenanceBailTwoDeckhandsThresholdPercent);
            SetMaintenanceBailAllDeckhandsThreshold(MaintenanceBailAllDeckhandsThresholdPercent);
        }

        public void RestorePayData(int totalSalaryPay, int[] totalSharePayByCurrency, Dictionary<int, CargoPaySaveData> cargoPayRecords)
        {
            TotalSalaryPay = Math.Max(0, totalSalaryPay);
            TotalSharePayByCurrency = new int[4];
            if (totalSharePayByCurrency != null)
            {
                for (int i = 0; i < TotalSharePayByCurrency.Length && i < totalSharePayByCurrency.Length; i++)
                    TotalSharePayByCurrency[i] = Math.Max(0, totalSharePayByCurrency[i]);
            }

            CargoPayRecords = cargoPayRecords != null
                ? new Dictionary<int, CargoPaySaveData>(cargoPayRecords)
                : new Dictionary<int, CargoPaySaveData>();
        }

        public void StoreLookoutCertainties(Dictionary<string, float> certainties)
        {
            LookoutCertainties = new Dictionary<string, float>();
            if (certainties == null)
                return;

            foreach (var kv in certainties)
            {
                float certainty = Mathf.Clamp(kv.Value, 0f, 2f);
                if (certainty > 0f)
                    LookoutCertainties[kv.Key] = certainty;
            }

            PruneLookoutIdentifiedNames();
        }

        public Dictionary<string, float> GetLookoutCertaintySnapshot()
        {
            return new Dictionary<string, float>(LookoutCertainties ?? new Dictionary<string, float>());
        }

        public float GetLookoutCertainty(IslandHorizon island)
        {
            if (island == null || LookoutCertainties == null)
                return 0f;

            return LookoutCertainties.TryGetValue(LookoutVisibility.GetIslandKey(island), out float certainty)
                ? certainty
                : 0f;
        }

        public void SetLookoutCertainty(IslandHorizon island, float certainty)
        {
            if (island == null)
                return;

            if (LookoutCertainties == null)
                LookoutCertainties = new Dictionary<string, float>();

            string key = LookoutVisibility.GetIslandKey(island);
            certainty = Mathf.Clamp(certainty, 0f, 2f);
            if (certainty <= 0f)
                LookoutCertainties.Remove(key);
            else
                LookoutCertainties[key] = certainty;

            if (certainty < 1f)
                ForgetLookoutIslandName(key);
        }

        public void StoreLookoutIdentifiedNames(Dictionary<string, string> identifiedNames)
        {
            LookoutIdentifiedNames = new Dictionary<string, string>();
            if (identifiedNames == null)
                return;

            foreach (var kv in identifiedNames)
            {
                if (!string.IsNullOrEmpty(kv.Key)
                    && !string.IsNullOrEmpty(kv.Value)
                    && LookoutCertainties != null
                    && LookoutCertainties.TryGetValue(kv.Key, out float certainty)
                    && certainty >= 1f)
                    LookoutIdentifiedNames[kv.Key] = kv.Value;
            }
        }

        public Dictionary<string, string> GetLookoutIdentifiedNamesSnapshot()
        {
            PruneLookoutIdentifiedNames();
            return new Dictionary<string, string>(LookoutIdentifiedNames ?? new Dictionary<string, string>());
        }

        public void RememberLookoutIslandName(IslandHorizon island, string islandName)
        {
            if (island == null
                || string.IsNullOrEmpty(islandName)
                || GetLookoutCertainty(island) < 1f
                || !LookoutIslandKnowledge.HasPlayerVisitedIsland(island))
                return;

            if (LookoutIdentifiedNames == null)
                LookoutIdentifiedNames = new Dictionary<string, string>();

            LookoutIdentifiedNames[LookoutVisibility.GetIslandKey(island)] = islandName;
        }

        public bool TryGetRememberedLookoutIslandName(IslandHorizon island, out string islandName)
        {
            islandName = null;
            if (island == null || LookoutIdentifiedNames == null)
                return false;

            string key = LookoutVisibility.GetIslandKey(island);
            if (GetLookoutCertainty(island) < 1f)
            {
                ForgetLookoutIslandName(key);
                return false;
            }

            if (!LookoutIslandKnowledge.HasPlayerVisitedIsland(island))
            {
                ForgetLookoutIslandName(key);
                return false;
            }

            return LookoutIdentifiedNames.TryGetValue(key, out islandName)
                && !string.IsNullOrEmpty(islandName);
        }

        private void ForgetLookoutIslandName(string key)
        {
            if (!string.IsNullOrEmpty(key) && LookoutIdentifiedNames != null)
                LookoutIdentifiedNames.Remove(key);
        }

        private void PruneLookoutIdentifiedNames()
        {
            if (LookoutIdentifiedNames == null || LookoutIdentifiedNames.Count == 0)
                return;

            foreach (string key in LookoutIdentifiedNames.Keys.ToList())
            {
                if (LookoutCertainties == null
                    || !LookoutCertainties.TryGetValue(key, out float certainty)
                    || certainty < 1f)
                    LookoutIdentifiedNames.Remove(key);
            }
        }

        public void StoreLookoutIgnoredUntil(Dictionary<string, float> ignoredUntil)
        {
            LookoutIgnoredUntil = new Dictionary<string, float>();
            if (ignoredUntil == null)
                return;

            float now = GetCurrentGameHours();
            foreach (var kv in ignoredUntil)
                if (!string.IsNullOrEmpty(kv.Key) && kv.Value > now)
                    LookoutIgnoredUntil[kv.Key] = kv.Value;
        }

        public Dictionary<string, float> GetLookoutIgnoredUntilSnapshot()
        {
            PruneExpiredLookoutIgnores();
            return new Dictionary<string, float>(LookoutIgnoredUntil ?? new Dictionary<string, float>());
        }

        public void IgnoreLookoutIsland(IslandHorizon island, float gameHours)
        {
            if (island == null || gameHours <= 0f)
                return;

            if (LookoutIgnoredUntil == null)
                LookoutIgnoredUntil = new Dictionary<string, float>();

            LookoutIgnoredUntil[LookoutVisibility.GetIslandKey(island)] = GetCurrentGameHours() + gameHours;
        }

        public void ClearLookoutIgnore(IslandHorizon island)
        {
            if (island == null || LookoutIgnoredUntil == null)
                return;

            LookoutIgnoredUntil.Remove(LookoutVisibility.GetIslandKey(island));
        }

        public bool IsLookoutIgnored(IslandHorizon island)
        {
            return GetLookoutIgnoreRemainingHours(island) > 0f;
        }

        public float GetLookoutIgnoreRemainingHours(IslandHorizon island)
        {
            if (island == null || LookoutIgnoredUntil == null)
                return 0f;

            string key = LookoutVisibility.GetIslandKey(island);
            if (!LookoutIgnoredUntil.TryGetValue(key, out float until))
                return 0f;

            float remaining = until - GetCurrentGameHours();
            if (remaining > 0f)
                return remaining;

            LookoutIgnoredUntil.Remove(key);
            return 0f;
        }

        public bool HasIgnoredLookoutIslands()
        {
            PruneExpiredLookoutIgnores();
            return LookoutIgnoredUntil != null && LookoutIgnoredUntil.Count > 0;
        }

        private void PruneExpiredLookoutIgnores()
        {
            if (LookoutIgnoredUntil == null || LookoutIgnoredUntil.Count == 0)
                return;

            float now = GetCurrentGameHours();
            foreach (string key in LookoutIgnoredUntil.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList())
                LookoutIgnoredUntil.Remove(key);
        }

        private static float GetCurrentGameHours()
        {
            float time = Sun.sun != null ? Sun.sun.globalTime : 0f;
            return GameState.day * 24f + time;
        }

        private void TickLookoutPassiveCertaintyDecay()
        {
            float now = GetCurrentGameHours();
            if (_lastLookoutPassiveDecayGameHours < 0f)
            {
                _lastLookoutPassiveDecayGameHours = now;
                return;
            }

            float deltaHours = now - _lastLookoutPassiveDecayGameHours;
            if (deltaHours <= 0f)
                return;

            _lastLookoutPassiveDecayGameHours = now;

            if (ActiveLookoutTask != null || LookoutCertainties == null || LookoutCertainties.Count == 0)
                return;

            foreach (string key in LookoutCertainties.Keys.ToList())
            {
                float certainty = Mathf.Clamp(LookoutCertainties[key] - deltaHours, 0f, 2f);
                if (certainty <= 0f)
                    LookoutCertainties.Remove(key);
                else
                    LookoutCertainties[key] = certainty;

                if (certainty < 1f)
                    ForgetLookoutIslandName(key);
            }
        }

        public void StoreVisitedPorts(Dictionary<string, bool> visitedPorts)
        {
            VisitedPorts = new Dictionary<string, bool>();
            if (visitedPorts == null)
                return;

            foreach (var kv in visitedPorts)
                if (!string.IsNullOrEmpty(kv.Key) && kv.Value)
                    VisitedPorts[kv.Key] = true;
        }

        public Dictionary<string, bool> GetVisitedPortsSnapshot()
        {
            return new Dictionary<string, bool>(VisitedPorts ?? new Dictionary<string, bool>());
        }

        public void StoreNavigatorIslandMap(Dictionary<string, NavigatorIslandMapEntrySaveData> saved)
        {
            NavigatorIslandMap = new Dictionary<string, NavigatorIslandMapEntrySaveData>();
            if (saved == null)
                return;

            foreach (var kv in saved)
            {
                var entry = kv.Value;
                if (entry == null || string.IsNullOrEmpty(kv.Key))
                    continue;

                entry.key = string.IsNullOrEmpty(entry.key) ? kv.Key : entry.key;
                if (entry.latitudeCount > 0 || entry.longitudeCount > 0)
                    NavigatorIslandMap[kv.Key] = entry;
            }
        }

        public Dictionary<string, NavigatorIslandMapEntrySaveData> GetNavigatorIslandMapSnapshot()
        {
            return new Dictionary<string, NavigatorIslandMapEntrySaveData>(
                NavigatorIslandMap ?? new Dictionary<string, NavigatorIslandMapEntrySaveData>());
        }

        public void RegisterVisitedPort(Port port)
        {
            if (port == null)
                return;

            RegisterVisitedPort(port.GetPortName());
        }

        public void RegisterVisitedPort(string portName)
        {
            if (string.IsNullOrEmpty(portName))
                return;

            if (VisitedPorts == null)
                VisitedPorts = new Dictionary<string, bool>();

            VisitedPorts[portName] = true;
        }

        public bool HasVisitedPort(string portName)
        {
            if (string.IsNullOrEmpty(portName))
                return false;

            if (VisitedPorts != null
                && VisitedPorts.TryGetValue(portName, out bool visited)
                && visited)
                return true;

            return false;
        }

        public void StoreQuartermasterWaterRefills(Dictionary<string, int> nextAllowedDays)
        {
            quartermasterWaterRefillNextAllowedDay = new Dictionary<string, int>();
            if (nextAllowedDays == null)
                return;

            foreach (var kv in nextAllowedDays)
                if (!string.IsNullOrEmpty(kv.Key) && kv.Value > GameState.day)
                    quartermasterWaterRefillNextAllowedDay[kv.Key] = kv.Value;
        }

        public Dictionary<string, int> GetQuartermasterWaterRefillSnapshot()
        {
            PruneQuartermasterWaterRefillCooldowns();
            return new Dictionary<string, int>(
                quartermasterWaterRefillNextAllowedDay ?? new Dictionary<string, int>());
        }

        private void PruneQuartermasterWaterRefillCooldowns()
        {
            if (quartermasterWaterRefillNextAllowedDay == null || quartermasterWaterRefillNextAllowedDay.Count == 0)
                return;

            foreach (string key in quartermasterWaterRefillNextAllowedDay
                .Where(kv => kv.Value <= GameState.day)
                .Select(kv => kv.Key)
                .ToList())
                quartermasterWaterRefillNextAllowedDay.Remove(key);
        }

        public void RecordCargoPurchase(ShipItem item, int price, int currency)
        {
            var saveable = item != null ? item.GetComponent<SaveablePrefab>() : null;
            if (saveable == null || saveable.instanceId <= 0 || price <= 0 || !IsSupportedCurrency(currency))
                return;

            CargoPayRecords[saveable.instanceId] = new CargoPaySaveData
            {
                instanceId = saveable.instanceId,
                prefabIndex = saveable.prefabIndex,
                purchasePrice = price,
                purchaseCurrency = currency,
                purchaseDay = GameState.day,
                sold = false
            };
        }

        public void RecordCargoSale(ShipItem item, int salePrice, int saleCurrency)
        {
            var saveable = item != null ? item.GetComponent<SaveablePrefab>() : null;
            if (saveable == null || saveable.instanceId <= 0 || salePrice <= 0 || !IsSupportedCurrency(saleCurrency))
                return;

            if (!CargoPayRecords.TryGetValue(saveable.instanceId, out var record) || record.sold)
                return;

            int purchaseInSaleCurrency = ConvertCurrency(record.purchasePrice, record.purchaseCurrency, saleCurrency);
            int profit = salePrice - purchaseInSaleCurrency;
            int sharePaid = 0;
            if (profit > 0 && Crew.Count > 0)
            {
                int shareOwed = Crew.Sum(c => Mathf.CeilToInt(profit * GetProfitSharePercent(c.Role) * 0.01f));
                sharePaid = DeductCurrency(saleCurrency, shareOwed);
                if (sharePaid > 0)
                {
                    TotalSharePayByCurrency[saleCurrency] += sharePaid;
                    LogCrewPayment(-sharePaid, saleCurrency);
                }
            }

            record.salePrice = salePrice;
            record.saleCurrency = saleCurrency;
            record.saleDay = GameState.day;
            record.profit = profit;
            record.sharePaid = sharePaid;
            record.sold = true;
        }

        public void ForgetDestroyedCargo(ShipItem item)
        {
            var saveable = item != null ? item.GetComponent<SaveablePrefab>() : null;
            if (saveable == null || saveable.instanceId <= 0)
                return;

            if (CargoPayRecords.TryGetValue(saveable.instanceId, out var record) && !record.sold)
                CargoPayRecords.Remove(saveable.instanceId);
        }

        private static int GetProfitSharePercent(ShipRole role)
        {
            switch (role)
            {
                case ShipRole.Quartermaster:
                case ShipRole.Supercargo:
                    return 2;
                case ShipRole.Lookout:
                case ShipRole.Pilot:
                    return 3;
                case ShipRole.Navigator:
                    return 4;
                case ShipRole.ChiefOfficer:
                    return 7;
                default:
                    return 1;
            }
        }

        public string GetSharePaySummary()
        {
            if (TotalSharePayByCurrency == null || TotalSharePayByCurrency.All(v => v <= 0))
                return "0";

            string[] parts = new string[TotalSharePayByCurrency.Length];
            int count = 0;
            for (int i = 0; i < TotalSharePayByCurrency.Length; i++)
            {
                if (TotalSharePayByCurrency[i] <= 0)
                    continue;
                parts[count++] = TotalSharePayByCurrency[i] + " " + PlayerGold.GetCurrencySymbol(i);
            }
            return string.Join(" / ", parts.Take(count).ToArray());
        }

        private static bool IsSupportedCurrency(int currency)
        {
            return currency >= 0 && currency < 4;
        }

        private static int DeductCurrency(int currency, int requestedAmount)
        {
            if (requestedAmount <= 0 || PlayerGold.currency == null || PlayerGold.currency.Length <= currency)
                return 0;
            if (PlayerGold.currency[currency] <= 0)
                return 0;

            int paid = Math.Min(requestedAmount, PlayerGold.currency[currency]);
            PlayerGold.currency[currency] -= paid;
            return paid;
        }

        private static int ConvertCurrency(int amount, int fromCurrency, int toCurrency)
        {
            if (amount <= 0 || fromCurrency == toCurrency || CurrencyMarket.instance == null)
                return amount;
            if (!IsSupportedCurrency(fromCurrency) || !IsSupportedCurrency(toCurrency))
                return amount;

            var prices = CurrencyMarket.instance.currentPrices;
            if (prices == null || prices.Length <= Math.Max(fromCurrency, toCurrency) || prices[fromCurrency] <= 0f)
                return amount;

            float rawValue = amount / prices[fromCurrency];
            return Mathf.RoundToInt(rawValue * prices[toCurrency]);
        }

        private static void LogCrewPayment(int amount, int currency)
        {
            if (DayLogs.instance != null && DayLogs.instance.dayLogs != null && DayLogs.instance.dayLogs.Length > currency)
                DayLogs.instance.dayLogs[currency].LogTransaction(amount, TransactionCategory.other);
            if (MoneyNotification.instance != null)
                MoneyNotification.instance.PlayNotif(amount, currency);
        }

        private static Crewman FromSaveData(CrewmanSaveData d)
        {
            var crewman = new Crewman(d.name, d.role,
                d.strength, d.dexterity, d.constitution, d.intelligence, d.wisdom, d.charisma,
                d.advStrength, d.advDexterity, d.advConstitution, d.advIntelligence, d.advWisdom, d.advCharisma,
                d.currentStamina,
                d.id,
                d.modelIndex,
                d.shift,
                d.adrenalineCrash);
            crewman.SetAppearance(d.appearance);
            return crewman;
        }

        public void addSail(SimpleSail sail)
        {
            Console.WriteLine(string.Format("Finalizing Sail:{0}, with Halyard:{1}, Sheet:{2}",
                sail.getRealSail().name, sail.getHalyardWinch()?.name ?? "NULL", sail.getSheetWinch()?.name ?? "NULL"));
            RestoreFriendlyName(sail);
            simpleSails.Add(sail);
            allSails.Add(sail);
        }

        public void addDualSheetSail(DualSheetSail sail)
        {
            Console.WriteLine(string.Format("Finalizing Sail:{0}, with Halyard:{1}, PortSheet:{2}, StarboardSheet:{3}",
                sail.getRealSail().name, sail.getHalyardWinch()?.name ?? "NULL", sail.getPortSheetWinch()?.name ?? "NULL", sail.getStarboardSheetWinch()?.name ?? "NULL"));
            RestoreFriendlyName(sail);
            dualSheetSails.Add(sail);
            allSails.Add(sail);
        }

        public void addSquareSail(DualSheetSail sail)
        {
            Console.WriteLine(string.Format("Finalizing Square Sail:{0}, with Halyard:{1}, PortSheet:{2}, StarboardSheet:{3}",
                sail.getRealSail().name, sail.getHalyardWinch()?.name ?? "NULL", sail.getPortSheetWinch()?.name ?? "NULL", sail.getStarboardSheetWinch()?.name ?? "NULL"));
            RestoreFriendlyName(sail);
            squareSails.Add(sail);
            allSails.Add(sail);
        }

        private void RestoreFriendlyName(ICommonSailActions sail)
        {
            if (CurrentVesselKey == null) return;
            if (!AllVesselsData.TryGetValue(CurrentVesselKey, out var d)) return;
            if (d.sailFriendlyNames != null && d.sailFriendlyNames.TryGetValue(sail.getDefaultIdentifier(), out string name))
                sail.FriendlyName = name;
        }

        public void SetSailFriendlyName(ICommonSailActions sail, string name)
        {
            sail.FriendlyName = name;
            if (CurrentVesselKey == null) return;
            if (!AllVesselsData.ContainsKey(CurrentVesselKey))
                AllVesselsData[CurrentVesselKey] = new VesselSaveData();
            var dict = AllVesselsData[CurrentVesselKey].sailFriendlyNames
                    ?? (AllVesselsData[CurrentVesselKey].sailFriendlyNames = new Dictionary<string, string>());
            if (string.IsNullOrEmpty(name))
                dict.Remove(sail.getDefaultIdentifier());
            else
                dict[sail.getDefaultIdentifier()] = name;
        }

        public bool HasPendingRequestForWinch(GPButtonRopeWinch winch)
        {
            if (!winch || winch.rope == null)
                return false;

            return WorkRequests.Any(r => r.Status != WorkRequestStatus.Complete
                                     && r.Targets.Any(t => t.Winch != null
                                                        && t.Winch.rope != null
                                                        && t.Winch.rope == winch.rope))
                || TrimRequests.Any(r => r.Status != WorkRequestStatus.Complete
                                     && r.Sail.getSheetWinch().rope == winch.rope)
                || JibTrimRequests.Any(r => r.Status != WorkRequestStatus.Complete
                                     && (r.Sail.getPortSheetWinch().rope == winch.rope
                                      || r.Sail.getStarboardSheetWinch().rope == winch.rope))
                || SquareTrimRequests.Any(r => r.Status != WorkRequestStatus.Complete
                                     && (r.Sail.getPortSheetWinch().rope == winch.rope
                                      || r.Sail.getStarboardSheetWinch().rope == winch.rope));
        }

        public bool HasPendingRequestForSail(ICommonSailActions sail)
        {
            return sail != null && HasPendingRequestForSailIdentifier(sail.getDefaultIdentifier());
        }

        public bool HasPendingRequestForSailIdentifier(string sailIdentifier)
        {
            if (string.IsNullOrEmpty(sailIdentifier))
                return false;

            return SailStorageRequests.Any(r => r.Status != WorkRequestStatus.Complete
                && r.SailIdentifier == sailIdentifier)
                || WorkRequests.Any(r => r.Status != WorkRequestStatus.Complete
                    && r.Sail != null && r.Sail.getDefaultIdentifier() == sailIdentifier)
                || TrimRequests.Any(r => r.Status != WorkRequestStatus.Complete
                    && r.Sail.getDefaultIdentifier() == sailIdentifier)
                || JibTrimRequests.Any(r => r.Status != WorkRequestStatus.Complete
                    && r.Sail.getDefaultIdentifier() == sailIdentifier)
                || SquareTrimRequests.Any(r => r.Status != WorkRequestStatus.Complete
                    && r.Sail.getDefaultIdentifier() == sailIdentifier);
        }

        public bool HasPendingRequestForAnyWinch(IEnumerable<GPButtonRopeWinch> winches)
        {
            if (winches == null)
                return false;

            foreach (var winch in winches)
                if (HasPendingRequestForWinch(winch))
                    return true;

            return false;
        }

        public void AddWorkRequest(WorkRequest request)
        {
            if (request == null || request.Targets == null)
                return;

            if (IsNoOpSailWorkRequest(request))
            {
                LogStandingOrderSuppressed(request, "already at target");
                return;
            }

            if (!CanQueueLiveSailWork(request?.Sail))
            {
                LogStandingOrderSuppressed(request, GetLiveSailWorkBlockedReason(request?.Sail));
                return;
            }

            // Reject if any of this request's target winches are already claimed.
            string blockedTargetReason = GetBlockedTargetReason(request.Targets);
            if (blockedTargetReason != null)
            {
                LogStandingOrderSuppressed(request, blockedTargetReason);
                return;
            }

            WorkRequests.Add(request);
            DiagnosticRecorder.OnRequestAdded(request, request.Sail, request.CommandName, request.Targets);
            LogStandingOrderQueued(request);
        }

        private static bool IsNoOpSailWorkRequest(WorkRequest request)
        {
            if (request == null || request.Sail == null || request.Targets == null || request.Targets.Length == 0)
                return false;

            return request.Targets.All(IsWinchTargetWithinNoOpTolerance);
        }

        private static bool IsWinchTargetWithinNoOpTolerance(WinchTarget target)
        {
            return target != null
                && target.Winch != null
                && target.Winch.rope != null
                && target.IsAtTarget();
        }

        public void CancelWorkRequest(WorkRequest request)
        {
            request.CancelPositioning();
            if (request.AssignedCrewman != null)
                request.AssignedCrewman.CurrentTask = null;
            if (request.AssignedCrewman2 != null)
                request.AssignedCrewman2.CurrentTask = null;
            foreach (var t in request.Targets)
                crewWinchInstructions.Remove(t.Winch);
            WorkRequests.Remove(request);
        }

        public void AddTrimRequest(TrimRequest request)
        {
            if (!CanQueueLiveSailWork(request?.Sail))
                return;
            if (HasPendingRequestForWinch(request.Sail.getSheetWinch()))
                return;
            TrimRequests.Add(request);
            DiagnosticRecorder.OnRequestAdded(request, request.Sail, request.CommandName, null);
        }

        public void CancelTrimRequest(TrimRequest request)
        {
            if (request.AssignedCrewman != null)
                request.AssignedCrewman.CurrentTask = null;
            crewWinchInstructions.Remove(request.Sail.getSheetWinch());
            CrewNavigationCoordinator.Instance.Cancel(request);
            TrimRequests.Remove(request);
        }

        public void AddJibTrimRequest(JibTrimRequest request)
        {
            if (!CanQueueLiveSailWork(request?.Sail))
                return;
            var port = request.Sail.getPortSheetWinch();
            var star = request.Sail.getStarboardSheetWinch();
            if (HasPendingRequestForWinch(port) || HasPendingRequestForWinch(star))
                return;
            JibTrimRequests.Add(request);
            DiagnosticRecorder.OnRequestAdded(request, request.Sail, request.CommandName, null);
        }

        public void CancelJibTrimRequest(JibTrimRequest request)
        {
            if (request.AssignedCrewman != null)
                request.AssignedCrewman.CurrentTask = null;
            crewWinchInstructions.Remove(request.Sail.getPortSheetWinch());
            crewWinchInstructions.Remove(request.Sail.getStarboardSheetWinch());
            var nav = CrewNavigationCoordinator.Instance;
            nav.Cancel(request);
            nav.Cancel((request, 1));
            JibTrimRequests.Remove(request);
        }

        public void AddSquareTrimRequest(SquareTrimRequest request)
        {
            if (!CanQueueLiveSailWork(request?.Sail))
                return;
            var port = request.Sail.getPortSheetWinch();
            var star = request.Sail.getStarboardSheetWinch();
            if (HasPendingRequestForWinch(port) || HasPendingRequestForWinch(star))
                return;
            SquareTrimRequests.Add(request);
            DiagnosticRecorder.OnRequestAdded(request, request.Sail, request.CommandName, null);
        }

        private bool CanQueueLiveSailWork(ICommonSailActions sail)
        {
            if (sail == null)
                return true;

            return sail.getRealSail() != null
                && !HasPendingSailStorageRequestForSail(sail);
        }

        private string GetLiveSailWorkBlockedReason(ICommonSailActions sail)
        {
            if (sail == null)
                return null;

            if (sail.getRealSail() == null)
                return "sail unavailable";

            if (HasPendingSailStorageRequestForSail(sail))
                return "sail storage request pending";

            return "live sail work unavailable";
        }

        private bool HasPendingSailStorageRequestForSail(ICommonSailActions sail)
        {
            if (sail == null)
                return false;

            string identifier = sail.getDefaultIdentifier();
            if (string.IsNullOrEmpty(identifier))
                return false;

            return SailStorageRequests.Any(r => r.Status != WorkRequestStatus.Complete
                && r.SailIdentifier == identifier);
        }

        private string GetBlockedTargetReason(IEnumerable<WinchTarget> targets)
        {
            foreach (var target in targets)
            {
                if (target == null || target.Winch == null)
                    return "target winch missing";

                if (target.Winch.rope == null)
                    return "target rope missing";

                if (HasPendingRequestForWinch(target.Winch))
                    return "winch already has pending request: " + target.Winch.name;
            }

            return null;
        }

        private static bool IsStandingOrderRequest(WorkRequest request)
        {
            return request != null
                && !string.IsNullOrEmpty(request.CommandName)
                && request.CommandName.StartsWith("Standing Order", StringComparison.Ordinal);
        }

        private static void LogStandingOrderQueued(WorkRequest request)
        {
            if (!IsStandingOrderRequest(request))
                return;

            CrewDebugLog.Info("StandingOrders",
                "Queued " + request.DisplayLabel + " targets=" + FormatWinchTargets(request.Targets));
        }

        private static void LogStandingOrderSuppressed(WorkRequest request, string reason)
        {
            if (!IsStandingOrderRequest(request))
                return;

            CrewDebugLog.Info("StandingOrders",
                "Suppressed " + request.DisplayLabel + ": " + reason
                + " targets=" + FormatWinchTargets(request.Targets));
            DiagnosticRecorder.Note("Standing order skipped: " + request.DisplayLabel + " (" + reason + ")");
        }

        private static void LogStandingOrderSuppressed(ICommonSailActions sail, string commandName,
                                                       string reason, WinchTarget target)
        {
            DiagnosticRecorder.Note("Standing order skipped: " + commandName + " — " + FormatSailName(sail) + " (" + reason + ")");
            CrewDebugLog.Info("StandingOrders",
                "Suppressed " + commandName + " - " + FormatSailName(sail) + ": " + reason
                + " targets=" + FormatWinchTargets(target == null
                    ? Enumerable.Empty<WinchTarget>()
                    : new[] { target }));
        }

        private static string FormatSailName(ICommonSailActions sail)
        {
            return sail != null ? sail.getSailName() : "no sail";
        }

        private static string FormatStandingOrderTargets(StandingOrderTargets targets)
        {
            if (targets == null)
                return "none";

            var parts = new List<string>();
            if (targets.HasHalyard)
                parts.Add("halyard=" + FormatPercent(targets.Halyard));
            if (targets.HasSimpleSheet)
                parts.Add("sheet=" + FormatPercent(targets.SimpleSheet));
            if (targets.HasPortSheet)
                parts.Add("port=" + FormatPercent(targets.PortSheet));
            if (targets.HasStarboardSheet)
                parts.Add("starboard=" + FormatPercent(targets.StarboardSheet));
            if (targets.HasTrim)
                parts.Add("trim");

            return parts.Count == 0 ? "none" : string.Join(", ", parts.ToArray());
        }

        private static string FormatPercent(float value)
        {
            return Mathf.Clamp01(value).ToString("P0");
        }

        private static string FormatWinchTargets(IEnumerable<WinchTarget> targets)
        {
            if (targets == null)
                return "none";

            return string.Join(", ", targets.Select(t =>
            {
                if (t == null)
                    return "null";
                if (t.Winch == null)
                    return "missing-winch";
                if (t.Winch.rope == null)
                    return t.Winch.name + ":missing-rope";

                return t.Winch.name
                    + " current=" + t.Winch.rope.currentLength.ToString("0.000")
                    + " target=" + t.TargetLength.ToString("0.000")
                    + " action=" + GetWinchTargetActionLabel(t);
            }).ToArray());
        }

        private static string GetWinchTargetActionLabel(WinchTarget target)
        {
            if (target == null || target.Winch == null || target.Winch.rope == null)
                return "unknown";

            float delta = target.TargetLength - target.Winch.rope.currentLength;
            if (delta > WinchTarget.TargetTolerance)
                return "loosen";
            if (delta < -WinchTarget.TargetTolerance)
                return "tighten";
            return "hold";
        }

        public void AddSailStorageRequest(SailStorageRequest request)
        {
            if (request == null || string.IsNullOrEmpty(request.SailIdentifier))
                return;

            if (HasPendingRequestForSailIdentifier(request.SailIdentifier))
                return;

            if (request.Kind == SailStorageRequestKind.Store && !SailStorageService.CanStore(request.Sail))
                return;

            if (request.Kind == SailStorageRequestKind.Restore && request.StowedData == null)
                return;

            SailStorageRequests.Add(request);
        }

        public void CancelSailStorageRequest(SailStorageRequest request)
        {
            request.CancelPositioning();
            if (request.AssignedCrewman != null)
                request.AssignedCrewman.CurrentTask = null;
            CrewNavigationCoordinator.Instance.Cancel(request);
            SailStorageRequests.Remove(request);
        }

        private void CompleteSailStorageRequest(SailStorageRequest request)
        {
            bool changed = false;
            if (request.Kind == SailStorageRequestKind.Store)
            {
                if (SailStorageService.Store(request.Sail, out StowedSailSaveData stored))
                {
                    AddStowedSailData(stored);
                    changed = true;
                }
            }
            else if (request.Kind == SailStorageRequestKind.Restore)
            {
                if (SailStorageService.Restore(request.StowedData))
                {
                    RemoveStowedSailData(request.StowedData?.sailIdentifier);
                    changed = true;
                }
            }

            request.Status = WorkRequestStatus.Complete;
            if (request.AssignedCrewman != null)
                request.AssignedCrewman.CurrentTask = null;

            if (changed)
                Plugin.Instance?.RequestVesselScan();
        }

        private void AddStowedSailData(StowedSailSaveData data)
        {
            if (data == null || string.IsNullOrEmpty(data.sailIdentifier))
                return;

            var vesselData = GetCurrentVesselData();
            if (vesselData == null)
                return;

            if (vesselData.stowedSails == null)
                vesselData.stowedSails = new List<StowedSailSaveData>();

            vesselData.stowedSails.RemoveAll(s => s == null || s.sailIdentifier == data.sailIdentifier);
            vesselData.stowedSails.Add(data);

            if (!string.IsNullOrEmpty(data.friendlyName))
            {
                if (vesselData.sailFriendlyNames == null)
                    vesselData.sailFriendlyNames = new Dictionary<string, string>();
                vesselData.sailFriendlyNames[data.sailIdentifier] = data.friendlyName;
            }
        }

        private void RemoveStowedSailData(string sailIdentifier)
        {
            if (string.IsNullOrEmpty(sailIdentifier))
                return;

            var vesselData = GetCurrentVesselData();
            if (vesselData?.stowedSails == null)
                return;

            vesselData.stowedSails.RemoveAll(s => s == null || s.sailIdentifier == sailIdentifier);
        }

        public void AddNavigateRequest(NavigateRequest request)
        {
            NavigateRequests.Add(request);
        }

        public bool TryAddNavigateRequest(NavigationMethod method, out string reason, bool requireTool = true, bool allowQueue = false, bool requireTimeWindow = true)
        {
            reason = null;
            if (!allowQueue && NavigateRequests.Any(r => r.Status != WorkRequestStatus.Complete))
            {
                reason = "Navigator is already plotting.";
                return false;
            }

            var navigator = Navigator;
            if (!IsCrewAssignable(navigator))
            {
                reason = "Navigator is not available.";
                return false;
            }

            if (requireTimeWindow && !IsNavigationMethodInTimeWindow(method))
            {
                reason = GetNavigationToolLabel(method) + " can't be used at this time.";
                return false;
            }

            if (IsNavigationToolOnCooldown(method))
            {
                reason = GetNavigationToolLabel(method) + " exhausted for now.";
                return false;
            }

            if (requireTool && !HasNavigationTool(method))
            {
                reason = "Can't find " + GetNavigationToolLabel(method).ToLowerInvariant() + " nearby!";
                return false;
            }

            AddNavigateRequest(new NavigateRequest(method, RecordNavigationResult, requireTimeWindow));
            return true;
        }

        public bool IsNavigationMethodInTimeWindow(NavigationMethod method)
        {
            if (Sun.sun == null)
                return false;

            switch (method)
            {
                case NavigationMethod.Quadrant:
                    return IsHourInWindow(Sun.sun.localTime, 18f, 6f);
                case NavigationMethod.SunCompass:
                    return IsHourInWindow(Sun.sun.localTime, 11f, 13f);
                case NavigationMethod.Chronometer:
                    return IsHourInWindow(Sun.sun.localTime, 11f, 13f);
                case NavigationMethod.Chronocompass:
                    return IsHourInWindow(Sun.sun.localTime, 8f, 16f);
                default:
                    return false;
            }
        }

        private static bool IsHourInWindow(float hour, float start, float end)
        {
            hour = NormalizeHour(hour);
            start = NormalizeHour(start);
            end = NormalizeHour(end);

            if (Mathf.Approximately(start, end))
                return true;

            if (start < end)
                return hour >= start && hour < end;

            return hour >= start || hour < end;
        }

        public bool HasNavigationTool(NavigationMethod method)
        {
            return LocatorUtils.findItem(new[] { GetNavigationToolItemName(method) })[0];
        }

        public bool IsNavigationToolOnCooldown(NavigationMethod method) =>
            navigationToolCooldownEnd.TryGetValue(method, out float end) && GetCurrentGameHours() < end;

        public float GetNavigationToolCooldownProgress(NavigationMethod method)
        {
            if (!navigationToolCooldownEnd.TryGetValue(method, out float end))
                return 1f;

            float remaining = end - GetCurrentGameHours();
            if (remaining <= 0f)
                return 1f;

            float total = navigationToolCooldownTotal.TryGetValue(method, out float value) ? value : remaining;
            return total <= 0f ? 1f : Mathf.Clamp01((total - remaining) / total);
        }

        public void RecordNavigationResult(NavigationResult result)
        {
            StartNavigationToolCooldown(result.Method);

            if (result.IsFailure)
            {
                AddNavigationResult(result.FailureMessage);
                return;
            }

            string coords = "";
            if (result.HasLatitude) coords += result.LatitudeText;
            if (result.HasLatitude && result.HasLongitude) coords += "  ";
            if (result.HasLongitude) coords += result.LongitudeText;
            AddNavigationResult(result.Header + "\n" + coords);
            RecordNavigatorMapMeasurement(result);
            RecordLastNavigatorFix(result);
        }

        // Keeps the latest reading of each coordinate separately, since some tools
        // (quadrant, chronometer) only measure one of them.
        private void RecordLastNavigatorFix(NavigationResult result)
        {
            if (result == null || result.IsFailure || (!result.HasLatitude && !result.HasLongitude))
                return;

            var vesselData = GetCurrentVesselData();
            if (vesselData == null)
                return;

            if (vesselData.lastNavigatorFix == null)
                vesselData.lastNavigatorFix = new NavigatorFixSaveData();

            if (result.HasLatitude)
            {
                vesselData.lastNavigatorFix.hasLatitude = true;
                vesselData.lastNavigatorFix.latitude = result.Latitude;
            }

            if (result.HasLongitude)
            {
                vesselData.lastNavigatorFix.hasLongitude = true;
                vesselData.lastNavigatorFix.longitude = result.Longitude;
            }
        }

        public bool TryGetLastNavigatorFix(out float latitude, out float longitude)
        {
            var fix = GetCurrentVesselData()?.lastNavigatorFix;
            latitude = fix != null ? fix.latitude : 0f;
            longitude = fix != null ? fix.longitude : 0f;
            return fix != null && fix.hasLatitude && fix.hasLongitude;
        }

        // Gives the island's live world position only when the on-watch Lookout has it in sight
        // (full certainty) and has identified it, by the same rules the Lookout window reports with.
        public bool TryGetLookoutSightedIsland(string islandKey, out Vector3 islandWorldPosition)
        {
            islandWorldPosition = Vector3.zero;
            var lookout = Lookout;
            var tracker = IslandDistanceTracker.instance;
            if (lookout == null || string.IsNullOrEmpty(islandKey)
                || tracker == null || tracker.islands == null)
                return false;

            var island = tracker.islands.FirstOrDefault(i => i != null && LookoutVisibility.GetIslandKey(i) == islandKey);
            if (island == null || GetLookoutCertainty(island) < 1f)
                return false;

            bool identified = TryGetRememberedLookoutIslandName(island, out _);
            if (!identified)
            {
                Vector3 observer;
                if (!CrewNavigationCoordinator.Instance.TryGetLookoutEyeWorldPosition(lookout, out observer))
                {
                    var worldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
                    if (worldBoat == null)
                        return false;
                    observer = worldBoat.position;
                }

                if (LookoutIslandKnowledge.TryIdentifyIsland(island, observer, lookout,
                        GetLookoutSpyglassZoom(), out string islandName, out _))
                {
                    RememberLookoutIslandName(island, islandName);
                    identified = true;
                }
            }

            if (!identified)
                return false;

            islandWorldPosition = island.GetPosition();
            return true;
        }

        private void RecordNavigatorMapMeasurement(NavigationResult result)
        {
            if (result == null || result.IsFailure || (!result.HasLatitude && !result.HasLongitude))
                return;

            bool nearLocalNoon = IsWithinLocalNoonWindow(result.LocalTime);
            bool mooredOrAnchored = IsCurrentBoatMooredOrAnchored();

            if (!mooredOrAnchored)
            {
                if (nearLocalNoon)
                    AddShipMapMeasurement(result.Day, result);
                return;
            }

            IslandHorizon island;
            if (!TryFindNearbyIsland(out island))
                return;

            if (nearLocalNoon)
                AddShipMapMeasurement(result.Day, result);

            AddIslandMapMeasurement(island, result);
        }

        private static bool IsWithinLocalNoonWindow(float localHour)
        {
            float delta = Mathf.Abs(NormalizeHour(localHour) - 12f);
            delta = Mathf.Min(delta, 24f - delta);
            return delta <= NavigatorMapNoonWindowHours;
        }

        private void AddShipMapMeasurement(int localDay, NavigationResult result)
        {
            var vesselData = GetCurrentVesselData();
            if (vesselData == null)
                return;

            if (vesselData.navigatorShipLog == null)
                vesselData.navigatorShipLog = new List<NavigatorShipLogEntrySaveData>();

            var entry = vesselData.navigatorShipLog.FirstOrDefault(e => e.localDay == localDay);
            if (entry == null)
            {
                entry = new NavigatorShipLogEntrySaveData { localDay = localDay };
                vesselData.navigatorShipLog.Add(entry);
            }

            AddMapMeasurement(entry, result);
        }

        private void AddIslandMapMeasurement(IslandHorizon island, NavigationResult result)
        {
            if (island == null)
                return;

            if (NavigatorIslandMap == null)
                NavigatorIslandMap = new Dictionary<string, NavigatorIslandMapEntrySaveData>();

            string key = LookoutVisibility.GetIslandKey(island);
            if (string.IsNullOrEmpty(key))
                return;

            NavigatorIslandMapEntrySaveData entry;
            if (!NavigatorIslandMap.TryGetValue(key, out entry) || entry == null)
            {
                entry = new NavigatorIslandMapEntrySaveData { key = key };
                NavigatorIslandMap[key] = entry;
            }

            entry.name = GetNavigatorMapIslandName(island);
            AddMapMeasurement(entry, result);
        }

        private static void AddMapMeasurement(NavigatorMapCoordinateAverageSaveData entry, NavigationResult result)
        {
            if (entry == null || result == null)
                return;

            if (result.HasLatitude)
            {
                entry.latitudeSum += result.Latitude;
                entry.latitudeCount++;
            }

            if (result.HasLongitude)
            {
                entry.longitudeSum += result.Longitude;
                entry.longitudeCount++;
            }
        }

        private static string GetNavigatorMapIslandName(IslandHorizon island)
        {
            if (LookoutIslandKnowledge.TryGetPortName(island, out string portName))
                return portName;

            string goName = island != null && island.gameObject != null ? island.gameObject.name : null;
            if (!string.IsNullOrEmpty(goName) && goName != "Island")
                return goName;

            return island != null && island.islandIndex >= 0
                ? "Island #" + island.islandIndex
                : "Unknown Island";
        }

        private static bool TryFindNearbyIsland(out IslandHorizon nearest)
        {
            nearest = null;
            var tracker = IslandDistanceTracker.instance;
            if (tracker == null || tracker.islands == null || tracker.islands.Count == 0)
                return false;

            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!boat)
                return false;

            float closestDistance = NavigatorMapIslandRangeMeters;
            foreach (var island in tracker.islands)
            {
                if (island == null)
                    continue;

                float distance = Vector3.Distance(island.GetPosition(), boat.position);
                if (distance <= closestDistance)
                {
                    closestDistance = distance;
                    nearest = island;
                }
            }

            return nearest != null;
        }

        private static bool IsCurrentBoatMooredOrAnchored()
        {
            var context = CrewBoatContextResolver.Resolve();
            if (context == null)
                return false;

            var mooringRopes = context.TopBoat
                ? context.TopBoat.GetComponent<BoatMooringRopes>()
                : null;

            if (mooringRopes == null && context.WorldBoat)
                mooringRopes = context.WorldBoat.GetComponentInParent<BoatMooringRopes>();

            return mooringRopes != null && mooringRopes.AnyRopeMoored();
        }

        public void AddNavigationMessage(string text)
        {
            AddNavigationResult(text);
        }

        public static string GetNavigationToolLabel(NavigationMethod method)
        {
            switch (method)
            {
                case NavigationMethod.Quadrant:      return "Quadrant";
                case NavigationMethod.SunCompass:    return "Sun Compass";
                case NavigationMethod.Chronometer:   return "Chronometer";
                case NavigationMethod.Chronocompass: return "Chronocompass";
                default: return method.ToString();
            }
        }

        private void StartNavigationToolCooldown(NavigationMethod method)
        {
            float hours = method == NavigationMethod.Quadrant ? 8f : 2f;
            navigationToolCooldownEnd[method] = GetCurrentGameHours() + hours;
            navigationToolCooldownTotal[method] = hours;
        }

        private void AddNavigationResult(string text)
        {
            recentNavigationResults.Insert(0, text);
            if (recentNavigationResults.Count > MaxNavigationResults)
                recentNavigationResults.RemoveAt(recentNavigationResults.Count - 1);
        }

        internal static string GetNavigationToolItemName(NavigationMethod method)
        {
            switch (method)
            {
                case NavigationMethod.Quadrant:      return "quadrant";
                case NavigationMethod.SunCompass:    return "sun compass";
                case NavigationMethod.Chronometer:   return "chronometer";
                case NavigationMethod.Chronocompass: return "chronocompass";
                default: return method.ToString().ToLowerInvariant();
            }
        }

        public void CancelNavigateRequest(NavigateRequest request)
        {
            if (request.Navigator != null)
                request.Navigator.CurrentTask = null;
            NavigateRequests.Remove(request);
        }

        public void AddBailRequest(BailRequest request)
        {
            BailRequests.Add(request);
            DiagnosticRecorder.OnRequestAdded(request, null, "Bail", null);
        }

        public void AddSwabDecksRequest(SwabDecksRequest request)
        {
            if (request == null
                || request.IsDone()
                || ActiveSwabDecksRequestCount >= SwabDecksRequestCapacity)
                return;

            SwabDecksRequests.Add(request);
        }

        public void AddLanternRequests(bool lightState)
        {
            foreach (var lantern in CrewLanternService.FindCurrentVesselLanterns())
                AddLanternRequest(new LanternRequest(lantern, lightState));
        }

        public void AddLanternRequest(LanternRequest request)
        {
            if (request == null || request.IsDone() || HasPendingLanternRequest(request.Lantern))
                return;

            LanternRequests.Add(request);
        }

        public void AddLanternRefillRequest(LanternRefillRequest request)
        {
            if (request == null || request.IsDone() || HasPendingLanternRefillRequest(request.Lantern))
                return;

            LanternRefillRequests.Add(request);
            CrewLanternService.TraceRefill("Queued request lantern='" + request.LanternName + "' fuel='" + request.FuelName + "'.");
        }

        public int ForceLanternRefillScan()
        {
            CrewLanternService.TraceRefill("Developer force scan requested.");
            return QueueLanternRefillRequests(requireAwakeQuartermaster: false, trace: true);
        }

        private bool HasPendingLanternRequest(ShipItemLight lantern)
        {
            return lantern && LanternRequests.Any(r => r.Lantern == lantern && r.Status != WorkRequestStatus.Complete);
        }

        private bool HasPendingLanternRefillRequest(ShipItemLight lantern)
        {
            return lantern && LanternRefillRequests.Any(r => r.Lantern == lantern && r.Status != WorkRequestStatus.Complete);
        }

        public void AddHaulSellRequest(HaulSellRequest request)
        {
            if (request == null || HasPendingHaulSellRequest(request.Item))
                return;

            HaulSellRequests.Add(request);
        }

        public bool CanStartStewardPhilosophy()
        {
            return ActiveStewardPhilosophyRequest == null
                && FreshestCrewman(ShipRole.Steward) != null
                && !PlayerWaitingState.IsActive;
        }

        public void StartStewardPhilosophy()
        {
            if (!CanStartStewardPhilosophy())
                return;

            var steward = FreshestCrewman(ShipRole.Steward);
            ActiveStewardPhilosophyRequest = new StewardPhilosophyRequest();
            ActiveStewardPhilosophyRequest.Begin(steward);
            if (ActiveStewardPhilosophyRequest.Status == WorkRequestStatus.Complete)
                ActiveStewardPhilosophyRequest = null;
        }

        public void AddHaulLoadRequest(HaulLoadRequest request)
        {
            if (request == null || HasPendingHaulLoadRequest(request.Item))
                return;

            HaulLoadRequests.Add(request);
        }

        public bool HasPendingHaulLoadRequest(ShipItem item)
        {
            return item
                && HaulLoadRequests.Any(r => r.Item == item && r.Status != WorkRequestStatus.Complete);
        }

        public bool TryCancelHaulLoadRequestForItem(ShipItem item)
        {
            if (!item)
                return false;

            var request = HaulLoadRequests.FirstOrDefault(r =>
                r.Item == item && r.Status != WorkRequestStatus.Complete);
            if (request == null)
                return false;

            CancelHaulLoadRequest(request);
            return true;
        }

        public void CancelHaulLoadRequest(HaulLoadRequest request)
        {
            if (request == null)
                return;

            request.Cancel();
            if (request.Status == WorkRequestStatus.Complete)
                HaulLoadRequests.Remove(request);
        }

        public bool HasPendingHaulSellRequest(ShipItem item)
        {
            return item
                && HaulSellRequests.Any(r => r.Item == item && r.Status != WorkRequestStatus.Complete);
        }

        public bool TryCancelHaulSellRequestForItem(ShipItem item)
        {
            if (!item)
                return false;

            var request = HaulSellRequests.FirstOrDefault(r =>
                r.Item == item && r.Status != WorkRequestStatus.Complete);
            if (request == null)
                return false;

            CancelHaulSellRequest(request);
            return true;
        }

        public bool HasPendingMooringRequest(MooringSide side)
        {
            return MooringRequests.Any(r => r.Side == side && r.Status != WorkRequestStatus.Complete);
        }

        public bool CanAddMooringRequest(MooringSide side)
        {
            return !HasPendingMooringRequest(side) && MooringLocator.HasAvailableTargets(side);
        }

        public bool CanAddUnmooringRequest(MooringSide side)
        {
            return !HasPendingMooringRequest(side) && MooringLocator.HasMooredTargets(side);
        }

        public void AddMooringRequests(MooringSide side)
        {
            if (HasPendingMooringRequest(side))
                return;

            var excluded = MooringRequests
                .Where(r => r.Status != WorkRequestStatus.Complete && r.TargetRope != null)
                .Select(r => r.TargetRope)
                .ToList();

            if (!MooringLocator.TryFindAvailableRopes(side, excluded, out var ropes))
                return;

            foreach (var rope in ropes)
                MooringRequests.Add(new MooringRequest(side, rope.Rope, MooringRequestKind.Moor));
        }

        public void AddUnmooringRequests(MooringSide side)
        {
            if (HasPendingMooringRequest(side))
                return;

            var excluded = MooringRequests
                .Where(r => r.Status != WorkRequestStatus.Complete && r.TargetRope != null)
                .Select(r => r.TargetRope)
                .ToList();

            if (!MooringLocator.TryFindMooredRopes(side, excluded, out var ropes))
                return;

            foreach (var rope in ropes)
                MooringRequests.Add(new MooringRequest(side, rope.Rope, MooringRequestKind.Unmoor));
        }

        public void AddMooringOrUnmooringRequests(MooringSide side)
        {
            if (CanAddUnmooringRequest(side))
                AddUnmooringRequests(side);
            else
                AddMooringRequests(side);
        }

        public void CancelMooringRequest(MooringRequest request)
        {
            request.CancelPositioning();
            if (request.AssignedCrewman != null)
                request.AssignedCrewman.CurrentTask = null;
            MooringRequests.Remove(request);
        }

        public void CancelBailRequest(BailRequest request)
        {
            if (request.AssignedCrewman != null)
                request.AssignedCrewman.CurrentTask = null;
            BailRequests.Remove(request);
        }

        public void CancelSwabDecksRequest(SwabDecksRequest request)
        {
            if (request == null)
                return;

            request.Cancel();
            SwabDecksRequests.Remove(request);
        }

        public void CancelLanternRequest(LanternRequest request)
        {
            if (request == null)
                return;

            request.Cancel();
            LanternRequests.Remove(request);
        }

        public void CancelLanternRefillRequest(LanternRefillRequest request)
        {
            if (request == null)
                return;

            request.Cancel();
            LanternRefillRequests.Remove(request);
        }

        public void CancelHaulSellRequest(HaulSellRequest request)
        {
            if (request == null)
                return;

            request.Cancel();
            if (request.Status == WorkRequestStatus.Complete)
                HaulSellRequests.Remove(request);
        }

        public void CancelStewardWaterRequest(StewardWaterRequest request)
        {
            if (request == null)
                return;

            request.Cancel();
            if (request.Status == WorkRequestStatus.Complete)
                StewardWaterRequests.Remove(request);
        }

        public void CancelStewardFoodRequest(StewardFoodRequest request)
        {
            if (request == null)
                return;

            request.Cancel();
            if (request.Status == WorkRequestStatus.Complete)
                StewardFoodRequests.Remove(request);
        }

        public void CancelStewardPhilosophy()
        {
            ActiveStewardPhilosophyRequest?.Cancel();
            ActiveStewardPhilosophyRequest = null;
        }

        // suppress: the player refused (moved), so leave them be for a while.
        public void CancelStewardTuckIn(bool suppress)
        {
            if (ActiveStewardTuckInRequest == null)
                return;

            ActiveStewardTuckInRequest.Cancel();
            ActiveStewardTuckInRequest = null;
            if (suppress)
                _stewardTuckInSuppressedUntilGameHours = GetCurrentGameHours() + StewardTuckInSuppressGameMinutes / 60f;
        }

        // Frame on which carried haul-sell cargo was put back for a save; -1 when not suspended. The game
        // captures item state at the end of that frame, so a few frames is ample; after that, hauls resume
        // on their own even if the save never ran.
        private int _haulSellSaveSuspendFrame = -1;
        private const int HaulSellSaveSuspendMaxFrames = 3;

        public bool IsHaulSellSuspendedForSave =>
            _haulSellSaveSuspendFrame >= 0 && Time.frameCount <= _haulSellSaveSuspendFrame + HaulSellSaveSuspendMaxFrames;

        public void SettleHaulSellRequestsForSave()
        {
            // Only cargo being carried needs settling; queued sales and loads (and their marks) survive the save.
            if ((HaulSellRequests != null && HaulSellRequests.Count > 0) || (HaulLoadRequests != null && HaulLoadRequests.Count > 0))
            {
                _haulSellSaveSuspendFrame = Time.frameCount;
                if (HaulSellRequests != null)
                    foreach (var request in HaulSellRequests)
                        request.SuspendForSave();
                if (HaulLoadRequests != null)
                    foreach (var request in HaulLoadRequests)
                        request.SuspendForSave();
            }

            if (StewardFoodRequests != null)
            {
                foreach (var request in StewardFoodRequests.ToList())
                    CancelStewardFoodRequest(request);
                StewardFoodRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            if (StewardWaterRequests != null)
            {
                foreach (var request in StewardWaterRequests.ToList())
                    CancelStewardWaterRequest(request);
                StewardWaterRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            CancelStewardPhilosophy();
            CancelStewardTuckIn(suppress: false);
        }

        // Called once the game has captured item state for the save.
        public void ResumeHaulSellRequestsAfterSave()
        {
            _haulSellSaveSuspendFrame = -1;
            if (HaulSellRequests != null)
                foreach (var request in HaulSellRequests)
                    request.ResumeAfterSave();
            if (HaulLoadRequests != null)
                foreach (var request in HaulLoadRequests)
                    request.ResumeAfterSave();
        }

        private void TickSteward()
        {
            if (!IsPlayerEmbarkedOnActiveVessel())
            {
                CancelStewardSurvivalRequests();
                return;
            }

            if (StewardWaterRequests != null)
            {
                foreach (var request in StewardWaterRequests)
                    request.Tick();
                StewardWaterRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            if (StewardFoodRequests != null)
            {
                foreach (var request in StewardFoodRequests)
                    request.Tick();
                StewardFoodRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            if (ActiveStewardPhilosophyRequest != null)
            {
                ActiveStewardPhilosophyRequest.Tick();
                if (ActiveStewardPhilosophyRequest.Status == WorkRequestStatus.Complete)
                    ActiveStewardPhilosophyRequest = null;
            }

            if (ActiveStewardTuckInRequest != null)
            {
                ActiveStewardTuckInRequest.Tick();
                if (ActiveStewardTuckInRequest.Status == WorkRequestStatus.Complete)
                    ActiveStewardTuckInRequest = null;
            }

            if (PlayerNeeds.instance == null)
                return;

            var steward = FreshestCrewman(ShipRole.Steward);
            if (steward == null)
                return;

            if (ShouldStartStewardTuckIn() && TryFindStewardTuckInBed(out var tuckInBed))
            {
                ActiveStewardTuckInRequest = new StewardTuckInRequest(tuckInBed);
                ActiveStewardTuckInRequest.Begin(steward);
                if (ActiveStewardTuckInRequest.Status == WorkRequestStatus.Complete)
                    ActiveStewardTuckInRequest = null;
                return;
            }

            if (PlayerNeeds.water < StewardThirstLimitPercent
                && !StewardWaterRequests.Any(r => r.Status != WorkRequestStatus.Complete)
                && Time.realtimeSinceStartup >= _nextStewardWaterSourceScanRealtime
                && TryFindStewardWaterSource(out var waterBarrel))
            {
                var request = new StewardWaterRequest(waterBarrel);
                StewardWaterRequests.Add(request);
                request.Begin(steward);
            }
            else if (PlayerNeeds.water < StewardThirstLimitPercent
                && !StewardWaterRequests.Any(r => r.Status != WorkRequestStatus.Complete)
                && Time.realtimeSinceStartup >= _nextStewardWaterSourceScanRealtime)
            {
                _nextStewardWaterSourceScanRealtime = Time.realtimeSinceStartup + StewardSourceScanCooldownSeconds;
            }

            if (PlayerNeeds.food < StewardHungerLimitPercent
                && !StewardFoodRequests.Any(r => r.Status != WorkRequestStatus.Complete)
                && Time.realtimeSinceStartup >= _nextStewardFoodSourceScanRealtime
                && TryFindStewardFoodSource(out var food))
            {
                var request = new StewardFoodRequest(food);
                StewardFoodRequests.Add(request);
                request.Begin(steward);
            }
            else if (PlayerNeeds.food < StewardHungerLimitPercent
                && !StewardFoodRequests.Any(r => r.Status != WorkRequestStatus.Complete)
                && Time.realtimeSinceStartup >= _nextStewardFoodSourceScanRealtime)
            {
                _nextStewardFoodSourceScanRealtime = Time.realtimeSinceStartup + StewardSourceScanCooldownSeconds;
            }
        }

        private bool ShouldStartStewardTuckIn()
        {
            return StewardTuckInEnabled
                && ActiveStewardTuckInRequest == null
                && PlayerNeeds.sleep < StewardTuckInEnergyPercent
                && GetCurrentGameHours() >= _stewardTuckInSuppressedUntilGameHours
                && Time.realtimeSinceStartup >= _nextStewardTuckInBedScanRealtime
                && !GameState.inBed
                && !GameState.sleeping
                && !GameState.recovering
                && !GameState.currentlyLoading
                && !GameState.onRatlines
                && !GameState.inCursorMenu
                && !PlayerSwimming.swimming
                && !PlayerWaitingState.IsActive
                && Refs.observerMirror != null
                && Refs.charController != null;
        }

        // The free bed nearest the player. Beds claimed by sleeping crew are left alone.
        private bool TryFindStewardTuckInBed(out Component bed)
        {
            bed = null;
            float bestDistance = float.MaxValue;
            Vector3 playerPosition = Refs.observerMirror.transform.position;
            foreach (var candidate in LocatorUtils.FindBedsOnBoat())
            {
                if (SleepRequests.Any(s => s.AssignedBed == candidate))
                    continue;

                float distance = (candidate.transform.position - playerPosition).sqrMagnitude;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bed = candidate;
                }
            }

            if (bed == null)
                _nextStewardTuckInBedScanRealtime = Time.realtimeSinceStartup + StewardSourceScanCooldownSeconds;
            return bed != null;
        }

        private void CancelStewardSurvivalRequests()
        {
            CancelStewardTuckIn(suppress: false);

            if (StewardWaterRequests != null)
            {
                foreach (var request in StewardWaterRequests.ToList())
                    CancelStewardWaterRequest(request);
                StewardWaterRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            if (StewardFoodRequests != null)
            {
                foreach (var request in StewardFoodRequests.ToList())
                    CancelStewardFoodRequest(request);
                StewardFoodRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            if (LanternRequests != null)
            {
                foreach (var request in LanternRequests.ToList())
                    CancelLanternRequest(request);
                LanternRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            if (LanternRefillRequests != null)
            {
                foreach (var request in LanternRefillRequests.ToList())
                    CancelLanternRefillRequest(request);
                LanternRefillRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }
        }

        private static bool IsPlayerEmbarkedOnActiveVessel()
        {
            var context = CrewBoatContextResolver.Resolve();
            return context != null && context.PlayerEmbarked;
        }

        private static bool TryFindStewardWaterSource(out ShipItemBottle barrel)
        {
            barrel = null;
            if (!TryGetActiveVesselItemContext(out var context))
                return false;

            foreach (var candidate in GameObject.FindObjectsOfType<ShipItemBottle>())
            {
                if (!IsStewardWaterSource(candidate, context))
                    continue;

                if (barrel == null || candidate.health < barrel.health)
                    barrel = candidate;
            }

            return barrel != null;
        }

        private static bool IsStewardWaterSource(ShipItemBottle bottle, ActiveVesselItemContext context)
        {
            if (bottle == null || !bottle.sold || bottle.GetCapacity() < BarrelCapacityThreshold || bottle.health < 1f)
                return false;

            if (Mathf.RoundToInt(bottle.amount) != Mathf.RoundToInt(WaterLiquidIndex))
                return false;

            var good = bottle.GetComponent<Good>();
            if (good != null && good.GetMissionIndex() > -1)
                return false;

            return IsItemOnActiveVessel(bottle, context);
        }

        private bool TryFindStewardFoodSource(out ShipItemFood food)
        {
            food = null;
            if (!TryGetActiveVesselItemContext(out var vesselContext))
                return false;

            var scanContext = new StewardFoodSourceScanContext(vesselContext);
            ShipItemFood bestVitaminFood = null;
            float bestVitaminEnergy = float.MinValue;
            ShipItemFood bestProteinFood = null;
            float bestProteinEnergy = float.MinValue;
            ShipItemFood bestSafeFood = null;
            float bestSafeEnergy = float.MinValue;
            ShipItemFood bestAnyFood = null;
            float bestAnyEnergy = float.MinValue;
            foreach (var candidate in GameObject.FindObjectsOfType<ShipItemFood>())
            {
                if (!IsStewardFoodSource(candidate, scanContext)
                    || HasActiveStewardFoodRequest(candidate))
                    continue;

                float energy = candidate.GetEnergyPerBite();
                float protein = GetFoodProteinPerBite(candidate);
                float vitamins = GetFoodVitaminsPerBite(candidate);
                if (vitamins > 0f && (bestVitaminFood == null || energy > bestVitaminEnergy))
                {
                    bestVitaminFood = candidate;
                    bestVitaminEnergy = energy;
                }

                if (protein > 0f && (bestProteinFood == null || energy > bestProteinEnergy))
                {
                    bestProteinFood = candidate;
                    bestProteinEnergy = energy;
                }

                if (PlayerNeeds.protein + protein <= 100f && PlayerNeeds.vitamins + vitamins <= 100f)
                {
                    if (bestSafeFood == null || energy > bestSafeEnergy)
                    {
                        bestSafeFood = candidate;
                        bestSafeEnergy = energy;
                    }
                }

                if (bestAnyFood == null || energy > bestAnyEnergy)
                {
                    bestAnyFood = candidate;
                    bestAnyEnergy = energy;
                }
            }

            if (PlayerNeeds.vitamins < 20f && bestVitaminFood != null)
                food = bestVitaminFood;
            else if (PlayerNeeds.protein < 20f && bestProteinFood != null)
                food = bestProteinFood;
            else
                food = bestSafeFood ?? bestProteinFood ?? bestAnyFood;

            return food != null;
        }

        private static float GetFoodProteinPerBite(ShipItemFood food)
        {
            if (food == null)
                return 0f;

            float protein = food.GetProtein();
            ApplyFoodAmountAndSpoilage(food, ref protein);
            return protein;
        }

        private static float GetFoodVitaminsPerBite(ShipItemFood food)
        {
            if (food == null)
                return 0f;

            float vitamins = food.GetVitamins();
            ApplyFoodAmountAndSpoilage(food, ref vitamins);
            return vitamins;
        }

        private static void ApplyFoodAmountAndSpoilage(ShipItemFood food, ref float nutrition)
        {
            if (food.amount >= 1.5f)
            {
                float burnt = Mathf.InverseLerp(1.5f, 1.75f, food.amount);
                nutrition = Mathf.Lerp(nutrition, 0f, burnt);
            }

            var state = food.GetComponent<FoodState>();
            if (state != null && state.spoiled > 0.9f)
            {
                float spoiled = Mathf.InverseLerp(0.9f, 1f, state.spoiled);
                nutrition = Mathf.Lerp(nutrition, 0f, spoiled);
            }
        }

        private bool HasActiveStewardFoodRequest(ShipItemFood food)
        {
            if (food == null || StewardFoodRequests == null)
                return false;

            foreach (var request in StewardFoodRequests)
                if (request.Food == food && request.Status != WorkRequestStatus.Complete)
                    return true;

            return false;
        }

        private static bool IsStewardFoodSource(ShipItemFood food, StewardFoodSourceScanContext context)
        {
            if (food == null || !food.sold || food.held != null || food.health <= 0f)
                return false;

            var good = food.GetComponent<Good>();
            if (good != null && good.GetMissionIndex() > -1)
                return false;

            if (IsFoodInCrate(food))
                return context.TryGetUnsealedFoodCrate(food, out _);

            return IsItemOnActiveVessel(food, context.Vessel);
        }

        public void ScanStewardFoodSources(
            out int looseFoodCount,
            out int unsealedCrateFoodCount,
            out List<string> looseFoodLines,
            out List<string> unsealedCrateFoodLines)
        {
            looseFoodCount = 0;
            unsealedCrateFoodCount = 0;
            var looseCounts = new Dictionary<string, int>();
            var crateCounts = new Dictionary<string, int>();
            ActiveVesselItemContext vesselContext;
            if (!TryGetActiveVesselItemContext(out vesselContext))
            {
                looseFoodLines = FormatFoodScanLines(looseCounts);
                unsealedCrateFoodLines = FormatFoodScanLines(crateCounts);
                return;
            }

            var scanContext = new StewardFoodSourceScanContext(vesselContext);
            foreach (var food in GameObject.FindObjectsOfType<ShipItemFood>())
            {
                if (!IsStewardFoodSource(food, scanContext))
                    continue;

                string name = GetFoodDisplayName(food);
                if (IsFoodInCrate(food))
                {
                    unsealedCrateFoodCount++;
                    IncrementCount(crateCounts, name);
                }
                else
                {
                    looseFoodCount++;
                    IncrementCount(looseCounts, name);
                }
            }

            looseFoodLines = FormatFoodScanLines(looseCounts);
            unsealedCrateFoodLines = FormatFoodScanLines(crateCounts);
        }

        private static string GetFoodDisplayName(ShipItemFood food)
        {
            if (food == null)
                return "food";

            string name = food.name ?? "food";
            name = name.Replace("(Clone)", "").Trim();
            return string.IsNullOrEmpty(name) ? "food" : name;
        }

        private static void IncrementCount(Dictionary<string, int> counts, string name)
        {
            if (counts.ContainsKey(name))
                counts[name]++;
            else
                counts[name] = 1;
        }

        private static List<string> FormatFoodScanLines(Dictionary<string, int> counts)
        {
            return counts
                .OrderBy(kv => kv.Key)
                .Select(kv => kv.Value + " x " + kv.Key)
                .ToList();
        }

        internal static bool TryGetUnsealedFoodCrate(ShipItemFood food, out CrateInventory crate)
        {
            crate = null;
            if (food == null)
                return false;

            ActiveVesselItemContext vesselContext;
            if (!TryGetActiveVesselItemContext(out vesselContext))
                return false;

            var saveable = food.GetComponent<SaveablePrefab>();
            if (saveable == null || saveable.currentCrateId <= 0)
                return false;

            foreach (var candidate in GameObject.FindObjectsOfType<CrateInventory>())
            {
                if (IsUnsealedFoodCrate(candidate, saveable.currentCrateId, food, vesselContext))
                {
                    crate = candidate;
                    return true;
                }
            }

            return false;
        }

        private static bool IsUnsealedFoodCrate(CrateInventory crate, int crateId, ShipItemFood food, ActiveVesselItemContext context)
        {
            if (crate == null || food == null || !crate.containedItems.Contains(food))
                return false;

            return IsUnsealedFoodCrate(crate, crateId, context);
        }

        private static bool IsUnsealedFoodCrate(CrateInventory crate, int crateId, ActiveVesselItemContext context)
        {
            if (crate == null)
                return false;

            var crateSaveable = crate.GetComponent<SaveablePrefab>();
            if (crateSaveable == null || crateSaveable.instanceId != crateId)
                return false;

            var shipCrate = crate.GetComponent<ShipItemCrate>();
            return shipCrate != null
                && shipCrate.amount <= 0f
                && IsItemOnActiveVessel(shipCrate, context);
        }

        private static bool IsFoodInCrate(ShipItemFood food)
        {
            var saveable = food != null ? food.GetComponent<SaveablePrefab>() : null;
            return saveable != null && saveable.currentCrateId > 0;
        }

        private sealed class StewardFoodSourceScanContext
        {
            private Dictionary<int, CrateInventory> _unsealedCratesById;

            internal ActiveVesselItemContext Vessel { get; private set; }

            internal StewardFoodSourceScanContext(ActiveVesselItemContext vessel)
            {
                Vessel = vessel;
            }

            internal bool TryGetUnsealedFoodCrate(ShipItemFood food, out CrateInventory crate)
            {
                crate = null;
                if (food == null)
                    return false;

                var saveable = food.GetComponent<SaveablePrefab>();
                if (saveable == null || saveable.currentCrateId <= 0)
                    return false;

                EnsureCrateLookup();
                if (!_unsealedCratesById.TryGetValue(saveable.currentCrateId, out crate) || crate == null)
                    return false;

                return crate.containedItems.Contains(food);
            }

            private void EnsureCrateLookup()
            {
                if (_unsealedCratesById != null)
                    return;

                _unsealedCratesById = new Dictionary<int, CrateInventory>();
                foreach (var crate in GameObject.FindObjectsOfType<CrateInventory>())
                {
                    if (crate == null)
                        continue;

                    var saveable = crate.GetComponent<SaveablePrefab>();
                    if (saveable == null || saveable.instanceId <= 0)
                        continue;

                    if (IsUnsealedFoodCrate(crate, saveable.instanceId, Vessel))
                        _unsealedCratesById[saveable.instanceId] = crate;
                }
            }
        }

        private void TickQuartermasterBailing()
        {
            if (!Crew.Any(c => c.Role == ShipRole.Quartermaster && IsCrewAvailable(c)))
                return;

            var damage = GetCurrentBoatDamage();
            if (damage == null)
                return;

            float waterLevel = damage.waterLevel;
            int deckhandCount = Crew.Count(IsDeckhandCapable);
            if (deckhandCount <= 0)
                return;

            int targetRequests = 0;
            if (waterLevel >= MaintenanceBailAllDeckhandsThresholdPercent / 100f)
            {
                WakeSleepingDeckhands();
                targetRequests = deckhandCount;
            }
            else if (waterLevel >= MaintenanceBailTwoDeckhandsThresholdPercent / 100f)
            {
                targetRequests = deckhandCount >= 2 ? 2 : 1;
            }
            else if (waterLevel >= MaintenanceBailOneDeckhandThresholdPercent / 100f)
            {
                targetRequests = 1;
            }

            if (targetRequests <= 0)
                return;

            int currentRequests = BailRequests.Count(r => r.Status != WorkRequestStatus.Complete);
            if (currentRequests >= targetRequests)
                return;

            using (DiagnosticRecorder.BeginOrder(OrderSource.Crew, "Quartermaster",
                       "Bail (bilge " + (waterLevel * 100f).ToString("0") + "%)"))
            {
                for (int i = currentRequests; i < targetRequests; i++)
                    AddBailRequest(new BailRequest(damage, GetNextBailToolUnits()));
            }
        }

        private void WakeSleepingDeckhands()
        {
            foreach (var sleep in SleepRequests
                .Where(r => r.AssignedCrewman != null && r.AssignedCrewman.Role == ShipRole.Deckhand)
                .ToList())
            {
                CancelSleepRequest(sleep);
            }
        }

        private float GetNextBailToolUnits()
        {
            int bucketCount = LocatorUtils.findItemCounts(new[] { "bucket" })[0];
            int bucketUsersQueued = BailRequests.Count(r =>
                r.Status != WorkRequestStatus.Complete
                && r.UnitsPerScoop >= BailBucketUnits);
            return bucketUsersQueued < bucketCount ? BailBucketUnits : BailMugUnits;
        }

        private static BoatDamage GetCurrentBoatDamage()
        {
            var topBoat = CrewBoatContextResolver.GetActiveTopBoat();
            return topBoat ? topBoat.GetComponent<BoatDamage>() : null;
        }

        private void TickLanternAutomation()
        {
            if (!MaintenanceLanternAutoEnabled
                || Sun.sun == null
                || !Crew.Any(c => c.Role == ShipRole.Quartermaster)
                || Time.realtimeSinceStartup < _nextLanternAutoScanRealtime)
                return;

            bool wantedLit = IsHourInWindow(Sun.sun.localTime, MaintenanceLanternLightHour, MaintenanceLanternExtinguishHour);
            _nextLanternAutoScanRealtime = Time.realtimeSinceStartup + LanternAutoScanIntervalSeconds;
            _lastLanternWantedLit = wantedLit;
            AddLanternRequests(wantedLit);
        }

        private void TickLanternRefillScan()
        {
            if (!MaintenanceLanternRefillEnabled || Sun.sun == null)
                return;

            float currentGameHours = GetCurrentGameHours();
            if (_lastLanternRefillScanGameHours >= 0f
                && currentGameHours - _lastLanternRefillScanGameHours < LanternRefillScanIntervalGameHours)
                return;

            if (QueueLanternRefillRequests(requireAwakeQuartermaster: true, trace: false) >= 0)
                _lastLanternRefillScanGameHours = currentGameHours;
        }

        private int QueueLanternRefillRequests(bool requireAwakeQuartermaster, bool trace)
        {
            bool hasQuartermaster = Crew.Any(c => c.Role == ShipRole.Quartermaster);
            bool hasAwakeQuartermaster = Crew.Any(c => c.Role == ShipRole.Quartermaster && IsCrewAvailable(c));
            if (requireAwakeQuartermaster && !hasAwakeQuartermaster)
            {
                _lastLanternRefillScanGameHours = -1f;
                if (trace || DeveloperMode.IsEnabled)
                    CrewLanternService.TraceRefill("Scan skipped: no awake quartermaster. hasQuartermaster=" + hasQuartermaster + ".");
                return -1;
            }

            if (trace || DeveloperMode.IsEnabled)
            {
                CrewLanternService.TraceRefill(
                    "Scan started. requireAwakeQuartermaster=" + requireAwakeQuartermaster
                    + " hasQuartermaster=" + hasQuartermaster
                    + " hasAwakeQuartermaster=" + hasAwakeQuartermaster
                    + " openRequests=" + LanternRefillRequests.Count(r => r.Status != WorkRequestStatus.Complete) + ".");
            }

            var usedFuel = LanternRefillRequests
                .Where(r => r.Status != WorkRequestStatus.Complete && r.Fuel)
                .Select(r => r.Fuel)
                .ToList();

            int scanned = 0;
            int needsRefill = 0;
            int queued = 0;
            foreach (var lantern in CrewLanternService.FindCurrentVesselLanterns())
            {
                scanned++;
                if (!CrewLanternService.NeedsRefill(lantern))
                    continue;

                needsRefill++;
                if (HasPendingLanternRefillRequest(lantern))
                {
                    if (trace || DeveloperMode.IsEnabled)
                        CrewLanternService.TraceRefill("Skipping lantern='" + CrewLanternService.GetObjectName(lantern) + "': pending request already exists.");
                    continue;
                }

                var fuel = CrewLanternService.FindFuelFor(lantern, usedFuel);
                if (!fuel)
                {
                    if (trace || DeveloperMode.IsEnabled)
                        CrewLanternService.TraceRefill("No fuel found for lantern='" + CrewLanternService.GetObjectName(lantern) + "' usesOil=" + lantern.usesOil + ".");
                    continue;
                }

                usedFuel.Add(fuel);
                AddLanternRefillRequest(new LanternRefillRequest(lantern, fuel));
                queued++;
            }

            if (trace || DeveloperMode.IsEnabled)
                CrewLanternService.TraceRefill("Scan finished. scanned=" + scanned + " needsRefill=" + needsRefill + " queued=" + queued + ".");

            return queued;
        }

        public void CancelSquareTrimRequest(SquareTrimRequest request)
        {
            if (request.AssignedCrewman  != null) request.AssignedCrewman.CurrentTask  = null;
            if (request.AssignedCrewman2 != null) request.AssignedCrewman2.CurrentTask = null;
            crewWinchInstructions.Remove(request.Sail.getPortSheetWinch());
            crewWinchInstructions.Remove(request.Sail.getStarboardSheetWinch());
            var nav = CrewNavigationCoordinator.Instance;
            nav.Cancel((request, 0));
            nav.Cancel((request, 1));
            SquareTrimRequests.Remove(request);
        }

        private void TickFirstOfficer()
        {
            if (Sun.sun == null)
                return;

            float currentLocalTime = Sun.sun.localTime;
            float currentGameHours = GetCurrentGameHours();
            var firstOfficer = Crew.FirstOrDefault(c => c.Role == ShipRole.ChiefOfficer && IsCrewAvailable(c));
            if (firstOfficer == null)
            {
                _lastFirstOfficerLocalTime = currentLocalTime;
                return;
            }

            RotateWatchCrew();

            bool hasPreviousLocalTime = _lastFirstOfficerLocalTime >= 0f;
            if (hasPreviousLocalTime)
            {
                if (CrossedLocalHour(_lastFirstOfficerLocalTime, currentLocalTime, 0f))
                    CommandMidnightNavigation();

                if (CrossedLocalHour(_lastFirstOfficerLocalTime, currentLocalTime, 12f))
                    CommandNoonNavigation();

                if (CrossedLocalHour(_lastFirstOfficerLocalTime, currentLocalTime, 4f)
                 || CrossedLocalHour(_lastFirstOfficerLocalTime, currentLocalTime, 14f))
                    SendNavigatorToSleep();

                if (CrossedLocalHour(_lastFirstOfficerLocalTime, currentLocalTime, 10f)
                 || CrossedLocalHour(_lastFirstOfficerLocalTime, currentLocalTime, 20f))
                    WakeNavigatorIfRested();
            }

            if (_lastFirstOfficerTrimGameHours < 0f)
            {
                _lastFirstOfficerTrimGameHours = currentGameHours;
            }
            else if (!FirstOfficerAutoTrimEnabled || IsFirstOfficerAutoTrimSuppressed())
            {
                _lastFirstOfficerTrimGameHours = currentGameHours;
            }
            else if (currentGameHours - _lastFirstOfficerTrimGameHours >= FirstOfficerTrimIntervalHours)
            {
                using (DiagnosticRecorder.BeginOrder(OrderSource.AutoTrim, "First Officer", "Trim all sails"))
                    QueueAutoTrimAllSails();
                _lastFirstOfficerTrimGameHours = currentGameHours;
            }

            TickFirstOfficerStandingOrders(currentGameHours);

            _lastFirstOfficerLocalTime = currentLocalTime;
        }

        private static bool IsFirstOfficerAutoTrimSuppressed()
        {
            return PlayerWaitingState.IsActive
                || GameState.sleeping
                || Time.timeScale > 1.1f;
        }

        private void TickFirstOfficerStandingOrders(float currentGameHours)
        {
            if (!FirstOfficerStandingOrdersEnabled)
            {
                ResetStandingOrdersRuntimeState();
                return;
            }

            // Special triggers go first so their (usually safety) orders claim the winches before
            // any wind-change orders issued in the same tick.
            TickSpecialStandingOrderTriggers();

            if (!WindAngleUtils.TryGetApparentWindAngle(out float apparentWindAngle))
                return;

            var state = WindAngleUtils.ClassifyStandingOrderWindState(apparentWindAngle);
            if (state != _lastStandingOrdersObservedState)
            {
                CrewDebugLog.Info("StandingOrders",
                    "Wind changed from " + WindAngleUtils.GetStateLabel(_lastStandingOrdersObservedState)
                    + " to " + WindAngleUtils.GetStateLabel(state)
                    + " angle=" + apparentWindAngle.ToString("0.0")
                    + " lastIssued=" + WindAngleUtils.GetStateLabel(_lastStandingOrdersIssuedState));
                _lastStandingOrdersObservedState = state;
            }

            if (state == StandingOrderWindState.None)
                return;

            if (_lastStandingOrdersIssuedState == StandingOrderWindState.None)
            {
                IssueStandingOrdersForWindState(state);
                RecordStandingOrdersIssuedState(state);
                return;
            }

            if (state == _lastStandingOrdersIssuedState)
            {
                _pendingStandingOrdersReturnState = StandingOrderWindState.None;
                _standingOrdersReturnStartedGameHours = -1f;
                return;
            }

            if (state == _previousStandingOrdersIssuedState)
            {
                if (_pendingStandingOrdersReturnState != state)
                {
                    _pendingStandingOrdersReturnState = state;
                    _standingOrdersReturnStartedGameHours = currentGameHours;
                    CrewDebugLog.Info("StandingOrders",
                        "Delaying return to " + WindAngleUtils.GetStateLabel(state)
                        + " for " + FirstOfficerStandingOrderReturnDelayHours.ToString("0.00") + " game hours.");
                    return;
                }

                if (currentGameHours - _standingOrdersReturnStartedGameHours < FirstOfficerStandingOrderReturnDelayHours)
                    return;

                IssueStandingOrdersForWindState(state);
                RecordStandingOrdersIssuedState(state);
                return;
            }

            IssueStandingOrdersForWindState(state);
            RecordStandingOrdersIssuedState(state);
        }

        private void TickSpecialStandingOrderTriggers()
        {
            if (WindAngleUtils.TryGetHeelAngle(out float heel))
            {
                // Check the steeper trigger first; when it fires, the 20 degree trigger is
                // considered fired too so its gentler orders don't follow and fight it.
                if (TickSpecialStandingOrderTrigger(StandingOrderWindState.HeelAbove40, heel, 40f,
                        StandingOrderHeelRearmMarginDegrees))
                {
                    _firedSpecialStandingOrders.Add(StandingOrderWindState.HeelAbove20);
                    _specialStandingOrderSustainTicks[StandingOrderWindState.HeelAbove20] = 0;
                }

                TickSpecialStandingOrderTrigger(StandingOrderWindState.HeelAbove20, heel, 20f,
                    StandingOrderHeelRearmMarginDegrees);
            }

            var damage = GetCurrentBoatDamage();
            if (damage != null)
                TickSpecialStandingOrderTrigger(StandingOrderWindState.WaterAbove30, damage.waterLevel * 100f, 30f,
                    StandingOrderWaterRearmMarginPercent);
        }

        // Fires the trigger's saved orders once when the reading stays above the threshold, then
        // waits for it to fall below threshold - rearmMargin before it can fire again.
        private bool TickSpecialStandingOrderTrigger(StandingOrderWindState trigger, float value,
                                                     float threshold, float rearmMargin)
        {
            if (_firedSpecialStandingOrders.Contains(trigger))
            {
                if (value < threshold - rearmMargin)
                {
                    _firedSpecialStandingOrders.Remove(trigger);
                    CrewDebugLog.Info("StandingOrders",
                        WindAngleUtils.GetStateLabel(trigger) + " re-armed at " + value.ToString("0.0") + ".");
                }
                return false;
            }

            if (value <= threshold)
            {
                _specialStandingOrderSustainTicks[trigger] = 0;
                return false;
            }

            _specialStandingOrderSustainTicks.TryGetValue(trigger, out int ticks);
            ticks++;
            _specialStandingOrderSustainTicks[trigger] = ticks;
            if (ticks < StandingOrderSpecialTriggerSustainTicks)
                return false;

            _specialStandingOrderSustainTicks[trigger] = 0;
            _firedSpecialStandingOrders.Add(trigger);
            CrewDebugLog.Info("StandingOrders",
                WindAngleUtils.GetStateLabel(trigger) + " triggered at " + value.ToString("0.0") + ".");
            IssueStandingOrdersForWindState(trigger);
            return true;
        }

        private void IssueStandingOrdersForWindState(StandingOrderWindState state)
        {
            using (DiagnosticRecorder.BeginOrder(OrderSource.Standing, "Standing orders", WindAngleUtils.GetStateLabel(state)))
                IssueStandingOrdersForWindStateCore(state);
        }

        private void IssueStandingOrdersForWindStateCore(StandingOrderWindState state)
        {
            int orderCount = 0;
            CrewDebugLog.Info("StandingOrders",
                "Issuing standing orders for " + WindAngleUtils.GetStateLabel(state) + ".");

            foreach (var sail in allSails)
            {
                if (!TryGetStandingOrderTargets(state, sail, out StandingOrderTargets targets))
                    continue;

                orderCount++;
                CrewDebugLog.Info("StandingOrders",
                    "Invoking " + WindAngleUtils.GetStateLabel(state)
                    + " for sail='" + sail.getSailName() + "' targets=" + FormatStandingOrderTargets(targets));
                QueueStandingOrderTargets(sail, targets);
            }

            if (orderCount == 0)
                CrewDebugLog.Info("StandingOrders",
                    "No saved standing orders for " + WindAngleUtils.GetStateLabel(state) + ".");
        }

        private void QueueStandingOrderTargets(ICommonSailActions sail, StandingOrderTargets targets)
        {
            if (sail == null || targets == null)
                return;

            if (targets.HasHalyard)
                QueueStandingOrderWinch(sail, "Standing Order Halyard",
                    sail.getHalyardWinch(), targets.Halyard);

            var simple = sail as SimpleSail;
            if (simple != null && targets.HasSimpleSheet)
            {
                QueueStandingOrderWinch(sail, "Standing Order Sheet",
                    simple.getSheetWinch(), targets.SimpleSheet);
                return;
            }

            var dual = sail as DualSheetSail;
            if (dual == null)
                return;

            if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
            {
                QueueStandingOrderSquareSheet(dual, targets);
                return;
            }

            if (targets.HasPortSheet)
                QueueStandingOrderWinch(sail, "Standing Order Port Sheet",
                    dual.getPortSheetWinch(), targets.PortSheet);

            if (targets.HasStarboardSheet)
                QueueStandingOrderWinch(sail, "Standing Order Starboard Sheet",
                    dual.getStarboardSheetWinch(), targets.StarboardSheet);
        }

        private void QueueStandingOrderSquareSheet(DualSheetSail sail, StandingOrderTargets targets)
        {
            if (sail == null || targets == null || (!targets.HasPortSheet && !targets.HasStarboardSheet))
                return;

            var requestTargets = new List<WinchTarget>();
            AddStandingOrderTarget(requestTargets, sail, "Standing Order Square Port Sheet",
                sail.getPortSheetWinch(), targets.HasPortSheet, targets.PortSheet);
            AddStandingOrderTarget(requestTargets, sail, "Standing Order Square Starboard Sheet",
                sail.getStarboardSheetWinch(), targets.HasStarboardSheet, targets.StarboardSheet);

            if (requestTargets.Count == 0)
                return;

            AddWorkRequest(new WorkRequest(sail, "Standing Order Square Sheet", requestTargets.ToArray())
            {
                RequiresTwoDeckhands = true
            });
        }

        private static void AddStandingOrderTarget(List<WinchTarget> requestTargets, ICommonSailActions sail,
                                                   string commandName, GPButtonRopeWinch winch,
                                                   bool hasTarget, float target)
        {
            if (!hasTarget)
                return;

            if (winch == null || winch.rope == null)
            {
                LogStandingOrderSuppressed(sail, commandName, "target winch or rope missing", null);
                return;
            }

            var winchTarget = new WinchTarget(winch, target);
            if (winchTarget.IsAtTarget())
            {
                LogStandingOrderSuppressed(sail, commandName, "already at target", winchTarget);
                return;
            }

            requestTargets.Add(winchTarget);
        }

        private void QueueStandingOrderWinch(ICommonSailActions sail, string commandName,
                                             GPButtonRopeWinch winch, float target)
        {
            if (winch == null || winch.rope == null)
            {
                LogStandingOrderSuppressed(sail, commandName, "target winch or rope missing", null);
                return;
            }

            var winchTarget = new WinchTarget(winch, target);
            if (winchTarget.IsAtTarget())
            {
                LogStandingOrderSuppressed(sail, commandName, "already at target", winchTarget);
                return;
            }

            AddWorkRequest(new WorkRequest(sail, commandName, winchTarget));
        }

        private void RecordStandingOrdersIssuedState(StandingOrderWindState state)
        {
            _previousStandingOrdersIssuedState = _lastStandingOrdersIssuedState;
            _lastStandingOrdersIssuedState = state;
            _pendingStandingOrdersReturnState = StandingOrderWindState.None;
            _standingOrdersReturnStartedGameHours = -1f;
        }

        private void ResetStandingOrdersRuntimeState()
        {
            _lastStandingOrdersIssuedState = StandingOrderWindState.None;
            _previousStandingOrdersIssuedState = StandingOrderWindState.None;
            _pendingStandingOrdersReturnState = StandingOrderWindState.None;
            _lastStandingOrdersObservedState = StandingOrderWindState.None;
            _standingOrdersReturnStartedGameHours = -1f;
            _specialStandingOrderSustainTicks.Clear();
            _firedSpecialStandingOrders.Clear();
        }

        private void RotateWatchCrew()
        {
            if (ActivePilotTask != null
                && ActivePilotTask.AssignedCrewman.IsExhausted)
                StopPilot();

            if (ActiveLookoutTask != null
                && ActiveLookoutTask.AssignedCrewman.IsExhausted)
                StopLookout();

            if (!Crew.Any(c => c.Role == ShipRole.ChiefOfficer))
                return;

            if (ActivePilotTask == null)
                StartPilot(FreshestContinuousDutyCrewman(ShipRole.Pilot));

            if (ActiveLookoutTask == null)
                StartLookout(FreshestContinuousDutyCrewman(ShipRole.Lookout));
        }

        private void CommandMidnightNavigation()
        {
            if (HasNavigationTool(NavigationMethod.Quadrant))
                TryAddNavigateRequest(NavigationMethod.Quadrant, out _, requireTool: true, allowQueue: true);
        }

        private void CommandNoonNavigation()
        {
            if (HasNavigationTool(NavigationMethod.Chronocompass))
            {
                TryAddNavigateRequest(NavigationMethod.Chronocompass, out _, requireTool: true, allowQueue: true);
            }

            if (HasNavigationTool(NavigationMethod.Chronometer))
            {
                TryAddNavigateRequest(NavigationMethod.Chronometer, out _, requireTool: true, allowQueue: true);
            }

            if (HasNavigationTool(NavigationMethod.SunCompass))
            {
                TryAddNavigateRequest(NavigationMethod.SunCompass, out _, requireTool: true, allowQueue: true);
            }
        }

        private void SendNavigatorToSleep()
        {
            var navigator = Navigator;
            if (IsCrewAssignable(navigator))
                AddSleepRequest(navigator);
        }

        private void WakeNavigatorIfRested()
        {
            var navigator = Navigator;
            if (navigator == null || navigator.AdrenalineCrash
                || navigator.CurrentStamina < navigator.MaxStamina * NavigatorWakeStaminaRatio)
                return;

            var sleep = SleepRequests.FirstOrDefault(r => r.AssignedCrewman == navigator);
            if (sleep != null)
                CancelSleepRequest(sleep);
        }

        private void QueueAutoTrimAllSails()
        {
            foreach (var sail in allSails)
            {
                var realSail = sail.getRealSail();
                if (realSail != null && realSail.currentUnroll < 0.05f)
                    continue;

                if (sail is SimpleSail simple)
                {
                    AddTrimRequest(new TrimRequest(simple));
                }
                else if (sail is DualSheetSail dual)
                {
                    if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Jib)
                        AddJibTrimRequest(new JibTrimRequest(dual));
                    else if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
                        AddSquareTrimRequest(new SquareTrimRequest(dual));
                }
            }
        }

        private void TickShiftSchedule()
        {
            if (Sun.sun == null)
                return;

            if (!EnsureFirstOfficerShiftAuthority())
                return;

            float currentLocalTime = NormalizeHour(Sun.sun.localTime);
            bool hasPreviousLocalTime = _lastShiftLocalTime >= 0f;
            if (hasPreviousLocalTime)
            {
                if (CrossedLocalHour(_lastShiftLocalTime, currentLocalTime, DayShiftStartHour))
                    BeginShiftChange(CrewShift.Day);

                if (CrossedLocalHour(_lastShiftLocalTime, currentLocalTime, DayShiftStartHour + ShiftSleepDelayHours))
                    SendShiftToSleep(CrewShift.Night);

                if (CrossedLocalHour(_lastShiftLocalTime, currentLocalTime, NightShiftStartHour))
                    BeginShiftChange(CrewShift.Night);

                if (CrossedLocalHour(_lastShiftLocalTime, currentLocalTime, NightShiftStartHour + ShiftSleepDelayHours))
                    SendShiftToSleep(CrewShift.Day);
            }

            _lastShiftLocalTime = currentLocalTime;
        }

        private bool EnsureFirstOfficerShiftAuthority()
        {
            if (HasFirstOfficer)
                return true;

            ResetAllCrewShiftsToAdHoc();
            _lastShiftLocalTime = -1f;
            return false;
        }

        private void ResetAllCrewShiftsToAdHoc()
        {
            foreach (var crewman in Crew)
            {
                crewman.SetShift(CrewShift.AdHoc);
                crewman.SetShiftSleepPending(false);
            }
        }

        private void BeginShiftChange(CrewShift newShift)
        {
            WakeCrewForShift(newShift);
            AssignShiftPilot(newShift);
            AssignShiftLookout(newShift);
        }

        private void AssignShiftPilot(CrewShift shift)
        {
            if (ActivePilotTask?.AssignedCrewman?.Shift == shift)
                return;

            var pilot = FreshestCrewmanInShift(ShipRole.Pilot, shift);
            if (pilot != null)
                StartPilot(pilot, shiftHandoff: true);
        }

        private void AssignShiftLookout(CrewShift shift)
        {
            if (ActiveLookoutTask?.AssignedCrewman?.Shift == shift)
                return;

            var lookout = FreshestCrewmanInShift(ShipRole.Lookout, shift);
            if (lookout != null)
                StartLookout(lookout, suppressFirstLandBell: true);
        }

        private Crewman FreshestCrewmanInShift(ShipRole role, CrewShift shift)
        {
            return Crew.Where(c => c.Role == role && c.Shift == shift && IsCrewAssignable(c))
                .OrderByDescending(c => (float)c.CurrentStamina / c.MaxStamina)
                .FirstOrDefault();
        }

        private void WakeCrewForShift(CrewShift shift)
        {
            foreach (var crewman in Crew.Where(c => c.Shift == shift))
            {
                crewman.SetShiftSleepPending(false);
                var sleep = SleepRequests.FirstOrDefault(r => r.AssignedCrewman == crewman);
                if (sleep != null)
                    CancelSleepRequest(sleep);
            }
        }

        private void SendShiftToSleep(CrewShift shift)
        {
            // All hands stay on duty through a panic.
            if (IsPanicActive)
                return;

            foreach (var crewman in Crew.Where(c => c.Shift == shift))
            {
                StopContinuousDutyForCrewman(crewman);

                if (!ShouldOffShiftCrewSleep(crewman))
                {
                    crewman.SetShiftSleepPending(false);
                    continue;
                }

                crewman.SetShiftSleepPending(true);
                if (!crewman.IsOccupied)
                    AddSleepRequest(crewman);
            }
        }

        private void StopContinuousDutyForCrewman(Crewman crewman)
        {
            if (crewman == null)
                return;

            if (ActivePilotTask?.AssignedCrewman == crewman)
                StopPilot();

            if (ActiveLookoutTask?.AssignedCrewman == crewman)
                StopLookout();
        }

        private void QueuePendingShiftSleepRequests()
        {
            foreach (var crewman in Crew)
            {
                if (!crewman.ShiftSleepPending)
                    continue;

                if (crewman.CurrentStamina >= crewman.MaxStamina)
                {
                    crewman.SetShiftSleepPending(false);
                    continue;
                }

                if (crewman.IsOccupied)
                    continue;

                AddSleepRequest(crewman);
            }
        }

        private void EvaluateOffShiftSleepNeeds()
        {
            foreach (var crewman in Crew)
            {
                if (!IsCrewOffShift(crewman))
                    continue;

                if (crewman.CurrentStamina >= crewman.MaxStamina)
                {
                    crewman.SetShiftSleepPending(false);
                    continue;
                }

                if (!crewman.ShiftSleepPending && ShouldOffShiftCrewSleep(crewman))
                    crewman.SetShiftSleepPending(true);
            }
        }

        private static bool ShouldOffShiftCrewSleep(Crewman crewman)
        {
            return crewman != null
                && crewman.CurrentStamina < crewman.MaxStamina * OffShiftSleepStaminaRatio;
        }

        private CrewShift GetActiveShift()
        {
            float currentLocalHour = GetCurrentLocalHour();
            return currentLocalHour >= DayShiftStartHour && currentLocalHour < NightShiftStartHour
                ? CrewShift.Day
                : CrewShift.Night;
        }

        private bool IsCrewOffShift(Crewman crewman)
        {
            return crewman != null
                && crewman.Shift != CrewShift.AdHoc
                && crewman.Shift != GetActiveShift();
        }

        private bool IsCrewEligibleForContinuousDuty(Crewman crewman)
        {
            return crewman != null && !IsCrewOffShift(crewman);
        }

        private static bool CrossedLocalHour(float previous, float current, float hour)
        {
            previous = NormalizeHour(previous);
            current = NormalizeHour(current);
            hour = NormalizeHour(hour);

            if (Mathf.Approximately(previous, current))
                return false;

            if (previous < current)
                return previous < hour && hour <= current;

            return previous < hour || hour <= current;
        }

        private static float NormalizeHour(float hour)
        {
            hour %= 24f;
            return hour < 0f ? hour + 24f : hour;
        }

        private bool HasNavigationTimekeepingDevice()
        {
            return HasNavigationTool(NavigationMethod.Chronometer)
                || HasNavigationTool(NavigationMethod.Chronocompass);
        }

        private static int GetCurrentLocalDay()
        {
            if (Sun.sun == null)
                return GameState.day;

            float global = NormalizeHour(Sun.sun.globalTime);
            float local = NormalizeHour(Sun.sun.localTime);
            float delta = local - global;

            if (delta < -12f)
                return GameState.day + 1;
            if (delta > 12f)
                return GameState.day - 1;

            return GameState.day;
        }

        private static float GetCurrentLocalHour()
        {
            return Sun.sun != null
                ? NormalizeHour(Sun.sun.localTime)
                : 0f;
        }

        // Called once per second from Plugin.Update(). Assigns open requests to free
        // deckhands and marks completed tasks as done.
        public void Tick()
        {
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.Panic"))
                TickPanic();

            // Drain stamina at 1 unit per in-game minute. Optional config restores the old
            // behavior where actively working crew drain twice as fast.
            // Sleeping crew are exempt from drain — their stamina is handled by SleepRequest.Tick().
            float deltaMinutes = 0f;
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.StaminaDrain"))
            {
                float currentTime = Sun.sun.globalTime;
                if (_lastGlobalTime >= 0f)
                {
                    float deltaHours = currentTime - _lastGlobalTime;
                    if (deltaHours < 0f) deltaHours += 24f; // midnight rollover
                    deltaMinutes = deltaHours * 60f;
                    foreach (var c in Crew)
                    {
                        if (c.CurrentTask is SleepRequest) continue;
                        float drain = deltaMinutes;
                        if (Plugin.ExtraWorkingStaminaDrain != null
                            && Plugin.ExtraWorkingStaminaDrain.Value
                            && c.IsOccupied)
                            drain *= 2f;
                        c.DrainStamina(drain);
                    }
                }
                _lastGlobalTime = currentTime;
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.ShiftSchedule"))
                TickShiftSchedule();
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.FirstOfficer"))
                TickFirstOfficer();
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.LookoutPassiveCertaintyDecay"))
                TickLookoutPassiveCertaintyDecay();
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.LookoutGroundingRisk"))
                LookoutGroundingRisk.Tick(ActiveLookoutTask);

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.OffShiftSleepEvaluation"))
            {
                EvaluateOffShiftSleepNeeds();
                QueuePendingShiftSleepRequests();
            }

            // Auto-trigger sleep for exhausted, unoccupied crew, but only up to the number of
            // available beds. Crew with no bed to claim stay unoccupied so the player can still
            // use them. Both Open and InProgress requests count as claimed beds.
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.AutoSleepRequests"))
            {
                int? autoTriggerBedCount = null;
                foreach (var c in Crew)
                {
                    if (!c.IsExhausted || c.IsOccupied) continue;
                    if (autoTriggerBedCount == null) autoTriggerBedCount = LocatorUtils.CountBeds();
                    if (SleepRequests.Count >= autoTriggerBedCount.Value) break;
                    AddSleepRequest(c);
                }
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.QuartermasterBailing"))
                TickQuartermasterBailing();
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.LanternAutomation"))
            {
                TickLanternAutomation();
                TickLanternRefillScan();
            }
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.Steward"))
                TickSteward();

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.SkullingRequest"))
            {
                if (ActiveSkullingRequest != null)
                {
                    ActiveSkullingRequest.Tick();
                    if (ActiveSkullingRequest.Status == WorkRequestStatus.Complete)
                        ActiveSkullingRequest = null;
                }
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.WorkRequests"))
            {
                foreach (var req in WorkRequests)
                {
                    if (req.Status == WorkRequestStatus.InProgress && req.IsComplete())
                    {
                        req.Status = WorkRequestStatus.Complete;
                        if (req.AssignedCrewman != null)
                            req.AssignedCrewman.CurrentTask = null;
                        if (req.AssignedCrewman2 != null)
                            req.AssignedCrewman2.CurrentTask = null;
                        foreach (var t in req.Targets)
                            crewWinchInstructions.Remove(t.Winch);
                    }
                    else if (req.Status == WorkRequestStatus.Positioning)
                    {
                        if (req.IsPositioningComplete())
                        {
                            for (int i = 0; i < req.Targets.Length; i++)
                            {
                                var t = req.Targets[i];
                                var targetCrew = req.RequiresTwoDeckhands && i == 1 && req.AssignedCrewman2 != null
                                    ? req.AssignedCrewman2
                                    : req.AssignedCrewman;
                                if (targetCrew == null)
                                    continue;
                                t.MaxPower = targetCrew.Strength * 5f;
                                crewWinchInstructions[t.Winch] = t;
                            }
                            req.Begin();
                        }
                    }
                }

                WorkRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.SailStorageRequests"))
            {
                foreach (var req in SailStorageRequests.ToList())
                {
                    if (req.Status == WorkRequestStatus.InProgress && req.IsComplete())
                    {
                        CompleteSailStorageRequest(req);
                    }
                    else if (req.Status == WorkRequestStatus.Positioning)
                    {
                        if (req.IsPositioningComplete())
                            req.Begin();
                    }
                }

                SailStorageRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            var navCoord = CrewNavigationCoordinator.Instance;

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.TrimRequests"))
            {
                foreach (var trim in TrimRequests)
                {
                    if (trim.Status == WorkRequestStatus.InProgress && trim.IsComplete())
                    {
                        trim.Status = WorkRequestStatus.Complete;
                        if (trim.AssignedCrewman != null)
                            trim.AssignedCrewman.CurrentTask = null;
                        crewWinchInstructions.Remove(trim.Sail.getSheetWinch());
                    }
                    else if (trim.Status == WorkRequestStatus.Positioning &&
                             (navCoord.IsPositioningComplete(trim) || trim.IsPositioningComplete()))
                    {
                        navCoord.Complete(trim);
                        trim.Begin(trim.AssignedCrewman);
                    }
                }

                TrimRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.JibTrimRequests"))
            {
                foreach (var jtrim in JibTrimRequests)
                {
                    if (jtrim.Status == WorkRequestStatus.InProgress && jtrim.IsComplete())
                    {
                        jtrim.Status = WorkRequestStatus.Complete;
                        if (jtrim.AssignedCrewman != null)
                            jtrim.AssignedCrewman.CurrentTask = null;
                        crewWinchInstructions.Remove(jtrim.Sail.getPortSheetWinch());
                        crewWinchInstructions.Remove(jtrim.Sail.getStarboardSheetWinch());
                    }
                    else if (jtrim.Status == WorkRequestStatus.InProgress && jtrim.IsRepositioning && jtrim.SecondWinch != null)
                    {
                        navCoord.TryBeginWinchPositioning((jtrim, 1), jtrim.AssignedCrewman, jtrim.SecondWinch);
                        if (navCoord.IsPositioningComplete((jtrim, 1)))
                        {
                            navCoord.Complete((jtrim, 1));
                            jtrim.BeginSecondWinch();
                        }
                    }
                    else if (jtrim.Status == WorkRequestStatus.Positioning &&
                             (navCoord.IsPositioningComplete(jtrim) || jtrim.IsPositioningComplete()))
                    {
                        navCoord.Complete(jtrim);
                        jtrim.Begin(jtrim.AssignedCrewman);
                    }
                }

                JibTrimRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.SquareTrimRequests"))
            {
                foreach (var strim in SquareTrimRequests)
                {
                    if (strim.Status == WorkRequestStatus.InProgress && strim.IsComplete())
                    {
                        strim.Status = WorkRequestStatus.Complete;
                        if (strim.AssignedCrewman  != null) strim.AssignedCrewman.CurrentTask  = null;
                        if (strim.AssignedCrewman2 != null) strim.AssignedCrewman2.CurrentTask = null;
                        crewWinchInstructions.Remove(strim.Sail.getPortSheetWinch());
                        crewWinchInstructions.Remove(strim.Sail.getStarboardSheetWinch());
                    }
                    else if (strim.Status == WorkRequestStatus.Positioning)
                    {
                        bool c1 = navCoord.IsPositioningComplete((strim, 0)) || strim.IsPositioningComplete();
                        bool c2 = navCoord.IsPositioningComplete((strim, 1)) || strim.IsPositioningComplete();
                        if (c1 && c2)
                        {
                            navCoord.Complete((strim, 0));
                            navCoord.Complete((strim, 1));
                            strim.Begin();
                        }
                    }
                }

                SquareTrimRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.AssignOpenDeckhandTasksByDistance"))
                AssignOpenDeckhandTasksByDistance();

            // Navigate requests: assign navigator when free, complete when timer expires.
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.NavigateRequests"))
            {
                foreach (var nav in NavigateRequests)
                {
                    if (nav.Status == WorkRequestStatus.Open)
                    {
                        var crewman = Navigator;
                        if (crewman != null && !crewman.IsOccupied)
                        {
                            if (!nav.RequireTimeWindow || IsNavigationMethodInTimeWindow(nav.Method))
                            {
                                nav.Begin(crewman);
                            }
                            else
                            {
                                nav.Status = WorkRequestStatus.Complete;
                                AddNavigationMessage(GetNavigationToolLabel(nav.Method) + " missed its time window.");
                            }
                        }
                    }
                    else if (nav.Status == WorkRequestStatus.InProgress && nav.IsComplete())
                    {
                        nav.Status = WorkRequestStatus.Complete;
                        if (nav.Navigator != null) nav.Navigator.CurrentTask = null;

                        var boat = CrewBoatContextResolver.GetActiveWorldBoat();
                        if (boat != null)
                        {
                            var coords  = FloatingOriginManager.instance.GetGlobeCoords(boat);
                            float trueLat = coords.z;
                            float trueLon = coords.x;

                            var weatherState = WeatherUtils.GetWeatherState();

                            if (weatherState >= WeatherState.Rain)
                            {
                                nav.OnComplete?.Invoke(NavigationResult.Failure(nav.Method, weatherState));
                            }
                            else
                            {
                                int intel    = nav.Navigator?.Intelligence ?? 3;
                                float maxErr = intel == 1 ? 5f : Mathf.Max(0f, (6 - intel) * 0.25f);
                                float latErr = (float)(rng.NextDouble() * 2.0 - 1.0) * maxErr;
                                float lonErr = (float)(rng.NextDouble() * 2.0 - 1.0) * maxErr;

                                var result = new NavigationResult(
                                    nav.Method,
                                    GetCurrentLocalDay(), GetCurrentLocalHour(),
                                    nav.CanEstimateLatitude,  trueLat + (nav.CanEstimateLatitude  ? latErr : 0f),
                                    nav.CanEstimateLongitude, trueLon + (nav.CanEstimateLongitude ? lonErr : 0f),
                                    HasNavigationTimekeepingDevice());
                                nav.OnComplete?.Invoke(result);
                            }
                        }
                    }
                }
                NavigateRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            // Mooring requests: walk to the selected side, tie available ropes to matching dock cleats, then complete.
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.MooringRequests"))
            {
                foreach (var mooring in MooringRequests)
                {
                    if (mooring.Status == WorkRequestStatus.Positioning
                        && (mooring.IsPositioningComplete() || mooring.IsPositioningTimedOut()))
                    {
                        mooring.Begin();
                    }
                    else if (mooring.Status == WorkRequestStatus.InProgress)
                    {
                        mooring.Tick();
                    }
                }

                MooringRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            // Haul & Sell requests: walk to the cargo, then hand off to the per-frame cargo haul.
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.HaulSellRequests"))
            {
                // Don't pick up new cargo, or abort-and-restore suspended cargo, while a save is capturing items.
                if (!IsHaulSellSuspendedForSave)
                {
                    foreach (var haul in HaulSellRequests)
                        haul.AbortIfPlayerLeftOriginBoat();

                    foreach (var haul in HaulSellRequests)
                    {
                        if (haul.Status == WorkRequestStatus.Positioning
                            && (haul.IsPositioningComplete() || haul.IsPositioningTimedOut()))
                        {
                            haul.BeginHaul();
                        }
                    }

                    HaulSellRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
                }
            }

            // Haul & Load requests: walk to the mooring, then hand off to the per-frame fetch and carry.
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.HaulLoadRequests"))
            {
                if (!IsHaulSellSuspendedForSave)
                {
                    foreach (var load in HaulLoadRequests)
                        load.AbortIfPlayerLeftOriginBoat();

                    foreach (var load in HaulLoadRequests)
                    {
                        if (load.Status == WorkRequestStatus.Positioning
                            && (load.IsPositioningComplete() || load.IsPositioningTimedOut()))
                        {
                            load.BeginHaul();
                        }
                    }
                }

                HaulLoadRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            // Bail requests: tick active ones. Open ones are assigned by AssignOpenDeckhandTasksByDistance.
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.BailRequests"))
            {
                foreach (var bail in BailRequests)
                {
                    if (bail.Status == WorkRequestStatus.InProgress)
                        bail.Tick();
                }

                BailRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            // Swab Decks requests: roam the deck in five second cycles, cleaning a little each cycle.
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.SwabDecksRequests"))
            {
                foreach (var swab in SwabDecksRequests)
                {
                    if (swab.Status == WorkRequestStatus.Open && swab.IsDone())
                        swab.Status = WorkRequestStatus.Complete;
                    else if (swab.Status == WorkRequestStatus.InProgress)
                        swab.Tick();
                }

                SwabDecksRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.LanternRequests"))
            {
                foreach (var lantern in LanternRequests)
                {
                    if (lantern.Status == WorkRequestStatus.Open && lantern.IsDone())
                        lantern.Cancel();
                    else if (lantern.Status == WorkRequestStatus.Positioning
                        && (lantern.IsPositioningComplete() || lantern.IsPositioningTimedOut()))
                        lantern.Begin();
                    else if (lantern.Status == WorkRequestStatus.InProgress)
                        lantern.Tick();
                }

                LanternRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.LanternRefillRequests"))
            {
                foreach (var refill in LanternRefillRequests)
                {
                    if (refill.Status == WorkRequestStatus.Open && refill.IsDone())
                        refill.Cancel();
                    else if (refill.Status == WorkRequestStatus.Positioning)
                        refill.Tick();
                }

                LanternRefillRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);

                foreach (var refill in LanternRefillRequests)
                {
                    if (refill.Status != WorkRequestStatus.Open) continue;
                    var quartermaster = Crew
                        .Where(c => c.Role == ShipRole.Quartermaster && IsCrewAssignable(c))
                        .OrderByDescending(c => (float)c.CurrentStamina / c.MaxStamina)
                        .FirstOrDefault();
                    if (quartermaster == null)
                    {
                        CrewLanternService.TraceRefill("Assignment paused: no assignable quartermaster for lantern='" + refill.LanternName + "' fuel='" + refill.FuelName + "'.");
                        break;
                    }
                    CrewLanternService.TraceRefill("Assigning quartermaster='" + quartermaster.Name + "' to lantern='" + refill.LanternName + "' fuel='" + refill.FuelName + "'.");
                    refill.Begin(quartermaster);
                }
            }

            // Sleep requests: tick active ones, advance positioning completions, assign beds to waiting ones.
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.SleepRequests"))
            {
                foreach (var sleep in SleepRequests)
                {
                    if (sleep.Status == WorkRequestStatus.InProgress)
                    {
                        sleep.Tick(deltaMinutes);
                        if (sleep.Status == WorkRequestStatus.Complete)
                        {
                            sleep.AssignedCrewman.SetShiftSleepPending(false);
                            navCoord.OnSleepCompleted(sleep.AssignedCrewman);
                        }
                    }
                    else if (sleep.Status == WorkRequestStatus.Positioning
                          && (navCoord.IsPositioningComplete(sleep) || sleep.IsPositioningTimedOut()))
                    {
                        navCoord.Complete(sleep);
                        sleep.Begin();
                    }
                }

                SleepRequests.RemoveAll(r => r.Status == WorkRequestStatus.Complete);

                // Wake crew whose bed has left the boat (e.g. unloaded onto the dock). Auto/shift
                // sleep will re-queue them if another bed is free.
                foreach (var sleep in SleepRequests
                    .Where(r => (r.Status == WorkRequestStatus.Positioning || r.Status == WorkRequestStatus.InProgress)
                             && !LocatorUtils.IsBedStillOnBoat(r.AssignedBed))
                    .ToList())
                {
                    CrewDebugLog.Warn("Sleep", "Bed no longer on board; waking crew='" + sleep.AssignedCrewman.Name + "'");
                    CancelSleepRequest(sleep);
                }

                int bedsInUse = SleepRequests.Count(r => r.Status == WorkRequestStatus.InProgress
                                                       || r.Status == WorkRequestStatus.Positioning);
                List<Component> availableBeds = null;
                foreach (var sleep in SleepRequests)
                {
                    if (sleep.Status != WorkRequestStatus.Open) continue;
                    if (sleep.AssignedCrewman.CurrentTask != sleep) continue;
                    if (availableBeds == null) availableBeds = LocatorUtils.FindBedsOnBoat();
                    var bed = availableBeds.FirstOrDefault(b => !SleepRequests.Any(s => s.AssignedBed == b)
                                                             && b != ActiveStewardTuckInRequest?.Bed);
                    if (bed == null) break;
                    if (navCoord.BeginSleep(sleep, sleep.AssignedCrewman, bed))
                    {
                        sleep.BeginPositioning(bed);
                        bedsInUse++;
                    }
                }
            }
        }

        // automatic = queued by auto/shift/navigator sleep logic, which is suspended during a panic.
        // The player can still order a crewman to bed manually.
        public void AddSleepRequest(Crewman crewman, bool automatic = true)
        {
            if (crewman == null || crewman.IsOccupied || (automatic && IsPanicActive))
                return;
            if (SleepRequests.Any(r => r.AssignedCrewman == crewman))
                return;
            SleepRequests.Add(new SleepRequest(crewman));
        }

        private void AssignOpenDeckhandTasksByDistance()
        {
            var allCandidates = new List<DeckhandTaskCandidate>();
            foreach (var crewman in Crew.Where(c => !c.IsOccupied && IsDeckhandCapable(c)).ToList())
                allCandidates.AddRange(GetOpenDeckhandTaskCandidates(crewman));

            var ranked = allCandidates
                .OrderByDescending(c => c.Priority)
                .ThenBy(c => c.Distance)
                .ToList();

            foreach (var candidate in ranked)
            {
                if (candidate.Crewman.IsOccupied)
                    continue;
                if (!candidate.IsStillOpen())
                    continue;

                CrewDebugLog.Ok("RuntimeNav",
                    "Assigning task '" + candidate.Label + "' to crew='" + candidate.Crewman.Name
                    + "' distance=" + FormatDistance(candidate.Distance)
                    + " priority=" + candidate.Priority);

                candidate.Begin(candidate.Crewman);
            }
        }

        private IEnumerable<DeckhandTaskCandidate> GetOpenDeckhandTaskCandidates(Crewman crewman)
        {
            foreach (var request in WorkRequests.Where(r => r.Status == WorkRequestStatus.Open))
            {
                if (request.RequiresTwoDeckhands && CountFreeDeckhands() < 2)
                    continue;

                yield return new DeckhandTaskCandidate(
                    GetWorkRequestLabel(request),
                    EstimateDistanceToWorkRequest(crewman, request),
                    GetWorkRequestPriority(request),
                    crewman,
                    () => request.Status == WorkRequestStatus.Open,
                    c =>
                    {
                        c.CurrentTask = request;
                        request.AssignedCrewman = c;
                        if (request.RequiresTwoDeckhands)
                        {
                            var second = FindSecondDeckhandForWorkRequest(request, c);
                            if (second == null)
                            {
                                c.CurrentTask = null;
                                request.AssignedCrewman = null;
                                return;
                            }

                            second.CurrentTask = request;
                            request.AssignedCrewman2 = second;
                            request.BeginPositioning(c, second);
                            return;
                        }

                        request.BeginPositioning(c);
                    });
            }

            foreach (var request in SailStorageRequests.Where(r => r.Status == WorkRequestStatus.Open))
            {
                yield return new DeckhandTaskCandidate(
                    request.DisplayLabel,
                    EstimateDistanceToSailStorageRequest(crewman, request),
                    PrioritySailStorage,
                    crewman,
                    () => request.Status == WorkRequestStatus.Open,
                    c => request.BeginPositioning(c));
            }

            foreach (var request in MooringRequests.Where(r => r.Status == WorkRequestStatus.Open))
            {
                yield return new DeckhandTaskCandidate(
                    request.CommandName,
                    EstimateDistanceToMooringRequest(crewman, request),
                    PriorityMooring,
                    crewman,
                    () => request.Status == WorkRequestStatus.Open,
                    c => request.BeginPositioning(c));
            }

            foreach (var request in HaulSellRequests.Where(r => r.Status == WorkRequestStatus.Open))
            {
                yield return new DeckhandTaskCandidate(
                    request.CommandName + " " + request.ItemName,
                    EstimateDistanceToHaulSellRequest(crewman, request),
                    PriorityHaulSell,
                    crewman,
                    () => request.Status == WorkRequestStatus.Open,
                    c => request.BeginPositioning(c));
            }

            foreach (var request in HaulLoadRequests.Where(r => r.IsReadyToAssign))
            {
                yield return new DeckhandTaskCandidate(
                    request.CommandName + " " + request.ItemName,
                    EstimateDistanceToHaulLoadRequest(crewman, request),
                    PriorityHaulLoad,
                    crewman,
                    () => request.Status == WorkRequestStatus.Open,
                    c => request.BeginPositioning(c));
            }

            foreach (var request in LanternRequests.Where(r => r.Status == WorkRequestStatus.Open))
            {
                yield return new DeckhandTaskCandidate(
                    request.CommandName + " " + request.LanternName,
                    CrewLanternService.EstimateDistanceToLantern(crewman, request.Lantern),
                    PriorityLantern,
                    crewman,
                    () => request.Status == WorkRequestStatus.Open,
                    c => request.BeginPositioning(c));
            }

            // Bailing and swabbing have no fixed work location, so distance doesn't discriminate.
            foreach (var request in BailRequests.Where(r => r.Status == WorkRequestStatus.Open))
            {
                yield return new DeckhandTaskCandidate(
                    "Bail (" + request.ToolName + ")",
                    0f,
                    PriorityBail,
                    crewman,
                    () => request.Status == WorkRequestStatus.Open,
                    c => request.Begin(c));
            }

            foreach (var request in SwabDecksRequests.Where(r => r.Status == WorkRequestStatus.Open && !r.IsDone()))
            {
                yield return new DeckhandTaskCandidate(
                    "Swab Decks",
                    0f,
                    PrioritySwabDecks,
                    crewman,
                    () => request.Status == WorkRequestStatus.Open,
                    c => request.Begin(c));
            }

            foreach (var request in TrimRequests.Where(r => r.Status == WorkRequestStatus.Open))
            {
                yield return new DeckhandTaskCandidate(
                    "Auto-Trim@" + (request.Sail?.getSailName() ?? "unknown"),
                    EstimateDistanceToTrimRequest(crewman, request),
                    PriorityAutoTrim,
                    crewman,
                    () => request.Status == WorkRequestStatus.Open,
                    c =>
                    {
                        c.CurrentTask = request;
                        request.AssignedCrewman = c;
                        request.BeginPositioning(c);
                        CrewNavigationCoordinator.Instance.TryBeginWinchPositioning(request, c, request.Sail.getSheetWinch());
                    });
            }

            foreach (var request in JibTrimRequests.Where(r => r.Status == WorkRequestStatus.Open))
            {
                yield return new DeckhandTaskCandidate(
                    "Jib Auto-Trim@" + (request.Sail?.getSailName() ?? "unknown"),
                    EstimateDistanceToJibTrimRequest(crewman, request),
                    PriorityAutoTrim,
                    crewman,
                    () => request.Status == WorkRequestStatus.Open,
                    c =>
                    {
                        c.CurrentTask = request;
                        request.AssignedCrewman = c;
                        request.BeginPositioning(c);
                        CrewNavigationCoordinator.Instance.TryBeginWinchPositioning(request, c, request.Sail.getPortSheetWinch());
                    });
            }

            // Square trim requires two simultaneous deckhands; only start when both are free.
            foreach (var request in SquareTrimRequests.Where(r => r.Status == WorkRequestStatus.Open))
            {
                if (CountFreeDeckhands() < 2)
                    continue;

                yield return new DeckhandTaskCandidate(
                    "Square Auto-Trim@" + (request.Sail?.getSailName() ?? "unknown"),
                    EstimateDistanceToSquareTrimRequest(crewman, request),
                    PriorityAutoTrim,
                    crewman,
                    () => request.Status == WorkRequestStatus.Open,
                    c =>
                    {
                        var second = FindSecondDeckhandForSquareTrimRequest(request, c);
                        if (second == null)
                        {
                            c.CurrentTask = null;
                            request.AssignedCrewman = null;
                            return;
                        }

                        c.CurrentTask = request;
                        request.AssignedCrewman = c;
                        second.CurrentTask = request;
                        request.AssignedCrewman2 = second;
                        request.BeginPositioning();
                        CrewNavigationCoordinator.Instance.TryBeginWinchPositioning((request, 0), c, request.Sail.getPortSheetWinch());
                        CrewNavigationCoordinator.Instance.TryBeginWinchPositioning((request, 1), second, request.Sail.getStarboardSheetWinch());
                    });
            }
        }

        // Deckhand task priorities, highest first. Ties are broken by distance.
        private const int PriorityWorkPayOut     = 100;
        private const int PriorityWorkHaulIn     = 90;
        private const int PriorityWorkNeutral    = 80;
        private const int PriorityBail           = 70;
        private const int PriorityAutoTrim       = 60;
        private const int PrioritySailStorage    = 50;
        private const int PriorityMooring        = 40;
        private const int PriorityLantern        = 30;
        private const int PriorityHaulSell       = 20;
        private const int PriorityHaulLoad       = 20;
        private const int PrioritySwabDecks      = 10;

        private static int GetWorkRequestPriority(WorkRequest request)
        {
            if (request == null || request.Targets == null || request.Targets.Length == 0)
                return PriorityWorkNeutral;

            if (request.Targets.Any(IsLooseningTarget))
                return PriorityWorkPayOut;

            if (request.Targets.Any(IsTighteningTarget))
                return PriorityWorkHaulIn;

            return PriorityWorkNeutral;
        }

        private int CountFreeDeckhands()
        {
            return Crew.Count(c => !c.IsOccupied && IsDeckhandCapable(c));
        }

        private Crewman FindSecondDeckhandForWorkRequest(WorkRequest request, Crewman first)
        {
            var secondWinch = request != null && request.Targets != null && request.Targets.Length > 1
                ? request.Targets[1].Winch
                : null;

            return Crew.Where(c => c != first && !c.IsOccupied && IsDeckhandCapable(c))
                .OrderBy(c => secondWinch
                    ? CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(c, secondWinch)
                    : 0f)
                .FirstOrDefault();
        }

        private Crewman FindSecondDeckhandForSquareTrimRequest(SquareTrimRequest request, Crewman first)
        {
            var starboardWinch = request?.Sail?.getStarboardSheetWinch();

            return Crew.Where(c => c != first && !c.IsOccupied && IsDeckhandCapable(c))
                .OrderBy(c => starboardWinch
                    ? CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(c, starboardWinch)
                    : 0f)
                .FirstOrDefault();
        }

        private static bool IsLooseningTarget(WinchTarget target)
        {
            return target != null
                && target.Winch != null
                && target.Winch.rope != null
                && target.TargetLength - target.Winch.rope.currentLength > WinchTarget.TargetTolerance;
        }

        private static bool IsTighteningTarget(WinchTarget target)
        {
            return target != null
                && target.Winch != null
                && target.Winch.rope != null
                && target.Winch.rope.currentLength - target.TargetLength > WinchTarget.TargetTolerance;
        }

        private static float EstimateDistanceToWorkRequest(Crewman crewman, WorkRequest request)
        {
            var winch = GetPrimaryWinch(request);
            return winch
                ? CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(crewman, winch)
                : float.MaxValue;
        }

        private static float EstimateDistanceToSailStorageRequest(Crewman crewman, SailStorageRequest request)
        {
            var winch = request?.HalyardWinch;
            if (winch == null && request != null && request.Kind == SailStorageRequestKind.Restore)
                winch = SailStorageService.FindHalyardWinch(request.StowedData);

            return winch
                ? CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(crewman, winch)
                : float.MaxValue;
        }

        private static float EstimateDistanceToMooringRequest(Crewman crewman, MooringRequest request)
        {
            if (request == null || !request.TryGetWorkLocalPosition(out var localPosition))
                return float.MaxValue;

            return CrewNavigationCoordinator.Instance.EstimateDistanceToLocalPosition(crewman, localPosition);
        }

        private static float EstimateDistanceToHaulSellRequest(Crewman crewman, HaulSellRequest request)
        {
            if (request == null || !request.Item)
                return float.MaxValue;

            Transform worldBoat = request.Item.currentActualBoat
                ? request.Item.currentActualBoat
                : CrewBoatContextResolver.GetActiveWorldBoat();
            if (!worldBoat)
                return float.MaxValue;

            Vector3 localPosition = worldBoat.InverseTransformPoint(request.Item.transform.position);
            return CrewNavigationCoordinator.Instance.EstimateDistanceToLocalPosition(crewman, localPosition);
        }

        // Loads with a planned spot go out first, so deckhands don't carry cargo aboard only to wait for a plan; then in
        // the order they were requested (the order their spots are planned, bow first); each to the nearest free
        // deckhand: the request's place in the queue outweighs any distance on a boat.
        private static float EstimateDistanceToHaulLoadRequest(Crewman crewman, HaulLoadRequest request)
        {
            if (request == null || !request.Item)
                return float.MaxValue;

            var worldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
            float distance = worldBoat
                ? CrewNavigationCoordinator.Instance.EstimateDistanceToLocalPosition(crewman, worldBoat.InverseTransformPoint(request.Item.transform.position))
                : 0f;
            return (request.HasSpot ? 0f : 1e7f) + request.Sequence * 1000f + Mathf.Min(distance, 999f);
        }

        private static float EstimateDistanceToTrimRequest(Crewman crewman, TrimRequest request)
        {
            var winch = request?.Sail?.getSheetWinch();
            return winch
                ? CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(crewman, winch)
                : float.MaxValue;
        }

        private static float EstimateDistanceToJibTrimRequest(Crewman crewman, JibTrimRequest request)
        {
            if (request?.Sail == null)
                return float.MaxValue;

            var port = request.Sail.getPortSheetWinch();
            var starboard = request.Sail.getStarboardSheetWinch();
            float distance = float.MaxValue;
            if (port)
                distance = Mathf.Min(distance, CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(crewman, port));
            if (starboard)
                distance = Mathf.Min(distance, CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(crewman, starboard));
            return distance;
        }

        private static float EstimateDistanceToSquareTrimRequest(Crewman crewman, SquareTrimRequest request)
        {
            var winch = request?.Sail?.getPortSheetWinch();
            return winch
                ? CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(crewman, winch)
                : float.MaxValue;
        }

        private static GPButtonRopeWinch GetPrimaryWinch(WorkRequest request)
        {
            return request?.Targets?.FirstOrDefault()?.Winch;
        }

        private static string GetWorkRequestLabel(WorkRequest request)
        {
            if (request == null)
                return "null";

            var winch = GetPrimaryWinch(request);
            string winchName = winch ? winch.name : "no-winch";
            return request.DisplayLabel + "@" + winchName;
        }

        private static string FormatDistance(float distance)
        {
            return float.IsInfinity(distance) || distance == float.MaxValue
                ? "unreachable"
                : distance.ToString("0.0") + "m";
        }

        private sealed class DeckhandTaskCandidate
        {
            internal string Label { get; }
            internal float Distance { get; }
            internal int Priority { get; }
            internal Crewman Crewman { get; }
            internal Func<bool> IsStillOpen { get; }
            internal Action<Crewman> Begin { get; }

            internal DeckhandTaskCandidate(string label, float distance, int priority, Crewman crewman, Func<bool> isStillOpen, Action<Crewman> begin)
            {
                Label = label;
                Distance = distance;
                Priority = priority;
                Crewman = crewman;
                IsStillOpen = isStillOpen;
                Begin = begin;
            }
        }

        public void CancelSleepRequest(SleepRequest request)
        {
            if (request.AssignedCrewman != null)
                request.AssignedCrewman.CurrentTask = null;
            CrewNavigationCoordinator.Instance.Cancel(request);
            SleepRequests.Remove(request);
        }

        // Called every frame from Plugin.Update(). Drives the per-frame evaluation logic
        // for active trim operations.
        public void TrimTick()
        {
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.SkullingRequest"))
                ActiveSkullingRequest?.UpdateFrame();

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.TrimRequests"))
            {
                foreach (var trim in TrimRequests)
                {
                    if (trim.Status == WorkRequestStatus.InProgress)
                        trim.UpdateFrame();
                }
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.JibTrimRequests"))
            {
                foreach (var jtrim in JibTrimRequests)
                {
                    if (jtrim.Status == WorkRequestStatus.InProgress)
                        jtrim.UpdateFrame();
                }
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.SquareTrimRequests"))
            {
                foreach (var strim in SquareTrimRequests)
                {
                    if (strim.Status == WorkRequestStatus.InProgress)
                        strim.UpdateFrame();
                }
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.HaulSellRequests"))
            {
                foreach (var haul in HaulSellRequests)
                {
                    if (haul.Status == WorkRequestStatus.InProgress)
                        haul.UpdateFrame();
                }
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.HaulLoadRequests"))
            {
                foreach (var load in HaulLoadRequests)
                {
                    if (load.Status == WorkRequestStatus.InProgress)
                        load.UpdateFrame();
                }
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.MooringRequests"))
            {
                foreach (var mooring in MooringRequests)
                {
                    if (mooring.Status == WorkRequestStatus.InProgress)
                        mooring.UpdateFrame();
                }
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.StewardFoodRequests"))
            {
                foreach (var food in StewardFoodRequests)
                    food.UpdateFrame();
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.LanternRefillRequests"))
            {
                foreach (var refill in LanternRefillRequests)
                    refill.UpdateFrame();
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.StewardPhilosophyRequest"))
                ActiveStewardPhilosophyRequest?.UpdateFrame();

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.StewardTuckInRequest"))
            {
                if (ActiveStewardTuckInRequest != null && PlayerWaitingState.HasMotionInput())
                    CancelStewardTuckIn(suppress: true);
                ActiveStewardTuckInRequest?.UpdateFrame();
            }
        }

        public void deployAllSails()
        {
            foreach (ICommonSailActions sail in allSails)
                sail.deploySail();
            PrepareWinchInstructions();
        }

        public void reefAllSails()
        {
            foreach (ICommonSailActions sail in allSails)
                sail.reefSail();
            PrepareWinchInstructions();
        }

        public void easeAllSails()
        {
            foreach (ICommonSailActions sail in allSails)
                sail.easeSail();
            PrepareWinchInstructions();
        }

        public void trimAllSails()
        {
            foreach (ICommonSailActions sail in allSails)
                sail.trimSail();
            PrepareWinchInstructions();
        }

        public void stop()
        {
            foreach (ICommonSailActions sail in allSails)
                sail.stop();
            PrepareWinchInstructions();
        }

        public void bringToPort()
        {
            foreach (DualSheetSail sail in squareSails)
                sail.bringToPort();
            PrepareWinchInstructions();
        }

        public void bringToStarboard()
        {
            foreach (DualSheetSail sail in squareSails)
                sail.bringToStarboard();
            PrepareWinchInstructions();
        }

        public void deploySquares()
        {
            foreach (DualSheetSail sail in squareSails)
                sail.deploySail();
            PrepareWinchInstructions();
        }

        public void reefSquares()
        {
            foreach (DualSheetSail sail in squareSails)
                sail.reefSail();
            PrepareWinchInstructions();
        }

        public void deployOthers()
        {
            foreach (ICommonSailActions sail in allSails)
            {
                if (!squareSails.Contains(sail))
                    sail.deploySail();
            }
            PrepareWinchInstructions();
        }

        public void reefOthers()
        {
            foreach (ICommonSailActions sail in allSails)
            {
                if (!squareSails.Contains(sail))
                    sail.reefSail();
            }
            PrepareWinchInstructions();
        }

        private void PrepareWinchInstructions()
        {
            winchInstructions = new Dictionary<GPButtonRopeWinch, float>();
            foreach (SimpleSail sail in simpleSails)
            {
                if (sail.getHalyardWinch() != null)
                    winchInstructions.Add(sail.getHalyardWinch(), sail.halyardWinchPower);
                else if (sail.halyardWinchPower != 0)
                    Console.WriteLine($"WARNING: Null halyard winch for Simple sail {sail.getSailName()} despite non-zero power instruction.");

                if (sail.getSheetWinch() != null)
                    winchInstructions.Add(sail.getSheetWinch(), sail.sheetWinchPower);
                else if (sail.sheetWinchPower != 0)
                    Console.WriteLine($"WARNING: Null sheet winch for Simple sail {sail.getSailName()} despite non-zero power instruction.");
            }

            foreach (DualSheetSail sail in dualSheetSails)
            {
                if (sail.getHalyardWinch() != null)
                    winchInstructions.Add(sail.getHalyardWinch(), sail.halyardWinchPower);
                else if (sail.halyardWinchPower != 0)
                    Console.WriteLine($"WARNING: Null halyard winch for DualSheet sail {sail.getSailName()} despite non-zero power instruction.");

                if (sail.getPortSheetWinch() != null)
                    winchInstructions.Add(sail.getPortSheetWinch(), sail.portSheetWinchPower);
                else if (sail.portSheetWinchPower != 0)
                    Console.WriteLine($"WARNING: Null port sheet winch for DualSheet sail {sail.getSailName()} despite non-zero power instruction.");

                if (sail.getStarboardSheetWinch() != null)
                    winchInstructions.Add(sail.getStarboardSheetWinch(), sail.starboardSheetWinchPower);
                else if (sail.starboardSheetWinchPower != 0)
                    Console.WriteLine($"WARNING: Null starboard sheet winch for DualSheet sail {sail.getSailName()} despite non-zero power instruction.");
            }

            foreach (DualSheetSail sail in squareSails)
            {
                if (sail.getHalyardWinch() != null)
                    winchInstructions.Add(sail.getHalyardWinch(), sail.halyardWinchPower);
                else if (sail.halyardWinchPower != 0)
                    Console.WriteLine($"WARNING: Null halyard winch for Square sail {sail.getSailName()} despite non-zero power instruction.");

                // Ganged square sails share sheet winches — avoid duplicating instructions.
                if (sail.getPortSheetWinch() != null)
                {
                    if (!winchInstructions.ContainsKey(sail.getPortSheetWinch()))
                        winchInstructions.Add(sail.getPortSheetWinch(), sail.portSheetWinchPower);
                }
                else if (sail.portSheetWinchPower != 0)
                {
                    Console.WriteLine($"WARNING: Null port sheet winch for Square sail {sail.getSailName()} despite non-zero power instruction.");
                }

                if (sail.getStarboardSheetWinch() != null)
                {
                    if (!winchInstructions.ContainsKey(sail.getStarboardSheetWinch()))
                        winchInstructions.Add(sail.getStarboardSheetWinch(), sail.starboardSheetWinchPower);
                }
                else if (sail.starboardSheetWinchPower != 0)
                {
                    Console.WriteLine($"WARNING: Null starboard sheet winch for Square sail {sail.getSailName()} despite non-zero power instruction.");
                }
            }
        }
    }
}
