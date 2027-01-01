using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    public sealed class VirtualCrewManager
    {
        private List<ICommonSailActions> allSails;
        private List<SimpleSail> simpleSails;
        private List<DualSheetSail> dualSheetSails;
        private List<DualSheetSail> squareSails;

        /// <summary>The ship's crew and the rules about them (step 6: a core service).</summary>
        public CrewRoster Roster { get; }
        public List<Crewman> Crew => Roster.Members;
        public IEnumerable<SailWorkTask> SailWorkTasks => Tasks?.OfType<SailWorkTask>() ?? Enumerable.Empty<SailWorkTask>();
        public IEnumerable<SailStorageTask> SailStorageTasks => Tasks?.OfType<SailStorageTask>() ?? Enumerable.Empty<SailStorageTask>();
        public IEnumerable<TrimTask> TrimTasks => Tasks?.OfType<TrimTask>() ?? Enumerable.Empty<TrimTask>();
        public IEnumerable<JibTrimTask> JibTrimTasks => Tasks?.OfType<JibTrimTask>() ?? Enumerable.Empty<JibTrimTask>();
        public IEnumerable<SquareTrimTask> SquareTrimTasks => Tasks?.OfType<SquareTrimTask>() ?? Enumerable.Empty<SquareTrimTask>();
        public IEnumerable<LateenTrimTask> LateenTrimTasks => Tasks?.OfType<LateenTrimTask>() ?? Enumerable.Empty<LateenTrimTask>();
        public IEnumerable<LateenDipTask> LateenDipTasks => Tasks?.OfType<LateenDipTask>() ?? Enumerable.Empty<LateenDipTask>();
        /// <summary>Every Breathing Lateens job: trims, dips and single pitch or ease orders.</summary>
        public IEnumerable<LateenWorkTask> LateenWorkTasks => Tasks?.OfType<LateenWorkTask>() ?? Enumerable.Empty<LateenWorkTask>();
        public IEnumerable<NavigateTask> NavigateTasks => Tasks?.OfType<NavigateTask>() ?? Enumerable.Empty<NavigateTask>();
        /// <summary>
        /// The task board (architecture step 4): bail and swab live here; the other families move one at a time.
        /// Null without a runtime (unit tests).
        /// </summary>
        public TaskBoard Tasks => CrewRuntime.Current?.Core.Tasks;
        /// <summary>Mooring and unmooring tasks still on the board.</summary>
        public IEnumerable<MooringTask> MooringTasks => Tasks?.OfType<MooringTask>() ?? Enumerable.Empty<MooringTask>();
        public IEnumerable<HaulSellTask> HaulSellTasks => Tasks?.OfType<HaulSellTask>() ?? Enumerable.Empty<HaulSellTask>();
        public IEnumerable<HaulLoadTask> HaulLoadTasks => Tasks?.OfType<HaulLoadTask>() ?? Enumerable.Empty<HaulLoadTask>();
        public IEnumerable<SleepTask> SleepTasks => Tasks?.OfType<SleepTask>() ?? Enumerable.Empty<SleepTask>();
        /// <summary>In-game minutes covered by the last one-second tick (sleep restores stamina by it).</summary>
        internal float LastTickGameMinutes { get; private set; }
        public IEnumerable<StewardWaterTask> StewardWaterTasks => Tasks?.OfType<StewardWaterTask>() ?? Enumerable.Empty<StewardWaterTask>();
        public IEnumerable<StewardFoodTask> StewardFoodTasks => Tasks?.OfType<StewardFoodTask>() ?? Enumerable.Empty<StewardFoodTask>();
        public StewardPhilosophyTask ActiveStewardPhilosophyTask => Tasks?.OfType<StewardPhilosophyTask>().FirstOrDefault();
        public StewardTuckInTask ActiveStewardTuckInTask => Tasks?.OfType<StewardTuckInTask>().FirstOrDefault();
        public StewardRouseTask ActiveStewardRouseTask => Tasks?.OfType<StewardRouseTask>().FirstOrDefault();
        public int ActiveSwabDecksRequestCount => Tasks?.OfType<SwabDecksTask>().Count() ?? 0;
        public int SwabDecksRequestCapacity => Crew.Count(IsDeckhand);
        public Dictionary<GPButtonRopeWinch, WinchTarget> crewWinchInstructions;

        private readonly System.Random rng = new System.Random();
        // Special standing-order triggers must hold for this many consecutive ticks (seconds) so a
        // single wave roll doesn't fire them, and re-arm only once the reading drops past a margin.
        private const float NavigatorMapIslandRangeMeters = 500f;
        // The first officer's timed orders and the standing orders' triggers (step 6: core services).
        private readonly FirstOfficerSchedule _firstOfficerSchedule = new FirstOfficerSchedule();
        private readonly StandingOrderDirector _standingOrderDirector = CreateStandingOrderDirector();

        private static StandingOrderDirector CreateStandingOrderDirector()
        {
            var director = new StandingOrderDirector();
            director.Log += line => CrewDebugLog.Debug("StandingOrders", line);
            return director;
        }

        /// <summary>The current vessel's standing orders (step 6: a core service).</summary>
        public StandingOrderBook StandingOrders { get; }
        // The watch schedule (step 6: a core service).
        private readonly WatchClock _watchClock = new WatchClock();
        private PilotTask _pilotShiftHandoffTask;
        private float _nextStewardWaterSourceScanRealtime;
        private float _nextStewardFoodSourceScanRealtime;
        private float _nextStewardTuckInBedScanRealtime;
        private float _stewardTuckInSuppressedUntilGameHours = -1f;
        private readonly DailyAlarm _rouseAlarm = new DailyAlarm();
        // The steward's daily round of the rotten food: due from its hour until it has been done.
        private readonly DailyAlarm _rottenAlarm = new DailyAlarm();
        private bool _rottenRoundDue;
        // The hour came while the player was in bed: the first free steward rouses them.
        private bool _rousePending;
        /// <summary>Rouse's hour has passed with the player in bed, and the steward is yet to get them up.</summary>
        internal bool IsRousePending => _rousePending;
        // Where the steward picked up the player now in bed; null if they went to bed on their own.
        private TuckInOrigin _tuckInOrigin;
        private float _nextLanternAutoScanRealtime;
        private float _lastLanternRefillScanGameHours = -1f;
        private float _nextCaulkScanRealtime;
        private bool? _lastLanternWantedLit;

        /// <summary>What the crew keep per vessel (step 6: out of the manager into VesselRecords).</summary>
        public VesselRecords Vessels { get; } = new VesselRecords();
        public Dictionary<string, VesselSaveData> AllVesselsData
        {
            get => Vessels.All;
            set => Vessels.All = value ?? new Dictionary<string, VesselSaveData>();
        }
        public string CurrentVesselKey => Vessels.CurrentKey;
        /// <summary>What the lookout remembers about islands (step 6: a core service).</summary>
        public LookoutMemory LookoutMemory { get; } = new LookoutMemory(GetCurrentGameHours);
        /// <summary>Reading results, tool cooldowns, visited ports and the island chart (step 6: a core service).</summary>
        public NavigatorLog NavigatorLog { get; } = new NavigatorLog(GetCurrentGameHours);
        public float LookoutSpyglassZoom { get; private set; } = 1f;
        public bool LookoutSpyglassScanned { get; private set; }
        /// <summary>First officer, steward and maintenance settings (step 6: a core service).</summary>
        public CrewSettings Settings { get; } = new CrewSettings();
        public bool FirstOfficerAutoTrimEnabled => Settings.FirstOfficer.AutoTrimEnabled;
        public bool FirstOfficerStandingOrdersEnabled => Settings.FirstOfficer.StandingOrdersEnabled;
        public float StewardThirstLimitPercent => Settings.Steward.ThirstLimitPercent;
        public float StewardHungerLimitPercent => Settings.Steward.HungerLimitPercent;
        public bool StewardTuckInEnabled => Settings.Steward.TuckInEnabled;
        public float MaintenanceBailOneDeckhandThresholdPercent => Settings.Maintenance.BailOneDeckhandPercent;
        public float MaintenanceBailTwoDeckhandsThresholdPercent => Settings.Maintenance.BailTwoDeckhandsPercent;
        public float MaintenanceBailAllDeckhandsThresholdPercent => Settings.Maintenance.BailAllDeckhandsPercent;
        public bool MaintenanceLanternAutoEnabled => Settings.Maintenance.LanternAutoEnabled;
        // Local hours (0-24) at which automatic lantern service lights and extinguishes lanterns.
        public float MaintenanceLanternLightHour => Settings.Maintenance.LanternLightHour;
        public float MaintenanceLanternExtinguishHour => Settings.Maintenance.LanternExtinguishHour;
        public bool MaintenanceLanternRefillEnabled => Settings.Maintenance.LanternRefillEnabled;
        public bool MaintenanceCaulkEnabled => Settings.Maintenance.CaulkEnabled;
        /// <summary>Uncaulked hull damage (percent) at which the quartermaster caulks.</summary>
        public float MaintenanceCaulkStartDamagePercent => Settings.Maintenance.CaulkStartDamagePercent;

        public List<SailGroup> SailGroups { get; private set; }
        public SailGroup AllSailsGroup { get; private set; }
        public SailGroup SelectedGroup { get; set; }

        public Port CurrentPort { get; private set; }
        public PortDude CurrentPortDude { get; private set; }
        public List<Crewman> AvailableAtPort { get; private set; } = new List<Crewman>();
        /// <summary>Crew for hire at each port (step 6: a core service).</summary>
        public Core.PortCrewPools PortPools { get; }
        public Dictionary<string, List<Crewman>> PortCrewPools => PortPools.Pools;
        public int LastPortCrewRefreshDay => PortPools.LastRefreshDay;
        private float _lastGlobalTime = -1f;

        private const float PortDudeHireTriggerPadding = 5f;
        private const float PortDudeHireFallbackRange = 100f;
        private const float WaterLiquidIndex = 1f;
        private const float BarrelCapacityThreshold = 30f;

        /// <summary>Salaries and profit shares (step 6: a core service; the manager only feeds it).</summary>
        public CrewPayroll Payroll { get; } = new CrewPayroll(new GameMoney(), new GameMoney());
        public int[] TotalSalaryPayByCurrency => Payroll.TotalSalaryPaidByCurrency;
        public int[] TotalSharePayByCurrency => Payroll.TotalSharePaidByCurrency;
        /// <summary>The coin the next day's salary will be drawn from (it follows the player's purse).</summary>
        public int SalaryCurrency => Payroll.SalaryCurrency;
        // Pay is the whole roster's, whichever vessel each crewman serves on (Ship Management).
        public int DailySalaryPay => Roster.All.Count * CrewPayroll.SalaryPerCrewPerDay(Payroll.SalaryCurrency);
        /// <summary>
        /// Who has a share in what the Captain sells: those with the Captain or posted to the active ship, not those posted
        /// to another. A stopgap until ships trade by themselves.
        /// </summary>
        public IEnumerable<Crewman> ProfitSharers => Roster.WithFlagship;
        public int CrewProfitSharePercent => ProfitSharers.Sum(c => c.RoleInfo.ProfitSharePercent);
        /// <summary>When the quartermaster may next refill water at each port (step 6: a core service).</summary>
        public DayCooldowns QuartermasterWaterRefills { get; } = new DayCooldowns(() => GameState.day);
        /// <summary>When each port may next have an automatic resupply, in game minutes.</summary>
        public DayCooldowns Resupplies { get; } = new DayCooldowns(() =>
            SuppliesRules.ClockMinutes(GameState.day, Sun.sun != null ? Sun.sun.globalTime : 0f));
        /// <summary>Whose care each opened crate is in (a core service).</summary>
        public CrateOwnerBook CrateOwners { get; } = new CrateOwnerBook();
        /// <summary>The latest prices known at each port (docs/TradingOpportunities.md).</summary>
        public TradePriceBook PriceBook { get; } = new TradePriceBook();

        internal static bool IsFemaleCrewName(string name) => CrewRoster.IsFemaleName(name);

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
            SailGroups = new List<SailGroup>();
            Roster = new CrewRoster(rng);
            Roster.SetPostings(c => Vessels?.PostedVessel(c.Id), () => CurrentVesselKey);
            StandingOrders = new StandingOrderBook(() => GetCurrentVesselData()?.standingOrders);
            PortPools = new Core.PortCrewPools(() => GameState.day, GenerateRandomCrewman, IsLegendaryCrewOnShip);
            Reset();
            Sun.OnNewDay += OnNewDay;
            // For the Crew API's CrewNavigatorRecordsChanged.
            NavigatorLog.IslandChanged += (key, sighted) =>
                CrewRuntime.Publish(new NavigatorRecordsChanged { What = sighted ? "island_sighted" : "island_changed", IslandKey = key });
        }

        private void OnNewDay()
        {
            int unpaidBefore = Payroll.UnpaidDays;
            Payroll.PayDailySalaries(Roster.All.Count);
            PayWatch.OnPayday(unpaidBefore, Payroll.UnpaidDays);
            if (PortPools.IsRefreshDue())
                RefreshPortCrewPools();
        }

        // Port pools are a core service (step 6); the manager tells it which ports the game knows.
        public void RefreshPortCrewPools()
        {
            var gamePorts = new Dictionary<string, bool>();
            if (Port.ports != null)
                foreach (var port in Port.ports)
                {
                    if (!GamePorts.IsReal(port)) continue;
                    string name = port.GetPortName();
                    if (!string.IsNullOrEmpty(name))
                        gamePorts[name] = port.hubPort;
                }
            if (CurrentPort != null)
                gamePorts[CurrentPort.GetPortName()] = CurrentPort.hubPort;

            PortPools.RefreshAll(gamePorts);
            if (CurrentPort != null && PortCrewPools.TryGetValue(CurrentPort.GetPortName(), out var current))
                AvailableAtPort = current;
        }

        public int GetPortCrewRefreshDaysRemaining() => PortPools.DaysUntilRefresh(GetCurrentGameHours());

        public void SetCurrentVessel(string key)
        {
            if (string.IsNullOrEmpty(key))
                return;

            // Store even when rescanning the same vessel; otherwise groups made since the last save or
            // vessel switch are wiped by the reload below.
            if (CurrentVesselKey != null)
                StoreCurrentSailGroups();

            string previousKey = CurrentVesselKey;
            Vessels.SetCurrent(key);
            if (previousKey != key)
            {
                // Another vessel: its crew come aboard and the rest stay off, frozen (Ship Management). Applied by
                // the scan, or the next tick when the key was set in passing (callers may be walking the crew list).
                // Those without a rest spot on it are given one once the scan has mapped its deck.
                _crewActivationPending = true;
                _fillRestSpotsAfterScan = previousKey != null;
            }

            // Restore user-created groups for this vessel (AllSails is always rebuilt by Reset).
            SailGroups.RemoveAll(g => !g.IsAllSails);
            SelectedGroup = null;
            SailGroups.AddRange(Vessels.LoadGroups());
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

        // What the crew keep per vessel lives in VesselRecords (step 6); these convert Unity positions for it.
        public void SetVesselFriendlyName(string name) => Vessels.SetFriendlyName(name);

        private static float[] ToArray(Vector3 v) => new[] { v.x, v.y, v.z };
        private static Vector3 ToVector(float[] a) => new Vector3(a[0], a[1], a[2]);
        private static Quaternion ToRotation(float[] euler) =>
            euler != null ? Quaternion.Euler(euler[0], euler[1], euler[2]) : Quaternion.identity;

        public void SetCrewRestLocation(Crewman crewman, Vector3 localPosition, Quaternion localRotation)
        {
            if (crewman == null) return;
            EnsureCurrentVesselKey();
            Vessels.SetRestLocation(crewman.Id, ToArray(localPosition), ToArray(CrewSpaceMapper.DeckFacing(localRotation).eulerAngles));
        }

        public bool TryGetCrewRestLocation(Crewman crewman, out Vector3 localPosition, out Quaternion localRotation)
        {
            localPosition = Vector3.zero;
            localRotation = Quaternion.identity;
            EnsureCurrentVesselKey();
            if (crewman == null || !Vessels.TryGetRestLocation(crewman.Id, out var position, out var euler))
                return false;
            localPosition = ToVector(position);
            // Flattened on the way out too: spots saved before the facing was kept level hold the hull's heel.
            localRotation = CrewSpaceMapper.DeckFacing(ToRotation(euler));
            return true;
        }

        public void ClearCrewRestLocation(Crewman crewman)
        {
            if (crewman != null)
                Vessels.ClearRestLocation(crewman.Id);
        }

        public void SetCustomWorkstationLocation(string workstationKey, Vector3 localPosition, Quaternion localRotation)
        {
            EnsureCurrentVesselKey();
            Vessels.SetWorkstation(workstationKey, ToArray(localPosition), ToArray(localRotation.eulerAngles));
        }

        public bool TryGetCustomWorkstationLocation(string workstationKey, out Vector3 localPosition, out Quaternion localRotation)
        {
            localPosition = Vector3.zero;
            localRotation = Quaternion.identity;
            EnsureCurrentVesselKey();
            if (!Vessels.TryGetWorkstation(workstationKey, out var position, out var euler))
                return false;
            localPosition = ToVector(position);
            localRotation = ToRotation(euler);
            return true;
        }

        public bool HasCustomWorkstationLocation(string workstationKey)
        {
            return TryGetCustomWorkstationLocation(workstationKey, out _, out _);
        }

        public void ClearCustomWorkstationLocation(string workstationKey)
        {
            EnsureCurrentVesselKey();
            Vessels.ClearWorkstation(workstationKey);
        }

        public void SetLookoutStation(Vector3 localPosition, Quaternion localRotation, bool isCrowsNest, Vector3 approachLocalPosition)
        {
            EnsureCurrentVesselKey();
            Vessels.SetLookoutStation(ToArray(localPosition), ToArray(localRotation.eulerAngles), isCrowsNest, ToArray(approachLocalPosition));
        }

        public bool TryGetLookoutStation(out LookoutStationSaveData station)
        {
            EnsureCurrentVesselKey();
            return Vessels.TryGetLookoutStation(out station);
        }

        public void ClearLookoutStation()
        {
            EnsureCurrentVesselKey();
            Vessels.ClearLookoutStation();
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
            CrewDebugLog.Debug("Favorites", "Created favorite action '" + action.DisplayName + "'");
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
            EnsureCurrentVesselKey();
            return Vessels.IsCargoKept(instanceId);
        }

        public void SetCargoKeepMark(ShipItem item, bool keepMarked)
        {
            if (!TryGetCargoInstanceId(item, out int instanceId))
                return;
            EnsureCurrentVesselKey();
            Vessels.SetCargoKept(instanceId, keepMarked);
        }

        public bool IsBedReserved(Component bed)
        {
            if (!bed) return false;
            EnsureCurrentVesselKey();
            return Vessels.IsBedReserved(BedReservations.GetBedKey(bed));
        }

        public void SetBedReserved(Component bed, bool reserved)
        {
            if (!bed) return;
            EnsureCurrentVesselKey();
            Vessels.SetBedReserved(BedReservations.GetBedKey(bed), reserved);
        }

        /// <summary>The crewman (by id) the bed is kept for; null when it is the Captain's or anyone's.</summary>
        public string BedCrew(Component bed)
        {
            if (!bed) return null;
            EnsureCurrentVesselKey();
            return Vessels.BedCrew(BedReservations.GetBedKey(bed));
        }

        public void SetBedCrew(Component bed, Crewman crewman)
        {
            if (!bed || crewman == null) return;
            EnsureCurrentVesselKey();
            Vessels.SetBedCrew(BedReservations.GetBedKey(bed), crewman.Id);
        }

        public void BeginVesselMapScan(string key)
        {
            SetCurrentVessel(key);
            ApplyPendingCrewActivation();
            simpleSails = new List<SimpleSail>();
            dualSheetSails = new List<DualSheetSail>();
            squareSails = new List<DualSheetSail>();
            allSails = new List<ICommonSailActions>();
            AnchorWinches = new List<GPButtonRopeWinch>();
            RebuildAllSailsGroup();
        }

        /// <summary>The sails and winches just read off the active vessel, between BeginVesselMapScan and FinishVesselMapScan.</summary>
        internal void TakeRig(ShipRig rig)
        {
            AnchorWinches.AddRange(rig.AnchorWinches);
            foreach (var sail in rig.Sails)
            {
                if (sail is SimpleSail simple)
                    addSail(simple);
                else if (sail is DualSheetSail square && square.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
                    addSquareSail(square);
                else if (sail is DualSheetSail dual)
                    addDualSheetSail(dual);
            }
        }

        public void FinishVesselMapScan()
        {
            AddStowedSailsForCurrentVessel();
            RebuildAllSailsGroup();
            if (_fillRestSpotsAfterScan)
            {
                _fillRestSpotsAfterScan = false;
                foreach (var c in Crew)
                    EnsureRestSpotAboard(c);
            }
        }

        private void AddStowedSailsForCurrentVessel()
        {
            EnsureCurrentVesselKey();
            foreach (var data in Vessels.StowedSails)
            {
                if (allSails.Any(s => s.getDefaultIdentifier() == data.sailIdentifier))
                    continue;

                var stowed = new StowedSail(data);
                RestoreFriendlyName(stowed);
                allSails.Add(stowed);
            }
        }

        public bool HasAnyRestLocationOnCurrentVessel() => Vessels.HasAnyRestLocation;

        internal void StoreCurrentSailGroups() => Vessels.StoreGroups(SailGroups);

        public void RemoveFavoriteActionsForGroup(string groupId)
        {
            EnsureCurrentVesselKey();
            Vessels.RemoveFavoritesForGroup(groupId);
        }

        public void SetFavoriteActionKey(FavoriteAction action, KeyCode key)
        {
            if (action == null) return;
            EnsureCurrentVesselKey();
            Vessels.SetFavoriteKey(action, (int)key);
            CrewDebugLog.Debug("Favorites", "Set favorite action key '" + action.DisplayName + "' key=" + key);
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
                CrewDebugLog.Debug("Favorites", "Invoked favorite action '" + action.DisplayName + "'");
                return;
            }

            var group = GetFavoriteActionGroup(action);
            if (group == null)
            {
                CrewDebugLog.Warn("Favorites", "Favorite action group not found id='" + action.groupId + "' name='" + action.groupName + "'");
                return;
            }

            InvokeFavoriteAction(group, action);
            CrewDebugLog.Debug("Favorites", "Invoked favorite action '" + action.DisplayName + "'");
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

        /// <summary>A Breathing Lateens yard pitch or sheet ease (0-1) for the group's lateens in this favorite.</summary>
        public void SetFavoriteActionLateen(FavoriteAction action, SailGroup group, LateenSetTask.Control what, float target)
        {
            var command = GetOrCreateFavoriteActionCommand(action, group);
            if (command == null) return;
            if (what == LateenSetTask.Control.Pitch)
            {
                command.hasPitch = true;
                command.pitch = Mathf.Clamp01(target);
            }
            else
            {
                command.hasEase = true;
                command.ease = Mathf.Clamp01(target);
            }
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

        /// <summary>
        /// What a favorite does to each sail once all its groups' orders are given: for a sail in several groups, the later
        /// group's order replaces the earlier one's on the same ropes.
        /// </summary>
        internal Dictionary<ICommonSailActions, StandingOrderTargets> GetFavoriteOrders(FavoriteAction action)
        {
            var orders = new Dictionary<ICommonSailActions, StandingOrderTargets>();
            if (action == null)
                return orders;
            if (action.IsCustom)
            {
                foreach (var command in action.commands ?? new List<FavoriteActionGroupCommand>())
                    Give(GetFavoriteActionGroup(command.groupId, command.groupName), FavoriteCommandToTargets(command), null);
                return orders;
            }

            var targets = new StandingOrderTargets();
            DualSheetSail.DualSheetSailSubtype? rig = null;
            switch (action.kind)
            {
                case FavoriteActionKind.Halyard: targets.HasHalyard = true; targets.Halyard = action.target; break;
                case FavoriteActionKind.SimpleSheet: targets.HasSimpleSheet = true; targets.SimpleSheet = action.target; break;
                case FavoriteActionKind.Trim: targets.HasTrim = true; break;
                case FavoriteActionKind.DualSheet:
                    targets.HasPortSheet = targets.HasStarboardSheet = true;
                    targets.PortSheet = action.portTarget;
                    targets.StarboardSheet = action.starboardTarget;
                    rig = action.dualSheetSubtype;
                    break;
            }
            Give(GetFavoriteActionGroup(action), targets, rig);
            return orders;

            void Give(SailGroup group, StandingOrderTargets given, DualSheetSail.DualSheetSailSubtype? only)
            {
                if (group == null)
                    return;
                foreach (var sail in group.GetMembers(AllSails))
                {
                    var dual = sail as DualSheetSail;
                    if (only.HasValue && dual?.getSubtype() != only)
                        continue;
                    var own = given.Clone();
                    own.HasSimpleSheet &= sail is SimpleSail;
                    own.HasPortSheet &= dual != null;
                    own.HasStarboardSheet &= dual != null;
                    if (!own.HasAny)
                        continue;
                    if (orders.TryGetValue(sail, out var standing)) Core.RigPicture.Supersede(standing, own);
                    else { orders[sail] = new StandingOrderTargets(); Core.RigPicture.Supersede(orders[sail], own); }
                }
            }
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

            AddWorkRequest(new SailWorkTask(null, commandName,
                AnchorWinches.Select(w => new WinchTarget(w, target)).ToArray()));
        }

        private void InvokeFavoriteActionCommand(SailGroup group, FavoriteActionGroupCommand command)
        {
            // Breathing Lateens: a lateen with a pitch or ease order gets its halyard and sheet in the same task.
            var lateens = new HashSet<ICommonSailActions>();
            if (command.hasPitch || command.hasEase)
            {
                foreach (var lateen in group.GetMembers(AllSails).OfType<SimpleSail>().Where(BreathingLateens.Handles))
                {
                    lateens.Add(lateen);
                    if (!CanQueueLiveSailWork(lateen))
                        continue;
                    AddLateenOrder(lateen, "Lateen Order",
                        command.hasHalyard ? command.halyard : (float?)null,
                        command.hasSimpleSheet ? command.simpleSheet : (float?)null,
                        command.hasPitch ? command.pitch : (float?)null,
                        command.hasEase ? command.ease : (float?)null);
                }
            }

            if (command.hasHalyard)
            {
                foreach (var sail in group.GetMembers(AllSails))
                {
                    if (lateens.Contains(sail) || !CanQueueLiveSailWork(sail) || sail.getHalyardWinch() == null)
                        continue;
                    AddWorkRequest(new SailWorkTask(sail, "Halyard " + FormatFavoriteTarget(command.halyard),
                        new WinchTarget(sail.getHalyardWinch(), command.halyard)));
                }
            }

            if (command.hasSimpleSheet)
            {
                foreach (var sail in group.GetMembers(AllSails).OfType<SimpleSail>())
                {
                    if (lateens.Contains(sail) || !CanQueueLiveSailWork(sail) || sail.getSheetWinch() == null)
                        continue;
                    AddWorkRequest(new SailWorkTask(sail, "Sheet " + FormatFavoriteTarget(command.simpleSheet),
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
                        AddWorkRequest(new SailWorkTask(sail, "Square Sheet " + FormatFavoriteTarget(command.portSheet)
                            + "/" + FormatFavoriteTarget(command.starboardSheet),
                            SquareBrace.Targets(sail, command.portSheet, command.starboardSheet))
                        {
                            RequiresTwoDeckhands = true
                        });
                        continue;
                    }
                    if (command.hasPortSheet && sail.getPortSheetWinch() != null)
                        AddWorkRequest(new SailWorkTask(sail, "Port Sheet " + FormatFavoriteTarget(command.portSheet),
                            new WinchTarget(sail.getPortSheetWinch(), command.portSheet)));
                    if (command.hasStarboardSheet && sail.getStarboardSheetWinch() != null)
                        AddWorkRequest(new SailWorkTask(sail, "Starboard Sheet " + FormatFavoriteTarget(command.starboardSheet),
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
                    AddTrimRequest(new TrimTask(simple));
                else if (sail is DualSheetSail dual)
                {
                    if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Jib)
                        AddJibTrimRequest(new JibTrimTask(dual));
                    else if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
                        AddSquareTrimRequest(new SquareTrimTask(dual));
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
                HasTrim = command.trim,
                HasPitch = command.hasPitch,
                Pitch = Mathf.Clamp01(command.pitch),
                HasEase = command.hasEase,
                Ease = Mathf.Clamp01(command.ease)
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
                        AddWorkRequest(new SailWorkTask(sail, "Halyard " + action.label,
                            new WinchTarget(sail.getHalyardWinch(), action.target)));
                    }
                    break;

                case FavoriteActionKind.SimpleSheet:
                    foreach (var sail in group.GetMembers(AllSails).OfType<SimpleSail>())
                    {
                        if (!CanQueueLiveSailWork(sail) || sail.getSheetWinch() == null)
                            continue;
                        AddWorkRequest(new SailWorkTask(sail, "Sheet " + action.label,
                            new WinchTarget(sail.getSheetWinch(), action.target)));
                    }
                    break;

                case FavoriteActionKind.RelativeSheet:
                    foreach (var sail in group.GetMembers(AllSails).OfType<SimpleSail>())
                    {
                        if (!CanQueueLiveSailWork(sail) || sail.getSheetWinch() == null || sail.getSheetWinch().rope == null)
                            continue;
                        var winch = sail.getSheetWinch();
                        AddWorkRequest(new SailWorkTask(sail, "Sheet " + action.label,
                            WinchTarget.Relative(winch, action.delta)));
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
                            AddWorkRequest(new SailWorkTask(sail, "Square Sheet " + action.label,
                                SquareBrace.Targets(sail, action.portTarget, action.starboardTarget))
                            {
                                RequiresTwoDeckhands = true
                            });
                            continue;
                        }
                        if (sail.getPortSheetWinch() != null)
                            AddWorkRequest(new SailWorkTask(sail, "Port Sheet " + action.label,
                            new WinchTarget(sail.getPortSheetWinch(), action.portTarget)));
                        if (sail.getStarboardSheetWinch() != null)
                            AddWorkRequest(new SailWorkTask(sail, "Starboard Sheet " + action.label,
                            new WinchTarget(sail.getStarboardSheetWinch(), action.starboardTarget)));
                    }
                    break;

                case FavoriteActionKind.Trim:
                    foreach (var sail in group.GetMembers(AllSails))
                    {
                        if (sail is SimpleSail simple)
                            AddTrimRequest(new TrimTask(simple));
                        else if (sail is DualSheetSail dual)
                        {
                            if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Jib)
                                AddJibTrimRequest(new JibTrimTask(dual));
                            else if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
                                AddSquareTrimRequest(new SquareTrimTask(dual));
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
            return Vessels.Current;
        }

        // The standing orders are a core service (step 6: StandingOrderBook over the vessel's save record); these
        // map the windows' groups and sails onto it.
        public void SetStandingOrderHalyard(StandingOrderWindState state, SailGroup group, float target)
        {
            foreach (var sail in GetEditableStandingOrderMembers(group))
            {
                var targets = StandingOrders.GetOrNew(state, sail.getDefaultIdentifier());
                targets.HasHalyard = true;
                targets.Halyard = Mathf.Clamp01(target);
                StandingOrders.Save(state, sail.getDefaultIdentifier(), targets);
            }
        }

        public void SetStandingOrderSimpleSheet(StandingOrderWindState state, SailGroup group, float target)
        {
            foreach (var sail in GetEditableStandingOrderMembers(group).OfType<SimpleSail>())
            {
                var targets = StandingOrders.GetOrNew(state, sail.getDefaultIdentifier());
                targets.HasSimpleSheet = true;
                targets.SimpleSheet = Mathf.Clamp01(target);
                StandingOrders.Save(state, sail.getDefaultIdentifier(), targets);
            }
        }

        public void SetStandingOrderDualSheet(StandingOrderWindState state, SailGroup group,
                                              DualSheetSail.DualSheetSailSubtype subtype,
                                              float portTarget, float starboardTarget)
        {
            foreach (var sail in GetEditableStandingOrderMembers(group).OfType<DualSheetSail>()
                         .Where(s => s.getSubtype() == subtype))
            {
                var targets = StandingOrders.GetOrNew(state, sail.getDefaultIdentifier());
                targets.HasPortSheet = true;
                targets.PortSheet = Mathf.Clamp01(portTarget);
                targets.HasStarboardSheet = true;
                targets.StarboardSheet = Mathf.Clamp01(starboardTarget);
                StandingOrders.Save(state, sail.getDefaultIdentifier(), targets);
            }
        }

        /// <summary>A Breathing Lateens yard pitch or sheet ease (0-1) for the group's lateens in this standing order.</summary>
        public void SetStandingOrderLateen(StandingOrderWindState state, SailGroup group, LateenSetTask.Control what, float target)
        {
            foreach (var sail in GetEditableStandingOrderMembers(group).OfType<SimpleSail>().Where(BreathingLateens.Handles))
            {
                var targets = StandingOrders.GetOrNew(state, sail.getDefaultIdentifier());
                if (what == LateenSetTask.Control.Pitch)
                {
                    targets.HasPitch = true;
                    targets.Pitch = Mathf.Clamp01(target);
                }
                else
                {
                    targets.HasEase = true;
                    targets.Ease = Mathf.Clamp01(target);
                }
                StandingOrders.Save(state, sail.getDefaultIdentifier(), targets);
            }
        }

        /// <summary>
        /// Saves how each of the group's sails is set now as its orders: every setting that can be read, each sail its own.
        /// A sail that isn't there (stowed) keeps the orders it had. Returns how many sails were read.
        /// </summary>
        public int SetStandingOrdersAsNow(StandingOrderWindState state, SailGroup group)
        {
            int read = 0;
            foreach (var sail in GetEditableStandingOrderMembers(group))
            {
                var now = PresentSettings.Read(sail);
                if (!now.HasAny)
                    continue;
                var targets = StandingOrders.GetOrNew(state, sail.getDefaultIdentifier());
                targets.Add(now);
                StandingOrders.Save(state, sail.getDefaultIdentifier(), targets);
                CrewDebugLog.Debug("StandingOrders", "Saved '" + sail.getSailName() + "' as now for "
                    + WindAngleUtils.GetStateLabel(state) + ": " + FormatStandingOrderTargets(now));
                read++;
            }
            return read;
        }

        public void ClearStandingOrdersForGroup(StandingOrderWindState state, SailGroup group)
        {
            foreach (var sail in GetEditableStandingOrderMembers(group))
                StandingOrders.Clear(state, sail.getDefaultIdentifier());
        }

        public bool TryGetStandingOrderTargets(StandingOrderWindState state, ICommonSailActions sail,
                                               out StandingOrderTargets targets)
        {
            targets = null;
            return sail != null && StandingOrders.TryGet(state, sail.getDefaultIdentifier(), out targets);
        }

        public void MirrorPortStandingOrdersToStarboard() =>
            StandingOrders.MirrorPortToStarboard(id => AllSails.FirstOrDefault(s => s.getDefaultIdentifier() == id) is DualSheetSail);

        private IEnumerable<ICommonSailActions> GetEditableStandingOrderMembers(SailGroup group)
        {
            if (group == null)
                return Enumerable.Empty<ICommonSailActions>();

            return group.GetMembers(AllSails);
        }

        private void ClearStandingOrdersForSail(ICommonSailActions sail)
        {
            if (sail != null)
                StandingOrders.ClearSail(sail.getDefaultIdentifier());
        }

        private void InheritStandingOrdersForAddedGroupSail(SailGroup group, ICommonSailActions addedSail) =>
            StandingOrders.Inherit(ToStandingOrderSail(addedSail), group.GetMembers(AllSails).Select(ToStandingOrderSail));

        // Sails with the same sheets take the same orders: one sheet, or two sheets of one rig.
        private static StandingOrderSail ToStandingOrderSail(ICommonSailActions sail)
        {
            string kind = sail is SimpleSail ? "simple"
                : sail is DualSheetSail dual ? "dual:" + dual.getSubtype()
                : null;
            return new StandingOrderSail(sail.getDefaultIdentifier(), kind, sail is DualSheetSail);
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
            _lastNavigator = null;
            simpleSails = new List<SimpleSail>();
            dualSheetSails = new List<DualSheetSail>();
            squareSails = new List<DualSheetSail>();
            allSails = new List<ICommonSailActions>();
            _stewardTuckInSuppressedUntilGameHours = -1f;
            _nextStewardTuckInBedScanRealtime = 0f;
            _rouseAlarm.Reset();
            _rottenAlarm.Reset();
            _rottenRoundDue = false;
            _rousePending = false;
            WakeUpCall.Reset();
            _tuckInOrigin = null;
            crewWinchInstructions = new Dictionary<GPButtonRopeWinch, WinchTarget>();
            AnchorWinches = new List<GPButtonRopeWinch>();
            _lastGlobalTime = -1f;
            LookoutMemory.ResetFade();
            _firstOfficerSchedule.Reset();
            _lastScrutinyDay = -1;
            ResetStandingOrdersRuntimeState();
            _watchClock.Reset();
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

        public PilotTask   ActivePilotTask   => Tasks?.OfType<PilotTask>().FirstOrDefault();
        public LookoutTask ActiveLookoutTask => Tasks?.OfType<LookoutTask>().FirstOrDefault();
        public SkullingTask ActiveSkullingTask => Tasks?.OfType<SkullingTask>().FirstOrDefault();
        // The last navigator chosen, kept on a tie so the post doesn't flip between equals.
        private Crewman _lastNavigator;

        public Crewman Pilot     => ActivePilotTask?.AssignedCrewman;

        /// <summary>Who navigates now: chosen by the roster's rules each time (CrewRoster.ChooseNavigator).</summary>
        public Crewman Navigator => _lastNavigator = Roster.ChooseNavigator(GetCurrentLocalHour(), _lastNavigator);
        public Crewman Lookout   => ActiveLookoutTask?.AssignedCrewman;
        public Crewman Steward   => Crew.FirstOrDefault(c => c.Role == ShipRole.Steward);
        public Crewman FirstOfficer => Crew.FirstOrDefault(c => c.Role == ShipRole.ChiefOfficer);
        public IReadOnlyList<Crewman> FirstOfficers => Crew.Where(c => c.Role == ShipRole.ChiefOfficer).ToList().AsReadOnly();

        // The First Officer can send the Pilot to a Navigator-plotted island only with all three aboard.
        public bool CanSetFirstOfficerDestination =>
            Crew.Any(c => c.Role == ShipRole.ChiefOfficer)
            && Crew.Any(c => c.Role == ShipRole.Navigator)
            && Crew.Any(c => c.Role == ShipRole.Pilot);
        // ... or to the land the lookout on watch is tracking, with no navigator at all (docs/LookoutDestination.md).
        public bool CanSetLookoutDestination =>
            Crew.Any(c => c.Role == ShipRole.ChiefOfficer) && Crew.Any(c => c.Role == ShipRole.Pilot);
        public int FirstOfficerCount => Roster.FirstOfficerCount;
        public bool HasFirstOfficer => Roster.HasFirstOfficer;
        public IReadOnlyList<string> RecentNavigationResults => NavigatorLog.RecentResults;
        public IReadOnlyList<NavigatorShipLogEntrySaveData> NavigatorShipLog
        {
            get
            {
                var vesselData = GetCurrentVesselData();
                return vesselData?.navigatorShipLog ?? new List<NavigatorShipLogEntrySaveData>();
            }
        }

        // Returns the crew member of the given role with the highest stamina ratio.
        // The roster's rules are a core service (step 6: CrewRoster).
        public Crewman FreshestCrewman(ShipRole role) => Roster.Freshest(role);

        private Crewman FreshestContinuousDutyCrewman(ShipRole role) => Roster.Freshest(role, IsCrewEligibleForContinuousDuty);

        public bool IsCrewAvailable(Crewman crewman) => Roster.IsAvailable(crewman);

        public bool IsCrewAssignable(Crewman crewman) => Roster.IsAssignable(crewman);

        // ── Panic / All Hands on Deck ───────────────────────────────────────
        // All hands on deck is one alert on the core's alert board (Crew API step E, docs/CrewApi.md "Alerts"): five
        // minutes of play time (it stops while paused), then the adrenaline crash. Mods raise alerts there too; what
        // each level does to the crew is here, in OnAlertChanged.
        public const string AllHandsAlertId = "vc.allhands";

        /// <summary>The ship's alerts; null before the runtime exists.</summary>
        public AlertBoard Alerts => CrewRuntime.Current?.Core.Alerts;

        /// <summary>Mods' standing-order triggers; null before the runtime exists.</summary>
        internal StandingOrderTriggers ModTriggers => CrewRuntime.Current?.Core.Triggers;

        /// <summary>Operations, mods' and VC's own (kedging); null before the runtime exists.</summary>
        public OperationRunner Operations => CrewRuntime.Current?.Core.Operations;

        public SailwindVirtualCrew.Api.AlertLevel AlertLevel => Alerts?.Level ?? SailwindVirtualCrew.Api.AlertLevel.None;

        /// <summary>All hands on deck: everyone up, stats raised (any AllHands alert, the player's or a mod's).</summary>
        public bool IsPanicActive => AlertLevel >= SailwindVirtualCrew.Api.AlertLevel.AllHands;

        /// <summary>A battle-stations alert is up: low work stops, nobody goes to bed or ashore.</summary>
        public bool IsAtBattleStations =>
            Alerts != null && Alerts.Active.Any(a => a.Level == SailwindVirtualCrew.Api.AlertLevel.BattleStations);

        /// <summary>Panic or battle stations: the crew stay up and aboard.</summary>
        public bool IsAlerted => IsPanicActive || IsAtBattleStations;

        public float PanicRemainingSeconds => (float)(Alerts?.RemainingAt(SailwindVirtualCrew.Api.AlertLevel.AllHands) ?? 0);

        // Panic's stat, energy and speed boosts don't reach crew in an adrenaline crash.
        public bool IsPanicBoosted(Crewman crewman) =>
            IsPanicActive && crewman != null && !crewman.AdrenalineCrash;

        // Deckhand work orders normally go to deckhands only; during a panic every crewman is a candidate for the
        // emergency work: sails and trim, the anchor, bailing and pumping, lanterns, stowing and restoring sails,
        // mooring and heaving in, sculling, and the man-overboard rescue line.
        internal bool IsDeckhandCapable(Crewman crewman) =>
            crewman != null && (crewman.Role == ShipRole.Deckhand || IsPanicActive && !Dockhands.Is(crewman));

        // Deckhand work a panic doesn't hand to the rest of the crew (loading and selling cargo, swabbing).
        internal static bool IsDeckhand(Crewman crewman) =>
            crewman != null && crewman.Role == ShipRole.Deckhand;

        public void ActivatePanic()
        {
            if (IsPanicActive || Alerts == null)
                return;
            Alerts.Raise(AllHandsAlertId, SailwindVirtualCrew.Api.AlertLevel.AllHands, "All hands on deck", "vc", PanicClock.DurationSeconds);
        }

        // Set while a save restores the panic: the alert comes back without the crew reacting again.
        private bool _quietAlerts;

        /// <summary>What a change of alert level does to the crew. Called by the alert board on every change.</summary>
        internal void OnAlertChanged(SailwindVirtualCrew.Api.AlertLevel before, SailwindVirtualCrew.Api.AlertLevel after, AlertChanged change)
        {
            ApplyBattleRules();
            if (_quietAlerts)
                return;

            const SailwindVirtualCrew.Api.AlertLevel allHands = SailwindVirtualCrew.Api.AlertLevel.AllHands;
            if (after >= allHands && before < allHands)
            {
                foreach (var sleep in SleepTasks.ToList())
                    CancelSleepRequest(sleep, "all hands on deck");
                foreach (var crewman in Crew)
                {
                    crewman.SetShiftSleepPending(false);
                    if (!crewman.AdrenalineCrash)
                        crewman.SetStaminaToMax();
                }

                // The first officer (or whoever can) calls it (react.panic); the banner only if nobody is heard to.
                CrewAnnounce.UnlessSpoken("react.panic", change?.AlertId == AllHandsAlertId || string.IsNullOrEmpty(change?.Reason)
                    ? "All hands on deck!" : "All hands on deck! " + change.Reason);
                CrewNavigationCoordinator.Instance.ForceRingLookoutBell();
            }
            else if (before >= allHands && after < allHands)
            {
                foreach (var crewman in Crew)
                {
                    crewman.SetStaminaToZero();
                    crewman.AdrenalineCrash = true;
                }

                // Each crewman says so as they crash (status.crash); the banner only if nobody is heard to.
                CrewAnnounce.UnlessSpoken("status.crash", "The crew's adrenaline wears off.", 4f);
            }

            if (change != null && change.How == "raised" && change.To < (int)allHands
                && change.To >= (int)SailwindVirtualCrew.Api.AlertLevel.BattleStations && IsAtBattleStations)
                BeatToQuarters(change.Reason);
        }

        // Battle stations: the off watch is woken (the player's own bed orders stand) and work below mooring stops.
        private void BeatToQuarters(string reason)
        {
            foreach (var sleep in SleepTasks.Where(s => !s.OrderedByPlayer).ToList())
                CancelSleepRequest(sleep, "battle stations");
            foreach (var crewman in Crew)
                crewman.SetShiftSleepPending(false);
            if (Tasks != null)
                foreach (var task in Tasks.Tasks.Where(t => t.Status != CrewTaskStatus.Finished && t.Status != CrewTaskStatus.Open
                                                            && t.Preemptible && !t.IsRest && !(t is SleepTask)
                                                            && Tasks.PriorityOf(t) < SailwindVirtualCrew.Api.CrewPriorities.Mooring).ToList())
                    Tasks.Cancel(task, "battle stations");

            CrewAnnounce.UnlessSpoken("react.battle", string.IsNullOrEmpty(reason) ? "Battle stations!" : "Battle stations! " + reason);
            CrewNavigationCoordinator.Instance.ForceRingLookoutBell();
        }

        /// <summary>The board's floor and the raising mods' bonus follow the battle-stations alerts up now.</summary>
        private void ApplyBattleRules()
        {
            var board = Tasks;
            if (board == null)
                return;
            var battle = Alerts?.Active.Where(a => a.Level == SailwindVirtualCrew.Api.AlertLevel.BattleStations).ToList();
            if (battle == null || battle.Count == 0)
            {
                board.StartFloor = int.MinValue;
                board.PriorityBonus = null;
                return;
            }
            board.StartFloor = SailwindVirtualCrew.Api.CrewPriorities.Mooring;
            var mods = new HashSet<string>(battle.Select(a => a.RaisedBy));
            board.PriorityBonus = t => t.Issuer.Kind == CommandSourceKind.Mod && t.Issuer.Detail != null && mods.Contains(t.Issuer.Detail)
                ? BattleModBonus : 0;
        }

        /// <summary>Added to the tasks of a mod with a battle-stations alert up.</summary>
        public const int BattleModBonus = 5;

        // A night at an inn leaves the whole crew fully rested, clearing any adrenaline crash. Crew still
        // asleep finish their SleepTask on the next tick.
        public void RestAllCrewAtInn()
        {
            foreach (var crewman in Crew)
                crewman.SetStaminaToMax();
        }

        // Alerts whose time is up end here (the crash, if it was all hands, in OnAlertChanged), and so do control holds.
        private void TickPanic()
        {
            Alerts?.Tick();
            CrewRuntime.Current?.Core.Controls.Tick();
        }

        /// <summary>
        /// From a save (or a scenario): all hands on deck with this much time left, or none. Quiet: the crew don't
        /// react again to a panic they were already in, and clearing it this way brings no crash.
        /// </summary>
        public void RestorePanic(float remainingSeconds)
        {
            var alerts = Alerts;
            if (alerts == null)
                return;
            bool wasOn = alerts.IsUp(AllHandsAlertId);
            _quietAlerts = !wasOn || remainingSeconds <= 0f;
            try
            {
                if (remainingSeconds > 0f)
                    alerts.Raise(AllHandsAlertId, SailwindVirtualCrew.Api.AlertLevel.AllHands, "All hands on deck", "vc", remainingSeconds);
                else
                    alerts.Clear(AllHandsAlertId, "restored");
            }
            finally
            {
                _quietAlerts = false;
            }
        }

        internal Crewman BestAvailableQuartermaster() =>
            Crew.Where(c => c.Role == ShipRole.Quartermaster && IsCrewAvailable(c))
                .OrderByDescending(c => c.Charisma)
                .FirstOrDefault();

        public int GetFirstOfficerStatModifier(Crewman target) => Roster.FirstOfficerStatModifier(target);

        /// <summary>
        /// Posts <paramref name="crewman"/> at the helm. If another pilot is already on duty this is a handover, as at
        /// a watch change: the new pilot keeps the standing order and the autopilot stays engaged or disengaged.
        /// </summary>
        public void StartPilot(Crewman crewman)
        {
            StartPilot(crewman, shiftHandoff: true);
        }

        private void StartPilot(Crewman crewman, bool shiftHandoff)
        {
            if (crewman == null || crewman.Role != ShipRole.Pilot || !IsCrewAssignable(crewman) || Tasks == null) return;
            var previousTask = ActivePilotTask;
            StopPilot();
            var task = Tasks.Submit(new PilotTask(crewman));
            if (!Tasks.AssignNow(task, crewman))
            {
                Tasks.Cancel(task, crewman.Name + " is busy");
                return;
            }
            if (shiftHandoff && previousTask != null)
                _pilotShiftHandoffTask = task;
        }

        public void StopPilot()
        {
            var task = ActivePilotTask;
            if (task == null)
                return;
            Tasks.Cancel(task, "stood down"); // PostChanged comes from the task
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
                bool hadRowers = ActiveSkullingTask != null;
                StopOrDismissSkulling();
                // Holding says nothing here: the window's status lines say it, and for as long as it lasts.
                reason = !hadRowers ? "Nobody is at the oars." : ActiveSkullingTask == null ? "Rowers dismissed." : "";
                return true;
            }

            var active = ActiveSkullingTask;
            if (active != null)
            {
                active.ChangeCommand(command);
                reason = "Skulling " + SkullingTask.GetCommandLabel(command) + ".";
                return true;
            }

            if (Tasks == null)
            {
                reason = "No task board.";
                return false;
            }

            if (!SkullingTask.TryCreate(command, Crew, out var task, out reason))
                return false;

            Tasks.Submit(task);
            if (!Tasks.AssignNow(task, task.Crew.Cast<ICrewMember>()))
            {
                Tasks.Cancel(task, "the rowers are busy");
                reason = "No awake idle deckhands available.";
                return false;
            }
            return true;
        }

        public void StopOrDismissSkulling()
        {
            var active = ActiveSkullingTask;
            if (active == null)
                return;

            if (active.IsWaiting)
            {
                DismissSkulling();
                return;
            }
            active.Wait();
            SayAtTheOars(active, "bark.skull.hold");
        }

        /// <summary>The player sends the rowers back to other work, whether they are rowing or holding.</summary>
        public void DismissSkulling()
        {
            var active = ActiveSkullingTask;
            if (active == null)
                return;

            CancelSkullingRequest();
            SayAtTheOars(active, "bark.skull.dismiss");
        }

        private static void SayAtTheOars(SkullingTask task, string key)
        {
            var speaker = task.Crew.FirstOrDefault();
            if (speaker != null)
                ChatterSystem.TrySay(speaker, key, new LineContext(), 1.0, null, 0);
        }

        public void CancelSkullingRequest()
        {
            CancelBoardTasks<SkullingTask>("dismissed");
        }

        public void StartLookout(Crewman crewman)
        {
            StartLookout(crewman, false);
        }

        private void StartLookout(Crewman crewman, bool suppressFirstLandBell)
        {
            if (crewman == null || crewman.Role != ShipRole.Lookout || !IsCrewAssignable(crewman) || Tasks == null) return;
            StopLookout();
            ScanLookoutSpyglass();
            var task = Tasks.Submit(new LookoutTask(crewman, suppressFirstLandBell));
            if (!Tasks.AssignNow(task, crewman))
                Tasks.Cancel(task, crewman.Name + " is busy");
        }

        public void StopLookout()
        {
            var task = ActiveLookoutTask;
            if (task == null)
                return;
            Tasks.Cancel(task, "stood down"); // PostChanged comes from the task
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

        /// <summary>
        ///  Deprecated for now, since we have developer commands to add randomized crew
        /// </summary>
        private void InitializeDefaultCrew()
        {
            Roster.Add(new Crewman("Silas",    ShipRole.Pilot,     rng));
            Roster.Add(new Crewman("Edmund",   ShipRole.Navigator, rng));
            Roster.Add(new Crewman("Barnabas", ShipRole.Deckhand,  rng));
            Roster.Add(new Crewman("Gideon",   ShipRole.Deckhand,  rng));
            Roster.Add(new Crewman("Margit",   ShipRole.Deckhand,  rng));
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
            if (port == null || GamePorts.IsTestPort(port))
                return;

            CurrentPort = port;
            CurrentPortDude = portDude != null ? portDude : port.GetDude();
            AvailableAtPort = PortPools.PoolAt(port.GetPortName(), port.hubPort);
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

            int refillLimit = MaintenanceRules.WaterBarrelsPerRefill(quartermaster.Charisma);
            if (refillLimit <= 0)
                return;

            int refilled = RefillWaterBarrels(refillLimit);
            if (refilled <= 0)
                return;

            QuartermasterWaterRefills.Start(portName, MaintenanceRules.WaterRefillCooldownDays);

            CrewAnnounce.Yell(quartermaster, "bark.qm.water_refill", new Core.LineContext().Set("count", refilled),
                $"{quartermaster.Name} refilled {refilled} water barrel{(refilled == 1 ? "" : "s")}.");
        }

        private bool CanQuartermasterRefillWaterAtPort(string portName) => QuartermasterWaterRefills.IsReady(portName);

        // How far past an oasis island's terrain an anchor may bite and still count as anchored at it.
        private const float OasisAnchorMarginMeters = 250f;

        /// <summary>
        /// The active vessel's anchor just set: off a Terra Incognita oasis, an available quartermaster fills every
        /// water barrel aboard from the spring. No cooldown and no limit, unlike a port's water seller.
        /// </summary>
        public void TryQuartermasterRefillWaterAtOasis(Anchor anchor)
        {
            if (anchor == null || GameState.currentlyLoading || GameState.justStarted || !GameState.playing)
                return;

            var context = CrewBoatContextResolver.Resolve();
            if (context == null)
                return;
            var ropes = context.TopBoat.GetComponent<BoatMooringRopes>()
                ?? context.WorldBoat.GetComponentInParent<BoatMooringRopes>();
            if (ropes == null || ropes.anchor != anchor)
                return;

            var oasis = OasisNear(anchor.transform.position);
            if (oasis == null)
                return;

            var quartermaster = BestAvailableQuartermaster();
            if (quartermaster == null)
                return;

            int refilled = RefillWaterBarrels(int.MaxValue);
            CrewDebugLog.Info("Water", "Anchored off " + oasis.gameObject.name + ": " + quartermaster.Name
                + " refilled " + refilled + " water barrel(s).");
            if (refilled <= 0)
                return;

            CrewAnnounce.Yell(quartermaster, "bark.qm.water_refill", new Core.LineContext().Set("count", refilled),
                $"{quartermaster.Name} refilled {refilled} water barrel{(refilled == 1 ? "" : "s")} at the oasis.");
        }

        /// <summary>The Terra Incognita oasis island whose terrain (plus a margin) lies under a point, or null.</summary>
        private static IslandHorizon OasisNear(Vector3 world)
        {
            var tracker = IslandDistanceTracker.instance;
            var islands = tracker != null && tracker.islands != null
                ? tracker.islands.Where(i => i != null)
                : GameObject.FindObjectsOfType<IslandHorizon>();
            foreach (var island in islands)
            {
                if (!IsOasis(island.gameObject.name))
                    continue;
                Bounds bounds;
                if (!TryIslandFootprint(island, out bounds))
                    continue;
                if (world.x >= bounds.min.x - OasisAnchorMarginMeters && world.x <= bounds.max.x + OasisAnchorMarginMeters
                    && world.z >= bounds.min.z - OasisAnchorMarginMeters && world.z <= bounds.max.z + OasisAnchorMarginMeters)
                    return island;
            }
            return null;
        }

        // "terra incognita OasisCrater (route) #27": Terra Incognita's oasis islands (fresh water at the crater).
        internal static bool IsOasis(string gameObjectName)
        {
            string type = IslandNames.TerraIncognitaType(gameObjectName);
            return type != null && type.StartsWith("Oasis", StringComparison.OrdinalIgnoreCase);
        }

        // Horizontal extent from the island's terrain collider, else all its colliders. Far islands are sunk, so only
        // x and z are used.
        private static bool TryIslandFootprint(IslandHorizon island, out Bounds bounds)
        {
            bounds = default(Bounds);
            var cols = island.GetComponentsInChildren<Collider>(true);
            var terrain = cols.FirstOrDefault(c => c.CompareTag("Terrain"));
            if (terrain != null)
            {
                bounds = terrain.bounds;
                return true;
            }
            if (cols.Length == 0)
                return false;
            bounds = cols[0].bounds;
            foreach (var c in cols)
                bounds.Encapsulate(c.bounds);
            return true;
        }

        private int RefillWaterBarrels(int limit)
        {
            int refilled = 0;
            foreach (var barrel in OwnedItems.Of<ShipItemBottle>()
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

            // A barrel made for a drink stays that drink's, emptied or not.
            if (!BarrelKinds.Takes(bottle, Mathf.RoundToInt(WaterLiquidIndex)))
                return false;

            var good = bottle.GetComponent<Good>();
            if (good != null && good.GetMissionIndex() > -1)
                return false;

            return IsItemOnActiveVessel(bottle);
        }

        internal static bool IsItemOnActiveVessel(ShipItem item)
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



        // A recruit's role is drawn from the role registry by its hire weights and hire filters (step 7; mods'
        // roles through the Crew API). A mod's role is ShipRole.Other with the role's own id.
        private Crewman GenerateRandomCrewman(string port, bool hub)
        {
            string roleId = null;
            var crewman = Roster.NewRecruit(next =>
            {
                roleId = BuiltInRoles.Current.PickForHire(new SailwindVirtualCrew.Api.PortInfo(port, hub), next).Id;
                return BuiltInRoles.ToShipRole(roleId);
            });
            crewman.SetRoleId(roleId);
            return crewman;
        }

        /// <summary>A recruit of a role chosen beforehand, another mod's included.</summary>
        internal Crewman NewRecruitOf(string roleId)
        {
            var crewman = Roster.NewRecruit(BuiltInRoles.ToShipRole(roleId));
            crewman.SetRoleId(roleId);
            return crewman;
        }

        public Crewman CreateRandomCrewman(ShipRole role) => Roster.NewRecruit(role);

        public IReadOnlyList<LegendaryCrewDefinition> LegendaryCrewDefinitions => LegendaryCrewCatalog.All;

        public bool IsLegendaryCrew(Crewman c)
        {
            return c != null && LegendaryCrewCatalog.IsLegendaryId(c.Id);
        }

        public bool IsLegendaryCrewOnShip(string id)
        {
            return Roster.All.Any(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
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

            if (!Roster.CanJoin(definition.Role, out reason))
                return false;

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

            PortPools.Remove(definition.Id);
            Roster.Add(LegendaryCrewCatalog.Create(definition));
            if (CurrentPort != null && PortCrewPools.TryGetValue(CurrentPort.GetPortName(), out var current))
                AvailableAtPort = current;
            return true;
        }

        /// <param name="vesselKey">The ship they are to work on (docs/Flotilla.md, Hiring); null: with the Captain.</param>
        public bool CanHireCrew(Crewman c, out string reason, string vesselKey = null)
        {
            reason = null;
            if (!ValidateCurrentPortDudeForHiring(out reason))
                return false;

            if (c == null)
            {
                reason = "No crew selected.";
                return false;
            }

            return CanWorkOn(c, vesselKey, out reason);
        }

        // Room on the ship for their role, and the ship near enough for them to join her.
        private bool CanWorkOn(Crewman c, string vesselKey, out string reason)
        {
            if (!Roster.CanJoin(c.Role, vesselKey, out reason))
                return false;
            if (vesselKey != null && !FlotillaShips.InReach(vesselKey))
                reason = Vessels.DisplayName(vesselKey) + " is too far away.";
            return reason == null;
        }

        /// <summary>
        /// Posts a crewman to one of the Captain's ships, or back with the Captain (null). Both the ship they leave and the
        /// one they join have to be in reach.
        /// </summary>
        public bool PostCrew(Crewman c, string vesselKey, out string reason)
        {
            reason = null;
            if (c == null || !Roster.All.Contains(c))
                reason = "Not in the crew.";
            if (reason != null)
                return false;
            string from = Vessels.PostedVessel(c.Id);
            if (from == vesselKey)
                return true;
            // One who is with the flagship already takes no new place there.
            bool staysWithFlagship = Roster.IsWithFlagship(c) && (vesselKey == null || vesselKey == CurrentVesselKey);
            if (!staysWithFlagship && !CanWorkOn(c, vesselKey, out reason))
                return false;
            // A ship that is no longer the Captain's holds nobody back.
            if (from != null && FlotillaShips.Find(from) && !FlotillaShips.InReach(from))
            {
                reason = Vessels.DisplayName(from) + " is too far away.";
                return false;
            }
            bool wasAboard = Roster.IsAboard(c);
            Vessels.PostCrew(c.Id, vesselKey);
            CrewDebugLog.Debug("ShipManagement", c.Name + (vesselKey == null ? " is with the Captain" : " is posted to " + Vessels.DisplayName(vesselKey)));
            ApplyCrewActivation("posted to another vessel");
            if (!wasAboard && Roster.IsAboard(c))
            {
                EnsureRestSpotAboard(c);
                CrewNavigationCoordinator.Instance?.OnRestLocationChanged(c);
            }
            return true;
        }

        public void HireCrew(Crewman c, string vesselKey = null)
        {
            if (!CanHireCrew(c, out _, vesselKey)) return;
            AvailableAtPort.Remove(c);
            Vessels.PostCrew(c.Id, vesselKey);
            Roster.Add(c);
            BringAboard(c);
            CrewRuntime.Publish(new Core.CrewHired { CrewId = c.Id, Name = c.Name, Role = c.RoleId });
        }

        public void FireCrew(Crewman c)
        {
            // Fired on shore leave they walk to the trader from where they are in town, so that is read before their leave ends.
            Vector3 firedPosition = Vector3.zero;
            Quaternion firedRotation = Quaternion.identity;
            bool firedAshore = ShoreLeave.IsAshore(c) && CrewNavigationCoordinator.Instance != null
                && CrewNavigationCoordinator.Instance.TryGetCrewWorldPose(c, out firedPosition, out firedRotation);
            ShoreLeave.LeftCrew(c, "crewman fired");
            // Every task they are on (work, sleep, a post) is abandoned, each with its own cleanup.
            Tasks?.ReleaseMember(c, "crewman fired");
            bool wasFirstOfficer = c != null && c.Role == ShipRole.ChiefOfficer;
            if (_lastNavigator == c) _lastNavigator = null;
            c.CurrentTask = null;
            // Fired at a port (beside its trader, or moored or ashore near one), they wait there for hire again
            // and walk from where they stood aboard to a spot by the trader (PortRecruits).
            bool hadPose = firedAshore || Crew.Contains(c) && CrewNavigationCoordinator.Instance != null
                && CrewNavigationCoordinator.Instance.TryGetCrewWorldPose(c, out firedPosition, out firedRotation);
            RemoveFromRoster(c);
            string firedAt = PortRecruits.FiringPortName() ?? PortRecruits.NearbyPortName();
            string waitsAt = PortPools.Return(c, firedAt);
            if (waitsAt != null && CurrentPort != null && LegendaryCrewCatalog.IsPortMatch(CurrentPort.GetPortName(), waitsAt))
                AvailableAtPort = PortCrewPools[waitsAt];
            if (waitsAt != null)
            {
                PortRecruits.OnFired(c, waitsAt, hadPose, firedPosition, firedRotation, firedAshore);
                CrewReactions.Farewell(c);
            }

            if (wasFirstOfficer && !HasFirstOfficer)
                ResetAllCrewShiftsToAdHoc();
            CrewRuntime.Publish(new Core.CrewFired { CrewId = c.Id, Name = c.Name, Role = c.RoleId });
        }

        /// <summary>
        /// In-world hiring: a crewman waiting by the trader of <paramref name="portName"/> can be hired in person
        /// when they are still waiting there and the roster has room for their role.
        /// </summary>
        public bool CanHireRecruitInPerson(Crewman c, string portName, out string reason, string vesselKey = null)
        {
            reason = null;
            if (c == null)
            {
                reason = "No crew selected.";
                return false;
            }

            if (string.IsNullOrEmpty(portName) || !PortCrewPools.TryGetValue(portName, out var pool) || !pool.Contains(c))
            {
                reason = c.Name + " is not waiting for hire here.";
                return false;
            }

            return CanWorkOn(c, vesselKey, out reason);
        }

        public void HireRecruitInPerson(Crewman c, string portName, string vesselKey = null)
        {
            if (!CanHireRecruitInPerson(c, portName, out _, vesselKey)) return;
            // When this is the current port, AvailableAtPort is this same list.
            PortCrewPools[portName].Remove(c);
            Vessels.PostCrew(c.Id, vesselKey);
            Roster.Add(c);
            BringAboard(c);
            CrewRuntime.Publish(new Core.CrewHired { CrewId = c.Id, Name = c.Name, Role = c.RoleId });
        }

        // Rest spots a new hire picks keep at least this far from everyone else's.
        private const float NewHireRestSpacing = 1.2f;

        /// <summary>Hired some other way than at a port's trader (Api.CrewHiring): onto the roster and aboard.</summary>
        internal void TakeOn(Crewman c)
        {
            Roster.Add(c);
            BringAboard(c);
            CrewRuntime.Publish(new Core.CrewHired { CrewId = c.Id, Name = c.Name, Role = c.RoleId });
        }

        /// <summary>
        /// For testing (Developer Tools): leaves everyone who is with the Captain off the vessel, then makes up the fewest crew
        /// she needs to sail on her own (<see cref="Core.FlotillaCrewRules.Needs"/>, by day) and posts them to her. Those posted
        /// to her already count. Returns how many were made up, and how many were left off.
        /// </summary>
        internal int MakeUpMinimumCrew(string vesselKey, out int leftOff)
        {
            const int Stat = 3;
            leftOff = 0;
            foreach (var c in Roster.All.Where(c => Vessels.PostedVessel(c.Id) == null && Vessels.IsCrewActive(vesselKey, c.Id)).ToList())
            {
                SetCrewActiveOnVessel(c, vesselKey, false);
                leftOff++;
            }
            int made = 0;
            foreach (var need in Core.FlotillaCrewRules.Missing(FlotillaShips.SizeOf(vesselKey), FlotillaShips.PostedTo(vesselKey).Select(c => c.Role)))
                for (int i = 0; i < need.Value; i++)
                {
                    // Only the name and the looks are drawn; a name nobody has yet, if there is one.
                    var drawn = CreateRandomCrewman(need.Key);
                    for (int tries = 0; tries < 50 && Roster.All.Any(c => c.Name == drawn.Name); tries++)
                        drawn = CreateRandomCrewman(need.Key);
                    var crewman = new Crewman(drawn.Name, need.Key, Stat, Stat, Stat, Stat, Stat, Stat, Stat, Stat, Stat, Stat, Stat, Stat,
                        modelIndex: drawn.ModelIndex);
                    Vessels.PostCrew(crewman.Id, vesselKey); // first, so that she has them aboard as they join
                    TakeOn(crewman);
                    made++;
                }
            return made;
        }

        /// <summary>
        /// Crew another mod put straight into <see cref="Crew"/> (Economy Overhaul's trade office) are hired like any other:
        /// on the roster, so they are paid and saved, with a place to rest.
        /// </summary>
        internal void AdoptCrewAddedDirectly()
        {
            foreach (var c in Roster.TakeAdopted())
            {
                CrewDebugLog.Info("Crew", c.Name + " (" + c.RoleId + ") was hired by another mod.");
                BringAboard(c);
                CrewRuntime.Publish(new Core.CrewHired { CrewId = c.Id, Name = c.Name, Role = c.RoleId });
            }
        }

        /// <summary>
        /// A new hire picks somewhere on deck to rest (the player can move it later), then walks from where they
        /// stood by the trader to the boat and comes aboard (<see cref="BoardTask"/>). With no body ashore, or no way
        /// between the boat and the shore, they simply appear at their rest spot. While her crew are on shore leave they
        /// join it instead (<see cref="ShoreLeave.TryJoin"/>).
        /// </summary>
        private void BringAboard(Crewman c)
        {
            // Hired while the active vessel leaves them off (Ship Management): they join the roster but not this deck.
            if (!Roster.IsAboard(c))
                return;
            EnsureRestSpotAboard(c);

            if (Tasks == null)
                return;
            bool ashore = PortRecruits.TakeHiredBody(c, out var startWorld, out var startRotation);
            if (ShoreLeave.TryJoin(c, ashore ? new Pose(startWorld, startRotation) : (Pose?)null) || !ashore)
                return;
            var task = Tasks.Submit(new BoardTask(c, startWorld, startRotation), Core.CommandSource.System("hiring"));
            if (!Tasks.AssignNow(task, c))
                Tasks.Cancel(task, c.Name + " is busy");
        }

        /// <summary>
        /// Gives a crewman aboard a rest spot on the active vessel when they have none there (a new hire, or crew on a
        /// vessel they have not served on), so they have a body and somewhere to stand. Needs the deck mapped.
        /// </summary>
        private void EnsureRestSpotAboard(Crewman c)
        {
            var navigation = CrewNavigationCoordinator.Instance;
            if (c == null || navigation == null || TryGetCrewRestLocation(c, out _, out _))
                return;
            if (navigation.TryPickRandomRestSpot(c, rng, NewHireRestSpacing, out var restLocal, out var restRotation))
            {
                SetCrewRestLocation(c, restLocal, restRotation);
                CrewDebugLog.Debug("Recruits", c.Name + " will rest at " + restLocal + " aboard");
            }
            else
                CrewDebugLog.Warn("Recruits", "No rest spot aboard for " + c.Name);
        }

        // ── Ship Management: who serves on which vessel ─────────────────────

        // Set when the active vessel changes, so crew new to it get rest spots once the scan has mapped its deck.
        private bool _fillRestSpotsAfterScan;
        // Set when the active vessel changes; ApplyPendingCrewActivation acts on it.
        private bool _crewActivationPending;

        private void ApplyPendingCrewActivation()
        {
            if (!_crewActivationPending)
                return;
            _crewActivationPending = false;
            ApplyCrewActivation("vessel changed");
        }

        /// <summary>Joins the roster directly (developer tools and the harness; hiring goes through HireCrew).</summary>
        public void AddToRoster(Crewman c) => Roster.Add(c);

        /// <summary>Leaves the roster: tasks released, and no vessel keeps a note of them.</summary>
        public void RemoveFromRoster(Crewman c)
        {
            if (c == null)
                return;
            StandDown(c, "left the crew");
            Roster.Remove(c);
            Vessels.ForgetCrew(c.Id);
        }

        /// <summary>Whether the crewman serves on the vessel when it is active (Ship Management; on unless left off).</summary>
        public bool IsCrewActiveOnVessel(Crewman c, string vesselKey) => c != null && Vessels.IsCrewActive(vesselKey, c.Id);

        /// <summary>
        /// Puts a crewman on, or leaves them off, a vessel. On the active vessel it takes effect at once: one left off
        /// drops what they were doing and vanishes; one put on appears at their rest spot.
        /// </summary>
        public void SetCrewActiveOnVessel(Crewman c, string vesselKey, bool active)
        {
            if (c == null || string.IsNullOrEmpty(vesselKey) || !Vessels.SetCrewActive(vesselKey, c.Id, active))
                return;
            CrewDebugLog.Debug("ShipManagement", c.Name + (active ? " serves on " : " is left off ") + Vessels.DisplayName(vesselKey));
            if (vesselKey != CurrentVesselKey)
                return;
            ApplyCrewActivation(active ? null : "left off the vessel");
            if (active && Roster.IsAboard(c))
            {
                EnsureRestSpotAboard(c);
                CrewNavigationCoordinator.Instance?.OnRestLocationChanged(c);
            }
        }

        /// <summary>
        /// Rebuilds who is aboard from the active vessel's record. Crew leaving drop every task and post; nothing else
        /// about them changes while they are off (they are frozen until a vessel they serve on is active).
        /// </summary>
        private void ApplyCrewActivation(string reason)
        {
            string key = CurrentVesselKey;
            var left = Roster.SetAboardFilter(c => Vessels.IsCrewActive(key, c.Id));
            foreach (var c in left)
                StandDown(c, reason ?? "left off the vessel");
        }

        // A crewman leaves the active vessel (or the crew): every task they are on (work, sleep, a post) is
        // abandoned with its own cleanup, as when fired.
        private void StandDown(Crewman c, string reason)
        {
            ShoreLeave.LeftCrew(c, reason);
            Tasks?.ReleaseMember(c, reason);
            if (_lastNavigator == c) _lastNavigator = null;
            c.CurrentTask = null;
        }

        public void RestoreShipCrew(List<CrewmanSaveData> saved)
        {
            _lastGlobalTime = -1f;
            _watchClock.Reset();
            Roster.Clear();
            if (saved == null || saved.Count == 0) { return; }
            foreach (var d in saved)
                Roster.Add(FromSaveData(d));
            Vessels.PruneInactiveCrew(new HashSet<string>(Roster.All.Select(c => c.Id)));
            ApplyCrewActivation("save loaded");
            EnsureFirstOfficerShiftAuthority();
        }

        public void RestorePortPools(Dictionary<string, List<CrewmanSaveData>> saved) =>
            // A pool saved at the game's test port (before it was skipped) is dropped: nobody waits there.
            PortPools.Restore(saved?.Where(kv => !GamePorts.IsTestPortName(kv.Key))
                    .ToDictionary(kv => kv.Key, kv => kv.Value?.Select(FromSaveData).ToList()),
                PortPools.LastRefreshDay);

        public void RestorePortCrewRefreshDay(int day) => PortPools.RestoreLastRefreshDay(day);

        public void SetCrewShift(Crewman crewman, CrewShift shift) => Roster.SetShift(crewman, shift);

        public bool CanSetCrewShift(CrewShift shift) => Roster.CanSetShift(shift);

        // After each auto-trim round the First Officer keeps the heel limit, when one is set, for
        // Plugin.AutoTrimWatchSeconds of real, normal-speed play. Auto-trim itself stays on until the Captain turns it off.
        private readonly Core.HeelWatch _heelWatch = new Core.HeelWatch();
        private float _heelWatchLastRealTime;

        /// <summary>Real seconds left of the First Officer's heel watch; null when none is open or it has no limit.</summary>
        public float? FirstOfficerHeelWatchSecondsLeft =>
            FirstOfficerAutoTrimEnabled && Settings.FirstOfficer.MaxHeelEnabled ? _heelWatch.SecondsLeft : null;

        private static float AutoTrimWatchSeconds =>
            AutoTrimLimitsOff ? 0f : Plugin.AutoTrimWatchSeconds != null ? Plugin.AutoTrimWatchSeconds.Value : 150f;

        /// <summary>
        /// Validation only (SailPlanDiagnostics): auto-trim runs with no time window and no per-invocation reach, so a
        /// long scenario can test the heel limit's own planning.
        /// </summary>
        internal static bool AutoTrimLimitsOff;

        public void SetFirstOfficerAutoTrimEnabled(bool enabled)
        {
            if (enabled && !Settings.FirstOfficer.AutoTrimEnabled)
            {
                BeginAutoTrim();
                RoleWatch.OnAutoTrimStart();
            }
            Settings.FirstOfficer.AutoTrimEnabled = enabled;
            if (!enabled)
            {
                _heelWatch.Close();
                _firstOfficerSchedule.RestartTrimInterval(GetCurrentGameHours());
            }
        }

        public void SetFirstOfficerStandingOrdersEnabled(bool enabled)
        {
            Settings.FirstOfficer.SetStandingOrders(enabled);
            if (!enabled)
                ResetStandingOrdersRuntimeState();
        }

        /// <summary>Standing orders are on, and she is neither moored nor anchored.</summary>
        internal bool StandingOrdersActive => Settings.FirstOfficer.StandingOrdersActive;

        // Moored or anchored, standing orders don't run; the Captain's setting stays as it is. Called once a second.
        private void TickStandingOrdersStoodDown()
        {
            if (GameState.currentlyLoading || GameState.justStarted)
                return;
            var top = CrewBoatContextResolver.GetActiveTopBoat();
            var lines = top ? top.GetComponent<BoatMooringRopes>() : null;
            if (!lines || lines.ropes == null)
                return;
            if (Settings.FirstOfficer.TickStoodDown(IsMooredOrAnchored(lines), 1f) && FirstOfficerStandingOrdersEnabled)
                CrewDebugLog.Info("StandingOrders", Settings.FirstOfficer.StandingOrdersStoodDown
                    ? "Moored or anchored: standing orders wait until she is under way."
                    : "Under way: standing orders are carried out again.");
        }

        public void RestoreFirstOfficerSettings(int settingsVersion, bool autoTrimEnabled,
                                                bool standingOrdersEnabled, bool standingOrdersStoodDown,
                                                bool destinationWear)
        {
            Settings.FirstOfficer.Restore(settingsVersion, autoTrimEnabled, standingOrdersEnabled, standingOrdersStoodDown);
            _heelWatch.Close();
            if (Settings.FirstOfficer.AutoTrimEnabled)
                BeginAutoTrim();
            Settings.FirstOfficer.RestorePolicies(destinationWear);
            ResetStandingOrdersRuntimeState();
        }

        /// <summary>Heeling policy: Max heel in degrees, 0 when off (docs/HeelLimitedTrim.md).</summary>
        public float FirstOfficerMaxHeelDegrees => Settings.FirstOfficer.MaxHeelDegrees;

        /// <summary>The Followers policy is to keep the flotilla together, and some of the Captain's ships follow her.</summary>
        internal bool PacingWanted => Settings.Flotilla.KeepTogether && FlotillaService.HasFollowers && !FlotillaService.FlagshipManoeuvring;

        /// <summary>The heel-limited trim's runtime: plans, learned stiffness, the sails it struck.</summary>
        internal HeelTrimDirector HeelTrim => _heelTrim ?? (_heelTrim = new HeelTrimDirector(this));
        private HeelTrimDirector _heelTrim;

        public void SetFirstOfficerMaxHeelDegrees(float degrees)
        {
            float was = Settings.FirstOfficer.MaxHeelDegrees;
            Settings.FirstOfficer.SetMaxHeelDegrees(degrees);
            if (Settings.FirstOfficer.MaxHeelDegrees != was)
            {
                HeelTrim.OnPolicyChanged(was, Settings.FirstOfficer.MaxHeelDegrees);
                // A new limit is kept at once, not from the next trim round.
                if (FirstOfficerAutoTrimEnabled && Settings.FirstOfficer.MaxHeelEnabled)
                    _heelWatch.Open(AutoTrimWatchSeconds);
            }
        }

        public void RestoreFirstOfficerMaxHeel(float degrees)
        {
            Settings.FirstOfficer.SetMaxHeelDegrees(degrees);
            HeelTrim.Reset();
        }

        /// <summary>The current vessel's save record (heel data), or null with no vessel.</summary>
        internal VesselSaveData CurrentVesselRecord => GetCurrentVesselData();

        internal bool SailsQuiet => AreSailsQuiet();

        /// <summary>Sail work on the board right now (no quiet period after it, unlike <see cref="SailsQuiet"/>).</summary>
        internal bool SailWorkOnBoard => Tasks != null && Tasks.Tasks.Any(IsSailWork);

        internal static bool IsSailWorkTask(CrewTask task) => IsSailWork(task);

        /// <summary>An auto-trim order onto the board under <paramref name="issuer"/> (heel-limited trim).</summary>
        internal bool SubmitAutoTrimOrder(SailWorkTask order, Core.CommandSource issuer)
        {
            if (order == null || Tasks == null || !CanQueueLiveSailWork(order.Sail))
                return false;
            if (IsNoOpSailWorkRequest(order) && !HasPendingOrderFor(order.Dimensions))
                return false;
            return SubmitOrder(order, order.Sail, order.CommandName, order.Targets, issuer);
        }

        /// <summary>Changing Tack policy: true to wear (the long way round), false to tack through the wind.</summary>
        public bool FirstOfficerDestinationWear => Settings.FirstOfficer.DestinationWear;

        public void SetFirstOfficerDestinationWear(bool wear)
        {
            if (wear == Settings.FirstOfficer.DestinationWear)
                return;
            Settings.FirstOfficer.DestinationWear = wear;
            ReaimDestination();
        }

        /// <summary>The Pilot's Wind Response policy: points off the wind to keep a heading order; 0 ignores the wind.</summary>
        public int PilotWindResponsePoints => Settings.Pilot.WindResponsePoints;

        /// <summary>How close to the wind, in points, she is sailed wherever the crew pick the course (<see cref="PilotSettings.ClosestWindPoints"/>).</summary>
        public int ClosestWindPoints => Settings.Pilot.ClosestWindPoints;

        public void SetPilotWindResponsePoints(int points)
        {
            if (points == Settings.Pilot.WindResponsePoints)
                return;
            Settings.Pilot.SetWindResponsePoints(points);
            // A pilot holding a heading, or steering for a destination, takes the new policy at once.
            Autopilot.Instance?.OnWindResponsePolicyChanged();
            ReaimDestination();
        }

        // A pilot steering for a destination takes a changed policy at once.
        private void ReaimDestination()
        {
            var ap = Autopilot.Instance;
            if (ap != null && ap.HasDestination && ActivePilotTask != null)
                ap.UpdateDestinationTarget(updateOnly: true);
        }

        public void SetStewardThirstLimit(float percent) => Settings.Steward.SetThirstLimit(percent);
        public void SetStewardHungerLimit(float percent) => Settings.Steward.SetHungerLimit(percent);

        public void SetStewardTuckInEnabled(bool enabled)
        {
            Settings.Steward.TuckInEnabled = enabled;
            if (!enabled)
                CancelStewardTuckIn(suppress: false);
        }

        public void SetStewardRouseEnabled(bool enabled)
        {
            Settings.Steward.RouseEnabled = enabled;
            if (enabled)
                return;
            _rousePending = false;
            CancelBoardTasks<StewardRouseTask>("stopped");
        }

        public void RestoreStewardSettings(int settingsVersion, float thirstLimitPercent, float hungerLimitPercent,
                                           bool tuckInEnabled) =>
            Settings.Steward.Restore(settingsVersion, thirstLimitPercent, hungerLimitPercent, tuckInEnabled);

        public void SetMaintenanceBailOneDeckhandThreshold(float percent) => Settings.Maintenance.SetBailOneDeckhand(percent);
        public void SetMaintenanceBailTwoDeckhandsThreshold(float percent) => Settings.Maintenance.SetBailTwoDeckhands(percent);
        public void SetMaintenanceBailAllDeckhandsThreshold(float percent) => Settings.Maintenance.SetBailAllDeckhands(percent);

        public void SetMaintenanceLanternAutoEnabled(bool enabled)
        {
            Settings.Maintenance.LanternAutoEnabled = enabled;
            ResetLanternAutomation();
        }

        public void SetMaintenanceLanternLightHour(float hour)
        {
            Settings.Maintenance.SetLanternLightHour(hour);
            ResetLanternAutomation();
        }

        public void SetMaintenanceLanternExtinguishHour(float hour)
        {
            Settings.Maintenance.SetLanternExtinguishHour(hour);
            ResetLanternAutomation();
        }

        private void ResetLanternAutomation()
        {
            _lastLanternWantedLit = null;
            _nextLanternAutoScanRealtime = 0f;
        }

        public void SetMaintenanceLanternRefillEnabled(bool enabled)
        {
            Settings.Maintenance.LanternRefillEnabled = enabled;
            _lastLanternRefillScanGameHours = -1f;
        }

        public void RestoreMaintenanceSettings(
            int settingsVersion,
            float oneDeckhandThresholdPercent,
            float twoDeckhandsThresholdPercent,
            float allDeckhandsThresholdPercent,
            bool lanternAutoEnabled = true,
            bool lanternRefillEnabled = true,
            float lanternLightHour = MaintenanceSettings.DefaultLanternLightHour,
            float lanternExtinguishHour = MaintenanceSettings.DefaultLanternExtinguishHour,
            bool caulkEnabled = true,
            float caulkStartDamagePercent = MaintenanceSettings.DefaultCaulkStartDamagePercent)
        {
            Settings.Maintenance.Restore(settingsVersion, oneDeckhandThresholdPercent, twoDeckhandsThresholdPercent,
                allDeckhandsThresholdPercent, lanternAutoEnabled, lanternRefillEnabled, lanternLightHour, lanternExtinguishHour);
            Settings.Maintenance.RestoreCaulk(settingsVersion, caulkEnabled, caulkStartDamagePercent);
            ResetLanternAutomation();
            _nextCaulkScanRealtime = 0f;
        }

        public void SetMaintenanceCaulkEnabled(bool enabled)
        {
            Settings.Maintenance.CaulkEnabled = enabled;
            _nextCaulkScanRealtime = 0f;
        }

        public void SetMaintenanceCaulkStartDamage(float percent)
        {
            Settings.Maintenance.SetCaulkStartDamage(percent);
            _nextCaulkScanRealtime = 0f;
        }

        public void RestorePayData(int legacyTotalSalaryPay, int[] totalSalaryPayByCurrency, int[] totalSharePayByCurrency,
            Dictionary<int, CargoPaySaveData> cargoPayRecords, int unpaidDays = 0, int? lastShareDay = null)
        {
            Payroll.Restore(legacyTotalSalaryPay, totalSalaryPayByCurrency, totalSharePayByCurrency,
                cargoPayRecords?.Values.Where(r => r != null).Select(r => new CargoPayRecord
                {
                    InstanceId = r.instanceId, PrefabIndex = r.prefabIndex,
                    PurchasePrice = r.purchasePrice, PurchaseCurrency = r.purchaseCurrency, PurchaseDay = r.purchaseDay, PurchasePort = r.purchasePort,
                    PlanPort = r.planPort, PlanPortName = r.planPortName,
                    SalePrice = r.salePrice, SaleCurrency = r.saleCurrency, SaleDay = r.saleDay,
                    Profit = r.profit, SharePaid = r.sharePaid, Sold = r.sold,
                }), unpaidDays, lastShareDay);
        }

        /// <summary>The payroll's cargo records in the save's shape.</summary>
        public Dictionary<int, CargoPaySaveData> GetCargoPayRecordsSnapshot() =>
            Payroll.Records.Values.ToDictionary(r => r.InstanceId, r => new CargoPaySaveData
            {
                instanceId = r.InstanceId, prefabIndex = r.PrefabIndex,
                purchasePrice = r.PurchasePrice, purchaseCurrency = r.PurchaseCurrency, purchaseDay = r.PurchaseDay, purchasePort = r.PurchasePort,
                planPort = r.PlanPort, planPortName = r.PlanPortName,
                salePrice = r.SalePrice, saleCurrency = r.SaleCurrency, saleDay = r.SaleDay,
                profit = r.Profit, sharePaid = r.SharePaid, sold = r.Sold,
            });

        // The lookout's island memory is a core service (step 6); these keep the manager's island-based API.
        public void StoreLookoutCertainties(Dictionary<string, float> certainties) => LookoutMemory.RestoreCertainties(certainties);
        public Dictionary<string, float> GetLookoutCertaintySnapshot() => LookoutMemory.CertaintySnapshot();
        public float GetLookoutCertainty(IslandHorizon island) =>
            island == null ? 0f : LookoutMemory.Certainty(LookoutVisibility.GetIslandKey(island));
        public void SetLookoutCertainty(IslandHorizon island, float certainty)
        {
            if (island != null)
                LookoutMemory.SetCertainty(LookoutVisibility.GetIslandKey(island), certainty);
        }

        public void StoreLookoutIdentifiedNames(Dictionary<string, string> identifiedNames) => LookoutMemory.RestoreNames(identifiedNames);
        public Dictionary<string, string> GetLookoutIdentifiedNamesSnapshot() => LookoutMemory.NamesSnapshot();

        public void RememberLookoutIslandName(IslandHorizon island, string islandName)
        {
            if (island != null && LookoutIslandKnowledge.HasPlayerVisitedIsland(island))
                LookoutMemory.RememberName(LookoutVisibility.GetIslandKey(island), islandName);
        }

        public bool TryGetRememberedLookoutIslandName(IslandHorizon island, out string islandName)
        {
            islandName = null;
            if (island == null)
                return false;
            string key = LookoutVisibility.GetIslandKey(island);
            // A name only stands for islands the player has been to.
            if (!LookoutIslandKnowledge.HasPlayerVisitedIsland(island))
            {
                LookoutMemory.ForgetName(key);
                return false;
            }
            return LookoutMemory.TryGetName(key, out islandName);
        }

        public void StoreLookoutIgnoredUntil(Dictionary<string, float> ignoredUntil) => LookoutMemory.RestoreIgnores(ignoredUntil);
        public Dictionary<string, float> GetLookoutIgnoredUntilSnapshot() => LookoutMemory.IgnoredSnapshot();
        public void IgnoreLookoutIsland(IslandHorizon island, float gameHours)
        {
            if (island != null)
                LookoutMemory.Ignore(LookoutVisibility.GetIslandKey(island), gameHours);
        }
        public void ClearLookoutIgnore(IslandHorizon island)
        {
            if (island != null)
                LookoutMemory.ClearIgnore(LookoutVisibility.GetIslandKey(island));
        }
        public bool IsLookoutIgnored(IslandHorizon island) => GetLookoutIgnoreRemainingHours(island) > 0f;
        public float GetLookoutIgnoreRemainingHours(IslandHorizon island) =>
            island == null ? 0f : LookoutMemory.IgnoreRemainingHours(LookoutVisibility.GetIslandKey(island));
        public bool HasIgnoredLookoutIslands() => LookoutMemory.HasIgnored();

        private static float GetCurrentGameHours()
        {
            float time = Sun.sun != null ? Sun.sun.globalTime : 0f;
            return GameState.day * 24f + time;
        }

        private void TickLookoutPassiveCertaintyDecay() => LookoutMemory.Fade(lookoutOnWatch: ActiveLookoutTask != null);

        // The navigator's records are a core service (step 6); these keep the manager's save and port API.
        public void StoreVisitedPorts(Dictionary<string, bool> visitedPorts) => NavigatorLog.RestoreVisitedPorts(visitedPorts);
        public Dictionary<string, bool> GetVisitedPortsSnapshot() => NavigatorLog.VisitedPortsSnapshot();

        public void StoreNavigatorIslandMap(Dictionary<string, NavigatorIslandMapEntrySaveData> saved)
        {
            NavigatorLog.ClearIslands();
            if (saved == null)
                return;
            foreach (var kv in saved)
            {
                var e = kv.Value;
                if (e == null)
                    continue;
                if (e.sights != null && e.sights.Count > 0)
                    NavigatorLog.RestoreIsland(kv.Key, CleanChartName(e.name), e.sights.Where(s => s != null).Select(s => new IslandSight
                    {
                        Day = s.day, Hours = s.hours, HasLatitude = s.hasLatitude, Latitude = s.latitude,
                        HasLongitude = s.hasLongitude, Longitude = s.longitude, Navigator = s.navigator,
                        ClaimedIntelligence = s.claimedIntelligence > 0 ? s.claimedIntelligence : 5, Method = s.method,
                        Session = s.session,
                        ErrorDegrees = s.errorDegrees > 0 ? s.errorDegrees : (float?)null, DialMinutes = s.dialMinutes > 0 ? s.dialMinutes : 15,
                    }));
                else
                    NavigatorLog.RestoreIsland(kv.Key, CleanChartName(e.name), e.latitudeSum, e.latitudeCount,
                        e.longitudeSum, e.longitudeCount);
            }
        }

        // Older saves charted islands without a port under the game's working name ("island 5 A (clear mind)").
        private static string CleanChartName(string name)
        {
            if (string.IsNullOrEmpty(name) || !name.StartsWith("island ", StringComparison.OrdinalIgnoreCase))
                return name;
            string parsed = Core.IslandNames.Parse(name, out _, out int index);
            return parsed ?? (index >= 0 ? "Island #" + index : name);
        }

        public Dictionary<string, NavigatorIslandMapEntrySaveData> GetNavigatorIslandMapSnapshot() =>
            NavigatorLog.Islands.Where(kv => kv.Value.Sights.Count > 0).ToDictionary(kv => kv.Key, kv => new NavigatorIslandMapEntrySaveData
            {
                key = kv.Value.Key,
                name = kv.Value.Name,
                // Older builds read only these: the weighted mean, as one reading.
                latitudeSum = kv.Value.HasLatitude ? kv.Value.Latitude : 0f,
                latitudeCount = kv.Value.HasLatitude ? 1 : 0,
                longitudeSum = kv.Value.HasLongitude ? kv.Value.Longitude : 0f,
                longitudeCount = kv.Value.HasLongitude ? 1 : 0,
                sights = kv.Value.Sights.Select(s => new NavigatorIslandSightSaveData
                {
                    day = s.Day, hours = s.Hours, hasLatitude = s.HasLatitude, latitude = s.Latitude,
                    hasLongitude = s.HasLongitude, longitude = s.Longitude, navigator = s.Navigator,
                    claimedIntelligence = s.ClaimedIntelligence, method = s.Method, session = s.Session,
                    errorDegrees = s.ErrorDegrees ?? 0f, dialMinutes = s.DialMinutes == 15 ? 0 : s.DialMinutes,
                }).ToList(),
            });

        public void RegisterVisitedPort(Port port)
        {
            if (port != null)
                RegisterVisitedPort(port.GetPortName());
        }

        public void RegisterVisitedPort(string portName)
        {
            NavigatorLog.VisitPort(portName);
            NavigatorMapService.Instance?.MarkInPort(portName);
        }
        public bool HasVisitedPort(string portName) => NavigatorLog.HasVisitedPort(portName);

        public void StoreIslandLandings(Dictionary<string, bool> landed, Dictionary<string, string> givenNames) =>
            NavigatorLog.RestoreLandings(landed, givenNames);

        /// <summary>
        /// The Captain set foot on the island: from now on it goes by its name (its chart entry takes it). True the
        /// first time.
        /// </summary>
        public bool RecordIslandLanding(IslandHorizon island)
        {
            string key = island != null ? LookoutVisibility.GetIslandKey(island) : null;
            if (!NavigatorLog.Land(key))
                return false;
            NavigatorLog.RenameIsland(key, IslandNaming.NameOf(island));
            return true;
        }

        /// <summary>The Captain names an uncharted island: the chart, the lookout and the crew use it from now on.</summary>
        public bool GiveIslandName(IslandHorizon island, string name)
        {
            string key = island != null ? LookoutVisibility.GetIslandKey(island) : null;
            if (!NavigatorLog.GiveName(key, name) || !NavigatorLog.TryGetGivenName(key, out string given))
                return false;
            LookoutMemory.Rename(key, given);
            return true;
        }

        public void StoreQuartermasterWaterRefills(Dictionary<string, int> nextAllowedDays) =>
            QuartermasterWaterRefills.Restore(nextAllowedDays);
        public Dictionary<string, int> GetQuartermasterWaterRefillSnapshot() => QuartermasterWaterRefills.Snapshot();

        public void RecordCargoPurchase(ShipItem item, int price, int currency)
        {
            var saveable = item != null ? item.GetComponent<SaveablePrefab>() : null;
            if (saveable == null)
                return;
            Payroll.RecordPurchase(saveable.instanceId, saveable.prefabIndex, price, currency, GameState.day, CurrentTradePort());
            TradeErrand.Purchased(item);
        }

        // The port the player is trading at: the one they last visited (set as they come into its range).
        private static string CurrentTradePort() => GameState.lastVisitedPort ? GameState.lastVisitedPort.GetPortName() : null;

        public void RecordCargoSale(ShipItem item, int salePrice, int saleCurrency)
        {
            var saveable = item != null ? item.GetComponent<SaveablePrefab>() : null;
            if (saveable == null)
                return;
            int share = Payroll.RecordSale(saveable.instanceId, salePrice, saleCurrency, GameState.day, ProfitSharers.Select(c => c.RoleInfo.ProfitSharePercent));
            // A tracked good (bought while the crew was aboard) sold now: the crew's chatter keeps the sale session.
            if (Payroll.Records.TryGetValue(saveable.instanceId, out var record) && record.Sold && record.SaleDay == GameState.day && record.SalePrice == salePrice)
                CrewRuntime.Publish(new Core.CargoSold
                {
                    InstanceId = saveable.instanceId,
                    Profit = record.Profit,
                    Currency = saleCurrency,
                    SharePaid = share,
                    BoughtAt = record.PurchasePort,
                    SoldAt = CurrentTradePort(),
                });
        }

        public void ForgetDestroyedCargo(ShipItem item)
        {
            var saveable = item != null ? item.GetComponent<SaveablePrefab>() : null;
            if (saveable != null)
                Payroll.Forget(saveable.instanceId);
        }


        public string GetSharePaySummary() => Payroll.SharePaySummary(PlayerGold.GetCurrencySymbol);

        private static Crewman FromSaveData(CrewmanSaveData d)
        {
            // The registry id wins over the enum when a save has one; an id nothing registers stays, as ShipRole.Other.
            ShipRole role = d.roleId != null ? BuiltInRoles.ToShipRole(d.roleId) : d.role;
            var crewman = new Crewman(d.name, role,
                d.strength, d.dexterity, d.constitution, d.intelligence, d.wisdom, d.charisma,
                d.advStrength, d.advDexterity, d.advConstitution, d.advIntelligence, d.advWisdom, d.advCharisma,
                d.currentStamina,
                d.id,
                d.modelIndex,
                d.shift,
                d.adrenalineCrash);
            crewman.SetAppearance(d.appearance);
            crewman.SetVoice(d.voice.ToProfile());
            if (d.saidFirsts != null)
                crewman.SaidFirsts.UnionWith(d.saidFirsts);
            crewman.SetRefreshment(d.refreshBonus, d.refreshUntilDay);
            crewman.RestoreScrutiny(d.blusterRemoved, d.scrutinyProgress);
            var dayShift = Enum.IsDefined(typeof(CrewShift), d.watchDayShift) ? (CrewShift)d.watchDayShift : d.shift;
            crewman.WatchDay.Restore(dayShift, d.watchDaySpoiled, d.watchDayOfficers);
            crewman.SetWanderRadius(d.wanderLimited ? d.wanderRadius : Core.DowntimeRules.NoLimit);
            crewman.SetRoleId(d.roleId);
            return crewman;
        }

        public void addSail(SimpleSail sail)
        {
            CrewDebugLog.Debug("VesselScan", string.Format("Finalizing Sail:{0}, with Halyard:{1}, Sheet:{2}",
                sail.getRealSail().name, sail.getHalyardWinch()?.name ?? "NULL", sail.getSheetWinch()?.name ?? "NULL"));
            RestoreFriendlyName(sail);
            simpleSails.Add(sail);
            allSails.Add(sail);
        }

        public void addDualSheetSail(DualSheetSail sail)
        {
            CrewDebugLog.Debug("VesselScan", string.Format("Finalizing Sail:{0}, with Halyard:{1}, PortSheet:{2}, StarboardSheet:{3}",
                sail.getRealSail().name, sail.getHalyardWinch()?.name ?? "NULL", sail.getPortSheetWinch()?.name ?? "NULL", sail.getStarboardSheetWinch()?.name ?? "NULL"));
            RestoreFriendlyName(sail);
            dualSheetSails.Add(sail);
            allSails.Add(sail);
        }

        public void addSquareSail(DualSheetSail sail)
        {
            CrewDebugLog.Debug("VesselScan", string.Format("Finalizing Square Sail:{0}, with Halyard:{1}, PortSheet:{2}, StarboardSheet:{3}",
                sail.getRealSail().name, sail.getHalyardWinch()?.name ?? "NULL", sail.getPortSheetWinch()?.name ?? "NULL", sail.getStarboardSheetWinch()?.name ?? "NULL"));
            RestoreFriendlyName(sail);
            squareSails.Add(sail);
            allSails.Add(sail);
        }

        private void RestoreFriendlyName(ICommonSailActions sail)
        {
            if (Vessels.TryGetSailName(sail.getDefaultIdentifier(), out string name))
                sail.FriendlyName = name;
        }

        public void SetSailFriendlyName(ICommonSailActions sail, string name)
        {
            sail.FriendlyName = name;
            Vessels.SetSailName(sail.getDefaultIdentifier(), name);
        }

        public bool HasPendingRequestForWinch(GPButtonRopeWinch winch)
        {
            if (!winch || winch.rope == null)
                return false;

            // Any unfinished board task worked at a winch on the same rope.
            return Tasks != null && Tasks.Tasks.Any(t => t.Status != Core.CrewTaskStatus.Finished
                && WinchesOf(t).Any(w => w.rope == winch.rope));
        }

        /// <summary>
        /// The winches a task is worked at: those it claims, and the one a lateen's pitch or ease is set at, which it
        /// shares with whoever works the rope.
        /// </summary>
        internal static IEnumerable<GPButtonRopeWinch> WinchesOf(Core.CrewTask task)
        {
            var claimed = task.Claims.OfType<GPButtonRopeWinch>().Where(w => w);
            return task is LateenSetTask set && set.Winch ? claimed.Concat(new[] { set.Winch }) : claimed;
        }

        public bool HasPendingRequestForSail(ICommonSailActions sail)
        {
            return sail != null && HasPendingRequestForSailIdentifier(sail.getDefaultIdentifier());
        }

        public bool HasPendingRequestForSailIdentifier(string sailIdentifier)
        {
            if (string.IsNullOrEmpty(sailIdentifier))
                return false;

            return SailStorageTasks.Any(r => r.SailIdentifier == sailIdentifier)
                || SailWorkTasks.Any(r => r.Sail != null && r.Sail.getDefaultIdentifier() == sailIdentifier)
                || TrimTasks.Any(r => r.Sail.getDefaultIdentifier() == sailIdentifier)
                || JibTrimTasks.Any(r => r.Sail.getDefaultIdentifier() == sailIdentifier)
                || SquareTrimTasks.Any(r => r.Sail.getDefaultIdentifier() == sailIdentifier)
                || LateenWorkTasks.Any(r => r.Sail.getDefaultIdentifier() == sailIdentifier);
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

        /// <param name="given">Who ordered it, when that is neither the running command, a standing order nor the Captain.</param>
        public void AddWorkRequest(SailWorkTask request, Core.CommandSource? given = null)
        {
            if (request == null || request.Targets == null)
                return;

            var issuer = IssuerFor(IsStandingOrderRequest(request), given);
            // Before the no-op check: "reef" on a sail the First Officer already struck still makes the furl the Captain's.
            foreach (var target in request.Targets)
                HeelTrim.OnSailOrder(request.Sail, target, issuer);

            // Already there, and no other order on these ropes to replace: nothing to do.
            if (IsNoOpSailWorkRequest(request) && !HasPendingOrderFor(request.Dimensions))
            {
                LogStandingOrderSuppressed(request, "already at target");
                return;
            }

            if (IsStandingOrderRequest(request) && IsAlreadyOrdered(request))
            {
                LogStandingOrderSuppressed(request, "already ordered");
                return;
            }

            if (!CanQueueLiveSailWork(request?.Sail))
            {
                LogStandingOrderSuppressed(request, GetLiveSailWorkBlockedReason(request?.Sail));
                return;
            }

            string missingTargetReason = GetMissingTargetReason(request.Targets);
            if (missingTargetReason != null)
            {
                RigWatch.OnRopeMissing();
                LogStandingOrderSuppressed(request, missingTargetReason);
                return;
            }

            if (Tasks == null)
                return;
            FoldRelativeTargets(request);
            if (!SubmitOrder(request, request.Sail, request.CommandName, request.Targets, issuer))
                return;
            LogStandingOrderQueued(request);
        }

        /// <summary>
        /// Who a sail order is from: <paramref name="given"/> if the caller said, a standing order, the running command's
        /// source, or else the Captain (a button in the crew windows, a favorite).
        /// </summary>
        private static Core.CommandSource IssuerFor(bool standingOrder, Core.CommandSource? given) =>
            given ?? (standingOrder ? Core.CommandSource.StandingOrders
                : CrewRuntime.Current?.Core.Commands.Current?.Source ?? Core.CommandSource.Player("Crew windows"));

        /// <summary>
        /// Puts an order on the board, one order per dimension: it replaces older orders on its dimensions unless one of
        /// them was given by a higher-ranked issuer (docs/SailOrderDimensions.md). False when refused; the refusal and
        /// any replacement are logged and noted in the vessel record.
        /// </summary>
        private bool SubmitOrder(Core.CrewTask order, ICommonSailActions sail, string commandName,
                                 IEnumerable<WinchTarget> targets, Core.CommandSource? issuer = null)
        {
            var admission = Tasks.SubmitOrder(order, issuer);
            if (!admission.Accepted)
            {
                CrewDebugLog.Debug("Sails", "Refused " + order.Label + ": " + admission.Reason);
                DiagnosticRecorder.Note("Order refused: " + order.Label + " (" + admission.Reason + ")");
                return false;
            }
            foreach (var old in admission.Replaced)
                CrewDebugLog.Debug("Sails", "Replaced " + old.Label + " [" + old.Status + ", " + old.Issuer + "] with " + order.Label);
            if (admission.WaitsBehind.Count > 0)
            {
                CrewDebugLog.Debug("Sails", order.Label + " waits behind " + string.Join(", ", admission.WaitsBehind.Select(t => t.Label).ToArray()));
                if (order.Issuer.Kind == Core.CommandSourceKind.Player)
                    RoleWatch.OnGearBusy(sail, admission.WaitsBehind[0]);
            }
            DiagnosticRecorder.OnRequestAdded(order, sail, commandName, targets?.ToArray());
            return true;
        }

        /// <summary>Any unfinished order holding one of these dimensions.</summary>
        public bool HasPendingOrderFor(IEnumerable<object> dimensions)
        {
            if (Tasks == null || dimensions == null)
                return false;
            var wanted = new HashSet<object>(dimensions);
            return wanted.Count > 0 && Tasks.Tasks.Any(t => t.Status != Core.CrewTaskStatus.Finished && !t.Cancelling
                                                            && t.Dimensions.Any(wanted.Contains));
        }

        /// <summary>
        /// A relative order (harden up, ease out) that will replace an earlier order on its rope builds on that order's
        /// target rather than on where the rope is now, so pressing twice asks for twice as much.
        /// </summary>
        private void FoldRelativeTargets(SailWorkTask request)
        {
            foreach (var target in request.Targets)
            {
                if (target?.RelativeDelta == null || target.Winch == null || target.Winch.rope == null)
                    continue;
                var rope = target.Winch.rope;
                var earlier = Tasks.Tasks.OfType<SailWorkTask>()
                    .Where(t => t != request && t.Status != Core.CrewTaskStatus.Finished && !t.Cancelling && t.Replaceable)
                    .SelectMany(t => t.Targets)
                    .LastOrDefault(t => t?.Winch != null && t.Winch.rope == rope);
                if (earlier != null)
                    target.FoldOnto(earlier);
            }
        }

        /// <summary>
        /// For the work list: an order waiting because another task holds one of its winches or something else it
        /// claims (a lateen's pitch during a dip), and which.
        /// Null when nothing holds them (it is waiting for a free deckhand).
        /// </summary>
        public string DescribeWinchWait(Core.CrewTask task, IEnumerable<GPButtonRopeWinch> winches)
        {
            if (Tasks == null || winches == null)
                return null;
            var ropes = new HashSet<object>(winches.Where(w => w && w.rope).Select(w => (object)w.rope));
            var claims = new HashSet<object>(task.Claims);
            if (ropes.Count == 0 && claims.Count == 0)
                return null;
            var holder = Tasks.Tasks.FirstOrDefault(t => t != task
                && (t.Status == Core.CrewTaskStatus.Positioning || t.Status == Core.CrewTaskStatus.Working)
                && t.Claims.Any(c => claims.Contains(c) || (c is GPButtonRopeWinch w && w && w.rope && ropes.Contains(w.rope))));
            return holder != null ? "waiting for " + holder.Label : null;
        }

        /// <summary>
        /// The newest order on each of its ropes already asks for the same length, at no lower a priority: giving it
        /// again (a sail's deploy repeats the order that set it) would only send the deckhands back to the start.
        /// </summary>
        private bool IsAlreadyOrdered(SailWorkTask request)
        {
            if (Tasks == null)
                return false;
            return request.Targets.All(target =>
            {
                if (target?.Winch == null || target.Winch.rope == null)
                    return false;
                var newest = Tasks.Tasks.OfType<SailWorkTask>()
                    .Where(t => t.Status != Core.CrewTaskStatus.Finished && !t.Cancelling)
                    .LastOrDefault(t => t.Targets.Any(x => x?.Winch != null && x.Winch.rope == target.Winch.rope));
                return newest != null && newest.PriorityLevel >= request.PriorityLevel
                    && newest.Targets.Any(x => x?.Winch != null && x.Winch.rope == target.Winch.rope && !x.RelativeDelta.HasValue
                        && Mathf.Abs(x.TargetLength - target.TargetLength) <= WinchTarget.TargetTolerance);
            });
        }

        private static bool IsNoOpSailWorkRequest(SailWorkTask request)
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

        public void CancelWorkRequest(SailWorkTask request) => Tasks?.Cancel(request);

        // ------------------------------------------------------------------ trim cooldown
        // A trim is a nudge (each sheet moves at most SailTrimSolver.MaxSheetMove), and a sail can be trimmed again only
        // after TrimCooldownSeconds, counted from when the last trim of that sail finished.

        public const float TrimCooldownSeconds = 30f;
        private readonly Dictionary<Sail, float> _trimReadyAt = new Dictionary<Sail, float>();

        /// <summary>Seconds until this sail may be trimmed again; 0 when it may be now.</summary>
        public float TrimCooldownRemaining(ICommonSailActions sail)
        {
            var real = sail?.getRealSail();
            if (real == null || !_trimReadyAt.TryGetValue(real, out float readyAt))
                return 0f;
            return Mathf.Max(0f, readyAt - Time.time);
        }

        internal void StartTrimCooldown(ICommonSailActions sail)
        {
            var real = sail?.getRealSail();
            if (real != null)
                _trimReadyAt[real] = Time.time + TrimCooldownSeconds;
        }

        public void AddTrimRequest(TrimTask request)
        {
            // With Breathing Lateens, a lateen trims pitch, ease and dip side too: route it to the lateen trim.
            if (request?.Sail != null && BreathingLateens.Handles(request.Sail))
            {
                AddLateenTrimRequest(new LateenTrimTask(request.Sail));
                return;
            }
            if (!CanQueueLiveSailWork(request?.Sail))
                return;
            if (TrimCooldownRemaining(request.Sail) > 0f)
                return;
            if (HasPendingRequestForWinch(request.Sail.getSheetWinch()) || Tasks == null)
                return;
            Tasks.Submit(request);
            DiagnosticRecorder.OnRequestAdded(request, request.Sail, request.CommandName, null);
        }

        public void CancelTrimRequest(TrimTask request) => Tasks?.Cancel(request);

        public void AddLateenTrimRequest(LateenTrimTask request)
        {
            if (!CanQueueLiveSailWork(request?.Sail))
                return;
            if (TrimCooldownRemaining(request.Sail) > 0f)
                return;
            if (HasPendingRequestForWinch(request.Sail.getSheetWinch()) || HasPendingRequestForWinch(request.Sail.getHalyardWinch()) || Tasks == null)
                return;
            Tasks.Submit(request);
            DiagnosticRecorder.OnRequestAdded(request, request.Sail, request.CommandName, null);
        }

        public void CancelLateenTrimRequest(LateenTrimTask request) => Tasks?.Cancel(request);

        /// <summary>Order a Breathing Lateens lateen's yard dipped across the mast (reef, align, dip, restore).</summary>
        public void AddLateenDipRequest(LateenDipTask request) => SubmitLateenDip(request, null);

        /// <summary>As <see cref="AddLateenDipRequest"/>, for a given issuer; false when refused.</summary>
        internal bool SubmitLateenDip(LateenDipTask request, Core.CommandSource? issuer)
        {
            if (request?.Sail == null || !BreathingLateens.Handles(request.Sail) || !CanQueueLiveSailWork(request.Sail)
                || request.Sail.getHalyardWinch() == null || Tasks == null)
                return false;
            return SubmitOrder(request, request.Sail, request.CommandName, null, issuer);
        }

        public void CancelLateenDipRequest(LateenDipTask request) => Tasks?.Cancel(request);

        /// <summary>
        /// Order a Breathing Lateens lateen's yard pitch (at the reef winch) or sheet ease (at the sheet winch) set to a
        /// value. One order per dimension: it replaces an older pitch (or ease) order, and waits its turn on the winch.
        /// </summary>
        public bool AddLateenSetRequest(LateenSetTask request, Core.CommandSource? issuer = null)
        {
            if (request?.Sail == null || !BreathingLateens.Handles(request.Sail) || !CanQueueLiveSailWork(request.Sail))
                return false;
            if (request.Winch == null || Tasks == null)
                return false;
            // Already there, and no other order on the setting to replace: nothing to do.
            var trim = BreathingLateens.Get(request.Sail.getRealSail());
            if (trim != null && !HasPendingOrderFor(request.Dimensions))
            {
                float now = request.What == LateenSetTask.Control.Pitch ? trim.YardPitch : trim.SheetEase;
                if (Mathf.Abs(now - request.Target) <= 0.01f)
                {
                    CrewDebugLog.Debug("Sails", "Skipped " + request.Label + ": already at target");
                    return false;
                }
            }
            // The same setting already ordered, at no lower a priority (a sail's deploy repeats the order that set it).
            var newest = Tasks.Tasks.OfType<LateenSetTask>().LastOrDefault(t => t.Status != Core.CrewTaskStatus.Finished
                && !t.Cancelling && t.Sail.getRealSail() == request.Sail.getRealSail() && t.What == request.What);
            if (newest != null && newest.Priority >= request.Priority && Mathf.Abs(newest.Target - request.Target) <= 0.01f
                && request.CommandPrefix != null && request.CommandPrefix.StartsWith("Standing Order", StringComparison.Ordinal))
            {
                CrewDebugLog.Debug("Sails", "Skipped " + request.Label + ": already ordered");
                return false;
            }
            return SubmitOrder(request, request.Sail, request.CommandName, null, IssuerFor(IsStandingOrderWork(request), issuer));
        }

        /// <summary>
        /// A standing order or favorite on a Breathing Lateens lateen: one order per setting given (sheet length, sheet
        /// ease, dip, reef, yard pitch, the order one deckhand alone works them in), each replacing an older order on its
        /// setting (docs/SailOrderDimensions.md). <paramref name="dipSide"/>: the side of the mast for the yard (1 or -1).
        /// </summary>
        public void AddLateenOrder(SimpleSail sail, string commandName, float? reef, float? sheet, float? pitch, float? ease,
                                   int? dipSide = null)
        {
            if (sail == null || !BreathingLateens.Handles(sail) || !CanQueueLiveSailWork(sail) || Tasks == null)
                return;
            var sheetWinch = sail.getSheetWinch();
            var reefWinch = sail.getHalyardWinch();
            if (sheet.HasValue && sheetWinch != null && sheetWinch.rope != null)
                AddWorkRequest(new SailWorkTask(sail, commandName + " Sheet", new WinchTarget(sheetWinch, sheet.Value)));
            if (ease.HasValue && sheetWinch != null)
                AddLateenSetRequest(new LateenSetTask(sail, LateenSetTask.Control.Ease, ease.Value,
                    global::SailwindVirtualCrew.UI.KitSailCommandPalette.FormatLateen(LateenSetTask.Control.Ease, ease.Value)) { CommandPrefix = commandName + " " });
            // A dip needs the sail at half or less, and puts the reef back after: so before setting more, after setting less.
            bool dipAfterReef = reef.HasValue && reef.Value <= LateenWorkTask.DipReef;
            if (dipSide.HasValue && !dipAfterReef)
                OrderLateenDipTo(sail, commandName, dipSide.Value);
            if (reef.HasValue && reefWinch != null && reefWinch.rope != null)
                AddWorkRequest(new SailWorkTask(sail, commandName + " Halyard", new WinchTarget(reefWinch, reef.Value)));
            if (dipSide.HasValue && dipAfterReef)
                OrderLateenDipTo(sail, commandName, dipSide.Value);
            if (pitch.HasValue && reefWinch != null)
                AddLateenSetRequest(new LateenSetTask(sail, LateenSetTask.Control.Pitch, pitch.Value,
                    global::SailwindVirtualCrew.UI.KitSailCommandPalette.FormatLateen(LateenSetTask.Control.Pitch, pitch.Value)) { CommandPrefix = commandName + " " });
        }

        // The yard to this side of the mast, unless it is there and nothing on the board would move it, or it is already ordered.
        private void OrderLateenDipTo(SimpleSail sail, string commandName, int side)
        {
            var trim = BreathingLateens.Get(sail.getRealSail());
            if (trim == null)
                return;
            var order = new LateenDipTask(sail) { ToSide = side, CommandPrefix = commandName + " " };
            if (trim.DipSide == side && !HasPendingOrderFor(order.Dimensions))
                return;
            var newest = Tasks.Tasks.OfType<LateenDipTask>().LastOrDefault(t => t.Status != Core.CrewTaskStatus.Finished
                && !t.Cancelling && t.Sail.getRealSail() == sail.getRealSail());
            if (newest != null && newest.ToSide == side)
                return;
            SubmitLateenDip(order, IssuerFor(IsStandingOrderWork(order), null));
        }

        /// <summary>
        /// Lateen auto-trim's plan, handed off once its task completes: one order per setting it moves, at auto-trim
        /// priority (the Captain's orders, and standing orders, replace them), under the trim's own issuer.
        /// Always auto-trim priority, even for the Captain's trim: replacing goes by issuer rank, not priority, and a
        /// higher priority would let one sail's hand-offs preempt another sail's auto-trim from the same order.
        /// </summary>
        internal void HandOffLateenTrim(SimpleSail sail, LateenTrimPlan plan, Core.CommandSource issuer)
        {
            // A dip that was under way when she began to change tack: its trim is for the old one.
            if (Tack.Active && IsAutomatic(issuer))
                return;
            if (sail == null || plan == null || !plan.Valid || Tasks == null || !CanQueueLiveSailWork(sail))
                return;
            const int priority = TrimTask.PriorityAutoTrim;
            var sheetWinch = sail.getSheetWinch();
            var reefWinch = sail.getHalyardWinch();
            int handed = 0;
            if (plan.Moves(LateenTrimPlan.Sheet) && sheetWinch != null && sheetWinch.rope != null)
            {
                // The plan speaks in rope length, like the winch.
                var order = new SailWorkTask(sail, "Auto-Trim Sheet",
                    new WinchTarget(sheetWinch, plan.Target[LateenTrimPlan.Sheet])) { PriorityLevel = priority };
                if (SubmitOrder(order, sail, order.CommandName, order.Targets, issuer)) handed++;
            }
            if (plan.Moves(LateenTrimPlan.Ease) && sheetWinch != null)
            {
                float ease = plan.Target[LateenTrimPlan.Ease];
                var order = new LateenSetTask(sail, LateenSetTask.Control.Ease, ease,
                    global::SailwindVirtualCrew.UI.KitSailCommandPalette.FormatLateen(LateenSetTask.Control.Ease, ease)) { PriorityLevel = priority, CommandPrefix = "Auto-Trim " };
                if (AddLateenSetRequest(order, issuer)) handed++;
            }
            if (plan.Moves(LateenTrimPlan.Pitch) && reefWinch != null)
            {
                float pitch = plan.Target[LateenTrimPlan.Pitch];
                var order = new LateenSetTask(sail, LateenSetTask.Control.Pitch, pitch,
                    global::SailwindVirtualCrew.UI.KitSailCommandPalette.FormatLateen(LateenSetTask.Control.Pitch, pitch)) { PriorityLevel = priority, CommandPrefix = "Auto-Trim " };
                if (AddLateenSetRequest(order, issuer)) handed++;
            }
            CrewDebugLog.Debug("Trim", "Lateen " + sail.getSailName() + ": handed off " + handed + " order(s)  [" + plan + "]");
        }

        public void AddJibTrimRequest(JibTrimTask request)
        {
            if (!CanQueueLiveSailWork(request?.Sail))
                return;
            if (TrimCooldownRemaining(request.Sail) > 0f)
                return;
            var port = request.Sail.getPortSheetWinch();
            var star = request.Sail.getStarboardSheetWinch();
            if (HasPendingRequestForWinch(port) || HasPendingRequestForWinch(star) || Tasks == null)
                return;
            Tasks.Submit(request);
            DiagnosticRecorder.OnRequestAdded(request, request.Sail, request.CommandName, null);
        }

        public void CancelJibTrimRequest(JibTrimTask request) => Tasks?.Cancel(request);

        public void AddSquareTrimRequest(SquareTrimTask request)
        {
            if (!CanQueueLiveSailWork(request?.Sail))
                return;
            if (TrimCooldownRemaining(request.Sail) > 0f)
                return;
            var port = request.Sail.getPortSheetWinch();
            var star = request.Sail.getStarboardSheetWinch();
            if (HasPendingRequestForWinch(port) || HasPendingRequestForWinch(star) || Tasks == null)
                return;
            Tasks.Submit(request);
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

            return SailStorageTasks.Any(r => r.SailIdentifier == identifier);
        }

        private static string GetMissingTargetReason(IEnumerable<WinchTarget> targets)
        {
            foreach (var target in targets)
            {
                if (target == null || target.Winch == null)
                    return "target winch missing";

                if (target.Winch.rope == null)
                    return "target rope missing";
            }

            return null;
        }

        private static bool IsStandingOrderRequest(SailWorkTask request)
        {
            return request != null
                && !string.IsNullOrEmpty(request.CommandName)
                && request.CommandName.StartsWith("Standing Order", StringComparison.Ordinal);
        }

        private static void LogStandingOrderQueued(SailWorkTask request)
        {
            if (!IsStandingOrderRequest(request))
                return;

            CrewDebugLog.Debug("StandingOrders",
                "Queued " + request.DisplayLabel + " targets=" + FormatWinchTargets(request.Targets));
        }

        private static void LogStandingOrderSuppressed(SailWorkTask request, string reason)
        {
            if (!IsStandingOrderRequest(request))
                return;

            CrewDebugLog.Debug("StandingOrders",
                "Suppressed " + request.DisplayLabel + ": " + reason
                + " targets=" + FormatWinchTargets(request.Targets));
            DiagnosticRecorder.Note("Standing order skipped: " + request.DisplayLabel + " (" + reason + ")");
        }

        private static void LogStandingOrderSuppressed(ICommonSailActions sail, string commandName,
                                                       string reason, WinchTarget target)
        {
            DiagnosticRecorder.Note("Standing order skipped: " + commandName + " — " + FormatSailName(sail) + " (" + reason + ")");
            CrewDebugLog.Debug("StandingOrders",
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
            if (targets.HasPitch)
                parts.Add("pitch=" + FormatPercent(targets.Pitch));
            if (targets.HasEase)
                parts.Add("ease=" + FormatPercent(targets.Ease));
            if (targets.HasDipSide)
                parts.Add("yard=" + (targets.DipSide < 0 ? "dipped" : "usual side"));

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

        public void AddSailStorageRequest(SailStorageTask request)
        {
            if (request == null || Tasks == null || string.IsNullOrEmpty(request.SailIdentifier))
                return;

            if (HasPendingRequestForSailIdentifier(request.SailIdentifier))
                return;

            if (request.Kind == SailStorageRequestKind.Store && !SailStorageService.CanStore(request.Sail))
                return;

            if (request.Kind == SailStorageRequestKind.Restore && request.StowedData == null)
                return;

            Tasks.Submit(request);
        }

        /// <summary>The work at the halyard is done: store or restore the sail. True when the sail changed.</summary>
        internal bool ApplySailStorage(SailStorageTask request)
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

            if (changed)
                Plugin.Instance?.RequestVesselScan();
            return changed;
        }

        private void AddStowedSailData(StowedSailSaveData data)
        {
            EnsureCurrentVesselKey();
            Vessels.AddStowed(data);
        }

        private void RemoveStowedSailData(string sailIdentifier)
        {
            EnsureCurrentVesselKey();
            Vessels.RemoveStowed(sailIdentifier);
        }

        public bool TryAddNavigateRequest(Instrument instrument, out string reason, bool requireTool = true, bool allowQueue = false, bool requireTimeWindow = true) =>
            TryAddNavigateRequest(instrument, out reason, requireTool, allowQueue, requireTimeWindow, null);

        private bool TryAddNavigateRequest(Instrument instrument, out string reason, bool requireTool, bool allowQueue, bool requireTimeWindow, IReadOnlyList<Instrument> instead)
        {
            reason = null;
            if (Tasks == null)
            {
                reason = "No task board.";
                return false;
            }

            if (!allowQueue && NavigateTasks.Any())
            {
                reason = "Navigator is already plotting.";
                return false;
            }

            var navigator = Navigator;
            // Chart work (NavigatorMapTask) gives way to a reading: the board preempts it.
            bool onlyCharting = IsCrewAvailable(navigator) && navigator.CurrentTask is NavigatorMapTask;
            // A mod's instrument can take minutes: what falls due meanwhile waits its turn.
            bool takingSights = allowQueue && navigator?.CurrentTask is NavigateTask t && t.TakingSights;
            if (!IsCrewAssignable(navigator) && !onlyCharting && !takingSights)
            {
                reason = "Navigator is not available.";
                return false;
            }

            if (requireTimeWindow && !IsInstrumentInTimeWindow(instrument))
            {
                reason = instrument.Label + " can't be used at this time.";
                return false;
            }

            if (IsNavigationToolOnCooldown(instrument))
            {
                reason = instrument.Label + " exhausted for now.";
                return false;
            }

            if (!instrument.IsOurs)
            {
                reason = ModInstruments.TryFindItems(instrument, out var items, out string missing)
                    ? ModInstruments.WhyNot(instrument, items) : "Can't find " + missing + " nearby!";
                if (reason != null)
                    return false;
            }
            else if (requireTool && !HasNavigationTool(instrument))
            {
                reason = "Can't find " + instrument.Label.ToLowerInvariant() + " nearby!";
                return false;
            }

            Tasks.Submit(new NavigateTask(instrument, RecordNavigationResult, requireTimeWindow, instead));
            return true;
        }

        /// <summary>Why an instrument that is aboard can't be used at this moment, whoever is navigator; null when it can.</summary>
        internal string WhyInstrumentNotReady(Instrument instrument) =>
            !IsInstrumentInTimeWindow(instrument) ? instrument.Label + " can't be used at this time."
            : IsNavigationToolOnCooldown(instrument) ? instrument.Label + " exhausted for now." : null;

        // What each instrument does is the core's (Instruments); this reads the game for it.
        public bool IsInstrumentInTimeWindow(Instrument instrument) =>
            Sun.sun != null && instrument.WorksAt(Sun.sun.localTime);

        public bool HasNavigationTool(Instrument instrument)
        {
            if (!instrument.IsOurs)
                return ModInstruments.TryFindItems(instrument, out _, out _);
            return LocatorUtils.findItem(new[] { instrument.ItemName })[0];
        }

        public bool IsNavigationToolOnCooldown(Instrument instrument) => NavigatorLog.IsToolOnCooldown(instrument.Id);

        public float GetNavigationToolCooldownProgress(Instrument instrument) =>
            NavigatorLog.ToolCooldownProgress(instrument.Id);

        public void RecordNavigationResult(NavigationResult result)
        {
            NavigatorLog.StartToolCooldown(result.Instrument.Id, result.Instrument.SpentHours);

            if (result.IsFailure)
            {
                AddNavigationResult(result.FailureMessage);
                string msg = result.FailureMessage.ToLowerInvariant();
                PublishNavigationReading(result, true, msg.Contains("storm") ? "storm" : msg.Contains("rain") ? "rain" : "weather", null);
                return;
            }

            if (result.HasSpeed)
            {
                string label = " " + result.Instrument.Label + "\n";
                NavigatorLog.AddResultReplacing(result.Header + "\n" + result.SpeedText, r => r.Contains(label));
                RecordChipLogReading(result);
                // Dead reckoning (docs/DeadReckoning.md): the leg since the last reading, on the ship's head.
                NavigatorMapService.Instance?.Reckoning.OnChipReading(result);
                PublishNavigationReading(result, false, null, null);
                return;
            }

            var fix = AddToSession(result);
            if (fix != null)
                RecordFix(fix, result);
        }

        /// <summary>
        /// A position the Captain worked out, written in the navigator's log: a fix as any reading makes, on the voyage track and the
        /// reckoning, or on the chart of the island she is moored at (then <paramref name="island"/> is its name). A fix of its
        /// own, so that it corrects what is there and isn't averaged with it. False with no ship to record it for.
        /// </summary>
        internal bool RecordCaptainsEntry(float? latitude, float? longitude, out string island)
        {
            island = null;
            if (!latitude.HasValue && !longitude.HasValue || CrewBoatContextResolver.GetActiveWorldBoat() == null)
                return false;
            var reading = new NavigationResult(Instruments.CaptainsEntry, GetCurrentLocalDay(), GetCurrentLocalHour(),
                latitude.HasValue, latitude ?? 0f, longitude.HasValue, longitude ?? 0f, HasNavigationTimekeepingDevice())
            {
                TakenBy = "the Captain", TakerClaimedIntelligence = 7, Precision = NavigationRules.CaptainsEntryPrecision,
            };
            NavigatorLog.Sessions.End();
            var fix = AddToSession(reading);
            NavigatorLog.Sessions.End();
            if (fix == null)
                return false;
            island = RecordFix(fix, reading);
            return true;
        }

        // The reading joins its session, and what the session comes to is the fix everything keeps.
        private SightFix AddToSession(NavigationResult reading)
        {
            var maps = NavigatorMapService.Instance;
            return NavigatorLog.Sessions.Add(reading, CrewReactions.GameHoursNow, CurrentVesselKey, IsCurrentBoatMooredOrAnchored(), Aids(), maps?.Track);
        }

        // What the navigator goes by besides the readings themselves.
        private SightAids Aids() => new SightAids
        {
            Chains = NavigatorMapService.Instance?.Reckoning.Log.Chains,
            Estimate = TryGetNavigatorPosition(out float latitude, out float longitude) ? (latitude, longitude) : ((double, double)?)null,
            Knots = !IsCurrentBoatMooredOrAnchored() && TryGetLastChipLogReading(out float knots, out _) ? knots : 0,
        };

        /// <summary>Puts a session's fix in every record, and tells of <paramref name="reading"/>, which it was worked out with. Returns the island it charted, if any.</summary>
        private string RecordFix(SightFix fix, NavigationResult reading)
        {
            NavigatorLog.AddFix(fix);
            RecordLastNavigatorFix(fix.Result);
            NavigatorMapService.Instance?.Reckoning.OnFix(fix);
            string plotted = RecordSightFix(fix, fix.Session.moored, out string plottedKey);
            PublishNavigationReading(reading, false, null, plotted, plottedKey, fix);
            return plotted;
        }

        // ------------------------------------------------------------------ other mods' instruments

        /// <summary>The session a reading by this navigator would join now, or null.</summary>
        internal SightSessionSaveData SessionToJoin(Crewman navigator) =>
            NavigatorLog.Sessions.Joined(navigator?.Name, CrewReactions.GameHoursNow, CurrentVesselKey, IsCurrentBoatMooredOrAnchored());

        // Where a navigator with no idea how a mod's instrument works puts the ship, off the truth: the same for a session.
        private string _lostSession;
        private double _lostLatitude, _lostLongitude;

        /// <summary>
        /// The navigator reads one measurement of a mod's instrument: the truth, misread as their Intelligence has it. It
        /// joins the session; <see cref="RecordSights"/> records what that comes to when the turn is over. Null when it gave
        /// no line; <paramref name="failed"/>: nor will another, the mod's code having failed or the ship being gone.
        /// </summary>
        internal SightFix TakeSight(NavigateTask task, Measurement measurement, out NavigationResult reading, out bool failed)
        {
            reading = null;
            failed = true;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (boat == null || measurement == null)
                return null;
            var navigator = task.Navigator;
            int intelligence = navigator?.Intelligence ?? 3;
            bool lost = intelligence <= 1;
            if (lost && (_lostSession == null || SessionToJoin(navigator)?.name != _lostSession))
            {
                _lostLatitude = (rng.NextDouble() * 2.0 - 1.0) * NavigationRules.LostDegrees;
                _lostLongitude = (rng.NextDouble() * 2.0 - 1.0) * NavigationRules.LostDegrees;
            }
            var coords = FloatingOriginManager.instance.GetGlobeCoords(boat);
            var at = ModInstruments.AtThisTime(task.Instrument, measurement);
            if (!ModInstruments.TryRead(task.Instrument, measurement, at, coords.z, coords.x, lost ? _lostLatitude : 0, lost ? _lostLongitude : 0, out double read))
                return null;
            failed = false;
            if (read < measurement.Lowest || read > measurement.Highest)
                return null;
            read += (rng.NextDouble() * 2.0 - 1.0) * measurement.Precision * NavigationRules.MisreadTimes(intelligence);
            if (measurement.WrapsAt > 0)
                read -= measurement.WrapsAt * Math.Floor(read / measurement.WrapsAt);
            bool latitude = measurement.Kind == MeasurementKind.Latitude, longitude = measurement.Kind == MeasurementKind.Longitude;
            reading = new NavigationResult(task.Instrument, GetCurrentLocalDay(), GetCurrentLocalHour(),
                latitude, latitude ? (float)read : 0f, longitude, longitude ? (float)read : 0f, HasNavigationTimekeepingDevice())
            {
                TakenBy = navigator?.Name, TakerClaimedIntelligence = navigator?.EstimatedStat("I") ?? 5,
                Precision = measurement.Precision, Measured = measurement.Name, Line = ApiHost.LineOf(measurement, read, at),
            };
            var fix = AddToSession(reading);
            if (lost)
                _lostSession = fix?.Name;
            return fix;
        }

        /// <summary>A mod's instrument is put away: the session's fix is recorded, and its readings told of as one.</summary>
        internal void RecordSights(Instrument instrument, SightFix fix, NavigationResult last, IReadOnlyList<SightReadingSaveData> taken)
        {
            NavigatorLog.StartToolCooldown(instrument.Id, instrument.SpentHours);
            var sum = SightSessionLog.Combine(last, taken, fix.Hours, Aids()).Result;
            sum.Measured = string.Join(", ", taken.Select(r => r.measured).Where(m => m != null).Distinct());
            RecordFix(fix, sum);
        }

        // For the navigator's calls (Speech/RoleWatch): the reading, a failure, or the island it plotted.
        internal void PublishNavigationReading(NavigationResult result, bool failed, string reason, string island, string islandKey = null, SightFix fix = null) =>
            CrewRuntime.Publish(new NavigationReading
            {
                CrewId = Navigator?.Id,
                Method = result.Instrument.EventName,
                InstrumentId = result.Instrument.Id,
                InstrumentName = result.Instrument.Label,
                Session = fix?.Name,
                SessionShape = fix?.Shape ?? SightShape.None,
                Measured = result.Measured,
                SessionHasLatitude = fix?.Result.HasLatitude ?? false,
                SessionLatitude = fix?.Result.Latitude ?? 0,
                SessionHasLongitude = fix?.Result.HasLongitude ?? false,
                SessionLongitude = fix?.Result.Longitude ?? 0,
                SessionErrorDegrees = fix != null ? NavigationRules.FixErrorDegrees(fix.Result) : 0,
                SessionReadings = fix?.Session.readings.ToList(),
                Failed = failed,
                Reason = reason,
                HasLatitude = !failed && result.HasLatitude,
                Latitude = result.Latitude,
                HasLongitude = !failed && result.HasLongitude,
                Longitude = result.Longitude,
                Island = island,
                IslandKey = island != null ? islandKey : null,
                ErrorDegrees = !failed && (result.HasLatitude || result.HasLongitude) ? NavigationRules.FixErrorDegrees(result) : 0,
                Hours = CrewReactions.GameHoursNow,
                HasSpeed = !failed && result.HasSpeed,
                Knots = result.Knots,
            });

        private void RecordChipLogReading(NavigationResult result)
        {
            var vesselData = GetCurrentVesselData();
            if (vesselData == null)
                return;
            vesselData.chipLogKnots = result.Knots;
            vesselData.chipLogHours = Math.Max(1e-3, CrewReactions.GameHoursNow);
        }

        /// <summary>The navigator's latest chip log reading on this vessel: knots as read, and game hours when.</summary>
        public bool TryGetLastChipLogReading(out float knots, out double gameHours)
        {
            var vesselData = GetCurrentVesselData();
            knots = vesselData?.chipLogKnots ?? 0f;
            gameHours = vesselData?.chipLogHours ?? 0;
            return gameHours > 0;
        }

        // Keeps the latest reading of each coordinate separately, since some tools
        // (quadrant, chronometer) only measure one of them.
        private void RecordLastNavigatorFix(NavigationResult result)
        {
            var vesselData = GetCurrentVesselData();
            if (vesselData != null)
                vesselData.lastNavigatorFix = NavigationRules.RecordFix(vesselData.lastNavigatorFix, result, CrewReactions.GameHoursNow);
        }

        public bool TryGetLastNavigatorFix(out float latitude, out float longitude)
        {
            var fix = GetCurrentVesselData()?.lastNavigatorFix;
            latitude = fix != null ? fix.latitude : 0f;
            longitude = fix != null ? fix.longitude : 0f;
            return fix != null && fix.hasLatitude && fix.hasLongitude;
        }

        /// <summary>
        /// Where the navigator puts the ship now: their dead reckoning (docs/DeadReckoning.md) when it runs later than the
        /// last full fix, else that fix. <paramref name="reckoned"/> says which. What the pilot steers a destination by,
        /// so a half-day-old fix doesn't hold her on a course the reckoning already knows is wrong.
        /// </summary>
        public bool TryGetNavigatorPosition(out float latitude, out float longitude, out bool reckoned)
        {
            reckoned = false;
            bool hasFix = TryGetLastNavigatorFix(out latitude, out longitude);
            var fix = GetCurrentVesselData()?.lastNavigatorFix;
            var reckoning = NavigatorMapService.Instance?.Reckoning;
            if (reckoning != null && reckoning.TryCurrentPosition(out float lat, out float lon, out double hours) && DeadReckoningLog.IsNewer(hours, fix))
            {
                latitude = lat;
                longitude = lon;
                reckoned = true;
                return true;
            }
            return hasFix;
        }

        public bool TryGetNavigatorPosition(out float latitude, out float longitude) =>
            TryGetNavigatorPosition(out latitude, out longitude, out _);

        /// <summary>
        /// As <see cref="TryGetNavigatorPosition(out float, out float, out bool)"/>, with when it dates from (game hours: the
        /// fix's later coordinate, or the reckoning's last leg) and, for a reckoned one, how far it may be off (degrees).
        /// </summary>
        internal bool TryGetNavigatorPosition(out float latitude, out float longitude, out bool reckoned, out double hours, out float errorDegrees)
        {
            hours = 0;
            errorDegrees = 0f;
            if (!TryGetNavigatorPosition(out latitude, out longitude, out reckoned))
                return false;
            if (reckoned)
            {
                var open = NavigatorMapService.Instance?.Reckoning.Log.Open;
                hours = DeadReckoningRules.EndHours(open);
                errorDegrees = DeadReckoningRules.ErrorDegrees(open);
            }
            else
            {
                var fix = GetCurrentVesselData()?.lastNavigatorFix;
                hours = fix != null ? Math.Max(fix.latitudeHours, fix.longitudeHours) : 0;
                errorDegrees = fix != null && fix.errorsKnown ? Math.Max(fix.latitudeErrorDegrees, fix.longitudeErrorDegrees) : NavigationRules.UnknownFixErrorDegrees;
            }
            return true;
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

        // Puts the fix on the track and the chart of the island she lies at. Returns the island's name when it charted
        // one (moored or anchored by it), else null.
        private string RecordSightFix(SightFix fix, bool moored, out string islandKey)
        {
            islandKey = null;
            // Lines alone chart no island, and place nothing when the navigator has no idea where she is.
            if (!fix.HasCoordinate && (moored || !fix.CanBeTracked))
                return null;
            IslandHorizon island = null;
            var place = NavigationRules.Place(fix.Session.noon, fix.HasPosition, moored, moored && TryFindNearbyIsland(out island));
            if (place.ShipLog)
            {
                var entry = fix.TrackEntry(fix.HasPosition || !fix.HasCoordinate ? null : ReckonedOther(fix.Result));
                var vesselData = GetCurrentVesselData();
                if (vesselData != null)
                    NavigationRules.RecordInShipLog(vesselData.navigatorShipLog, entry);
                // The voyage track follows the Captain across vessels (navigator maps, fix reports).
                NavigatorMapService.Instance?.RecordOnTrack(entry.Clone());
            }
            if (place.Island && island != null)
            {
                AddIslandMapMeasurement(island, fix);
                NavigatorMapService.Instance?.OnIslandCharted(island, fix.Result.Instrument);
                islandKey = LookoutVisibility.GetIslandKey(island);
                return GetNavigatorMapIslandName(island);
            }
            return null;
        }

        // The coordinate a lone latitude or longitude leaves out, as the navigator puts it now: where the reckoning it
        // just corrected starts again, else the last fix's. Null when they have no idea.
        private float? ReckonedOther(NavigationResult lone)
        {
            var open = NavigatorMapService.Instance?.Reckoning.Log.Open;
            if (open != null && open.anchorAbsolute && DeadReckoningRules.TryPosition(open, out float latitude, out float longitude))
                return lone.HasLatitude ? longitude : latitude;
            var last = GetCurrentVesselData()?.lastNavigatorFix;
            if (last == null || !(lone.HasLatitude ? last.hasLongitude : last.hasLatitude))
                return null;
            return lone.HasLatitude ? last.longitude : last.latitude;
        }

        private void AddIslandMapMeasurement(IslandHorizon island, SightFix fix)
        {
            var result = fix.Result;
            NavigatorLog.AddIslandSight(LookoutVisibility.GetIslandKey(island), GetNavigatorMapIslandName(island), new IslandSight
            {
                Day = result.Day, Hours = fix.Hours, Session = fix.Name,
                HasLatitude = result.HasLatitude, Latitude = result.Latitude,
                HasLongitude = result.HasLongitude, Longitude = result.Longitude,
                Navigator = result.TakenBy, ClaimedIntelligence = result.TakerClaimedIntelligence,
                ErrorDegrees = result.OwnErrorDegrees, DialMinutes = result.DialMinutes,
                Method = fix.Instruments,
            });
        }

        // The port's name, else the name in the game's working name ("island 5 A (clear mind)" is Clear Mind).
        private static string GetNavigatorMapIslandName(IslandHorizon island) => IslandNaming.DisplayName(island);

        internal static bool TryFindNearbyIsland(out IslandHorizon nearest)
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

        internal static bool IsCurrentBoatMooredOrAnchored()
        {
            var context = CrewBoatContextResolver.Resolve();
            if (context == null)
                return false;

            var mooringRopes = context.TopBoat
                ? context.TopBoat.GetComponent<BoatMooringRopes>()
                : null;

            if (mooringRopes == null && context.WorldBoat)
                mooringRopes = context.WorldBoat.GetComponentInParent<BoatMooringRopes>();

            return mooringRopes != null && IsMooredOrAnchored(mooringRopes);
        }

        // Being hauled on her anchor she isn't lying to it: only her lines count.
        private static bool IsMooredOrAnchored(BoatMooringRopes mooringRopes) =>
            KedgeOperation.IsKedge(mooringRopes.anchor)
                ? mooringRopes.ropes != null && mooringRopes.ropes.Any(r => r && r.IsMoored())
                : mooringRopes.AnyRopeMoored();

        public void AddNavigationMessage(string text)
        {
            AddNavigationResult(text);
        }

        private void AddNavigationResult(string text) => NavigatorLog.AddResult(text);

        // The chip log reads the water, so weather doesn't stop it; the game has no currents, so speed through the water
        // is speed over the ground.
        private NavigationResult ReadChipLog(Crewman navigator)
        {
            Rigidbody body = WindAngleUtils.GetSailInfoBoatRigidbody(WindAngleUtils.GetSailInfoBoatTransform());
            Vector3 v = body != null ? body.velocity : Vector3.zero;
            v.y = 0f;
            double knots = ChipLogRules.Reading(v.magnitude, navigator?.Intelligence ?? 3, rng.NextDouble() * 2.0 - 1.0);
            return NavigationResult.Speed(GetCurrentLocalDay(), GetCurrentLocalHour(), (float)knots, HasNavigationTimekeepingDevice());
        }

        /// <summary>The chip log heaved between two sights with a mod's instrument.</summary>
        internal void ReportChipLog(Crewman navigator)
        {
            if (CrewBoatContextResolver.GetActiveWorldBoat() != null)
                RecordNavigationResult(ReadChipLog(navigator));
        }

        /// <summary>A reading is done: work out what the navigator found, with an error that shrinks with intelligence.</summary>
        internal void ReportNavigationReading(NavigateTask nav)
        {
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (boat == null)
                return;

            var coords  = FloatingOriginManager.instance.GetGlobeCoords(boat);
            float trueLat = coords.z;
            float trueLon = coords.x;

            if (nav.Instrument.MeasuresSpeed)
            {
                nav.OnComplete?.Invoke(ReadChipLog(nav.Navigator));
                return;
            }

            var weatherState = WeatherUtils.GetWeatherState();

            if (nav.Instrument.NeedsSky && weatherState >= WeatherState.Rain)
            {
                nav.OnComplete?.Invoke(NavigationResult.Failure(nav.Instrument,
                    weatherState == WeatherState.Rain ? "the rain" : weatherState == WeatherState.Storm ? "the storm" : "the weather"));
                return;
            }

            int intel    = nav.Navigator?.Intelligence ?? 3;
            float maxErr = NavigationRules.MaxErrorDegrees(intel);
            float latErr = (float)(rng.NextDouble() * 2.0 - 1.0) * maxErr;
            float lonErr = (float)(rng.NextDouble() * 2.0 - 1.0) * maxErr;

            var result = new NavigationResult(
                nav.Instrument,
                GetCurrentLocalDay(), GetCurrentLocalHour(),
                nav.CanEstimateLatitude,  trueLat + (nav.CanEstimateLatitude  ? latErr : 0f),
                nav.CanEstimateLongitude, trueLon + (nav.CanEstimateLongitude ? lonErr : 0f),
                HasNavigationTimekeepingDevice())
            {
                TakenBy = nav.Navigator?.Name,
                TakerClaimedIntelligence = nav.Navigator?.EstimatedStat("I") ?? 5,
            };
            nav.OnComplete?.Invoke(result);
        }

        /// <summary>Lanterns on this vessel that a light (or extinguish) order would change, with no task on them yet.</summary>
        internal List<LanternTask> NewLanternTasks(bool lightState)
        {
            var tasks = new List<LanternTask>();
            foreach (var lantern in CrewLanternService.FindCurrentVesselLanterns())
            {
                var task = new LanternTask(lantern, lightState);
                if (!task.IsDone() && !HasPendingLanternRequest(lantern))
                    tasks.Add(task);
            }
            return tasks;
        }

        /// <summary>Puts one task per lantern on the board; see <see cref="CrewCommands.Lanterns"/>.</summary>
        internal int AddLanternTasks(List<LanternTask> tasks)
        {
            if (Tasks == null)
                return 0;
            foreach (var task in tasks)
                Tasks.Submit(task);
            return tasks.Count;
        }

        private void AddLanternRefillTask(LanternRefillTask task, bool byQuartermaster)
        {
            if (Tasks == null || task.IsDone() || HasPendingLanternRefillRequest(task.Lantern))
                return;

            // The hourly scan is the quartermaster's; a forced scan runs inside its own command.
            Tasks.Submit(task, byQuartermaster ? Core.CommandSource.Crew("quartermaster") : (Core.CommandSource?)null);
            CrewLanternService.TraceRefill("Queued request lantern='" + task.LanternName + "' fuel='" + task.FuelName + "'.");
        }

        public int ForceLanternRefillScan()
        {
            CrewLanternService.TraceRefill("Developer force scan requested.");
            return QueueLanternRefillRequests(requireAwakeQuartermaster: false, trace: true);
        }

        private bool HasPendingLanternRequest(ShipItemLight lantern)
        {
            return lantern && Tasks != null && Tasks.OfType<LanternTask>().Any(r => r.Lantern == lantern);
        }

        private bool HasPendingLanternRefillRequest(ShipItemLight lantern)
        {
            return lantern && Tasks != null && Tasks.OfType<LanternRefillTask>().Any(r => r.Lantern == lantern);
        }

        public void AddHaulSellTask(HaulSellTask task)
        {
            if (task == null || Tasks == null || HasPendingHaulSellRequest(task.Item))
                return;

            Tasks.Submit(task);
        }

        public bool CanStartStewardPhilosophy()
        {
            return Tasks != null
                && ActiveStewardPhilosophyTask == null
                && FreshestCrewman(ShipRole.Steward) != null
                && !PlayerWaitingState.IsActive;
        }

        public void StartStewardPhilosophy()
        {
            if (!CanStartStewardPhilosophy())
                return;

            var steward = FreshestCrewman(ShipRole.Steward);
            var task = Tasks.Submit(new StewardPhilosophyTask());
            if (!Tasks.AssignNow(task, steward))
                Tasks.Cancel(task, "the steward is busy");
        }

        public void AddHaulLoadTask(HaulLoadTask task)
        {
            if (task == null || Tasks == null || HasPendingHaulLoadRequest(task.Item))
            {
                task?.Abort("already queued");
                return;
            }

            Tasks.Submit(task);
        }

        public bool HasPendingHaulLoadRequest(ShipItem item)
        {
            return item
                && HaulLoadTasks.Any(r => r.Item == item);
        }

        public bool TryCancelHaulLoadRequestForItem(ShipItem item)
        {
            if (!item)
                return false;

            var task = HaulLoadTasks.FirstOrDefault(r => r.Item == item && !r.Cancelling);
            if (task == null)
                return false;

            Tasks.Cancel(task);
            return true;
        }

        public bool HasPendingHaulSellRequest(ShipItem item)
        {
            return item
                && HaulSellTasks.Any(r => r.Item == item);
        }

        public bool TryCancelHaulSellRequestForItem(ShipItem item)
        {
            if (!item)
                return false;

            var task = HaulSellTasks.FirstOrDefault(r => r.Item == item && !r.Cancelling);
            if (task == null)
                return false;

            Tasks.Cancel(task);
            return true;
        }

        public bool HasPendingMooringRequest(MooringSide side)
        {
            return MooringTasks.Any(r => r.Side == side);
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

            var excluded = MooringTasks
                .Where(r => r.TargetRope != null)
                .Select(r => r.TargetRope)
                .ToList();

            var reserved = MooringTasks
                .Where(r => r.PlannedDock != null)
                .Select(r => r.PlannedDock)
                .ToList();

            // Pair every line with its cleat now, while the vessel lies as she does, so they can't end up crossed.
            if (Tasks == null || !MooringLocator.TryFindUncrossedPairs(side, excluded, reserved, out var pairs))
                return;

            foreach (var pair in pairs)
                Tasks.Submit(new MooringTask(side, pair.Rope.Rope, MooringRequestKind.Moor, pair.Dock.Mooring));
        }

        public void AddUnmooringRequests(MooringSide side)
        {
            if (HasPendingMooringRequest(side))
                return;

            var excluded = MooringTasks
                .Where(r => r.TargetRope != null)
                .Select(r => r.TargetRope)
                .ToList();

            if (Tasks == null || !MooringLocator.TryFindMooredRopes(side, excluded, out var ropes))
                return;

            foreach (var rope in ropes)
                Tasks.Submit(new MooringTask(side, rope.Rope, MooringRequestKind.Unmoor));
        }

        public void AddMooringOrUnmooringRequests(MooringSide side)
        {
            if (CanAddUnmooringRequest(side))
                AddUnmooringRequests(side);
            else
                AddMooringRequests(side);
        }

        /// <summary>Cancels every board task of one kind (a family switched off, the player went ashore, a save).</summary>
        public void CancelBoardTasks<T>(string reason) where T : CrewTask
        {
            if (Tasks == null)
                return;
            foreach (var task in Tasks.OfType<T>().ToList())
                Tasks.Cancel(task, reason);
        }

        public void CancelStewardPhilosophy()
        {
            CancelBoardTasks<StewardPhilosophyTask>("stopped");
        }

        // suppress: the player refused (moved), so leave them be for a while.
        public void CancelStewardTuckIn(bool suppress)
        {
            if (ActiveStewardTuckInTask == null)
                return;

            CancelBoardTasks<StewardTuckInTask>(suppress ? "the player moved away" : "stopped");
            if (suppress)
                _stewardTuckInSuppressedUntilGameHours = GetCurrentGameHours() + StewardRules.TuckInSuppressGameMinutes / 60f;
        }

        /// <summary>The steward is putting the player to bed: where to walk them back to when they are roused.</summary>
        internal void NoteTuckedIn(TuckInOrigin origin) => _tuckInOrigin = origin;

        /// <summary>The steward got the player up: no carrying them straight back to bed, tired as they may be.</summary>
        internal void NoteRoused()
        {
            _rousePending = false;
            _tuckInOrigin = null;
            _stewardTuckInSuppressedUntilGameHours = GetCurrentGameHours() + StewardRules.RousedTuckInSuppressGameMinutes / 60f;
        }

        // Rouse: the hour passing with the player in bed calls for it, once; it stands until a steward is free to do it or
        // the player gets up. The hour is followed whatever the player does, so lying down after it waits for tomorrow.
        private void TickRouseAlarm()
        {
            bool passed = Sun.sun != null && _rouseAlarm.Advance(Sun.sun.localTime, Settings.Steward.RouseHour);
            if (!GameState.inBed)
            {
                _rousePending = false;
                _tuckInOrigin = null;
            }
            else if (passed && Settings.Steward.RouseEnabled)
                _rousePending = true;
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
            if (HaulSellTasks.Any() || HaulLoadTasks.Any())
            {
                _haulSellSaveSuspendFrame = Time.frameCount;
                foreach (var task in HaulSellTasks)
                    task.SuspendForSave();
                foreach (var task in HaulLoadTasks)
                    task.SuspendForSave();
            }

            CancelBoardTasks<StewardFoodTask>("the game is saving");
            CancelBoardTasks<StewardWaterTask>("the game is saving");
            // Whatever the steward carries goes back where it was; the order carries on from what is saved.
            Galley.SuspendForSave();
            LooseFood.SuspendForSave();

            CancelStewardPhilosophy();
            CancelStewardTuckIn(suppress: false);
            CancelBoardTasks<StewardRouseTask>("the game is saving");
        }

        // Called once the game has captured item state for the save.
        public void ResumeHaulSellRequestsAfterSave()
        {
            _haulSellSaveSuspendFrame = -1;
            foreach (var task in HaulSellTasks)
                task.ResumeAfterSave();
            foreach (var task in HaulLoadTasks)
                task.ResumeAfterSave();
        }

        private void TickSteward()
        {
            TickRouseAlarm();
            if (Sun.sun != null && _rottenAlarm.Advance(Sun.sun.localTime, StewardSettings.ThrowOutRottenHour))
                _rottenRoundDue = true;

            if (!IsPlayerEmbarkedOnActiveVessel())
            {
                CancelStewardSurvivalRequests();
                return;
            }

            if (PlayerNeeds.instance == null)
                return;

            var steward = FreshestCrewman(ShipRole.Steward);
            if (steward == null)
                return;

            if (_rousePending && Tasks != null && ActiveStewardRouseTask == null && !GameState.recovering)
            {
                var rouse = Tasks.Submit(new StewardRouseTask(_tuckInOrigin), Core.CommandSource.Crew("steward"));
                if (!Tasks.AssignNow(rouse, steward))
                    Tasks.Cancel(rouse, "the steward is busy");
                return;
            }

            if (Tasks != null && ShouldStartStewardTuckIn() && TryFindStewardTuckInBed(out var tuckInBed))
            {
                var tuckIn = Tasks.Submit(new StewardTuckInTask(tuckInBed), Core.CommandSource.Crew("steward"));
                if (!Tasks.AssignNow(tuckIn, steward))
                    Tasks.Cancel(tuckIn, "the steward is busy");
                return;
            }

            // Cut short (the Captain ashore), the round stays due and starts again.
            if (_rottenRoundDue && !Settings.Steward.ThrowOutRotten)
                _rottenRoundDue = false;
            if (_rottenRoundDue && !Galley.Busy<RottenFoodJob>())
                Galley.StartRottenRound(() => _rottenRoundDue = false);

            // When the player needs what is the core's (step 6: StewardRules); finding it on board is ours. The Dining
            // Style says whether it is set before them (the old tasks) or offered with a hail (the galley's rounds).
            if (StewardRules.NeedsWater(PlayerNeeds.water, Settings.Steward)
                && !StewardWaterTasks.Any() && !Galley.Pending("water")
                && Time.realtimeSinceStartup >= _nextStewardWaterSourceScanRealtime)
            {
                if (Tasks != null && TryFindStewardWaterSource(out var waterBarrel))
                {
                    // Taken by the freshest free steward on the next assignment pass.
                    if (Settings.Steward.IsHailed(DiningCategory.Water))
                        Galley.OfferWater(waterBarrel, PlayerNeeds.water);
                    else
                        Tasks.Submit(new StewardWaterTask(waterBarrel), Core.CommandSource.Crew("steward"));
                }
                else
                    _nextStewardWaterSourceScanRealtime = Time.realtimeSinceStartup + StewardRules.SourceScanCooldownSeconds;
            }

            if (StewardRules.NeedsFood(PlayerNeeds.food, Settings.Steward)
                && !StewardFoodTasks.Any() && !Galley.Pending("food")
                && Time.realtimeSinceStartup >= _nextStewardFoodSourceScanRealtime)
            {
                // Meals: a soup on the stove feeds the Captain (unless they are starving meanwhile).
                bool souping = Galley.Busy<SoupJob>();
                if (souping && PlayerNeeds.food > StewardStarvingPercent)
                    return;
                if (!souping && Settings.Steward.PreferSoup && TryStartStewardSoup("a single item instead"))
                    return;

                if (Tasks != null && TryFindStewardFoodSource(out var food))
                {
                    if (Settings.Steward.IsHailed(DiningCategory.Food))
                        Galley.OfferFood(food);
                    else
                        Tasks.Submit(new StewardFoodTask(food), Core.CommandSource.Crew("steward"));
                }
                else if (!souping && !Settings.Steward.PreferSoup && TryStartStewardSoup("nothing else"))
                {
                    // Single items first, but none to bring: the soup in the pot (or one made of what's left).
                }
                else
                    _nextStewardFoodSourceScanRealtime = Time.realtimeSinceStartup + StewardRules.SourceScanCooldownSeconds;
            }
        }

        /// <summary>Below this the Captain gets a single item even while a soup cooks.</summary>
        private const float StewardStarvingPercent = 10f;
        /// <summary>A soup that couldn't be made is tried again after this long.</summary>
        private const float StewardSoupRetrySeconds = 120f;
        private float _nextStewardSoupRealtime;

        /// <summary>
        /// Starts a soup for the hungry Captain, unless one was started or refused lately; false if it can't be made now.
        /// A started one counts too: a soup that fails while being put on (food that won't go in, a pot taken) would
        /// otherwise be planned again the next second, drawing fresh water for the pot every round.
        /// </summary>
        private bool TryStartStewardSoup(string otherwise)
        {
            if (Time.realtimeSinceStartup < _nextStewardSoupRealtime)
                return false;
            string missing = Galley.StartSoup(Core.CommandSource.Crew("steward"));
            _nextStewardSoupRealtime = Time.realtimeSinceStartup + StewardSoupRetrySeconds;
            if (missing == null)
                return true;
            CrewDebugLog.Debug("Galley", "no soup for the hungry Captain (" + missing + "): " + otherwise);
            return false;
        }

        private bool ShouldStartStewardTuckIn() =>
            ActiveStewardTuckInTask == null
            && ActiveStewardRouseTask == null
            && Time.realtimeSinceStartup >= _nextStewardTuckInBedScanRealtime
            && StewardRules.ShouldTuckIn(Settings.Steward, PlayerNeeds.sleep, GetCurrentGameHours(),
                _stewardTuckInSuppressedUntilGameHours, CanPlayerBeCarriedToBed());

        private static bool CanPlayerBeCarriedToBed() =>
            !GameState.inBed
            && !GameState.sleeping
            && !GameState.recovering
            && !GameState.currentlyLoading
            && !GameState.onRatlines
            && !GameState.inCursorMenu
            && !PlayerSwimming.swimming
            && !PlayerWaitingState.IsActive
            && Refs.observerMirror != null
            && Refs.charController != null;

        // The free bed nearest the player, a bed they reserved for themselves first, one kept for a crewman last. Beds
        // claimed by sleeping crew are left alone.
        private bool TryFindStewardTuckInBed(out Component bed)
        {
            bed = null;
            float bestDistance = float.MaxValue;
            int bestRank = int.MinValue;
            Vector3 playerPosition = Refs.observerMirror.transform.position;
            foreach (var candidate in LocatorUtils.FindBedsOnBoat())
            {
                if (SleepTasks.Any(s => s.AssignedBed == candidate))
                    continue;

                int rank = IsBedReserved(candidate) ? 1 : BedCrew(candidate) != null ? -1 : 0;
                if (rank < bestRank)
                    continue;
                float distance = (candidate.transform.position - playerPosition).sqrMagnitude;
                if (distance < bestDistance || rank > bestRank)
                {
                    bestDistance = distance;
                    bestRank = rank;
                    bed = candidate;
                }
            }

            if (bed == null)
                _nextStewardTuckInBedScanRealtime = Time.realtimeSinceStartup + StewardRules.SourceScanCooldownSeconds;
            return bed != null;
        }

        private void CancelStewardSurvivalRequests()
        {
            CancelStewardTuckIn(suppress: false);
            CancelBoardTasks<StewardRouseTask>("the player is not aboard");

            CancelBoardTasks<StewardWaterTask>("the player is not aboard");
            CancelBoardTasks<StewardFoodTask>("the player is not aboard");
            // Lanterns are the ship's, not the player's: the crew aboard keep tending them while the player is ashore.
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

            foreach (var candidate in OwnedItems.Of<ShipItemBottle>())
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

            return IsItemOnActiveVessel(bottle, context) && Api.CrewStores.MayUse(bottle, Api.StoreUse.Drink);
        }

        private bool TryFindStewardFoodSource(out ShipItem food)
        {
            food = null;
            if (!TryGetActiveVesselItemContext(out var vesselContext))
                return false;

            var scanContext = new StewardFoodSourceScanContext(vesselContext);
            var options = OwnedItems.Of<ShipItemFood>()
                .Where(candidate => CanStewardServe(candidate, scanContext) && !HasActiveStewardFoodRequest(candidate)
                                    && !Galley.IsClaimed(candidate))
                .Select(candidate => new FoodOption<ShipItem>(candidate, candidate.GetEnergyPerBite(),
                    GetFoodProteinPerBite(candidate), GetFoodVitaminsPerBite(candidate), SpoiledOf(candidate)))
                .Concat(Api.CrewStores.ModFood()
                    .Where(f => !HasActiveStewardFoodRequest(f.Key) && !Galley.IsClaimed(f.Key))
                    .Select(f => new FoodOption<ShipItem>(f.Key, f.Value.Energy, f.Value.Protein, f.Value.Vitamins)));
            return StewardRules.TryChooseFood(options, PlayerNeeds.protein, PlayerNeeds.vitamins, out food);
        }

        private static float SpoiledOf(ShipItem food)
        {
            var state = food ? food.GetComponent<FoodState>() : null;
            return state ? state.spoiled : 0f;
        }

        /// <summary>Rotten food is never served: eating it makes the Captain hungrier (ShipItemFood.EatFood).</summary>
        internal static bool IsRotten(ShipItem food) => SuppliesRules.IsRotten(SpoiledOf(food));

        internal static float GetFoodProteinPerBite(ShipItemFood food)
        {
            if (food == null)
                return 0f;

            float protein = food.GetProtein();
            ApplyFoodAmountAndSpoilage(food, ref protein);
            return protein;
        }

        internal static float GetFoodVitaminsPerBite(ShipItemFood food)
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

        private bool HasActiveStewardFoodRequest(ShipItem food)
        {
            return food != null && StewardFoodTasks.Any(r => r.Food == food);
        }

        // Renamed from IsStewardFoodSource, which Bundle Up patches by name to keep the steward off hanging bundles:
        // StoredGoods handles those.
        private static bool CanStewardServe(ShipItemFood food, StewardFoodSourceScanContext context)
        {
            if (food == null || !food.sold || food.held != null || food.health <= 0f)
                return false;

            var good = food.GetComponent<Good>();
            if (good != null && good.GetMissionIndex() > -1)
                return false;

            if (StoredGoods.Pieces(food) == 0 || !Api.CrewStores.MayUse(food, Api.StoreUse.Eat))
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
            foreach (var food in OwnedItems.Of<ShipItemFood>())
            {
                if (!CanStewardServe(food, scanContext))
                    continue;

                string name = GetFoodDisplayName(food);
                int pieces = StoredGoods.Pieces(food);
                if (IsFoodInCrate(food))
                {
                    unsealedCrateFoodCount += pieces;
                    IncrementCount(crateCounts, name, pieces);
                }
                else
                {
                    looseFoodCount += pieces;
                    IncrementCount(looseCounts, name, pieces);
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

        private static void IncrementCount(Dictionary<string, int> counts, string name, int by)
        {
            counts.TryGetValue(name, out int count);
            counts[name] = count + by;
        }

        private static List<string> FormatFoodScanLines(Dictionary<string, int> counts)
        {
            return counts
                .OrderBy(kv => kv.Key)
                .Select(kv => kv.Value + " x " + kv.Key)
                .ToList();
        }

        internal static bool TryGetUnsealedFoodCrate(ShipItem food, out CrateInventory crate)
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

            foreach (var candidate in OwnedItems.Of<CrateInventory>())
            {
                if (IsUnsealedFoodCrate(candidate, saveable.currentCrateId, food, vesselContext))
                {
                    crate = candidate;
                    return true;
                }
            }

            return false;
        }

        private static bool IsUnsealedFoodCrate(CrateInventory crate, int crateId, ShipItem food, ActiveVesselItemContext context)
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

        /// <summary>
        /// What the Captain has to eat and drink aboard (crew speech: the quartermaster's and steward's warnings): the
        /// water in the steward's barrels (sips), the food's energy (as eaten), and whether anything in reach supplies
        /// vitamins or protein. Food in sealed crates counts towards the energy (it can be opened), not the nutrients.
        /// False when there is no active vessel.
        /// </summary>
        /// <summary>
        /// The Captain's provisions aboard the active vessel. <paramref name="foodEnergy"/> is loose food and food in
        /// opened crates; <paramref name="sealedFoodEnergy"/> is what still-sealed crates hold (the game only creates
        /// those items when the seal is broken, so they are counted from the crate's amount and contained prefab).
        /// </summary>
        internal static bool TryGetSupplies(out float waterUnits, out float foodEnergy, out float sealedFoodEnergy, out bool hasVitamins, out bool hasProtein)
        {
            waterUnits = 0f;
            foodEnergy = 0f;
            sealedFoodEnergy = 0f;
            hasVitamins = hasProtein = false;
            if (!TryGetActiveVesselItemContext(out var vessel))
                return false;

            foreach (var bottle in OwnedItems.Of<ShipItemBottle>())
                if (IsStewardWaterSource(bottle, vessel))
                    waterUnits += bottle.health;

            var crates = new Dictionary<int, ShipItemCrate>();
            foreach (var crate in OwnedItems.Of<CrateInventory>())
            {
                var saveable = crate.GetComponent<SaveablePrefab>();
                var shipCrate = crate.GetComponent<ShipItemCrate>();
                if (saveable != null && shipCrate != null && IsItemOnActiveVessel(shipCrate, vessel))
                    crates[saveable.instanceId] = shipCrate;
            }

            var scan = new StewardFoodSourceScanContext(vessel);
            foreach (var food in OwnedItems.Of<ShipItemFood>())
            {
                if (food == null || !food.sold || food.health <= 0f)
                    continue;
                var good = food.GetComponent<Good>();
                if (good != null && good.GetMissionIndex() > -1)
                    continue;
                bool inReach = CanStewardServe(food, scan);
                bool sealedAboard = !inReach && IsFoodInCrate(food) && crates.ContainsKey(food.GetComponent<SaveablePrefab>().currentCrateId);
                if (!inReach && !sealedAboard)
                    continue;
                var state = food.GetComponent<FoodState>();
                foodEnergy += StoredGoods.Pieces(food) * FoodAsEaten(food, food.amount, state != null ? state.spoiled : 0f);
                if (inReach && GetFoodVitaminsPerBite(food) > 0f) hasVitamins = true;
                if (inReach && GetFoodProteinPerBite(food) > 0f) hasProtein = true;
            }
            foreach (var food in Api.CrewStores.ModFood())
            {
                foodEnergy += StoredGoods.Pieces(food.Key) * SuppliesRules.FoodPerEnergy * food.Value.Energy;
                if (food.Value.Vitamins > 0f) hasVitamins = true;
                if (food.Value.Protein > 0f) hasProtein = true;
            }

            foreach (var crate in crates.Values)
            {
                if (crate == null || !crate.sold || crate.amount < 1f)
                    continue;
                var good = crate.GetComponent<Good>();
                if (good != null && good.GetMissionIndex() > -1)
                    continue;
                var prefab = crate.GetContainedPrefab();
                var contained = prefab != null ? prefab.GetComponent<ShipItemFood>() : null;
                // Smoked goods come out of the crate cooked (ShipItemCrate.UnsealCrate).
                if (contained != null)
                    sealedFoodEnergy += Mathf.Floor(crate.amount)
                        * FoodAsEaten(contained, crate.smokedFood && contained.GetComponent<CookableFood>() ? 1.01f : contained.amount, 0f);
            }
            return true;
        }

        private static readonly HarmonyLib.AccessTools.FieldRef<ShipItemFood, float> RawEnergyMult =
            HarmonyLib.AccessTools.FieldRefAccess<ShipItemFood, float>("rawEnergyMult");

        /// <summary>The food the Captain would gain from eating it as it is (raw food gives a fraction, rotten food none).</summary>
        private static float FoodAsEaten(ShipItemFood food, float cooked, float spoiled) =>
            SuppliesRules.FoodPerEnergy * EnergyAsEaten(food, cooked, spoiled);

        internal static float EnergyAsEaten(ShipItemFood food, float cooked, float spoiled) =>
            SuppliesRules.EnergyAsEaten(food.GetEnergyPerBite(), RawEnergyMult(food), cooked, spoiled);

        /// <summary>What the food in the steward's reach would give the Captain: loose or in opened crates, not rotten.</summary>
        internal static Nutrition NutritionAboard()
        {
            float energy = 0f, protein = 0f, vitamins = 0f;
            if (TryGetActiveVesselItemContext(out var vessel))
            {
                var scan = new StewardFoodSourceScanContext(vessel);
                foreach (var food in OwnedItems.Of<ShipItemFood>())
                {
                    if (!CanStewardServe(food, scan))
                        continue;
                    var state = food.GetComponent<FoodState>();
                    float spoiled = state != null ? state.spoiled : 0f;
                    if (spoiled > SuppliesRules.RottenAbove)
                        continue;
                    int pieces = StoredGoods.Pieces(food);
                    energy += pieces * EnergyAsEaten(food, food.amount, spoiled);
                    protein += pieces * GetFoodProteinPerBite(food);
                    vitamins += pieces * GetFoodVitaminsPerBite(food);
                }
                foreach (var food in Api.CrewStores.ModFood())
                {
                    int pieces = StoredGoods.Pieces(food.Key);
                    energy += pieces * food.Value.Energy;
                    protein += pieces * food.Value.Protein;
                    vitamins += pieces * food.Value.Vitamins;
                }
            }
            return new Nutrition(energy, protein, vitamins);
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
                foreach (var crate in OwnedItems.Of<CrateInventory>())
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
            // How many bail is the core's (step 6: MaintenanceRules). A bail by hand stops at 5%; ordering one below
            // that finished at once and was re-ordered every tick (seen in the trace, step 4), so from 5% down only
            // the bilge pumps are worked.
            bool pumpsOnly = waterLevel <= MaintenanceRules.BailDoneLevel;
            int pumps = pumpsOnly && waterLevel > 0f ? BailTask.UsablePumps(damage).Count : 0;
            int targetRequests = MaintenanceRules.BailersWanted(waterLevel, Crew.Count(IsDeckhandCapable), pumps,
                Settings.Maintenance, out bool wakeSleepers,
                Api.CrewUpkeep.ThresholdScale(Api.UpkeepWork.Bail, waterLevel));
            if (wakeSleepers)
                WakeSleepingDeckhands();

            if (targetRequests <= 0)
                return;

            if (Tasks == null)
                return;
            int currentRequests = Tasks.OfType<BailTask>().Count(b => !pumpsOnly || b.UsesPump);
            if (currentRequests >= targetRequests)
                return;

            string bilge = "bilge " + (waterLevel * 100f).ToString("0") + "%";
            using (DiagnosticRecorder.BeginOrder(OrderSource.Crew, "Quartermaster", "Bail (" + bilge + ")"))
            using (CrewRuntime.BeginCommand(Core.CommandSource.Crew("quartermaster"), "maintenance.bail", bilge))
            {
                for (int i = currentRequests; i < targetRequests; i++)
                    Tasks.Submit(NewBailTask(damage));
            }
        }

        /// <summary>
        /// Every <see cref="MaintenanceRules.CaulkScanIntervalSeconds"/>, an awake quartermaster looks the hull over
        /// and, once its uncaulked damage reaches the threshold, caulks it with oakum aboard (one caulking at a time).
        /// </summary>
        private void TickQuartermasterCaulking()
        {
            if (!MaintenanceCaulkEnabled || Tasks == null || Time.realtimeSinceStartup < _nextCaulkScanRealtime)
                return;
            _nextCaulkScanRealtime = Time.realtimeSinceStartup + MaintenanceRules.CaulkScanIntervalSeconds;

            if (Tasks.OfType<CaulkHullTask>().Any()
                || !Crew.Any(c => c.Role == ShipRole.Quartermaster && IsCrewAvailable(c)))
                return;

            var damage = GetCurrentBoatDamage();
            if (damage == null
                || !MaintenanceRules.CaulkWanted(damage.hullDamage, damage.oakum, damage.waterUnitsCapacity, Settings.Maintenance,
                    Api.CrewUpkeep.ThresholdScale(Api.UpkeepWork.Caulk,
                        MaintenanceRules.UncaulkedDamage(damage.hullDamage, damage.oakum, damage.waterUnitsCapacity))))
                return;

            var oakum = FindOakumAboard();
            if (oakum == null)
            {
                CrewDebugLog.Debug("Caulk", "Hull wants caulking (damage " + damage.hullDamage.ToString("0.###")
                    + ", oakum " + damage.oakum.ToString("0.##") + ") but there is no oakum aboard.");
                return;
            }

            string hull = "hull " + (MaintenanceRules.UncaulkedDamage(damage.hullDamage, damage.oakum, damage.waterUnitsCapacity) * 100f)
                .ToString("0") + "% uncaulked";
            using (DiagnosticRecorder.BeginOrder(OrderSource.Crew, "Quartermaster", "Caulk (" + hull + ")"))
            using (CrewRuntime.BeginCommand(Core.CommandSource.Crew("quartermaster"), "maintenance.caulk", hull))
                Tasks.Submit(new CaulkHullTask(damage, oakum));
        }

        /// <summary>Usable oakum aboard, the emptiest first so part-used oakum is finished before a new one is opened.</summary>
        internal static ShipItemOakum FindOakumAboard() =>
            OwnedItems.Of<ShipItemOakum>()
                .Where(CaulkHullTask.IsUsable)
                .OrderBy(o => o.amount)
                .FirstOrDefault();

        internal BoatDamage CurrentBoatDamage => GetCurrentBoatDamage();

        private void WakeSleepingDeckhands()
        {
            foreach (var sleep in SleepTasks
                .Where(r => r.AssignedCrewman != null && r.AssignedCrewman.Role == ShipRole.Deckhand)
                .ToList())
            {
                CancelSleepRequest(sleep, "woken to bail");
            }
        }

        /// <summary>
        /// The next bailer's job: a bilge pump nobody is queued at first, then a free bucket, then a mug.
        /// </summary>
        internal BailTask NewBailTask(BoatDamage damage)
        {
            var queued = Tasks?.OfType<BailTask>().ToList() ?? new List<BailTask>();
            var pump = BailTask.UsablePumps(damage).FirstOrDefault(p => !queued.Any(b => b.Pump == p));
            return pump != null ? new BailTask(damage, pump) : new BailTask(damage, GetNextBailToolUnits());
        }

        private float GetNextBailToolUnits()
        {
            int bucketCount = LocatorUtils.findItemCounts(new[] { "bucket" })[0];
            int bucketUsersQueued = Tasks?.OfType<BailTask>().Count(r => !r.UsesPump && r.UnitsPerScoop >= MaintenanceRules.BucketUnits) ?? 0;
            return MaintenanceRules.ScoopUnits(bucketCount, bucketUsersQueued);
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
                || !Crew.Any(c => c.Role == ShipRole.Quartermaster))
                return;

            bool wantedLit = MaintenanceRules.LanternsWanted(Sun.sun.localTime, Settings.Maintenance);
            // While the Captain sleeps, hours pass in seconds: the lanterns are set at once (checked every tick), so
            // a Captain woken in the night finds them already lit, and at dawn already out.
            if (GameState.sleeping && SetLanternsWhileCaptainSleeps(wantedLit))
                return;
            if (Time.realtimeSinceStartup < _nextLanternAutoScanRealtime)
                return;
            _nextLanternAutoScanRealtime = Time.realtimeSinceStartup + MaintenanceRules.LanternScanIntervalSeconds;
            _lastLanternWantedLit = wantedLit;
            var lanternTasks = NewLanternTasks(wantedLit);
            if (lanternTasks.Count == 0)
                return;
            using (CrewRuntime.BeginCommand(Core.CommandSource.Crew("quartermaster"),
                wantedLit ? "lanterns.light" : "lanterns.extinguish", lanternTasks.Count + " lantern(s)"))
                AddLanternTasks(lanternTasks);
        }

        /// <summary>
        /// The Captain is asleep: every lantern aboard goes straight to the wanted state, with no walk to it, and
        /// queued lantern work that would undo it is dropped. False (normal automation goes on) with no deckhand aboard
        /// to have done it.
        /// </summary>
        private bool SetLanternsWhileCaptainSleeps(bool wantedLit)
        {
            if (!Crew.Any(IsDeckhandCapable))
                return false;

            _lastLanternWantedLit = wantedLit;
            _nextLanternAutoScanRealtime = 0f;
            if (Tasks != null)
                foreach (var task in Tasks.OfType<LanternTask>().Where(t => t.LightState != wantedLit).ToList())
                    Tasks.Cancel(task, wantedLit ? "lighting time" : "extinguishing time");

            int changed = 0;
            foreach (var lantern in CrewLanternService.FindCurrentVesselLanterns().ToList())
            {
                if (CrewLanternService.IsLanternLit(lantern) == wantedLit || (wantedLit && lantern.health <= 0f))
                    continue;
                CrewLanternService.SetLight(lantern, wantedLit);
                changed++;
            }
            if (changed > 0)
                CrewDebugLog.Debug("Lanterns", (wantedLit ? "Lit " : "Put out ") + changed
                    + " lantern(s) at once while the Captain slept.");
            return true;
        }

        private void TickLanternRefillScan()
        {
            if (!MaintenanceLanternRefillEnabled || Sun.sun == null)
                return;

            float currentGameHours = GetCurrentGameHours();
            if (!MaintenanceRules.IsRefillScanDue(_lastLanternRefillScanGameHours, currentGameHours))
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
                    + " openRequests=" + (Tasks?.OfType<LanternRefillTask>().Count() ?? 0) + ".");
            }

            var usedFuel = (Tasks?.OfType<LanternRefillTask>() ?? Enumerable.Empty<LanternRefillTask>())
                .Where(r => r.Fuel)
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
                AddLanternRefillTask(new LanternRefillTask(lantern, fuel), requireAwakeQuartermaster);
                queued++;
            }

            if (trace || DeveloperMode.IsEnabled)
                CrewLanternService.TraceRefill("Scan finished. scanned=" + scanned + " needsRefill=" + needsRefill + " queued=" + queued + ".");

            return queued;
        }

        public void CancelSquareTrimRequest(SquareTrimTask request) => Tasks?.Cancel(request);

        // The first officer's timed orders and when standing orders fire are core services (step 6:
        // FirstOfficerSchedule, StandingOrderDirector); this carries them out.
        private void TickFirstOfficer()
        {
            if (Sun.sun == null)
                return;

            float currentLocalTime = Sun.sun.localTime;
            float currentGameHours = GetCurrentGameHours();
            var firstOfficer = Crew.FirstOrDefault(c => c.Role == ShipRole.ChiefOfficer && IsCrewAvailable(c));
            // Mods' routines (docs/CrewApi.md): run while she has a first officer, passed over while not.
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.ModRoutines"))
                CrewRuntime.Current?.Core.Routines.Advance(currentGameHours, firstOfficer != null, Core.ApiHost.ReportFailure);
            if (firstOfficer == null)
            {
                _firstOfficerSchedule.Observe(currentLocalTime);
                return;
            }

            RotateWatchCrew();
            TickHeelWatch();

            bool autoTrimAllowed = (FirstOfficerAutoTrimEnabled || (DockingOrder.Current?.WantsTrim ?? false) || (PutToSeaOrder.Current?.WantsTrim ?? false)) && !IsFirstOfficerAutoTrimSuppressed();
            // Changing tack, a trim that falls due waits as it does for any sail work.
            bool sailsQuiet = AreSailsQuiet() && !Tack.Active;
            foreach (float hour in _firstOfficerSchedule.SightHours(currentLocalTime, Instruments.OrderHours))
                CommandNavigationAt(hour);
            foreach (var order in _firstOfficerSchedule.Advance(currentLocalTime, currentGameHours, autoTrimAllowed, sailsQuiet))
            {
                switch (order)
                {
                    case FirstOfficerOrder.MidnightReading: CommandNavigationAt(0f); break;
                    case FirstOfficerOrder.NoonReading: CommandNavigationAt(12f); break;
                    case FirstOfficerOrder.NavigatorToBed: SendNavigatorToSleep(); break;
                    case FirstOfficerOrder.WakeNavigator: WakeNavigatorIfRested(); break;
                    case FirstOfficerOrder.ChipLogReading: CommandChipLogReading(); break;
                    case FirstOfficerOrder.TrimAllSails:
                        // The round after a heel watch ran out opens the next. If the limit bound last time, the sail
                        // plan takes this round too: a max-forward trim would heel her more, only to be undone.
                        bool planTrims = HeelTrim.OwnsTrim;
                        if (Settings.FirstOfficer.MaxHeelEnabled && !_heelWatch.IsOpen)
                        {
                            planTrims = HeelTrim.LimitBoundLastPlan;
                            _heelWatch.Open(AutoTrimWatchSeconds);
                            HeelTrim.BeginRound();
                            CrewDebugLog.Info("AutoTrim", "New trim round: keeping the heel limit.");
                        }
                        else if (Settings.FirstOfficer.MaxHeelEnabled ? AutoTrimWatchSeconds <= 0f : HeelTrim.Wanted)
                            HeelTrim.BeginRound();   // always watching: each round still measures its reach afresh
                        if (planTrims)
                        {
                            // The heel limit binds: the sail plan sets every trim (a max-forward trim would heel her more).
                            CrewDebugLog.Debug("AutoTrim", "Trim all sails: left to the heel limit's sail plan.");
                            break;
                        }
                        using (DiagnosticRecorder.BeginOrder(OrderSource.AutoTrim, "First Officer", "Trim all sails"))
                            QueueAutoTrimAllSails(firstOfficer, out _);
                        break;
                }
            }

            TickFirstOfficerStandingOrders(currentGameHours);

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.HeelTrim"))
            {
                if (Tack.Active)
                    HeelTrim.StandBy();
                else
                    HeelTrim.Tick(firstOfficer, autoTrimAllowed && _heelWatch.IsOpen, !IsFirstOfficerAutoTrimSuppressed());
            }
        }

        // ------------------------------------------------------------------ changing tack (docs/TackStandingOrders.md)

        /// <summary>Pre-Tack and Post-Tack orders: while a tack is under way the other automatic sail work is held.</summary>
        internal TackDirector Tack => _tack ?? (_tack = new TackDirector(this));
        private TackDirector _tack;

        internal bool FirstOfficerOnDuty => Crew.Any(c => c.Role == ShipRole.ChiefOfficer && IsCrewAvailable(c));

        /// <summary>Any sail of hers has orders saved for the state.</summary>
        internal bool HasStandingOrders(StandingOrderWindState state) =>
            allSails.Any(s => TryGetStandingOrderTargets(state, s, out _));

        /// <summary>
        /// Issues Pre-Tack or Post-Tack orders. <paramref name="given"/> gets the work put on the board for them;
        /// <paramref name="awaited"/> that and any standing orders' work still to do, which the helm waits for too.
        /// </summary>
        internal void IssueTackOrders(StandingOrderWindState state, List<CrewTask> given, List<CrewTask> awaited)
        {
            var before = new HashSet<CrewTask>(Tasks != null ? Tasks.Tasks : Enumerable.Empty<CrewTask>());
            IssueStandingOrdersForWindState(state);
            if (Tasks == null)
                return;
            foreach (var task in Tasks.Tasks)
            {
                if (task.Status == Core.CrewTaskStatus.Finished || !IsStandingOrderWork(task))
                    continue;
                awaited?.Add(task);
                if (!before.Contains(task))
                    given?.Add(task);
            }
        }

        /// <summary>The tack is over: the orders for the wind she has, whether or not they were the last ones issued.</summary>
        internal void IssueClosingOrders(StandingOrderWindState state)
        {
            _standingOrderDirector.Settle(state);
            IssueStandingOrdersForWindState(state);
        }

        private static bool IsStandingOrderWork(CrewTask task) =>
            task is SailWorkTask work ? IsStandingOrderRequest(work)
            : task is LateenDipTask dip ? dip.CommandPrefix != null
                && dip.CommandPrefix.StartsWith("Standing Order", StringComparison.Ordinal)
            : task is LateenSetTask set && set.CommandPrefix != null
                && set.CommandPrefix.StartsWith("Standing Order", StringComparison.Ordinal);

        private static bool IsAutomatic(Core.CommandSource issuer) =>
            Core.TaskBoard.OrderRank(issuer) < Core.TaskBoard.OrderRank(Core.CommandSource.Player());

        /// <summary>Takes auto-trim's work (not the Captain's trims, nor a lateen in the middle of a dip) off the board.</summary>
        internal void CancelAutomaticTrimWork()
        {
            if (Tasks == null)
                return;
            foreach (var task in Tasks.Tasks.Where(t => t.Status != Core.CrewTaskStatus.Finished
                         && t.Priority == TrimTask.PriorityAutoTrim && IsSailWork(t) && t.Replaceable && IsAutomatic(t.Issuer)).ToList())
            {
                CrewDebugLog.Debug("AutoTrim", task.Label + ": cancelled, changing tack.");
                Tasks.Cancel(task, "changing tack");
            }
        }

        // Auto-trim switched on (or loaded on): a trim round at once, a fresh heel watch, and the heel limit's lines
        // measured from where they stand now.
        private void BeginAutoTrim()
        {
            _heelWatch.Open(AutoTrimWatchSeconds);
            _firstOfficerSchedule.RequestTrimNow();
            HeelTrim?.BeginInvocation();
        }

        // Only a heel limit needs watching: without one a trim round is a single look at the sails. Only real seconds of
        // normal-speed play count: not paused, sleeping, waiting or in fast time (auto-trim is held then).
        private void TickHeelWatch()
        {
            float now = Time.unscaledTime;
            float dt = Mathf.Clamp(now - _heelWatchLastRealTime, 0f, 2f);
            _heelWatchLastRealTime = now;
            if (!FirstOfficerAutoTrimEnabled || !HeelTrim.Wanted)
            {
                _heelWatch.Close();
                return;
            }
            // No time limit (the config's 0, or validation): always watching. So too while keeping the flotilla together,
            // or setting back sail taken in for it, with no heel limit: that has no rounds.
            if (AutoTrimWatchSeconds <= 0f || !Settings.FirstOfficer.MaxHeelEnabled)
            {
                _heelWatch.Open(0f);
                return;
            }
            bool worthALook = HeelTrim.ReefsWorthALook();
            if (Time.timeScale <= 0f || IsFirstOfficerAutoTrimSuppressed())
                return;
            if (_heelWatch.IsOpen)
            {
                if (!_heelWatch.Tick(dt))
                    return;
                if (HeelTrim.KeepWatching())
                {
                    _heelWatch.Open(AutoTrimWatchSeconds);
                    CrewDebugLog.Info("AutoTrim", "Heel watch kept open: reefs still to shake out.");
                }
                else
                    CrewDebugLog.Info("AutoTrim", "Heel watch over; auto-trim stays on for the next round.");
            }
            else if (worthALook && !Tack.Active)
            {
                _heelWatch.Open(AutoTrimWatchSeconds);
                HeelTrim.BeginRound();
                CrewDebugLog.Info("AutoTrim", "She is pressed less than when she was reefed: minding the heel again to shake out reefs.");
            }
        }

        /// <summary>
        /// Auto-trim work (trim rounds, their hand-offs, the heel limit's trims) on a furled sail is cancelled: nothing
        /// to trim, and deckhands walking to it waste their time. Left alone: halyard work, and anything on a sail an
        /// order is about to hoist.
        /// </summary>
        private void CancelAutoTrimOnFurledSails()
        {
            if (Tasks == null)
                return;
            List<CrewTask> cancel = null;
            foreach (var task in Tasks.Tasks)
            {
                if (task.Status == Core.CrewTaskStatus.Finished || task.Priority != TrimTask.PriorityAutoTrim || !task.Replaceable)
                    continue;
                var sail = AutoTrimSail(task);
                var real = sail?.getRealSail();
                if (real == null || real.currentUnroll >= 0.05f)
                    continue;
                var halyard = sail.getHalyardWinch();
                if (task is SailWorkTask work && work.Targets.Any(t => t?.Winch != null && halyard && t.Winch.rope == halyard.rope))
                    continue;
                if (halyard && halyard.rope != null && Tasks.Tasks.Any(t => t != task && t.Status != Core.CrewTaskStatus.Finished
                        && t is SailWorkTask w && w.Targets.Any(x => x?.Winch != null && x.Winch.rope == halyard.rope)))
                    continue;
                (cancel ?? (cancel = new List<CrewTask>())).Add(task);
            }
            if (cancel == null)
                return;
            foreach (var task in cancel)
            {
                CrewDebugLog.Debug("AutoTrim", task.Label + ": the sail is furled; cancelled.");
                Tasks.Cancel(task);
            }
        }

        private static ICommonSailActions AutoTrimSail(CrewTask task)
        {
            switch (task)
            {
                case TrimTask t: return t.Sail;
                case JibTrimTask j: return j.Sail;
                case SquareTrimTask q: return q.Sail;
                case LateenWorkTask l: return l.Sail;
                case SailWorkTask w: return w.Sail;
                default: return null;
            }
        }

        private static bool IsFirstOfficerAutoTrimSuppressed()
        {
            return PlayerWaitingState.IsActive
                || (DockingOrder.Current?.SailsStruck ?? false)
                || GameState.sleeping
                || Time.timeScale > 1.1f;
        }

        private void TickFirstOfficerStandingOrders(float currentGameHours)
        {
            TickStandingOrdersStoodDown();
            if (!StandingOrdersActive)
            {
                ResetStandingOrdersRuntimeState();
                return;
            }

            float? wind = WindAngleUtils.TryGetApparentWindAngle(out float apparentWindAngle) ? apparentWindAngle : (float?)null;
            float? heel = WindAngleUtils.TryGetHeelAngle(out float heelAngle) ? heelAngle : (float?)null;
            var damage = GetCurrentBoatDamage();
            float? water = damage != null ? damage.waterLevel * 100f : (float?)null;
            // Changing tack the wind's orders wait, and until she has got under way when putting to sea; with sail struck to dock
            // they would set it again.
            bool struck = DockingOrder.Current?.SailsStruck ?? false;
            bool holdWind = Tack.Active || struck || (PutToSeaOrder.Current?.GettingUnderWay ?? false);
            var issued = _standingOrderDirector.Tick(currentGameHours, wind, heel, water, holdWind, ModTriggers);
            WakeCaptainFor(issued.Concat(_standingOrderDirector.Superseded));
            foreach (var state in issued)
            {
                IssueStandingOrdersForWindState(state);
                if (StandingOrderStates.IsSpecialTrigger(state))
                    StartTriggerOperations(state);
            }
            // Nor are they made up for once she lies at the quay.
            if (struck && wind.HasValue)
                _standingOrderDirector.Settle(StandingOrderStates.Classify(wind.Value));

            // Loading runs every halyard out and back.
            if (GameState.currentlyLoading || GameState.justStarted)
                return;
            foreach (var deployed in _standingOrderDirector.TickDeploys(allSails
                         .Where(s => s.getRealSail() != null)
                         .Select(s => new KeyValuePair<object, float>(s.getRealSail(), s.getRealSail().currentUnroll))))
            {
                // After a tack every set sail is given her heading's orders.
                if (!holdWind)
                    IssueStandingOrdersForDeployedSail(
                        allSails.First(s => ReferenceEquals(s.getRealSail(), deployed.Key)), deployed.Value);
            }
        }

        // Wake Captain (Standing Orders window): a heel trigger rings the bell for a Captain who is asleep. A gust that goes
        // straight past a trigger to a steeper one has passed both, so the gentler one's setting counts too.
        private void WakeCaptainFor(IEnumerable<StandingOrderWindState> fired)
        {
            if (!GameState.sleeping)
                return;
            foreach (var state in fired)
            {
                if (!StandingOrders.WakesCaptain(state))
                    continue;
                CrewDebugLog.Info("StandingOrders", WindAngleUtils.GetStateLabel(state) + ": waking the Captain.");
                CrewNavigationCoordinator.Instance.RingWakeCaptainBell(WindAngleUtils.GetStateLabel(state));
                return;
            }
        }

        // The operations the Captain attached to a trigger in Standing Orders (docs/CrewApi.md, First officer: operations).
        private void StartTriggerOperations(StandingOrderWindState state)
        {
            var runner = Operations;
            if (runner == null)
                return;
            foreach (var id in StandingOrders.OperationsFor(state).ToList())
            {
                if (runner.Definition(id) == null)
                {
                    CrewDebugLog.Debug(OperationLines.Phase, WindAngleUtils.GetStateLabel(state) + ": " + id + " isn't installed.");
                    continue;
                }
                if (runner.RunningOf(id) != null)
                    continue;
                if (runner.Start(id, CommandSource.StandingOrders, out string why) == null)
                    CrewDebugLog.Info(OperationLines.Phase, WindAngleUtils.GetStateLabel(state) + ": " + id + " not started: " + why + ".");
            }
        }

        // A sail has started to deploy: it takes the orders for the heading, which it was passed over for while reefed.
        private void IssueStandingOrdersForDeployedSail(ICommonSailActions sail, StandingOrderWindState state)
        {
            if (!TryGetStandingOrderTargets(state, sail, out StandingOrderTargets targets))
                return;

            // Whoever is setting it has said how much; and raising it by hand must not have the crew furl it again.
            if (targets.HasHalyard && (!targets.DeploysSail
                || HasPendingOrderFor(SailDimension.Of(new[] { sail.getHalyardWinch() }))))
            {
                targets = targets.Clone();
                targets.HasHalyard = false;
            }
            if (!targets.HasAny)
                return;

            CrewDebugLog.Debug("StandingOrders",
                "Sail '" + sail.getSailName() + "' is deploying: " + WindAngleUtils.GetStateLabel(state)
                + " targets=" + FormatStandingOrderTargets(targets));
            _standingOrderBeingGiven = state;
            using (DiagnosticRecorder.BeginOrder(OrderSource.Standing, "Standing orders",
                       WindAngleUtils.GetStateLabel(state) + " (sail deployed)"))
                QueueStandingOrderTargets(sail, targets);
        }

        // Reefed, stowed or gone: standing orders pass it over unless they set it.
        private static bool IsReefed(ICommonSailActions sail)
        {
            var real = sail.getRealSail();
            return real == null || StandingOrderTargets.IsReefed(real.currentUnroll);
        }

        private void IssueStandingOrdersForWindState(StandingOrderWindState state)
        {
            using (DiagnosticRecorder.BeginOrder(OrderSource.Standing, "Standing orders", WindAngleUtils.GetStateLabel(state)))
            {
                HeelTrim.TackOrders = StandingOrderStates.IsTackOrder(state);
                try { IssueStandingOrdersForWindStateCore(state); }
                finally { HeelTrim.TackOrders = false; }
            }
        }

        private void IssueStandingOrdersForWindStateCore(StandingOrderWindState state)
        {
            int orderCount = 0;
            ICommonSailActions firstOrdered = null;
            _standingOrderBeingGiven = state;
            CrewDebugLog.Debug("StandingOrders",
                "Issuing standing orders for " + WindAngleUtils.GetStateLabel(state) + ".");

            foreach (var sail in allSails)
            {
                if (!TryGetStandingOrderTargets(state, sail, out StandingOrderTargets targets))
                    continue;

                if (!WindAngleUtils.IsSpecialTrigger(state))
                {
                    targets = Tack.LessEmergency(sail, targets);
                    if (!targets.HasAny)
                        continue;
                }

                if (!targets.DeploysSail && IsReefed(sail))
                {
                    CrewDebugLog.Debug("StandingOrders", "Passing over '" + sail.getSailName() + "': reefed.");
                    continue;
                }

                orderCount++;
                firstOrdered = firstOrdered ?? sail;
                if (WindAngleUtils.IsSpecialTrigger(state))
                    Tack.NoteEmergency(sail, targets);
                CrewDebugLog.Debug("StandingOrders",
                    "Invoking " + WindAngleUtils.GetStateLabel(state)
                    + " for sail='" + sail.getSailName() + "' targets=" + FormatStandingOrderTargets(targets));
                QueueStandingOrderTargets(sail, targets);
            }

            // A heel standing order that orders sail work has the sails for a while; one with nothing saved leaves the
            // heel limit free to act.
            if (orderCount > 0 && StandingOrderStates.IsHeelTrigger(state))
                HeelTrim.OnHeelStandingOrder();

            if (orderCount == 0)
                CrewDebugLog.Debug("StandingOrders",
                    "No standing orders to carry out for " + WindAngleUtils.GetStateLabel(state) + ".");
            else if (!StandingOrderStates.IsTackOrder(state)) // "Ready about!" is the tack's own
                RoleWatch.OnStandingOrder(state, firstOrdered);
        }

        private void QueueStandingOrderTargets(ICommonSailActions sail, StandingOrderTargets targets)
        {
            if (sail == null || targets == null)
                return;

            // Breathing Lateens: pitch, ease and dip share the reef and sheet winches, so they are ordered together.
            if ((targets.HasPitch || targets.HasEase || targets.HasDipSide) && sail is SimpleSail lateen && BreathingLateens.Handles(lateen))
            {
                if (CanQueueLiveSailWork(lateen))
                    AddLateenOrder(lateen, "Standing Order",
                        targets.HasHalyard ? targets.Halyard : (float?)null,
                        targets.HasSimpleSheet ? targets.SimpleSheet : (float?)null,
                        targets.HasPitch ? targets.Pitch : (float?)null,
                        targets.HasEase ? targets.Ease : (float?)null,
                        targets.HasDipSide ? targets.DipSide : (int?)null);
                return;
            }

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

            SquareBrace.Fit(sail, targets.PortSheet, targets.StarboardSheet, out float port, out float starboard);
            var requestTargets = new List<WinchTarget>();
            AddStandingOrderTarget(requestTargets, sail, "Standing Order Square Port Sheet",
                sail.getPortSheetWinch(), targets.HasPortSheet, port);
            AddStandingOrderTarget(requestTargets, sail, "Standing Order Square Starboard Sheet",
                sail.getStarboardSheetWinch(), targets.HasStarboardSheet, starboard);

            if (requestTargets.Count == 0)
                return;

            AddWorkRequest(new SailWorkTask(sail, "Standing Order Square Sheet", requestTargets.ToArray())
            {
                RequiresTwoDeckhands = true
            });
        }

        // The state whose orders are being given, for those that find no rope.
        private StandingOrderWindState _standingOrderBeingGiven;

        private void NoteStandingOrderMissed(ICommonSailActions sail)
        {
            RigWatch.OnRopeMissing();
            RigWatch.OnStandingOrderMissed(sail.getRealSail(), _standingOrderBeingGiven);
        }

        /// <summary>After the sails were found on other winches: the standing orders lost to the old ones, given again.</summary>
        internal void ReissueMissedStandingOrders()
        {
            foreach (var missed in RigWatch.TakeMissed())
            {
                var sail = allSails.FirstOrDefault(s => ReferenceEquals(s.getRealSail(), missed.Key));
                if (sail == null || !TryGetStandingOrderTargets(missed.Value, sail, out StandingOrderTargets targets)
                    || (!targets.DeploysSail && IsReefed(sail)))
                    continue;
                string label = WindAngleUtils.GetStateLabel(missed.Value);
                CrewDebugLog.Debug("StandingOrders", "Giving " + label + " again for sail='" + sail.getSailName() + "': its ropes were found.");
                _standingOrderBeingGiven = missed.Value;
                using (DiagnosticRecorder.BeginOrder(OrderSource.Standing, "Standing orders", label + " (ropes found)"))
                    QueueStandingOrderTargets(sail, targets);
            }
        }

        private void AddStandingOrderTarget(List<WinchTarget> requestTargets, ICommonSailActions sail,
                                                   string commandName, GPButtonRopeWinch winch,
                                                   bool hasTarget, float target)
        {
            if (!hasTarget)
                return;

            if (winch == null || winch.rope == null)
            {
                NoteStandingOrderMissed(sail);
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
                NoteStandingOrderMissed(sail);
                LogStandingOrderSuppressed(sail, commandName, "target winch or rope missing", null);
                return;
            }

            var winchTarget = new WinchTarget(winch, target);
            if (winchTarget.IsAtTarget())
            {
                HeelTrim.OnSailOrder(sail, winchTarget, Core.CommandSource.StandingOrders);
                LogStandingOrderSuppressed(sail, commandName, "already at target", winchTarget);
                return;
            }

            AddWorkRequest(new SailWorkTask(sail, commandName, winchTarget));
        }

        private void ResetStandingOrdersRuntimeState()
        {
            _standingOrderDirector.Reset();
            _tack?.Abandon("standing orders were reset");
        }

        private void RotateWatchCrew()
        {
            if (ActivePilotTask != null
                && ActivePilotTask.AssignedCrewman.IsExhausted)
            {
                RoleWatch.OnStoodDownExhausted(ActivePilotTask.AssignedCrewman, "helm");
                StopPilot();
            }

            if (ActiveLookoutTask != null
                && ActiveLookoutTask.AssignedCrewman.IsExhausted)
            {
                RoleWatch.OnStoodDownExhausted(ActiveLookoutTask.AssignedCrewman, "lookout");
                StopLookout();
            }

            if (!Crew.Any(c => c.Role == ShipRole.ChiefOfficer))
                return;

            // The first officer keeps the helm and the watch manned (so a stood-down pilot is replaced at once).
            if (ActivePilotTask == null)
            {
                var pilot = FreshestContinuousDutyCrewman(ShipRole.Pilot);
                if (pilot != null)
                {
                    using (CrewRuntime.BeginCommand(Core.CommandSource.Crew("first officer"), "pilot.post", pilot.Name))
                        StartPilot(pilot);
                    if (ActivePilotTask?.AssignedCrewman == pilot)
                        RoleWatch.OnStation(pilot, "helm");
                }
            }

            if (ActiveLookoutTask == null)
            {
                var lookout = FreshestContinuousDutyCrewman(ShipRole.Lookout);
                if (lookout != null)
                {
                    using (CrewRuntime.BeginCommand(Core.CommandSource.Crew("first officer"), "lookout.post", lookout.Name))
                        StartLookout(lookout);
                    if (ActiveLookoutTask?.AssignedCrewman == lookout)
                        RoleWatch.OnStation(lookout, "lookout");
                }
            }
        }

        // The navigator's Allowed Instruments policy binds the First Officer's readings only: the Captain's own orders
        // (the Navigator window) go straight to TryAddNavigateRequest.
        private bool MayFirstOfficerUse(Instrument instrument) =>
            Settings.Navigator.IsAllowed(instrument) && HasNavigationTool(instrument);

        // The readings instruments are asked for at a set hour (Instrument.OrderedAt): midnight and noon, and mods' own.
        private void CommandNavigationAt(float localHour) => OrderReadings(Instruments.OrderedAt(localHour));

        /// <summary>
        /// The First Officer orders readings with those of <paramref name="wanted"/> that can be used now. Those another
        /// supersedes are left alone, and ordered after all if that comes to nothing.
        /// </summary>
        internal void OrderReadings(IEnumerable<Instrument> wanted)
        {
            if (wanted == null)
                return;
            var usable = wanted.Where(i => WhyInstrumentNotReady(i) == null && MayFirstOfficerUse(i)).ToList();
            foreach (var order in Instruments.Choose(usable))
                if (!TryAddNavigateRequest(order.Instrument, out _, requireTool: true, allowQueue: true, requireTimeWindow: true, instead: order.Instead))
                    OrderReadings(order.Instead);
        }

        // Hourly, while the navigator is free: not while asleep or off watch (the request is refused), not over
        // chart work (a reading would interrupt it every hour), and never a second one waiting.
        private void CommandChipLogReading()
        {
            var navigator = Navigator;
            if (!MayFirstOfficerUse(Instruments.ChipLog) || navigator?.CurrentTask is NavigatorMapTask
                || NavigateTasks.Any(t => t.Instrument == Instruments.ChipLog))
                return;
            if (navigator?.CurrentTask is NavigateTask turn && turn.TakingSights)
            {
                turn.HeaveLogNext();
                return;
            }
            TryAddNavigateRequest(Instruments.ChipLog, out _, requireTool: true, allowQueue: true);
        }

        // The navigator's own bed times (04:00, 14:00) and wake-ups (10:00, 20:00) keep a navigator without a shift
        // up for the noon and midnight sights. A navigator with a shift keeps the watch clock like everyone else.
        private void SendNavigatorToSleep()
        {
            var navigator = Navigator;
            if (navigator == null || navigator.Shift != CrewShift.AdHoc)
                return;
            // Chart work gives way to the watch's sleep; the chart is offered again later.
            if (navigator?.CurrentTask is NavigatorMapTask chart && IsCrewAvailable(navigator))
                Tasks?.End(chart, CrewTaskResult.Abandoned("to bed"));
            if (IsCrewAssignable(navigator))
                AddSleepRequest(navigator);
        }

        private void WakeNavigatorIfRested()
        {
            // Every rested navigator without a shift: the one asleep may be the better navigator.
            foreach (var navigator in Crew.Where(c => c.Role == ShipRole.Navigator && c.Shift == CrewShift.AdHoc).ToList())
            {
                if (!CrewRoster.IsRestedForWatch(navigator))
                    continue;
                var sleep = SleepTasks.FirstOrDefault(r => r.AssignedCrewman == navigator);
                if (sleep != null)
                    CancelSleepRequest(sleep, "rested enough for the watch");
            }
        }

        // ------------------------------------------------------------------ auto-trim
        // The first officer's trim waits until the sails have been left alone: no sail work on the board, and none
        // finished in the last FirstOfficerSchedule.QuietSailsSeconds. Sampled once a second, so a task counts as
        // finished at the first tick that no longer sees it.

        private float _lastSailWorkSeenAt = float.NegativeInfinity;

        /// <summary>Somebody is at work on a sail, or about to be.</summary>
        internal bool SailWorkUnderWay => Tasks != null && Tasks.Tasks.Any(IsSailWork);

        /// <summary>The First Officer has every set sail trimmed now, whatever the auto-trim's hours: she is leaving the quay.</summary>
        /// <param name="thinking">Some lateen still has to be thought over: ask again in a moment.</param>
        /// <returns>Anything was ordered.</returns>
        internal bool TrimAllSailsNow(out bool thinking)
        {
            using (DiagnosticRecorder.BeginOrder(OrderSource.AutoTrim, "First Officer", "Trim all sails"))
                return QueueAutoTrimAllSails(Crew.FirstOrDefault(c => c.Role == ShipRole.ChiefOfficer), out thinking);
        }

        private bool AreSailsQuiet()
        {
            if (Tasks != null && Tasks.Tasks.Any(IsSailWork))
                _lastSailWorkSeenAt = Time.time;
            return Time.time - _lastSailWorkSeenAt >= FirstOfficerSchedule.QuietSailsSeconds;
        }

        // Work on a sail's halyard or sheets, trims and stowing; not anchor work (a SailWorkTask without a sail).
        private static bool IsSailWork(CrewTask task) =>
            (task is SailWorkTask work && work.Sail != null)
            || task is TrimTask || task is JibTrimTask || task is SquareTrimTask || task is LateenWorkTask
            || task is SailStorageTask;

        /// <summary>
        /// The first officer looks the set sails over and orders a trim on each one whose sheets are far enough from
        /// their ideal lengths for them to notice (FirstOfficerSchedule.TrimNoticeThreshold, from their Wisdom).
        /// </summary>
        private bool QueueAutoTrimAllSails(Crewman officer, out bool thinking)
        {
            int wisdom = officer != null ? officer.Wisdom : 1;
            float threshold = FirstOfficerSchedule.TrimNoticeThreshold(wisdom);
            int ordered = 0;
            thinking = false;
            foreach (var sail in allSails)
            {
                var realSail = sail.getRealSail();
                if (realSail != null && realSail.currentUnroll < 0.05f)
                    continue;

                if (BreathingLateens.Handles(sail))
                {
                    thinking |= LateenTrimPlanner.LatestIdeal((SimpleSail)sail) == null;
                    if (QueueLateenAutoTrim((SimpleSail)sail, wisdom, threshold))
                        ordered++;
                    continue;
                }

                var ideal = SailTrimSolver.PlanIdeal(sail);
                float off = ideal.MaxDeviation;
                bool notices = ideal.HasMove && FirstOfficerSchedule.NoticesTrimError(wisdom, off);
                CrewDebugLog.Debug("AutoTrim",
                    sail.getSailName() + ": sheets " + (off * 100f).ToString("F0") + "% off ideal, notice threshold "
                    + (threshold * 100f).ToString("F0") + "% (Wisdom " + wisdom + ") -> " + (notices ? "trim" : "leave")
                    + "  [" + ideal + "]");
                if (!notices)
                    continue;

                int before = Tasks?.Tasks.Count ?? 0;
                if (sail is SimpleSail simple)
                {
                    AddTrimRequest(new TrimTask(simple));
                }
                else if (sail is DualSheetSail dual)
                {
                    if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Jib)
                        AddJibTrimRequest(new JibTrimTask(dual));
                    else if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
                        AddSquareTrimRequest(new SquareTrimTask(dual));
                }
                if ((Tasks?.Tasks.Count ?? 0) > before)
                    ordered++;
            }
            if (ordered > 0)
                RoleWatch.OnAutoTrim();
            return ordered > 0;
        }

        // A Breathing Lateens lateen: judged on the planner's latest ideal plan (planned in the background while
        // auto-trim is on). A yard on the bad tack (a recommended dip) is always noticed; otherwise as for any sail, by how far off it is.
        private bool QueueLateenAutoTrim(SimpleSail sail, int wisdom, float threshold)
        {
            var ideal = LateenTrimPlanner.LatestIdeal(sail);
            if (ideal == null)
            {
                LateenTrimPlanner.RequestIdeal(sail);
                CrewDebugLog.Debug("AutoTrim", sail.getSailName() + ": no recent lateen plan yet; planning");
                return false;
            }
            float off = ideal.MaxDeviation;
            bool notices = ideal.DipRecommended || (ideal.HasMove && FirstOfficerSchedule.NoticesTrimError(wisdom, off));
            CrewDebugLog.Debug("AutoTrim",
                sail.getSailName() + ": lateen " + (off * 100f).ToString("F0") + "% off ideal, notice threshold "
                + (threshold * 100f).ToString("F0") + "% (Wisdom " + wisdom + ") -> " + (notices ? "trim" : "leave")
                + "  [" + ideal + "]");
            if (!notices)
                return false;
            int before = Tasks?.Tasks.Count ?? 0;
            AddLateenTrimRequest(new LateenTrimTask(sail));
            return (Tasks?.Tasks.Count ?? 0) > before;
        }

        private void TickShiftSchedule()
        {
            if (Sun.sun == null)
                return;

            if (!EnsureFirstOfficerShiftAuthority())
                return;

            foreach (var passed in _watchClock.Advance(Sun.sun.localTime))
            {
                switch (passed)
                {
                    case WatchEvent.DayWatchBegins: BeginShiftChange(CrewShift.Day); break;
                    case WatchEvent.NightWatchToBed: SendShiftToSleep(CrewShift.Night); break;
                    case WatchEvent.NightWatchBegins: BeginShiftChange(CrewShift.Night); break;
                    case WatchEvent.DayWatchToBed: SendShiftToSleep(CrewShift.Day); break;
                }
            }
        }

        private bool EnsureFirstOfficerShiftAuthority()
        {
            if (HasFirstOfficer)
                return true;

            ResetAllCrewShiftsToAdHoc();
            _watchClock.Reset();
            return false;
        }

        private void ResetAllCrewShiftsToAdHoc() => Roster.ResetShiftsToAdHoc();

        // The game day scrutiny last saw; -1 until the first tick after a reset or load, which only sets it (the
        // saved watch-day records carry on from there).
        private int _lastScrutinyDay = -1;

        /// <summary>
        /// First officers seeing through bluster (<see cref="BlusterScrutiny"/>): when the game day turns over, the
        /// day just ended is credited; then this second is noted against the new one.
        /// </summary>
        private void TickBlusterScrutiny()
        {
            int day = GameState.day;
            if (_lastScrutinyDay >= 0 && day > _lastScrutinyDay)
            {
                foreach (var c in BlusterScrutiny.EndDay(Roster))
                    CrewDebugLog.Debug("BlusterScrutiny", c.Name + ": bluster removed now " + c.BlusterRemoved + " (" + c.AdvertisedStatLine() + ")");
            }
            else if (day < _lastScrutinyDay)
            {
                // The clock went back (another save): start a fresh day without crediting anything.
                foreach (var c in Roster.All)
                    c.WatchDay.Begin(c.Shift);
            }
            _lastScrutinyDay = day;
            BlusterScrutiny.Observe(Roster, ShoreLeave.IsOnLeave);
        }

        private void BeginShiftChange(CrewShift newShift)
        {
            var oldPilot = ActivePilotTask?.AssignedCrewman;
            var oldLookout = ActiveLookoutTask?.AssignedCrewman;
            WakeCrewForShift(newShift);
            AssignShiftPilot(newShift);
            AssignShiftLookout(newShift);
            RoleWatch.OnShiftChange(newShift, oldPilot, ActivePilotTask?.AssignedCrewman, oldLookout, ActiveLookoutTask?.AssignedCrewman);
        }

        private void AssignShiftPilot(CrewShift shift)
        {
            if (ActivePilotTask?.AssignedCrewman?.Shift == shift)
                return;

            var pilot = FreshestCrewmanInShift(ShipRole.Pilot, shift);
            if (pilot != null)
                using (CrewRuntime.BeginCommand(Core.CommandSource.System("shift change"), "pilot.post", pilot.Name))
                    StartPilot(pilot, shiftHandoff: true);
        }

        private void AssignShiftLookout(CrewShift shift)
        {
            if (ActiveLookoutTask?.AssignedCrewman?.Shift == shift)
                return;

            var lookout = FreshestCrewmanInShift(ShipRole.Lookout, shift);
            if (lookout != null)
                using (CrewRuntime.BeginCommand(Core.CommandSource.System("shift change"), "lookout.post", lookout.Name))
                    StartLookout(lookout, suppressFirstLandBell: true);
        }

        private Crewman FreshestCrewmanInShift(ShipRole role, CrewShift shift) => Roster.Freshest(role, c => c.Shift == shift);

        private void WakeCrewForShift(CrewShift shift)
        {
            foreach (var crewman in Crew.Where(c => c.Shift == shift))
            {
                var sleep = SleepTasks.FirstOrDefault(r => r.AssignedCrewman == crewman);
                // Sent to bed by the player: they sleep on, and the watch starts without them.
                if (sleep != null && sleep.OrderedByPlayer)
                    continue;
                crewman.SetShiftSleepPending(false);
                if (sleep != null)
                    CancelSleepRequest(sleep, "their shift");
            }
        }

        private void SendShiftToSleep(CrewShift shift)
        {
            // All hands stay on duty through a panic or at battle stations.
            if (IsAlerted)
                return;

            foreach (var crewman in Roster.EndWatch(shift, StopContinuousDutyForCrewman))
                AddSleepRequest(crewman);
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

        private void UpdateShiftSleep()
        {
            foreach (var crewman in Roster.UpdateShiftSleep(GetCurrentLocalHour()))
                AddSleepRequest(crewman);
        }

        private bool IsCrewEligibleForContinuousDuty(Crewman crewman) => IsOnWatch(crewman);

        /// <summary>Not off watch: their shift is the one on now, or they are ad-hoc (always on watch).</summary>
        internal bool IsOnWatch(Crewman crewman) =>
            crewman != null && !CrewRoster.IsOffShift(crewman, GetCurrentLocalHour());

        private static bool CrossedLocalHour(float previous, float current, float hour) => WatchClock.CrossedHour(previous, current, hour);

        private static float NormalizeHour(float hour) => WatchClock.NormalizeHour(hour);

        private bool HasNavigationTimekeepingDevice()
        {
            return HasNavigationTool(Instruments.Chronometer)
                || HasNavigationTool(Instruments.Chronocompass);
        }

        private static int GetCurrentLocalDay() =>
            Sun.sun == null ? GameState.day : NavigationRules.LocalDay(GameState.day, Sun.sun.globalTime, Sun.sun.localTime);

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
            AdoptCrewAddedDirectly();
            ApplyPendingCrewActivation();

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.Panic"))
                TickPanic();

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.Operations"))
                Operations?.Tick(1.0);

            // Drain stamina at 1 unit per in-game minute. Optional config restores the old
            // behavior where actively working crew drain twice as fast.
            // Sleeping crew are exempt from drain — their stamina is handled by SleepTask.
            float deltaMinutes = 0f;
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.StaminaDrain"))
            {
                float currentTime = Sun.sun.globalTime;
                if (_lastGlobalTime >= 0f)
                {
                    float deltaHours = currentTime - _lastGlobalTime;
                    if (deltaHours < 0f) deltaHours += 24f; // midnight rollover
                    deltaMinutes = deltaHours * 60f;
                    Roster.Drain(deltaMinutes, Plugin.ExtraWorkingStaminaDrain != null && Plugin.ExtraWorkingStaminaDrain.Value);
                }
                _lastGlobalTime = currentTime;
            }
            LastTickGameMinutes = deltaMinutes;

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.ShiftSchedule"))
                TickShiftSchedule();
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.FirstOfficer"))
                TickFirstOfficer();
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.AutoTrimFurled"))
                CancelAutoTrimOnFurledSails();
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.BlusterScrutiny"))
                TickBlusterScrutiny();
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.LookoutPassiveCertaintyDecay"))
                TickLookoutPassiveCertaintyDecay();
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.LookoutGroundingRisk"))
                LookoutGroundingRisk.Tick(ActiveLookoutTask);

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.OffShiftSleepEvaluation"))
                UpdateShiftSleep();

            // Auto-trigger sleep for exhausted, unoccupied crew, but only up to the number of
            // available beds. Crew with no bed to claim stay unoccupied so the player can still
            // use them. Both Open and InProgress requests count as claimed beds.
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.AutoSleepRequests"))
            {
                BedReservations.CrewBeds beds = null;
                foreach (var c in Crew)
                {
                    if (!c.IsExhausted || c.IsOccupied) continue;
                    if (beds == null) beds = BedReservations.FindCrewBeds(BedListSeconds);
                    // Those still waiting for a bed may take one of these too.
                    var mine = beds.For(c);
                    if (SleepTasks.Count(s => s.AssignedBed == null || mine.Contains(s.AssignedBed)) >= mine.Count) continue;
                    AddSleepRequest(c);
                }
            }

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.QuartermasterBailing"))
                TickQuartermasterBailing();
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.QuartermasterCaulking"))
                TickQuartermasterCaulking();
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.LanternAutomation"))
            {
                TickLanternAutomation();
                TickLanternRefillScan();
            }
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.Steward"))
                TickSteward();


            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.AssignOpenDeckhandTasksByDistance"))
                AssignOpenDeckhandTasksByDistance();
            // What cargo work is left over, with every deckhand busy, the supercargo may pay others to do.
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.Dockhands"))
                Dockhands.Assign();

            // Board tasks (bail, swab so far): tick running ones, prune finished ones. Assignment comes below.
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.TaskBoard"))
                Tasks?.Tick(1.0);


            // Sleep tasks run on the board; hand free beds to crew still waiting for one.
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.Tick.SleepBeds"))
            {
                DisplaceCrewFromPlayerBed();
                ResettleDisplacedSleepers();
                var navCoord = CrewNavigationCoordinator.Instance;
                BedReservations.CrewBeds availableBeds = null;
                foreach (var sleep in SleepTasks.Where(s => s.WaitingForBed).ToList())
                {
                    if (availableBeds == null) availableBeds = BedReservations.FindCrewBeds(BedListSeconds);
                    var bed = availableBeds.For(sleep.AssignedCrewman).FirstOrDefault(b => !SleepTasks.Any(s => s.AssignedBed == b)
                                                             && b != ActiveStewardTuckInTask?.Bed);
                    if (bed == null) continue; // another may have one of their own
                    if (navCoord.BeginSleep(sleep, sleep.AssignedCrewman, bed))
                        sleep.BeginPositioning(bed);
                }
            }
        }

        // How old the list of all beds may be for the once-a-second checks: a bed brought aboard is noticed this late.
        private const float BedListSeconds = 5f;

        // automatic = queued by auto/shift/navigator sleep logic, which is suspended during a panic.
        // The player can still order a crewman to bed manually.
        public void AddSleepRequest(Crewman crewman, bool automatic = true)
        {
            if (crewman == null || crewman.IsOccupied || (automatic && IsAlerted) || Tasks == null)
                return;
            // A steward seeing a soup or a brew through stays up until it's done.
            if (automatic && Galley.KeepsOnDuty(crewman))
                return;
            if (SleepTasks.Any(r => r.AssignedCrewman == crewman))
                return;
            var task = Tasks.Submit(new SleepTask(crewman, orderedByPlayer: !automatic), automatic ? Core.CommandSource.System("shifts") : (Core.CommandSource?)null);
            if (!Tasks.AssignNow(task, crewman))
                Tasks.Cancel(task, crewman.Name + " is busy");
        }

        /// <summary>One ranked pass over all open work on the board: priority first, then distance (TaskBoard.Assign).</summary>
        private void AssignOpenDeckhandTasksByDistance()
        {
            // Board tasks check roles themselves, so everyone on watch joins the same pass (lantern refills for the
            // quartermaster, water and food for the steward, deck work for the deckhands).
            var eligible = Crew.Where(c => IsDeckhandCapable(c) || IsCrewAvailable(c));
            Tasks?.Assign(eligible.Cast<ICrewMember>());
        }

        // Deckhand task priorities, highest first; ties are broken by distance.
        // Throwing a mooring line: 95, never preempting (MooringTask.PriorityThrowLine).
        // Sail work: 90 (SailWorkTask). Auto-trim: 60 (TrimTask).
        // Sail storage: 50 (SailStorageTask.PrioritySailStorage)
        // Casting off: 40 (MooringTask.PriorityMooring)
        // Lanterns: 30 (LanternTask.PriorityLantern)
        // Haul & sell, haul & load: 20 (HaulSellTask, HaulLoadTask)



        // Crew woken because the Captain climbed into their bed, each with whether the player had sent them to bed,
        // until they are free to be sent to another one.
        private readonly Dictionary<Crewman, bool> _displacedSleepers = new Dictionary<Crewman, bool>();
        private readonly Dictionary<Crewman, float> _displacedSince = new Dictionary<Crewman, float>();
        // Woken from sleep (not just turned back on the way): they grumble once they are up.
        private readonly HashSet<Crewman> _displacedGrumble = new HashSet<Crewman>();
        private const float DisplacedResettleSeconds = 30f;

        /// <summary>
        /// The Captain lies down in a bed a crewman is asleep in (or walking to): the crewman gets up and looks for
        /// another bed. Called when the player enters a bed (Sleep.EnterBed) and every tick.
        /// </summary>
        internal void DisplaceCrewFromPlayerBed()
        {
            if (!GameState.inBed)
                return;
            foreach (var sleep in SleepTasks.Where(s => s.Status != CrewTaskStatus.Finished && !s.Cancelling
                                                         && s.AssignedBed != null && BedReservations.IsPlayerInBed(s.AssignedBed)).ToList())
            {
                var crewman = sleep.AssignedCrewman;
                bool wasAsleep = sleep.Asleep;
                CrewDebugLog.Debug("Beds", "Captain took the bed of crew='" + crewman?.Name + "' (" + (wasAsleep ? "asleep" : "on the way") + ")");
                CancelSleepRequest(sleep, "the Captain took their bed");
                if (crewman == null)
                    continue;
                _displacedSleepers[crewman] = sleep.OrderedByPlayer;
                _displacedSince[crewman] = Time.time;
                if (wasAsleep)
                    _displacedGrumble.Add(crewman);
            }
        }

        // Displaced crew go back to bed (another one) once the cancelled sleep has let them go.
        private void ResettleDisplacedSleepers()
        {
            if (_displacedSleepers.Count == 0)
                return;
            foreach (var crewman in _displacedSleepers.Keys.ToList())
            {
                bool expired = !Crew.Contains(crewman) || Time.time - _displacedSince[crewman] > DisplacedResettleSeconds;
                // Up (the sleep has let them go, so they can talk): a word about the Captain in their bed.
                if (!expired && _displacedGrumble.Contains(crewman) && !(crewman.CurrentTask?.IsRest ?? false))
                {
                    _displacedGrumble.Remove(crewman);
                    CrewReactions.Fire("react.bed_taken", new LineContext(), opener: crewman, who: c => c == crewman);
                }
                if (!expired && !HasLiveSleep(crewman))
                {
                    if (crewman.IsOccupied)
                        continue; // still getting up
                    AddSleepRequest(crewman, automatic: !_displacedSleepers[crewman]);
                    if (!HasLiveSleep(crewman))
                        continue; // not taken yet (a panic): try again next tick
                }
                _displacedSleepers.Remove(crewman);
                _displacedSince.Remove(crewman);
                _displacedGrumble.Remove(crewman);
            }
        }

        private bool HasLiveSleep(Crewman crewman) =>
            SleepTasks.Any(s => s.AssignedCrewman == crewman && s.Status != CrewTaskStatus.Finished && !s.Cancelling);

        public void CancelSleepRequest(SleepTask task, string reason = "woken")
        {
            Tasks?.Cancel(task, reason);
        }

        // Called every frame from Plugin.Update(). Drives the per-frame evaluation logic
        // for active trim operations.
        public void TrimTick()
        {
            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.TaskBoard"))
                Tasks?.Frame(Time.deltaTime);

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.HeelTrim"))
                _heelTrim?.Frame();

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.Tack"))
                _tack?.Frame();

            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.Mooring"))
            {
                HeaveInOperation.Frame(Time.deltaTime);
                Operations?.Frame(Time.deltaTime);   // kedging, and mods' operations
                MooringLineTender.Frame();
            }


            using (PerformanceInstrumentation.Measure("VirtualCrewManager.TrimTick.StewardTuckInRequest"))
            {
                // Moving refuses the tuck-in (the per-frame carry itself runs on the board).
                if (ActiveStewardTuckInTask != null && PlayerWaitingState.HasMotionInput())
                    CancelStewardTuckIn(suppress: true);
                // Roused and on their feet, moving means they need no walking back.
                if ((ActiveStewardRouseTask?.PlayerIsUp ?? false) && PlayerWaitingState.HasMotionInput())
                    CancelBoardTasks<StewardRouseTask>("the player moved off");
            }
        }
    }
}
