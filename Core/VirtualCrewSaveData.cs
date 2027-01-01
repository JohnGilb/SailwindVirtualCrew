using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew
{
    [Serializable]
    public class CrewmanSaveData
    {
        public string id;
        public string   name;
        public ShipRole role;
        // The role's registry id (step 7); null in saves from before it, where role alone says it.
        public string roleId;
        public int strength, dexterity, constitution, intelligence, wisdom, charisma;
        public int advStrength, advDexterity, advConstitution, advIntelligence, advWisdom, advCharisma;
        // Negative sentinel means "use MaxStamina on load" (handles saves from before this field existed).
        public float currentStamina = -1f;
        public int modelIndex = -1;
        public CrewShift shift = CrewShift.AdHoc;
        public bool adrenalineCrash;
        // Sailwind Player Model appearance string; null in saves from before bodies had a stored look.
        public string appearance;
        // Animalese voice; null in saves from before crew spoke, and for anyone not yet rolled (rolled on first use
        // from id + sex, so a missing voice needs no migration).
        public VoiceSaveData voice;
        // Sections whose one-off "(first)" line they have said; null when none.
        public List<string> saidFirsts;
        // Shore leave refreshment: the bonus to every stat and the game day (with fraction) it ends; 0 when none.
        [System.Runtime.Serialization.OptionalField] public int refreshBonus;
        [System.Runtime.Serialization.OptionalField] public double refreshUntilDay;
        // Bluster a First Officer has removed (0-3) and each level's progress (BlusterScrutiny); 0 / null when none.
        [System.Runtime.Serialization.OptionalField] public int blusterRemoved;
        [System.Runtime.Serialization.OptionalField] public List<int> scrutinyProgress;
        // The game day under way for scrutiny: the watch it began on (-1 in older saves: their watch now), whether
        // they left the vessel or went ashore, and the officers seen sharing it (id to best Wisdom; null when none).
        [System.Runtime.Serialization.OptionalField] public int watchDayShift = -1;
        [System.Runtime.Serialization.OptionalField] public bool watchDaySpoiled;
        [System.Runtime.Serialization.OptionalField] public Dictionary<string, int> watchDayOfficers;
        // How far downtime may take them from their rest location, metres, when limited. Missing in older saves, which
        // must read as no limit: crew records load without their field initializers, so the flag's default is false.
        [System.Runtime.Serialization.OptionalField] public bool wanderLimited;
        [System.Runtime.Serialization.OptionalField] public float wanderRadius;
    }

    [Serializable]
    public class VoiceSaveData
    {
        public string sampleSet;
        public int octave = 4;
        public int root;
        public string scale;
        public int delay = 3;
        public float variance = 0.08f;
        public int noteVar = 3;
        // Edited by hand: a change of sex no longer re-rolls the pitch.
        public bool custom;
    }

    [Serializable]
    public class SailGroupSaveData
    {
        public string id;
        public string name;
        public List<string> memberIdentifiers = new List<string>();
    }

    [Serializable]
    public class StowedSailSaveData
    {
        public string sailIdentifier;
        public string mastName;
        public int mastIndex;
        public int prefabIndex;
        public float installHeight;
        public float minAngle;
        public float maxAngle;
        public int sailColor;
        public float scaleY;
        public float scaleZ;
        public string sailName;
        public string friendlyName;
    }

    [Serializable]
    public class CrewRestLocationSaveData
    {
        public float[] localPosition;
        public float[] localEulerAngles;
    }

    [Serializable]
    public class WorkstationLocationSaveData
    {
        public float[] localPosition;
        public float[] localEulerAngles;
    }

    [Serializable]
    public class LookoutStationSaveData
    {
        public float[] localPosition;
        public float[] localEulerAngles;
        public bool isCrowsNest;
        public float[] approachLocalPosition;
    }

    [Serializable]
    public class CargoPaySaveData
    {
        public int instanceId;
        public int prefabIndex;
        public int purchasePrice;
        public int purchaseCurrency;
        public int purchaseDay;
        public string purchasePort;
        // Where the trade plan it was bought for sells; null when bought by none, and in older saves.
        [System.Runtime.Serialization.OptionalField] public int? planPort;
        [System.Runtime.Serialization.OptionalField] public string planPortName;
        public int salePrice;
        public int saleCurrency;
        public int saleDay;
        public int profit;
        public int sharePaid;
        public bool sold;
    }

    [Serializable]
    public class NavigatorToolScanSaveData
    {
        public bool hasChronocompass;
        public bool hasChronometer;
        public bool hasCompass;
        public bool hasQuadrant;
        public bool hasSunCompass;
        public bool hasChipLog;
        // Ids of the instruments aboard (null in older saves, which have only the bools above; they are still written for older builds).
        [System.Runtime.Serialization.OptionalField] public List<string> instrumentsAboard;

        /// <summary>The instruments aboard, by id, from the list or an older save's bools. The compass isn't one.</summary>
        internal IEnumerable<string> InstrumentIds()
        {
            if (instrumentsAboard != null)
                return instrumentsAboard;
            var ids = new List<string>();
            if (hasQuadrant) ids.Add(SailwindVirtualCrew.Core.Instruments.Quadrant.Id);
            if (hasSunCompass) ids.Add(SailwindVirtualCrew.Core.Instruments.SunCompass.Id);
            if (hasChronometer) ids.Add(SailwindVirtualCrew.Core.Instruments.Chronometer.Id);
            if (hasChronocompass) ids.Add(SailwindVirtualCrew.Core.Instruments.Chronocompass.Id);
            if (hasChipLog) ids.Add(SailwindVirtualCrew.Core.Instruments.ChipLog.Id);
            return ids;
        }
    }

    [Serializable]
    public class PilotingSaveData
    {
        public bool autopilotEngaged;
        public bool hasPlayerSelection;
        public bool holdWindAngle;
        public float playerSelectedHeading;
        public float playerSelectedWindAngle;
        // First Officer destination order: the pilot steers for this plotted island.
        public bool holdDestination;
        public string destinationKey;
        public string destinationName;
        public float destinationLatitude;
        public float destinationLongitude;
        // The destination was standing with nobody at the helm; the next pilot posted engages for it.
        public bool destinationAwaitingPilot;
        // The destination is the land the lookout was tracking, not a plotted island (no latitude or longitude).
        [System.Runtime.Serialization.OptionalField] public bool destinationIsMark;
        // Dock at the destination before handing command back: "Trader" or "Shipyard" (DockingGoal); null if not.
        public string docking;
        // Taking her out of harbour when saved: the key of the island she was leaving; null if not (docs/Departure.md).
        [System.Runtime.Serialization.OptionalField] public string leaving;
        // Crewman.Id of the pilot on the helm when saved; null if none (or a save from before this field).
        public string pilotCrewId;
        // Wind Response: the heading order has stood clear of the policy's limit, so the pilot keeps her off the wind
        // if it heads her (false in older saves, and armed again as soon as the heading is seen clear).
        public bool windResponseArmed;
        // Ordered closer to the wind than the policy allows: the pilot holds it until then, in game hours since day 0
        // (CloseWindOrder). 0, and in older saves: no such order.
        [System.Runtime.Serialization.OptionalField] public double closeToWindUntil;
        // A one-time tack or wear to the order, not finished when saved (HeadingManoeuvre), and the side of the wind it is
        // bound for (+1 starboard, -1 port). 0 in older saves: none.
        [System.Runtime.Serialization.OptionalField] public int manoeuvre;
        [System.Runtime.Serialization.OptionalField] public int manoeuvreSide;
    }

    [Serializable]
    public class VesselSaveData
    {
        public string friendlyName;
        public Dictionary<string, string> sailFriendlyNames = new Dictionary<string, string>();
        public List<StowedSailSaveData> stowedSails = new List<StowedSailSaveData>();
        public List<SailGroupSaveData> sailGroups = new List<SailGroupSaveData>();
        public List<StandingOrderConditionSaveData> standingOrders = new List<StandingOrderConditionSaveData>();
        public Dictionary<string, CrewRestLocationSaveData> crewRestLocations = new Dictionary<string, CrewRestLocationSaveData>();
        public Dictionary<string, WorkstationLocationSaveData> customWorkstationLocations = new Dictionary<string, WorkstationLocationSaveData>();
        public LookoutStationSaveData lookoutStation;
        // The lookout never calls or reports this ship, until she is unmarked (Lookout window, Ignored Ships). False in older saves.
        [System.Runtime.Serialization.OptionalField] public bool lookoutIgnored;
        public List<FavoriteAction> favoriteActions = new List<FavoriteAction>();
        public List<int> keptCargoInstanceIds = new List<int>();
        public List<NavigatorShipLogEntrySaveData> navigatorShipLog = new List<NavigatorShipLogEntrySaveData>();
        // Most recent Navigator reading of each coordinate; the Pilot steers for destinations from here.
        public NavigatorFixSaveData lastNavigatorFix;
        // Painted cargo area (CargoArea.ToSaveString), in boat-local space; null when nothing is painted.
        public string cargoArea;
        // What the player settled for the separate parts of it (CargoArea.Zones), and whether their order is the player's.
        // Null: nothing settled.
        [System.Runtime.Serialization.OptionalField] public List<CargoZoneSaveData> cargoZones;
        [System.Runtime.Serialization.OptionalField] public bool cargoZonesOrdered;
        // Ship Management: crew (by id) left off this vessel while it is the active one. Everyone else serves on it,
        // so a new hire or a vessel never seen before has the whole crew. Null or empty: everyone aboard.
        [System.Runtime.Serialization.OptionalField] public List<string> inactiveCrewIds;
        // Crew (by id) posted to this vessel and serving on no other (docs/Flotilla.md). Null or empty: none.
        [System.Runtime.Serialization.OptionalField] public List<string> postedCrewIds;
        // What she was told to do on her own (docs/Flotilla.md, Orders). Null: no orders.
        [System.Runtime.Serialization.OptionalField] public Core.FlotillaOrderSaveData flotillaOrder;
        // How she was getting on with it, and when she was last seen. Null: she has had no orders.
        [System.Runtime.Serialization.OptionalField] public Core.FlotillaStateSaveData flotillaState;
        // The island of her home port, by its key (docs/Flotilla.md, Home). Null: not settled yet.
        [System.Runtime.Serialization.OptionalField] public string flotillaHomeKey;
        // The vessel's model name ("dhow"), shown when it has no friendly name. Kept so a record keyed by the
        // vessel's save index still reads well.
        [System.Runtime.Serialization.OptionalField] public string modelName;
        // Beds the player keeps for themselves (BedReservations.GetBedKey); the crew never sleep in them. Null: none.
        [System.Runtime.Serialization.OptionalField] public List<string> reservedBeds;
        // Beds kept for one of the crew: bed key to crew id. A bed is here or in reservedBeds, never both. Null: none.
        [System.Runtime.Serialization.OptionalField] public Dictionary<string, string> crewBeds;
        // The navigator's latest chip log reading: knots as read, and when (game hours: day * 24 + global hour;
        // 0: no reading yet).
        [System.Runtime.Serialization.OptionalField] public float chipLogKnots;
        [System.Runtime.Serialization.OptionalField] public double chipLogHours;
        // Heeling policy (docs/HeelLimitedTrim.md): this hull's learned heeling moment per degree of heel, and the
        // steady windows it was learned from (0: not learned yet).
        [System.Runtime.Serialization.OptionalField] public double heelStiffness;
        [System.Runtime.Serialization.OptionalField] public int heelStiffnessWindows;
        // What it was learned with (HeelBudgetEstimator.Model). 0, in older saves: her list wasn't allowed for, so it is learned again.
        [System.Runtime.Serialization.OptionalField] public int heelStiffnessModel;
        // Sails the First Officer reefed or struck to keep within Max heel, as "step|identifier" (getDefaultIdentifier,
        // and the hoist step 0-4 it came from): set again, up to that, when the wind allows. Null or empty: none.
        [System.Runtime.Serialization.OptionalField] public List<string> heelReefedSails;
    }

    [Serializable]
    public class VirtualCrewSaveData
    {
        public int firstOfficerSettingsVersion;
        public bool firstOfficerAutoTrimEnabled = true;
        public bool firstOfficerStandingOrdersEnabled;
        // Standing orders are on but wait while she is moored or anchored. Saves up to 0.4.2 have the setting above off meanwhile.
        [System.Runtime.Serialization.OptionalField] public bool firstOfficerStandingOrdersStoodDown;
        // Read only, from saves before 2026-12-22: the First Officer's own closest approach to the wind, in compass points.
        // It is the Pilot's Wind Response now (PilotSettings.RestorePolicies).
        [System.Runtime.Serialization.OptionalField] public int firstOfficerDestinationWindPoints;
        // Changing Tack policy: true to wear instead of tack; false (tack) in older saves.
        [System.Runtime.Serialization.OptionalField] public bool firstOfficerDestinationWear;
        // Heeling policy: Max heel in degrees, 0 (off) in older saves.
        [System.Runtime.Serialization.OptionalField] public float firstOfficerMaxHeelDegrees;
        // Flotilla formation (FlotillaFormation as a number): 0, the line, in older saves.
        [System.Runtime.Serialization.OptionalField] public int flotillaFormation;
        // Followers policy: the flagship waits for stragglers; false (leave them) in older saves.
        [System.Runtime.Serialization.OptionalField] public bool flotillaKeepTogether;
        public int stewardSettingsVersion;
        public float stewardThirstLimitPercent = 50f;
        public float stewardHungerLimitPercent = 50f;
        public bool stewardTuckInEnabled;
        // Steward policies (settings version 3): Meals (soup first when true), Dining Style.
        [System.Runtime.Serialization.OptionalField] public bool stewardSoupEnabled;
        [System.Runtime.Serialization.OptionalField] public int stewardHailMask = -1;
        // Rouse (settings version 4): wake the Captain at this local hour.
        [System.Runtime.Serialization.OptionalField] public bool stewardRouseEnabled;
        [System.Runtime.Serialization.OptionalField] public float stewardRouseHour;
        // Throw out rotten food daily (settings version 5): on in older saves.
        [System.Runtime.Serialization.OptionalField] public bool stewardThrowOutRotten = true;
        // Cold Pillow: sleep until fully rested; off in older saves.
        [System.Runtime.Serialization.OptionalField] public bool stewardColdPillowEnabled;
        // Keep them coming until my wake-up call: off in older saves.
        [System.Runtime.Serialization.OptionalField] public bool stewardWakeUpCallEnabled;
        // Supercargo policies: Cargo Load Direction (a CargoLoadDirection; 0, fore to aft, in older saves).
        [System.Runtime.Serialization.OptionalField] public int supercargoLoadDirection;
        // Hire dockhands: off in older saves.
        [System.Runtime.Serialization.OptionalField] public bool supercargoHireDockhands;
        // Layer cargo in closed holds: off in older saves.
        [System.Runtime.Serialization.OptionalField] public bool supercargoLayerEnclosedHolds;
        // Stand first layer on end: off in older saves.
        [System.Runtime.Serialization.OptionalField] public bool supercargoStandFirstLayer;
        // Trading Opportunities (docs/TradingOpportunities.md): the last limits given (0 in older saves: the defaults),
        // the plan noted down, and the price book; null in older saves.
        [System.Runtime.Serialization.OptionalField] public int supercargoTradeWeightLimit;
        [System.Runtime.Serialization.OptionalField] public int supercargoTradeHoldShare;
        [System.Runtime.Serialization.OptionalField] public string supercargoTradeNote;
        // The plan to buy by (the note above is from before it could be), and whether they buy without asking (no in older saves).
        [System.Runtime.Serialization.OptionalField] public SailwindVirtualCrew.Core.TradeOrderSaveData supercargoTradeOrder;
        [System.Runtime.Serialization.OptionalField] public bool supercargoTradeAutomatic;
        // Whether they sell by the plan without asking; no in older saves.
        [System.Runtime.Serialization.OptionalField] public bool supercargoSellAutomatic;
        // Salary Reserve: the days of pay left alone when buying by the plan; 0 (no reserve) in older saves.
        [System.Runtime.Serialization.OptionalField] public int supercargoSalaryReserveDays;
        [System.Runtime.Serialization.OptionalField] public List<SailwindVirtualCrew.Core.PortPricesSaveData> tradePriceBook;
        // Pilot policies: Wind Response, points off the wind to keep a heading order (0, ignore the wind, in older saves).
        [System.Runtime.Serialization.OptionalField] public int pilotWindResponsePoints;
        // Captain Response: stay off the helm once the Captain lets go of the wheel. Saved this way round, so in older saves they take it.
        [System.Runtime.Serialization.OptionalField] public bool pilotStaysOffHelm;
        // Lookout policies: ring the bell for ships; off in older saves.
        [System.Runtime.Serialization.OptionalField] public bool lookoutRingBellForShips;
        // Lookout policies: what goes in a report; everything in older saves.
        [System.Runtime.Serialization.OptionalField] public bool lookoutLeaveShipsOut;
        [System.Runtime.Serialization.OptionalField] public bool lookoutNearestOnly;
        // Lookout policies for mods' kinds of sighting: "dw.pirate=Bell" (none, every kind on its default, in older saves).
        [System.Runtime.Serialization.OptionalField] public List<string> lookoutSightingPolicies;
        // Navigator policies: the ids of the instruments not used for the First Officer, those of missing mods kept (null in older
        // saves, which have only the bits: one per NavigationMethod, 0 for all allowed; still written for older builds).
        [System.Runtime.Serialization.OptionalField] public List<string> navigatorDisallowedInstrumentIds;
        [System.Runtime.Serialization.OptionalField] public int navigatorDisallowedInstruments;
        // Quartermaster policies: what a resupply buys (settings version 1; the defaults in older saves).
        [System.Runtime.Serialization.OptionalField] public int quartermasterSettingsVersion;
        [System.Runtime.Serialization.OptionalField] public int quartermasterKeptMask;
        [System.Runtime.Serialization.OptionalField] public int quartermasterFoodDays;
        [System.Runtime.Serialization.OptionalField] public int quartermasterFirewood;
        [System.Runtime.Serialization.OptionalField] public int quartermasterHooks;
        // Stores other mods have them keep: amounts by the store's id (none, every store on its default, in older saves).
        [System.Runtime.Serialization.OptionalField] public Dictionary<string, int> quartermasterModStores;
        // Automatic resupply: off in older saves. The game minute (day * 1440) each port may next have one.
        [System.Runtime.Serialization.OptionalField] public bool quartermasterAutomatic;
        [System.Runtime.Serialization.OptionalField] public Dictionary<string, int> quartermasterResupplyNextAllowedMinute;
        public int maintenanceSettingsVersion;
        public float maintenanceBailOneDeckhandThresholdPercent = 15f;
        public float maintenanceBailTwoDeckhandsThresholdPercent = 35f;
        public float maintenanceBailAllDeckhandsThresholdPercent = 66f;
        public bool maintenanceLanternAutoEnabled = true;
        public bool maintenanceLanternRefillEnabled = true;
        public float maintenanceLanternLightHour = 18f;
        public float maintenanceLanternExtinguishHour = 6f;
        // Quartermaster caulking (maintenance settings version 4); on at 15% in older saves.
        [System.Runtime.Serialization.OptionalField] public bool maintenanceCaulkEnabled = true;
        [System.Runtime.Serialization.OptionalField] public float maintenanceCaulkStartDamagePercent = 15f;
        public Dictionary<string, VesselSaveData> vessels = new Dictionary<string, VesselSaveData>();
        public List<CrewmanSaveData> shipCrew;
        public Dictionary<string, List<CrewmanSaveData>> portCrewPools;
        /// <summary>The day until which crew the Captain has heard of or sent for wait at their port, by crew id; null in older saves.</summary>
        [System.Runtime.Serialization.OptionalField] public Dictionary<string, int> portCrewHolds;
        public Dictionary<string, float[]> windowPositions;
        public Dictionary<string, bool> windowVisibility;
        /// <summary>Al'Ankh Lions paid in salary (all salary, in saves from before <see cref="totalSalaryPayByCurrency"/>).</summary>
        public int totalSalaryPay;
        /// <summary>Salary paid in each currency; null in older saves.</summary>
        public int[] totalSalaryPayByCurrency;
        public int[] totalSharePayByCurrency;
        public Dictionary<int, CargoPaySaveData> cargoPayRecords;
        // Paydays in a row the crew went short, and the day of their last profit share (docs/CrewPay.md); 0 and null in older saves.
        [System.Runtime.Serialization.OptionalField] public int payUnpaidDays;
        [System.Runtime.Serialization.OptionalField] public int? payLastShareDay;
        public int lastPortCrewRefreshDay;
        public Dictionary<string, float> lookoutCertainties;
        public Dictionary<string, string> lookoutIdentifiedNames;
        public Dictionary<string, float> lookoutIgnoredUntil;
        public Dictionary<string, bool> visitedPorts;
        // Islands the Captain has set foot on (by island key), and the names given to uncharted ones; null in older saves.
        [System.Runtime.Serialization.OptionalField] public Dictionary<string, bool> landedIslands;
        [System.Runtime.Serialization.OptionalField] public Dictionary<string, string> givenIslandNames;
        public Dictionary<string, int> quartermasterWaterRefillNextAllowedDay;
        // Opened crates given to a crew role: crate instance id to ShipRole name. Null in older saves.
        [System.Runtime.Serialization.OptionalField] public Dictionary<int, string> crateOwners;
        public NavigatorToolScanSaveData navigatorToolScan;
        public Dictionary<string, NavigatorIslandMapEntrySaveData> navigatorIslandMap;
        // The Captain has had the game's world map: the islands it names stay charted exactly. False in older saves.
        [System.Runtime.Serialization.OptionalField] public bool navigatorWorldMapSeen;
        public PilotingSaveData piloting;
        // Navigator maps (docs/NavigatorMaps.md). The voyage track follows the Captain across vessels; null in saves
        // from before it, when it is built from every vessel's ship log.
        [System.Runtime.Serialization.OptionalField] public List<NavigatorShipLogEntrySaveData> navigatorVoyageTrack;
        [System.Runtime.Serialization.OptionalField] public NavigatorLastPortSaveData navigatorLastPort;
        [System.Runtime.Serialization.OptionalField] public List<NavigatorMapSaveData> navigatorMaps;
        // The navigators' scroll cases and the charts in them (docs/NavigatorMaps.md 13); null in older saves.
        [System.Runtime.Serialization.OptionalField] public List<ScrollCaseSaveData> scrollCases;
        // Island surveys for depth charts (docs/NavigatorMaps.md 12.3), by island key: base64 of IslandSurveyCodec's
        // format. Null in older saves.
        [System.Runtime.Serialization.OptionalField] public Dictionary<string, string> islandSurveys;
        // Baked island coastlines (docs/NavigatorMaps.md 5.4), this game's own; null in older saves.
        [System.Runtime.Serialization.OptionalField] public List<CoastlineSaveData> coastlines;
        // The open sight session and the last name given (SightSessionLog); null in older saves.
        [System.Runtime.Serialization.OptionalField] public SightSessionsSaveData navigatorSessions;
        // The navigators' dead reckoning (docs/DeadReckoning.md); null in older saves.
        [System.Runtime.Serialization.OptionalField] public DeadReckoningSaveData navigatorReckoning;
        // Real-time seconds left on an active All Hands on Deck panic; 0 when inactive.
        public float panicRemainingSeconds;
        // Shore leave under way when saved (docs/ShoreLeave.md); null when none.
        [System.Runtime.Serialization.OptionalField] public ShoreLeaveSaveData shoreLeave;
        // Orders on paper still on their way to the Captain's other ships (docs/Flotilla.md, Dispatches). Null: none.
        [System.Runtime.Serialization.OptionalField] public List<Core.DispatchSaveData> dispatches;
        // The key of the vessel the crew serve on (VesselIdentity.Remembered); null in older saves and when there was none.
        [System.Runtime.Serialization.OptionalField] public string activeVessel;
        // Mooring lines the deckhands tend against tide and swell after a Heave In; null in older saves.
        [System.Runtime.Serialization.OptionalField] public List<TendedLineSaveData> tendedMooringLines;
        // Trader boards the navigator copied (Scrambled Seas, docs/ScrambledSeasCharting.md 5.1); null in older saves.
        [System.Runtime.Serialization.OptionalField] public List<BoardSightingSaveData> navigatorBoardLedger;
    }
}
