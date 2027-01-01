using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The player's standing settings for the first officer, the steward and maintenance (architecture step 6),
    /// with the rules they keep: percentages clamp to 0-100, bailing thresholds stay in order, lantern hours snap to
    /// quarter hours, and older saves get the defaults their version predates. Side effects of a change (resetting
    /// a tick's state, cancelling a tuck-in) stay with the caller.
    /// </summary>
    public sealed class CrewSettings
    {
        public FirstOfficerSettings FirstOfficer { get; } = new FirstOfficerSettings();
        public StewardSettings Steward { get; } = new StewardSettings();
        public MaintenanceSettings Maintenance { get; } = new MaintenanceSettings();
        public SupercargoSettings Supercargo { get; } = new SupercargoSettings();
        public PilotSettings Pilot { get; } = new PilotSettings();
        public LookoutSettings Lookout { get; } = new LookoutSettings();
        public NavigatorSettings Navigator { get; } = new NavigatorSettings();
        public QuartermasterSettings Quartermaster { get; } = new QuartermasterSettings();
        public FlotillaSettings Flotilla { get; } = new FlotillaSettings();

        internal static float ClampPercent(float percent) => percent < 0f ? 0f : percent > 100f ? 100f : percent;
    }

    public sealed class FirstOfficerSettings
    {
        public const int CurrentVersion = 1;

        public bool AutoTrimEnabled { get; set; } = true;
        public bool StandingOrdersEnabled { get; private set; }

        /// <summary>
        /// She is moored or anchored, so standing orders don't run, whatever the Captain's setting: otherwise the next wind
        /// shift would set sail at the quay. <see cref="StandingOrdersEnabled"/> is left as it is.
        /// </summary>
        public bool StandingOrdersStoodDown { get; private set; }

        /// <summary>Standing orders are on and she is free to sail.</summary>
        public bool StandingOrdersActive => StandingOrdersEnabled && !StandingOrdersStoodDown;

        /// <summary>Seconds with no line or anchor fast before she counts as under way.</summary>
        public const float CastOffSeconds = 3f;
        /// <summary>The same after a load, until one has been seen fast: the game makes them fast again some time after.</summary>
        public const float CastOffAfterLoadSeconds = 90f;
        private float _adrift;
        private bool _seenFast;

        public void SetStandingOrders(bool enabled) => StandingOrdersEnabled = enabled;

        /// <summary>Watches her lines and anchor. True when <see cref="StandingOrdersStoodDown"/> changed.</summary>
        public bool TickStoodDown(bool fast, float seconds)
        {
            if (fast)
            {
                _seenFast = true;
                _adrift = 0f;
                if (StandingOrdersStoodDown) return false;
                StandingOrdersStoodDown = true;
                return true;
            }
            if (!StandingOrdersStoodDown) return false;
            _adrift += seconds;
            if (_adrift < (_seenFast ? CastOffSeconds : CastOffAfterLoadSeconds)) return false;
            StandingOrdersStoodDown = false;
            return true;
        }

        // ---- policies (the First Officer's Policies conversation)

        /// <summary>A compass point: 32 to the circle.</summary>
        public const float DegreesPerPoint = 11.25f;

        /// <summary>
        /// Version 0 saves predate both settings: auto-trim on, standing orders off. Older saves turned standing orders off
        /// to stand them down, so stood down means the Captain had them on.
        /// </summary>
        public void Restore(int version, bool autoTrimEnabled, bool standingOrdersEnabled, bool standingOrdersStoodDown = false)
        {
            AutoTrimEnabled = version <= 0 || autoTrimEnabled;
            StandingOrdersEnabled = version > 0 && (standingOrdersEnabled || standingOrdersStoodDown);
            StandingOrdersStoodDown = version > 0 && standingOrdersStoodDown;
            _adrift = 0f;
            _seenFast = false;
        }

        /// <summary>
        /// Changing Tack: false (the default) tacks, bow through the wind; true wears, turning the long way round with
        /// the stern through the wind.
        /// </summary>
        public bool DestinationWear { get; set; }

        /// <summary>Heeling policy steps (degrees); <see cref="MaxHeelOff"/> is no limit.</summary>
        public const float MaxHeelOff = 0f, MaxHeelStep = 5f, MinMaxHeel = 5f, MaxMaxHeel = 30f;

        /// <summary>
        /// Heeling: the most the First Officer lets the ship heel, in degrees (docs/HeelLimitedTrim.md). Auto-trim then
        /// reefs and re-trims for the most drive within it, and sets struck sails again when the wind drops. 0: off.
        /// </summary>
        public float MaxHeelDegrees { get; private set; } = MaxHeelOff;

        public bool MaxHeelEnabled => MaxHeelDegrees > 0f;

        /// <summary>Snaps to 5° steps between 5° and 30°; anything below 2.5° turns the limit off.</summary>
        public void SetMaxHeelDegrees(float degrees)
        {
            if (float.IsNaN(degrees) || degrees < MinMaxHeel / 2f)
            {
                MaxHeelDegrees = MaxHeelOff;
                return;
            }
            float snapped = (float)Math.Round(degrees / MaxHeelStep) * MaxHeelStep;
            MaxHeelDegrees = snapped < MinMaxHeel ? MinMaxHeel : snapped > MaxMaxHeel ? MaxMaxHeel : snapped;
        }

        /// <summary>Saves from before the policy hold false: tack.</summary>
        public void RestorePolicies(bool destinationWear) => DestinationWear = destinationWear;
    }

    public sealed class StewardSettings
    {
        public const int CurrentVersion = 5;
        public const float DefaultLimitPercent = 50f;

        // ---- policies (the Steward's Policies conversation; docs/Galley.md)

        /// <summary>
        /// Meals: when the Captain is hungry, cook a soup first (a single item if none can be made), rather than bring a
        /// single item first (soup already in the pot if there's none).
        /// </summary>
        public bool PreferSoup { get; set; }

        /// <summary>Dining Style by default: water and single items set before the Captain as always; the rest hailed.</summary>
        public const int DefaultHailMask = (1 << (int)DiningCategory.Stimulants) | (1 << (int)DiningCategory.Alcohol)
                                           | (1 << (int)DiningCategory.Soup);

        /// <summary>Dining Style, one bit per <see cref="DiningCategory"/>: set, hailed and taken with a click.</summary>
        public int HailMask { get; private set; } = DefaultHailMask;

        /// <summary>Is this kind offered with a hail (taken with a click) rather than set before the Captain?</summary>
        public bool IsHailed(DiningCategory category) => (HailMask & (1 << (int)category)) != 0;

        public void SetHailed(DiningCategory category, bool hailed) =>
            HailMask = hailed ? HailMask | (1 << (int)category) : HailMask & ~(1 << (int)category);

        /// <summary>Saves before version 3 predate the policies: single items first, the default dining style.</summary>
        public void RestorePolicies(int version, bool preferSoup, int hailMask)
        {
            if (version < 3)
            {
                PreferSoup = false;
                HailMask = DefaultHailMask;
                return;
            }
            PreferSoup = preferSoup;
            HailMask = hailMask & 0x1F;
        }

        public float ThirstLimitPercent { get; private set; } = DefaultLimitPercent;
        public float HungerLimitPercent { get; private set; } = DefaultLimitPercent;
        public bool TuckInEnabled { get; set; }

        public void SetThirstLimit(float percent) => ThirstLimitPercent = CrewSettings.ClampPercent(percent);
        public void SetHungerLimit(float percent) => HungerLimitPercent = CrewSettings.ClampPercent(percent);

        /// <summary>Version 0 saves predate the limits (50%), versions before 2 predate tuck-in (off).</summary>
        public void Restore(int version, float thirstLimitPercent, float hungerLimitPercent, bool tuckInEnabled)
        {
            ThirstLimitPercent = version <= 0 ? DefaultLimitPercent : CrewSettings.ClampPercent(thirstLimitPercent);
            HungerLimitPercent = version <= 0 ? DefaultLimitPercent : CrewSettings.ClampPercent(hungerLimitPercent);
            TuckInEnabled = version >= 2 && tuckInEnabled;
        }

        // ---- Rouse

        public const float DefaultRouseHour = 6f;

        /// <summary>Rouse: at <see cref="RouseHour"/> the steward wakes the Captain and gets them out of bed.</summary>
        public bool RouseEnabled { get; set; }

        /// <summary>The local hour the Captain is roused at, in quarter hours.</summary>
        public float RouseHour { get; private set; } = DefaultRouseHour;

        public void SetRouseHour(float hour) => RouseHour = MaintenanceSettings.SnapQuarterHour(hour);

        /// <summary>Versions before 4 predate Rouse: off, at the default hour.</summary>
        public void RestoreRouse(int version, bool enabled, float hour)
        {
            RouseEnabled = version >= 4 && enabled;
            SetRouseHour(version >= 4 ? hour : DefaultRouseHour);
        }

        // ---- rotten food

        /// <summary>The local hour the steward's daily round of the rotten food comes due.</summary>
        public const float ThrowOutRottenHour = 8f;

        /// <summary>Once a day the steward throws the rotten food aboard overboard. On by default.</summary>
        public bool ThrowOutRotten { get; set; } = true;

        /// <summary>Versions before 5 predate it: on.</summary>
        public void RestoreThrowOutRotten(int version, bool enabled) => ThrowOutRotten = version < 5 || enabled;

        // ---- Cold Pillow

        /// <summary>
        /// Cold Pillow: the Captain sleeps until fully rested, an alarm or Rouse, not just the few hours the game allows,
        /// and sleeps through bumps from floating items.
        /// Off by default, and in saves from before it.
        /// </summary>
        public bool ColdPillowEnabled { get; set; }

        // ---- Keep them coming until my wake-up call

        /// <summary>
        /// Keep them coming until my wake-up call (WakeUpCallRules): asleep under Cold Pillow, the steward keeps the
        /// Captain abed with drink until Rouse, to wake at 95-100% energy. It works only with Rouse and Cold Pillow on
        /// (and NANDTweaks' Drunken Sleep). Off by default, and in saves from before it.
        /// </summary>
        public bool WakeUpCallEnabled { get; set; }
    }

    /// <summary>Which end of the hold cargo is stowed from first.</summary>
    public enum CargoLoadDirection
    {
        /// <summary>Bow first, working aft (the default).</summary>
        ForeToAft = 0,
        /// <summary>Stern first, working forward.</summary>
        AftToFore = 1,
    }

    public sealed class SupercargoSettings
    {
        // ---- policies (the Supercargo's Policies conversation)

        /// <summary>
        /// Cargo Load Direction: the end of each painted area the stowing starts from. It orders spots for cargo loaded
        /// from now on; cargo already stowed or with a spot reserved stays where it is.
        /// </summary>
        public CargoLoadDirection LoadDirection { get; set; } = CargoLoadDirection.ForeToAft;

        /// <summary>Saves from before the policy hold 0 (fore to aft); unknown values fall back to it too.</summary>
        public void RestorePolicies(int loadDirection) =>
            LoadDirection = loadDirection == (int)CargoLoadDirection.AftToFore ? CargoLoadDirection.AftToFore : CargoLoadDirection.ForeToAft;

        /// <summary>
        /// With every deckhand busy, pay people carrying crates about the port to load and unload too
        /// (<see cref="DockhandRules"/>). Off by default, and in saves from before it.
        /// </summary>
        public bool HireDockhands { get; set; }

        /// <summary>
        /// Layer cargo in closed holds: under a deck, fill the hold a layer at a time while the Captain could still
        /// crouch over the cargo, and only then pack tight from the starting end (CargoStowLayers). Cargo open to the
        /// sky is always layered. Off by default, and in saves from before it.
        /// </summary>
        public bool LayerEnclosedHolds { get; set; }

        /// <summary>
        /// Stand first layer on end: crates resting on the floor are stood as tall as they fit, those on other cargo lie
        /// flat (CargoFirstLayer). With Economy Overhaul, tall cargo takes deeper water to damage. Off by default, and in
        /// saves from before it.
        /// </summary>
        public bool StandFirstLayer { get; set; }

        // ---- the Trading Opportunities conversation (docs/TradingOpportunities.md): the Captain's last answers

        private const int DefaultTradeWeight = 1000, DefaultTradeShare = 50;

        /// <summary>Pounds of new cargo a trade plan may add.</summary>
        public int TradeWeightLimit { get; set; } = DefaultTradeWeight;
        /// <summary>Percent of the free hold a trade plan may fill.</summary>
        public int TradeHoldShare { get; set; } = DefaultTradeShare;
        /// <summary>The plan the Captain had noted down, and how much of it is bought; null when none.</summary>
        public TradeOrderSaveData TradeOrder { get; private set; }
        /// <summary>A plan noted before they could be bought by, as it was told: words only. Null when none.</summary>
        public string TradeNote { get; private set; }
        /// <summary>Buying by the Plan: moored where the noted plan has goods to buy, buy and load them without asking.</summary>
        public bool TradeAutomatic { get; set; }
        /// <summary>
        /// Selling by the Plan: moored at the port a plan's cargo was bought for, sell it without asking. Off by default, and
        /// in saves from before it.
        /// </summary>
        public bool SellAutomatic { get; set; }

        /// <summary>The answers the Salary Reserve policy offers, in days of pay; 0 is no reserve.</summary>
        public static readonly int[] SalaryReserveChoices = { 0, 3, 10, 30, 100 };

        private int _salaryReserveDays;

        /// <summary>
        /// Salary Reserve: buying by the plan stops at the crate that would leave less than this many days' pay for the
        /// whole crew. 0 (the default, and in saves from before it): no reserve.
        /// </summary>
        public int SalaryReserveDays
        {
            get => _salaryReserveDays;
            set => _salaryReserveDays = Math.Max(0, value);
        }

        /// <summary>Notes a plan in place of the last one; null strikes it out.</summary>
        public void NoteTrade(TradeOrderSaveData order)
        {
            TradeOrder = order;
            TradeNote = null;
        }

        /// <summary>Saves from before it hold 0 for both limits: the defaults.</summary>
        public void RestoreTrade(int weightLimit, int holdShare, string note, TradeOrderSaveData order, bool automatic)
        {
            TradeOrder = order?.lines != null && order.lines.Count > 0 ? order : null;
            TradeAutomatic = automatic;
            TradeWeightLimit = weightLimit > 0 ? weightLimit : DefaultTradeWeight;
            TradeHoldShare = holdShare > 0 && holdShare <= 100 ? holdShare : DefaultTradeShare;
            TradeNote = string.IsNullOrEmpty(note) ? null : note;
        }
    }

    public sealed class PilotSettings
    {
        // ---- policies (the Pilot's Policies conversation)

        public const int WindResponseIgnore = 0;
        public const int MaxWindResponsePoints = 8;

        /// <summary>
        /// Wind Response: how close to the apparent wind, in compass points, the pilot sails her; the one such setting there is.
        /// Holding a heading on the autopilot, she is kept this far off when the wind shifts round toward the bow. 0 (the
        /// default) ignores the wind and holds the heading. It only acts on a heading that stood clear of the limit: the
        /// Captain may still order her up into the wind. For everything else that needs a limit: <see cref="ClosestWindPoints"/>.
        /// </summary>
        public int WindResponsePoints { get; private set; } = WindResponseIgnore;

        public bool WindResponseEnabled => WindResponsePoints > WindResponseIgnore;

        public float WindResponseDegrees => WindResponsePoints * FirstOfficerSettings.DegreesPerPoint;

        /// <summary>The limit for a course the crew choose themselves when the wind is ignored on the Captain's headings.</summary>
        public const int DefaultClosestWindPoints = 3;

        /// <summary>
        /// How close to the apparent wind she is sailed wherever the crew pick the course: beating for a First Officer's
        /// destination, coming round, docking, putting to sea, and the Captain's other ships. The Wind Response, or the default
        /// when that ignores the wind: they can't sail straight into it.
        /// </summary>
        public int ClosestWindPoints => WindResponseEnabled ? WindResponsePoints : DefaultClosestWindPoints;

        public float ClosestWindDegrees => ClosestWindPoints * FirstOfficerSettings.DegreesPerPoint;

        public void SetWindResponsePoints(int points) =>
            WindResponsePoints = points < WindResponseIgnore ? WindResponseIgnore
                : points > MaxWindResponsePoints ? MaxWindResponsePoints : points;

        /// <summary>
        /// Saves from before the policy hold 0: ignore the wind. Until 2026-12-22 the First Officer had a limit of their own for
        /// destinations (<paramref name="oldDestinationPoints"/>; 0 in saves since): one the Captain had moved off the default is
        /// taken over when the Pilot had none.
        /// </summary>
        public void RestorePolicies(int windResponsePoints, int oldDestinationPoints = 0) =>
            SetWindResponsePoints(windResponsePoints <= WindResponseIgnore && oldDestinationPoints > 0 && oldDestinationPoints != DefaultClosestWindPoints
                ? oldDestinationPoints : windResponsePoints);

        /// <summary>
        /// Captain Response: once the Captain lets go of the wheel, the pilot takes it and holds the heading the ship is on
        /// (the default). Off, they stay off the helm until told to resume.
        /// </summary>
        public bool TakesHelmBack { get; set; } = true;
    }

    public sealed class LookoutSettings
    {
        /// <summary>
        /// Ship Bell (the Lookout's Policies conversation): ring the land-ho bell, which wakes the Captain, for a new ship
        /// under way (<see cref="ShipBellRules"/>). Off by default, and in saves from before it.
        /// </summary>
        public bool RingBellForShips { get; set; }

        /// <summary>Leave other ships out of the reports the Captain asks for. Saved this way round, so older saves keep them in.</summary>
        public bool LeaveShipsOut { get; set; }

        /// <summary>Report only the nearest of each kind of thing: one island, one ship, one of each mod's kind.</summary>
        public bool NearestOnly { get; set; }

        /// <summary>What of these goes in a report: all, or only the nearest of each kind.</summary>
        public List<T> ForReport<T>(IEnumerable<T> inSight, Func<T, string> kind, Func<T, double> distance) =>
            !NearestOnly ? inSight.ToList()
                : inSight.GroupBy(kind).Select(g => g.OrderBy(distance).First()).ToList();

        // What the lookout does about each mod's kind of sighting (docs/CrewApi.md, Lookout: sighting sources), by
        // kind id. Kept for kinds whose mod is missing, so the choice comes back with it.
        private readonly Dictionary<string, Api.SightingPolicy> _sightingPolicies = new Dictionary<string, Api.SightingPolicy>(StringComparer.Ordinal);

        /// <summary>The player's choice for <paramref name="kind"/>, or the importance's default.</summary>
        public Api.SightingPolicy SightingPolicy(string kind, Api.SightingImportance importance) =>
            kind != null && _sightingPolicies.TryGetValue(kind, out var p) ? p : Api.SightingPolicies.DefaultFor(importance);

        public bool HasSightingPolicy(string kind) => kind != null && _sightingPolicies.ContainsKey(kind);

        public void SetSightingPolicy(string kind, Api.SightingPolicy policy)
        {
            if (string.IsNullOrEmpty(kind)) throw new ArgumentException("give the kind", nameof(kind));
            _sightingPolicies[kind] = policy;
        }

        /// <summary>For the save: "dw.pirate=Bell", one per kind the player chose for.</summary>
        public List<string> SaveSightingPolicies() =>
            _sightingPolicies.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value).ToList();

        /// <summary>From a save (null in saves from before it: every kind on its default). Unreadable entries are skipped.</summary>
        public void RestoreSightingPolicies(IEnumerable<string> saved)
        {
            _sightingPolicies.Clear();
            if (saved == null) return;
            foreach (var entry in saved)
            {
                int eq = entry?.LastIndexOf('=') ?? -1;
                if (eq <= 0) continue;
                if (Enum.TryParse(entry.Substring(eq + 1), out Api.SightingPolicy policy) && Enum.IsDefined(typeof(Api.SightingPolicy), policy))
                    _sightingPolicies[entry.Substring(0, eq)] = policy;
            }
        }
    }

    public sealed class NavigatorSettings
    {
        // By instrument id. Those of mods that are gone stay, for when they are back.
        private readonly HashSet<string> _disallowed = new HashSet<string>();

        /// <summary>
        /// Allowed Instruments (the Navigator's Policies conversation): whether the navigator uses it when the First Officer
        /// asks for a reading. The Captain's own orders use it all the same. All are, by default.
        /// </summary>
        public bool IsAllowed(Instrument instrument) => !_disallowed.Contains(instrument.Id);

        public void SetAllowed(Instrument instrument, bool allowed)
        {
            if (allowed) _disallowed.Remove(instrument.Id);
            else _disallowed.Add(instrument.Id);
        }

        /// <summary>For the save: the ids of those not allowed.</summary>
        public List<string> SaveDisallowed() => _disallowed.OrderBy(id => id, StringComparer.Ordinal).ToList();

        /// <summary>For the save, as builds from before ids read it: a bit per <see cref="NavigationMethod"/>.</summary>
        public int DisallowedMask => Instruments.All.Where(i => i.OldMethod.HasValue && !IsAllowed(i)).Sum(i => Bit(i));

        /// <summary>From a save. The ids are null in one from before them, and the bits say it (0, all allowed, from before the policy).</summary>
        public void RestorePolicies(IEnumerable<string> disallowedIds, int disallowedMask)
        {
            _disallowed.Clear();
            _disallowed.UnionWith(disallowedIds?.Where(id => !string.IsNullOrEmpty(id))
                ?? Instruments.All.Where(i => i.OldMethod.HasValue && (disallowedMask & Bit(i)) != 0).Select(i => i.Id));
        }

        private static int Bit(Instrument ours) => 1 << (int)ours.OldMethod.Value;
    }

    /// <summary>Supplies the quartermaster keeps full, or leaves alone. The values are the bits of the saved mask.</summary>
    public enum SupplyFill { Water = 0, Alcohol = 1, Light = 2, Oakum = 3 }

    /// <summary>Supplies the quartermaster keeps a set amount of: days of the Captain's food, pieces of the others.</summary>
    public enum SupplyAmount { Food, Firewood, Hooks }

    /// <summary>What the quartermaster buys back at a port (docs/SuppliesRefresh.md, 6).</summary>
    public sealed class QuartermasterSettings
    {
        public const int CurrentVersion = 1;

        /// <summary>The amounts offered; 0 is off.</summary>
        private static readonly int[] FoodChoices = { 0, 5, 10, 20, 30, 50, 100 }, PieceChoices = { 0, 10, 20, 30, 50, 100 };

        public static IReadOnlyList<int> Choices(SupplyAmount supply) => supply == SupplyAmount.Food ? FoodChoices : PieceChoices;

        /// <summary>Everything but alcohol.</summary>
        public const int DefaultKept = (1 << (int)SupplyFill.Water) | (1 << (int)SupplyFill.Light) | (1 << (int)SupplyFill.Oakum);

        private static int Default(SupplyAmount supply) => supply == SupplyAmount.Firewood ? 20 : 10;

        /// <summary>One bit per <see cref="SupplyFill"/>: set, kept full.</summary>
        public int KeptMask { get; private set; } = DefaultKept;

        /// <summary>Resupply without asking, on mooring at a port.</summary>
        public bool Automatic { get; set; }

        private readonly Dictionary<SupplyAmount, int> _amounts = new Dictionary<SupplyAmount, int>();

        public bool IsKept(SupplyFill supply) => (KeptMask & (1 << (int)supply)) != 0;

        public void SetKept(SupplyFill supply, bool kept) =>
            KeptMask = kept ? KeptMask | (1 << (int)supply) : KeptMask & ~(1 << (int)supply);

        public int Amount(SupplyAmount supply) => _amounts.TryGetValue(supply, out int amount) ? amount : Default(supply);

        /// <summary>An amount not offered goes to the nearest that is.</summary>
        public void Set(SupplyAmount supply, int amount) =>
            _amounts[supply] = Choices(supply).OrderBy(c => Math.Abs(c - amount)).First();

        // Stores other mods have the quartermaster keep (docs/CrewApi.md): amounts by id, kept when the mod is missing.
        private readonly Dictionary<string, int> _modAmounts = new Dictionary<string, int>();

        public int ModAmount(string id, int otherwise) => id != null && _modAmounts.TryGetValue(id, out int amount) ? amount : otherwise;
        public void SetModAmount(string id, int amount) => _modAmounts[id] = Math.Max(0, amount);
        public Dictionary<string, int> SaveModAmounts() => new Dictionary<string, int>(_modAmounts);
        public void RestoreModAmounts(Dictionary<string, int> saved)
        {
            _modAmounts.Clear();
            if (saved != null)
                foreach (var pair in saved)
                    _modAmounts[pair.Key] = Math.Max(0, pair.Value);
        }

        /// <summary>Version 0 saves predate the policies: the defaults.</summary>
        public void Restore(int version, int keptMask, int foodDays, int firewood, int hooks, bool automatic)
        {
            Automatic = automatic;
            KeptMask = version < 1 ? DefaultKept : keptMask & 0xF;
            _amounts.Clear();
            if (version < 1)
                return;
            Set(SupplyAmount.Food, foodDays);
            Set(SupplyAmount.Firewood, firewood);
            Set(SupplyAmount.Hooks, hooks);
        }
    }

    public sealed class MaintenanceSettings
    {
        public const int CurrentVersion = 4;
        /// <summary>
        /// Uncaulked hull damage (percent) at which the quartermaster caulks. Every buyable boat's bilge starts
        /// gaining water at about 17% damage (below that the hull's own drain keeps up), so 15% starts just ahead.
        /// </summary>
        public const float DefaultCaulkStartDamagePercent = 15f;
        public const float DefaultBailOnePercent = 15f;
        public const float DefaultBailTwoPercent = 35f;
        public const float DefaultBailAllPercent = 66f;
        public const float DefaultLanternLightHour = 18f;
        public const float DefaultLanternExtinguishHour = 6f;

        /// <summary>Water levels (percent) at which one, two and all deckhands bail; always one &lt;= two &lt;= all.</summary>
        public float BailOneDeckhandPercent { get; private set; } = DefaultBailOnePercent;
        public float BailTwoDeckhandsPercent { get; private set; } = DefaultBailTwoPercent;
        public float BailAllDeckhandsPercent { get; private set; } = DefaultBailAllPercent;

        public bool LanternAutoEnabled { get; set; } = true;
        public bool LanternRefillEnabled { get; set; } = true;
        /// <summary>Local hours (0-24) at which the crew light and extinguish lanterns.</summary>
        public float LanternLightHour { get; private set; } = DefaultLanternLightHour;
        public float LanternExtinguishHour { get; private set; } = DefaultLanternExtinguishHour;

        public bool CaulkEnabled { get; set; } = true;
        /// <summary>Uncaulked hull damage (percent, 0-100) at which the quartermaster caulks.</summary>
        public float CaulkStartDamagePercent { get; private set; } = DefaultCaulkStartDamagePercent;

        public void SetCaulkStartDamage(float percent) => CaulkStartDamagePercent = CrewSettings.ClampPercent(percent);

        /// <summary>Versions before 4 predate caulking: on, at the default threshold.</summary>
        public void RestoreCaulk(int version, bool enabled, float startDamagePercent)
        {
            CaulkEnabled = version < 4 || enabled;
            SetCaulkStartDamage(version < 4 ? DefaultCaulkStartDamagePercent : startDamagePercent);
        }

        // Each threshold pushes the others out of its way, so the order holds whichever slider moves.
        public void SetBailOneDeckhand(float percent)
        {
            BailOneDeckhandPercent = CrewSettings.ClampPercent(percent);
            if (BailTwoDeckhandsPercent < BailOneDeckhandPercent)
                BailTwoDeckhandsPercent = BailOneDeckhandPercent;
            if (BailAllDeckhandsPercent < BailTwoDeckhandsPercent)
                BailAllDeckhandsPercent = BailTwoDeckhandsPercent;
        }

        public void SetBailTwoDeckhands(float percent)
        {
            BailTwoDeckhandsPercent = CrewSettings.ClampPercent(percent);
            if (BailOneDeckhandPercent > BailTwoDeckhandsPercent)
                BailOneDeckhandPercent = BailTwoDeckhandsPercent;
            if (BailAllDeckhandsPercent < BailTwoDeckhandsPercent)
                BailAllDeckhandsPercent = BailTwoDeckhandsPercent;
        }

        public void SetBailAllDeckhands(float percent)
        {
            BailAllDeckhandsPercent = CrewSettings.ClampPercent(percent);
            if (BailTwoDeckhandsPercent > BailAllDeckhandsPercent)
                BailTwoDeckhandsPercent = BailAllDeckhandsPercent;
            if (BailOneDeckhandPercent > BailTwoDeckhandsPercent)
                BailOneDeckhandPercent = BailTwoDeckhandsPercent;
        }

        public void SetLanternLightHour(float hour) => LanternLightHour = SnapQuarterHour(hour);
        public void SetLanternExtinguishHour(float hour) => LanternExtinguishHour = SnapQuarterHour(hour);

        /// <summary>Quarter-hour steps; 24:00 is the same as 00:00.</summary>
        public static float SnapQuarterHour(float hour)
        {
            float clamped = hour < 0f ? 0f : hour > 24f ? 24f : hour;
            return WatchClock.NormalizeHour((float)Math.Round(clamped * 4f) / 4f);
        }

        /// <summary>
        /// Version 0 saves predate the thresholds, versions before 2 the lantern switches (on), versions before 3 the
        /// lantern hours. Thresholds out of order in a save are put back in order.
        /// </summary>
        public void Restore(int version, float bailOnePercent, float bailTwoPercent, float bailAllPercent,
                            bool lanternAutoEnabled, bool lanternRefillEnabled, float lanternLightHour, float lanternExtinguishHour)
        {
            SetLanternLightHour(version < 3 ? DefaultLanternLightHour : lanternLightHour);
            SetLanternExtinguishHour(version < 3 ? DefaultLanternExtinguishHour : lanternExtinguishHour);

            if (version <= 0)
            {
                BailOneDeckhandPercent = DefaultBailOnePercent;
                BailTwoDeckhandsPercent = DefaultBailTwoPercent;
                BailAllDeckhandsPercent = DefaultBailAllPercent;
                LanternAutoEnabled = true;
                LanternRefillEnabled = true;
                return;
            }

            BailOneDeckhandPercent = CrewSettings.ClampPercent(bailOnePercent);
            BailTwoDeckhandsPercent = CrewSettings.ClampPercent(bailTwoPercent);
            BailAllDeckhandsPercent = CrewSettings.ClampPercent(bailAllPercent);
            LanternAutoEnabled = version < 2 || lanternAutoEnabled;
            LanternRefillEnabled = version < 2 || lanternRefillEnabled;
            SetBailTwoDeckhands(BailTwoDeckhandsPercent);
            SetBailAllDeckhands(BailAllDeckhandsPercent);
        }
    }
}
