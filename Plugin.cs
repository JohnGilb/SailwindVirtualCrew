using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.Diagnostics;

namespace SailwindVirtualCrew
{
    [BepInPlugin(PLUGIN_ID, PLUGIN_NAME, PLUGIN_VERSION)]
    [BepInDependency(PlayerModelCrewBodies.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
    // No dependency on Economy Overhaul: it has one on us, and BepInEx loads no plugins at all on a cycle, soft or not.
    // Its integrations are set up in Start, when every plugin has loaded.
    // Soft, not hard: a hard dependency would have BepInEx skip this plugin with only a log line, and the player
    // would never learn why the crew is gone. Soft still loads ModSaveBackups first when it is there.
    [BepInDependency(MissingDependencyNotice.ModSaveBackupsGuid, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(MissingDependencyNotice.ModSaveBackupsLegacyGuid, BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PLUGIN_ID = "com.zorkinian.virtualcrew";
        public const string PLUGIN_NAME = "VirtualCrew";
        public const string PLUGIN_VERSION = "0.4.1";

        //--settings--
        internal static ConfigEntry<KeyboardShortcut> ToggleCrewWindow;
        internal static ConfigEntry<KeyboardShortcut> ResetWindowPositions;
        internal static ConfigEntry<KeyboardShortcut> SupercargoSellAtPortKey;
        internal static ConfigEntry<KeyboardShortcut> ReserveBedKey;
        internal static ConfigEntry<KeyboardShortcut> CrateOwnerKey;
        internal static ConfigEntry<KeyboardShortcut> CargoControllerGrabPortCargoKey;
        internal static ConfigEntry<KeyboardShortcut> CargoPaintCycleModeKey;
        internal static ConfigEntry<bool> ShowCargoArea;
        internal static ConfigEntry<bool> ShowKeepStamps;
        internal static ConfigEntry<KeyboardShortcut> CargoSolverKey;
        internal static ConfigEntry<KeyboardShortcut> CargoSolverClaimKey;
        internal static ConfigEntry<bool> RequireCrewForExternalModFeatures;
        internal static ConfigEntry<bool> TrimTraderSails;
        internal static ConfigEntry<bool> ExtraWorkingStaminaDrain;
        internal static ConfigEntry<float> AutoTrimWatchSeconds;
        internal static ConfigEntry<float> HeaveInGap;
        internal static ConfigEntry<bool> InstrumentationEnabled;
        internal static ConfigEntry<bool> LockWindowPositions;
        internal static ConfigEntry<bool> UsePlayerModelBodies;
        internal static ConfigEntry<float> CrewHeelLean;
        internal static ConfigEntry<string> InstrumentationOutputDirectory;
        internal static ConfigEntry<float> InstrumentationFlushIntervalSeconds;
        internal static ConfigEntry<bool> DiagnosticLogEnabled;
        internal static ConfigEntry<float> DiagnosticSnapshotIntervalSeconds;
        internal static ConfigEntry<int> DiagnosticMaxFileSizeMb;
        internal static ConfigEntry<int> DiagnosticMaxFiles;
        internal static ConfigEntry<bool> DiagnosticSkipUnchangedSnapshots;
        internal static ConfigEntry<KeyboardShortcut> DiagnosticMarkKey;
        internal static ConfigEntry<KeyboardShortcut> ReportKey;
        internal static ConfigEntry<bool> VerboseLogging;
        internal static ConfigEntry<int> ReportLogBufferMb;
        internal static ConfigEntry<int> ReportVesselBufferMb;
        internal static ConfigEntry<int> ReportShipBufferMb;
        internal static ConfigEntry<int> ReportSleepBufferMb;
        internal static ConfigEntry<int> ReportBlueprintBufferMb;
        internal static ConfigEntry<int> ReportSessionsKept;

        internal static ConfigEntry<KeyboardShortcut> PanicAllHands;
        internal static ConfigEntry<bool> SailPicturesEnabled;
        internal static ConfigEntry<bool> ShipPreviewOpen;
        internal static ConfigEntry<bool> CommandWheelEnabled;
        internal static ConfigEntry<bool> CommandWheelPicturesEnabled;
        internal static ConfigEntry<KeyboardShortcut> CommandWheelKey;
        internal static ConfigEntry<CrewRosterSortOrder> CrewRosterSort;

        // Conversations with whoever the Captain looks at, by slot (see CrewKeys): what each slot opens depends on who it is.
        internal static ConfigEntry<KeyboardShortcut> CrewPrimaryKey;
        internal static ConfigEntry<KeyboardShortcut> CrewSecondaryKey;
        internal static ConfigEntry<KeyboardShortcut> CrewTertiaryKey;

        // Navigator maps (docs/NavigatorMaps.md)
        internal static ConfigEntry<string> NavigatorMajorPorts;
        internal static ConfigEntry<bool> ShowNavigatorMapWindow;

        // Crew speech (docs/AnimaleseIntegration.md)
        internal static ConfigEntry<bool> CitizensEnabled;
        internal static ConfigEntry<float> CitizensHubDensity;
        internal static ConfigEntry<float> CitizensSmallPortDensity;
        internal static ConfigEntry<float> CitizensDistance;

        internal static ConfigEntry<bool> ChatterEnabled;
        internal static ConfigEntry<float> ChatterVolume;
        internal static ConfigEntry<bool> ChatterTextOnly;
        internal static ConfigEntry<DarkBalloonMode> ChatterDarkBalloons;
        internal static ConfigEntry<float> ChatterBalloonScale;
        internal static ConfigEntry<int> ChatterBalloonTextSize;
        internal static ConfigEntry<float> ChatterBalloonOpacity;
        internal static ConfigEntry<float> ChatterChattiness;
        internal static ConfigEntry<bool> ChatterActionBarks;
        internal static ConfigEntry<int> ChatterMaxSpeakers;
        internal static ConfigEntry<bool> ChatterForceAllBarks;
        internal static ConfigEntry<bool> ChatterReactions;

        // PID slider ranges
        internal static ConfigEntry<float> PidMaxP;
        internal static ConfigEntry<float> PidMaxI;
        internal static ConfigEntry<float> PidMaxD;

        public static Plugin Instance { get; private set; }

        /// <summary>1 for the copy BepInEx loaded; the harness sets 2, 3, ... on each hot-reloaded copy before it starts.</summary>
        internal static int Generation = 1;

        /// <summary>Patch classes that failed to apply ("Type: message"). The rest of the mod still runs.</summary>
        internal static readonly List<string> PatchFailures = new List<string>();

        /// <summary>True when a required mod is missing: nothing is patched and no crew runtime starts.</summary>
        internal static bool Disabled;

        private Harmony _harmony;
        private CrewRuntime _runtime;

        private void Awake()
        {
            Instance = this;
            CrewDebugLog.Initialize(Logger);

            // Config first: several patches read config entries as soon as they run.
            BindConfig();

            // Without ModSaveBackups the crew could not be saved: run nothing, and say why on screen.
            if (!MissingDependencyNotice.ModSaveBackupsPresent())
            {
                Disabled = true;
                Logger.LogError("ModSaveBackups is not installed. Virtual Crew needs it to save the crew and is disabled. "
                    + "Get it from " + MissingDependencyNotice.ModSaveBackupsUrl);
                gameObject.AddComponent<MissingDependencyNotice>();
                return;
            }

            _harmony = new Harmony(PLUGIN_ID);
            PatchEachClass();

            _runtime = new CrewRuntime();
        }

        private void BindConfig()
        {
            PidMaxP = Config.Bind("Autopilot", "PidMaxP", 0.25f, "Maximum value for the P (proportional) slider.");
            PidMaxI = Config.Bind("Autopilot", "PidMaxI", 0.25f, "Maximum value for the I (integral) slider.");
            PidMaxD = Config.Bind("Autopilot", "PidMaxD", 0.25f, "Maximum value for the D (derivative) slider.");
            ExtraWorkingStaminaDrain = Config.Bind(
                "Crew",
                "ExtraWorkingStaminaDrain",
                false,
                "When enabled, crew assigned to active tasks lose stamina twice as fast. When disabled, working and idle crew use the same baseline stamina drain.");
            AutoTrimWatchSeconds = Config.Bind(
                "Crew",
                "AutoTrimWatchSeconds",
                150f,
                new ConfigDescription("With a Max heel set, how long the First Officer keeps the heel limit after each auto-trim round, in real seconds of normal-speed play (paused, sleeping, waiting and fast time don't count). In one round no sheet or lateen control moves more than a fifth from where it stood (halyards are free: reefing keeps the heel limit). Auto-trim stays on, and the next round (every two game hours) starts another watch. Without a Max heel a round is a single look at the sails and this isn't used. 0 = always keep the heel limit.",
                    new AcceptableValueRange<float>(0f, 600f)));
            HeaveInGap = Config.Bind(
                "Crew",
                "HeaveInGap",
                0.6f,
                new ConfigDescription("Heave In: the gap in metres the deckhands leave between hull and dock.",
                    new AcceptableValueRange<float>(0.1f, 3f)));
            InstrumentationEnabled = Config.Bind(
                "Instrumentation",
                "Enabled",
                false,
                "High-level opt-in for VirtualCrew performance instrumentation. When disabled, profiling cannot run.");
            InstrumentationOutputDirectory = Config.Bind(
                "Instrumentation",
                "OutputDirectory",
                "BepInEx\\VirtualCrewProfiles",
                "Directory for profiling TSV and folded-stack files. Relative paths are resolved from the game working directory.");
            InstrumentationFlushIntervalSeconds = Config.Bind(
                "Instrumentation",
                "FlushIntervalSeconds",
                5f,
                new ConfigDescription(
                    "How often active profiling data is flushed to disk.",
                    new AcceptableValueRange<float>(1f, 60f)));
            DiagnosticLogEnabled = Config.Bind(
                "DiagnosticLog",
                "Enabled",
                false,
                "Record a diagnostic session log (VirtualCrew.log, next to the game's Player.log) for bug reports. Toggled from the Diagnostics window.");
            DiagnosticSnapshotIntervalSeconds = Config.Bind(
                "DiagnosticLog",
                "SnapshotIntervalSeconds",
                1f,
                new ConfigDescription(
                    "Real seconds between ship and sail snapshots, fewer when sleep or waiting speeds the game up. Orders and crew actions are always logged when they happen.",
                    new AcceptableValueRange<float>(0.25f, 30f)));
            DiagnosticMaxFileSizeMb = Config.Bind(
                "DiagnosticLog",
                "MaxFileSizeMB",
                10,
                new ConfigDescription("The log rolls over to VirtualCrew.1.log at this size.",
                    new AcceptableValueRange<int>(1, 200)));
            DiagnosticMaxFiles = Config.Bind(
                "DiagnosticLog",
                "MaxFiles",
                3,
                new ConfigDescription("How many log files to keep, including the current one.",
                    new AcceptableValueRange<int>(1, 9)));
            DiagnosticSkipUnchangedSnapshots = Config.Bind(
                "DiagnosticLog",
                "SkipUnchangedSnapshots",
                true,
                "Skip snapshots when nothing has moved (at anchor, asleep). One is still written every 30 seconds.");
            DiagnosticMarkKey = Config.Bind(
                "DiagnosticLog",
                "MarkKey",
                KeyboardShortcut.Empty,
                "Optional hotkey that drops a player mark into the diagnostic log.");
            ReportKey = Config.Bind(
                "DiagnosticLog",
                "ReportKey",
                new KeyboardShortcut(KeyCode.F12, KeyCode.LeftControl),
                "Writes a problem report (the same as the Report Issue button in the Virtual Crew launcher) to a zip in the save folder's VirtualCrewReports, for sending with a bug report.");
            VerboseLogging = Config.Bind(
                "Logging",
                "Verbose",
                false,
                "Write Virtual Crew's detailed log lines (crew movement, chatter, task progress) to LogOutput.log. "
                + "Off: only warnings, errors and occasional notices. Turn on when reproducing a problem for a bug report.");
            ReportLogBufferMb = Config.Bind(
                "Report",
                "LogBufferMB",
                10,
                new ConfigDescription(
                    "How much of Virtual Crew's recent detailed log to keep in memory for the Report Issue button, whether or not Verbose is on. "
                    + "The oldest lines are dropped first. Uses about twice this much memory. 0 keeps none.",
                    new AcceptableValueRange<int>(0, 100)));
            ReportVesselBufferMb = Config.Bind(
                "Report",
                "VesselBufferMB",
                5,
                new ConfigDescription(
                    "How much of the recent vessel record (ship, sails, wind, orders and crew actions; about 1 MB an hour) to keep in memory for the Report Issue button. "
                    + "Each of your other ships under orders gets a record of her own, of up to half this size. "
                    + "The oldest records are dropped first. 0 keeps none, and the recorder then runs only while the diagnostic log is on.",
                    new AcceptableValueRange<int>(0, 100)));
            ReportShipBufferMb = Config.Bind(
                "Report",
                "ShipBufferMB",
                5,
                new ConfigDescription(
                    "How much of the recent ship motion record (place, heading, speed, heel, rudder, sails and water over the rail twice a second, more often in real time while sleep or waiting speeds the game up; about 3 MB an hour under way) "
                    + "to keep in memory for the Report Issue button. The oldest records are dropped first. 0 keeps none and stops the recording.",
                    new AcceptableValueRange<int>(0, 100)));
            ReportSleepBufferMb = Config.Bind(
                "Report",
                "SleepBufferMB",
                32,
                new ConfigDescription(
                    "How much of the detailed sleep record (the ship's motion and the water around her in every frame and physics step, only while you sleep aboard) "
                    + "to keep in memory for the Report Issue button. Eight game hours asleep take about 5 MB, up to 10 at very high frame rates. "
                    + "The oldest records are dropped first. 0 keeps none and stops the recording.",
                    new AcceptableValueRange<int>(0, 200)));
            ReportBlueprintBufferMb = Config.Bind(
                "Report",
                "BlueprintBufferMB",
                20,
                new ConfigDescription(
                    "How much room (compressed) to keep for vessel blueprints: the layout of each boat you sail this session (decks, controls, rigging, "
                    + "not its look), taken when you change boat or leave a shipyard, for the Report Issue button. About 0.3 MB each. "
                    + "The oldest are dropped first. 0 keeps none (a report still includes the current boat).",
                    new AcceptableValueRange<int>(0, 200)));
            ReportSessionsKept = Config.Bind(
                "Report",
                "SessionsKept",
                3,
                new ConfigDescription(
                    "How many earlier play sessions to keep on disk, so a problem from a session that has ended can still be reported. "
                    + "Each is the buffers above plus the game's logs, written when you quit (and when the game saves, in case it crashes); "
                    + "up to about 30 MB each. 0 keeps none.",
                    new AcceptableValueRange<int>(0, 10)));
            ReportLogBufferMb.SettingChanged += (s, e) => ReportBuffers.ApplyConfig();
            ReportVesselBufferMb.SettingChanged += (s, e) => ReportBuffers.ApplyConfig();
            ReportShipBufferMb.SettingChanged += (s, e) => ReportBuffers.ApplyConfig();
            ReportSleepBufferMb.SettingChanged += (s, e) => ReportBuffers.ApplyConfig();
            ReportBlueprintBufferMb.SettingChanged += (s, e) => ReportBuffers.ApplyConfig();
            ReportBuffers.ApplyConfig();
            TrimTraderSails = Config.Bind(
                "Experimental",
                "TrimTraderSails",
                false,
                "With Economy Overhaul: pose its trading ships' sails by our trim solver instead of its own rule. Looks only. Read when the game starts.");
            RequireCrewForExternalModFeatures = Config.Bind(
                "Integrations",
                "RequireCrewForProfitPercentAndCargoController",
                true,
                "When enabled, VirtualCrew gates Profit Percent and Cargo Controller features behind an awake Supercargo. Disable to avoid interacting with those mods.");

            UsePlayerModelBodies = Config.Bind(
                "Integrations",
                "UsePlayerModelBodies",
                true,
                "When the Sailwind Player Model mod is installed, build crew bodies with it so they walk and put their hands on the helm and winches. Applies to crew spawned after the change.");
            CrewHeelLean = Config.Bind(
                "Integrations",
                "CrewHeelLean",
                0.7f,
                new ConfigDescription("How far Player Model crew bodies lean their upper body back toward upright as the ship heels and pitches: 0 stands square to the deck, 1 keeps the torso fully upright.",
                    new AcceptableValueRange<float>(0f, 1f)));

            CitizensEnabled = Config.Bind("Citizens", "Enabled", true,
                "Ports have people about: they stroll, look over the stalls, carry crates, sit, drink, talk to each other and remark on you. Scenery only: they don't block you, and nothing about them is saved. Turn this off if ports run slowly on your machine: no citizens are made at all, which saves the frame rate they cost. To keep some, lower the densities below instead.");
            CitizensHubDensity = Config.Bind("Citizens", "Citizen Density for Hubs", 5f,
                new ConfigDescription("How crowded the big trading hubs are: 1 is about 14 citizens by day, 5 about 70, 0 none. No port has more than it has room for, and fewer are about at night. A large crowd costs some frame rate.",
                    new AcceptableValueRange<float>(0f, 20f)));
            CitizensSmallPortDensity = Config.Bind("Citizens", "Citizen Density for Small Ports", 1f,
                new ConfigDescription("How crowded every other port is: 1 is about 5 to 14 citizens by day, by the number of shops; 0 none. No port has more than it has room for, and fewer are about at night.",
                    new AcceptableValueRange<float>(0f, 20f)));
            CitizensDistance = Config.Bind("Citizens", "Distance", 90f,
                new ConfigDescription("Citizens further than this from you (metres) are removed, and new ones appear nearer, out of your sight.",
                    new AcceptableValueRange<float>(30f, 150f)));

            ChatterEnabled = Config.Bind("Chatter", "Enabled", true,
                "Crew and recruits speak: their words appear letter by letter over their heads, with a mumbled voice.");
            ChatterVolume = Config.Bind("Chatter", "Volume", 0.6f,
                new ConfigDescription("Loudness of crew voices.", new AcceptableValueRange<float>(0f, 1f)));
            ChatterTextOnly = Config.Bind("Chatter", "TextOnly", false,
                "Show what the crew say without playing their voices.");
            ChatterDarkBalloons = Config.Bind("Chatter", "DarkBalloons", DarkBalloonMode.AtNight,
                "When speech balloons are dark with muted text, easier on the eyes at night: AtNight (follows the sun), Never or Always. A balloon already showing keeps its colours.");
            ChatterBalloonScale = Config.Bind("Chatter", "BalloonScale", 1f,
                new ConfigDescription("Size of the speech balloons on screen, text and frame together (1 = normal, 0.6 = a little over half).",
                    new AcceptableValueRange<float>(0.5f, 1.5f)));
            ChatterBalloonTextSize = Config.Bind("Chatter", "BalloonTextSize", 25,
                new ConfigDescription("Size of the words inside a speech balloon; the balloon fits around them. Multiplied by BalloonScale on screen.",
                    new AcceptableValueRange<int>(12, 40)));
            ChatterBalloonOpacity = Config.Bind("Chatter", "BalloonOpacity", 1f,
                new ConfigDescription("How solid a speech balloon's background is (1 = solid, 0 = words only). Below solid, the words get a thin outline in the background's colour so they stay readable.",
                    new AcceptableValueRange<float>(0f, 1f)));
            ChatterChattiness = Config.Bind("Chatter", "Chattiness", 1f,
                new ConfigDescription("How often the crew speak: multiplies every line's chance (0 = never, 2 = twice as often).",
                    new AcceptableValueRange<float>(0f, 2f)));
            ChatterActionBarks = Config.Bind("Chatter", "ActionBarks", true,
                "Crew may say something as they start a job (\"Hauling on the Jib!\") or acknowledge your orders.");
            ChatterMaxSpeakers = Config.Bind("Chatter", "MaxSimultaneousSpeakers", 2,
                new ConfigDescription("Most crew speaking at the same moment.", new AcceptableValueRange<int>(1, 6)));
            ChatterReactions = Config.Bind("Chatter", "Reactions", true,
                "Crew react to what happens: land sighted, mooring and anchoring, setting off, a panic, crew hired or fired, dawn and dusk, getting tired.");
            // Temporary, for reviewing lines: remove once the line set settles.
            ChatterForceAllBarks = Config.Bind("Chatter", "ForceAllBarks", false,
                "TESTING: every job bark and acknowledgement is said (100% chance, no shared cooldown for automatic work). Crew still wait a few seconds between their own lines. Also toggled by the Developer window's \"Force All Barks\" button.");

            LockWindowPositions = Config.Bind("UI", "LockWindowPositions", false,
                "Prevent Virtual Crew windows from being dragged. Toggled by the Lock/Unlock Windows button in the launcher.");

            ToggleCrewWindow = Config.Bind("CrewHotkeys", "ToggleCrewWindow", new KeyboardShortcut(KeyCode.B),
                "Tap to show or hide the Virtual Crew windows. Hold to free the mouse cursor so the windows can be clicked.");
            ResetWindowPositions = Config.Bind("CrewHotkeys", "ResetWindowPositions", new KeyboardShortcut(KeyCode.Backslash));
            SupercargoSellAtPortKey = Config.Bind("CrewHotkeys", "SupercargoSellAtPort", new KeyboardShortcut(KeyCode.X));
            ReserveBedKey = Config.Bind("CrewHotkeys", "ReserveBed", new KeyboardShortcut(KeyCode.K),
                "Looking at a bed aboard: reserve it for yourself so the crew won't sleep in it, or open it to the crew again.");
            CrateOwnerKey = Config.Bind("CrewHotkeys", "CrateOwner", new KeyboardShortcut(KeyCode.L),
                "Looking at an unsealed crate aboard: assign it to the next owner. The Quartermaster stows supplies in crates assigned to them.");
            CargoControllerGrabPortCargoKey = Config.Bind("CrewHotkeys", "CargoControllerGrabPortCargo", new KeyboardShortcut(KeyCode.Z),
                "With Cargo Controller near a port: aboard, take the next port cargo into your hands; ashore, take the next cargo off your boat (skipping KEPT and nailed cargo).");
            CargoPaintCycleModeKey = Config.Bind("CrewHotkeys", "CargoPaintCycleMode", new KeyboardShortcut(KeyCode.Semicolon),
                "Cycle cargo area painting between Paint, Erase and Off.");
            ShowCargoArea = Config.Bind("UI", "ShowCargoArea", false,
                "Show the painted cargo area on the boat. Toggled from the Supercargo window.");
            ShowKeepStamps = Config.Bind("UI", "ShowKeepStamps", false,
                "Show the KEEP text on cargo marked to keep. Toggled from the Supercargo window.");
            ShowKeepStamps.SettingChanged += (_, __) => SupercargoTradeService.RefreshAllKeepMarkers();
            CargoSolverKey = Config.Bind("CrewHotkeys", "CargoSolverPreviewPlace", new KeyboardShortcut(KeyCode.Quote),
                "Developer mode only: preview where the held or looked-at item would be packed in the painted cargo area; press again on the same item to place it.");
            CargoSolverClaimKey = Config.Bind("CrewHotkeys", "CargoSolverClaimSpot", new KeyboardShortcut(KeyCode.RightBracket),
                "Developer mode only: claim that the looked-at item's current spot works, and log how the packing solver judges it.");

            CrewPrimaryKey = Config.Bind("CrewHotkeys", CrewKeys.PrimaryName, new KeyboardShortcut(KeyCode.J),
                "Looking at someone: the first conversation they offer, as the hint over them shows. "
                + "Navigator: Charts (a navigation or depth chart, or a scroll case for your charts; hand back a chart you hold). "
                + "First Officer: a destination. Steward: refreshments. Quartermaster: a resupply. Supercargo: the cargo. "
                + "A port's trader: send a dispatch to another of your ships. A navigator's chart set out aboard: have it redrawn. "
                + "A recruit waiting by a port's trader: hire them. Cargo aboard: mark it to keep, or unmark it. A scroll case: rename it.");
            CrewSecondaryKey = Config.Bind("CrewHotkeys", CrewKeys.SecondaryName, new KeyboardShortcut(KeyCode.K),
                "Looking at someone: the second conversation they offer. Navigator: My Records (naming land you have set foot "
                + "on, when any awaits a name, then the Island Log). First Officer, Pilot, Lookout, Steward, Quartermaster, "
                + "Supercargo: their standing policies.");
            CrewTertiaryKey = Config.Bind("CrewHotkeys", CrewKeys.TertiaryName, new KeyboardShortcut(KeyCode.L),
                "Looking at someone: the third conversation they offer. Navigator: their standing policies.");
            CrewKeys.MigrateOldKeys(Config);
            ScrambledSeasCharting.BindConfig(Config);
            NavigatorMajorPorts = Config.Bind("NavigatorMaps", "MajorPorts", "",
                "Port names (comma separated) a navigator's chart letters under \"Major ports\". Empty: the game's regional capitals (hub ports).");
            ShowNavigatorMapWindow = Config.Bind("NavigatorMaps", "ShowNavigatorMapWindow", false,
                "Show the Navigator Map window in the launcher. Off by default: ask a navigator for a chart instead. Takes effect on restart.");

            SailPicturesEnabled = Config.Bind("UI", "SailPictures", true,
                "Show the halyard and sheet orders in the windows as pictures of the sail. Off, they are words (1/4 Port, Let Fly). "
                + "The right-click wheel has a setting of its own: CommandWheelPictures.");
            ShipPreviewOpen = Config.Bind("UI", "ShipPreview", true,
                "Show the picture of the ship's sails beside the windows that give sail orders. The boat in their title bars switches it.");
            CommandWheelEnabled = Config.Bind("UI", "CommandWheel", true,
                "Hold the command wheel key (CrewHotkeys > CommandWheel, right-click by default) for half a second to open a wheel of orders: for the sail you are looking at "
                + "(reef or deploy, sheet positions), for another of your ships (follow me, stop, return home, load, sell), or, looking at nothing in particular, Take My Heading for the pilot. "
                + "Release on an order to give it; release on the centre or press Escape to cancel.");
            CommandWheelPicturesEnabled = Config.Bind("UI", "CommandWheelPictures", true,
                "Show the halyard and sheet orders on the command wheel as pictures of the sail. Off, they are words (1/4 Port, Let Fly). "
                + "The windows have a setting of their own: SailPictures.");
            CommandWheelKey = Config.Bind("CrewHotkeys", "CommandWheel", new KeyboardShortcut(KeyCode.Mouse1),
                "Hold to open the command wheel (see UI > CommandWheel). Mouse1 (right-click) uses the game's Activate button, "
                + "and then the wheel stays out of the way of right-click's own uses (an item in hand, a button or winch under the "
                + "crosshair, hailing a crewman). Any other mouse button or key opens the wheel wherever it can.");

            CrewRosterSort = Config.Bind("UI", "CrewRosterSortOrder", CrewRosterSortOrder.DateHired,
                "How the Crew Roster lists the crew on the ship: DateHired, Watch, Role or Alphabetical. "
                + "The roster's Sort Order button cycles through them.");

            PanicAllHands = Config.Bind("CrewHotkeys", "PanicAllHandsOnDeck", new KeyboardShortcut(KeyCode.P),
                "Panic: for 5 real-time minutes all crew are fully rested, awake, have at least 5 in every stat, "
                + "take deckhand work regardless of role, and move twice as fast. Afterwards all crew crash to 0 energy.");
        }

        /// <summary>
        /// Applies each patch class on its own, so one class broken by a game update does not stop the rest
        /// (Harmony's PatchAll stops at the first failure).
        /// </summary>
        private void PatchEachClass()
        {
            PatchFailures.Clear();
            foreach (Type type in AccessTools.GetTypesFromAssembly(Assembly.GetExecutingAssembly()))
            {
                try
                {
                    _harmony.CreateClassProcessor(type).Patch();
                }
                catch (Exception e)
                {
                    PatchFailures.Add(type.Name + ": " + e.Message);
                    Logger.LogError("Patch class " + type.Name + " failed; that feature is disabled. " + e);
                }
            }
        }

        private void OnApplicationQuit()
        {
            if (Disabled)
                return;
            DiagnosticRecorder.Shutdown();
            // Last, so the archive has everything logged on the way out.
            SessionArchive.Flush(final: true);
        }

        private void Start()
        {
            if (Disabled)
                return;
            ModIntegrations.Initialize(_harmony);
            IslandTallTerrainPatches.ApplyToStartedSwitchers();
            if (DeveloperMode.IsEnabled)
                CrewApiProbe.Run();
        }

        private void Update()
        {
            _runtime?.Update();
        }

        /// <summary>
        /// Stops this generation of the mod completely: the runtime's teardown, then every Harmony patch, then
        /// this component. Used by hot reload; returns what was done.
        /// </summary>
        internal List<string> Teardown()
        {
            MapLookTextPlacementPatch.RestoreName();
            MoneyPopupPatch.Restore();
            var report = _runtime != null ? _runtime.Teardown() : new List<string>();
            try
            {
                _harmony?.UnpatchSelf();
                report.Add("unpatched " + PLUGIN_ID);
            }
            catch (Exception e)
            {
                report.Add("unpatch failed: " + e.Message);
            }
            _runtime = null;
            StopAllCoroutines();
            if (Instance == this)
                Instance = null;
            Destroy(this);
            return report;
        }

        internal void RequestEmbarkedVesselScan() => _runtime?.RequestEmbarkedVesselScan();

        internal void RequestVesselScan() => _runtime?.RequestVesselScan();

        internal void OnShipyardEntered() => _runtime?.OnShipyardEntered();

        internal void OnShipyardLeft() => _runtime?.OnShipyardLeft();

        internal bool IsVesselScanPending => _runtime != null && _runtime.IsVesselScanPending;

        /// <summary>Counts vessel scans run, so windows showing sails can rebuild after one.</summary>
        internal int VesselScanCount => _runtime != null ? _runtime.VesselScanCount : 0;
    }
}
