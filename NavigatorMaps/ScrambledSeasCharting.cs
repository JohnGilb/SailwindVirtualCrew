using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Charting the unknown with Scrambled Seas (docs/ScrambledSeasCharting.md). When the Scrambled Seas mod is
    /// loaded and enabled, islands start unplaced and its trader boards say only how far (and, as it is set, which way
    /// or roughly where) each destination lies. A navigator aboard copies the board of each port the ship moors at,
    /// and the Captain's own reading of a mission is noted too; the board book feeds the <see cref="ChartSolver"/>,
    /// whose answers the Island Log gives from port, and whose zones the charts pencil in.
    /// Without it, the game's own charts (<see cref="ChartsAboard"/>) feed the solver in the boards' place.
    /// </summary>
    internal sealed class ScrambledSeasCharting : MonoBehaviour
    {
        private const string Phase = "ScrambledSeas";
        private const string Guid = "com.nandbrew.scrambledseas";
        /// <summary>A port's board can be copied from aboard within this distance of its trade office.</summary>
        internal const float BoardRangeMeters = 1500f;
        /// <summary>A fix is where the boat lay, up to 500 m (8 chart miles) from the trade office.</summary>
        private const double PortOffsetMiles = 8;

        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<int> BoardRefreshDays;
        internal static ConfigEntry<bool> CaptainNotes;

        internal static ScrambledSeasCharting Instance { get; private set; }
        internal static readonly BoardLedger Ledger = new BoardLedger();

        private static bool? _installed;
        private static FieldInfo _pluginEnabled;
        private static object _hint, _cardinal, _coords, _hideDistance;
        private float _nextCheck;

        private readonly Dictionary<int, string> _portKeys = new Dictionary<int, string>();
        /// <summary>Port index to the game day its board was found empty: not offered again until the next day.</summary>
        private static readonly Dictionary<int, int> _emptyBoardDay = new Dictionary<int, int>();

        internal static void BindConfig(ConfigFile config)
        {
            Enabled = config.Bind("ScrambledSeas", "Integration", true,
                "When the Scrambled Seas mod is loaded and enabled: navigators copy trader boards and work out where unseen islands lie "
                + "(the Island Log, key L, and pencilled charts).");
            BoardRefreshDays = config.Bind("ScrambledSeas", "BoardRefreshDays", 3,
                "A navigator copies the whole of a port's trader board again after this many days (at least 1). "
                + "Destinations new to the board are copied sooner.");
            CaptainNotes = config.Bind("ScrambledSeas", "CaptainNotes", true,
                "Note the missions the Captain reads at a trader too (with a navigator aboard).");
        }

        private void Awake()
        {
            Instance = this;
            IslandLogDialog.PortGuess = Guess;
            IslandLogDialog.PortSolving = Solving;
            IslandLogDialog.PortIslands = PortIslands;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (IslandLogDialog.PortGuess == Guess) IslandLogDialog.PortGuess = null;
            IslandLogDialog.PortIslands = null;
            IslandLogDialog.PortSolving = null;
        }

        // ------------------------------------------------------------------ the Scrambled Seas mod

        /// <summary>Scrambled Seas is loaded, enabled for this save, and the integration is on.</summary>
        internal static bool Active
        {
            get
            {
                if (Enabled != null && !Enabled.Value) return false;
                if (_installed == null) Find();
                if (_installed != true) return false;
                try { return _pluginEnabled == null || (bool)_pluginEnabled.GetValue(null); }
                catch { return false; }
            }
        }

        /// <summary>
        /// Scrambled Seas has moved the islands, whether or not the integration is on: the printed charts are wrong. Taken
        /// as so when the mod is there but can't be read.
        /// </summary>
        internal static bool MapScrambled
        {
            get
            {
                if (!Chainloader.PluginInfos.ContainsKey(Guid)) return false;
                if (_installed == null) Find();
                try { return _pluginEnabled == null || (bool)_pluginEnabled.GetValue(null); }
                catch { return true; }
            }
        }

        /// <summary>
        /// Entries the solver may use: the crew's own (lookout bearings, reckoning) always, trader-board entries only while
        /// Scrambled Seas is active.
        /// </summary>
        internal static bool Use(BoardSightingSaveData e) => BoardLedger.IsOwn(e) || Active;

        /// <summary>There is something to pencil in or guess from: lookout bearings, printed charts, or boards under Scrambled Seas.</summary>
        internal static bool HasEvidence => Ledger.LookoutCount > 0 || ChartsAboard.Places.Count > 0 || (Ledger.Count > 0 && Active);

        private static void Find()
        {
            _installed = false;
            if (!Chainloader.PluginInfos.ContainsKey(Guid)) return;
            var main = AccessTools.TypeByName("ScrambledSeas.Main");
            if (main == null)
            {
                CrewDebugLog.Warn(Phase, "Scrambled Seas is loaded but ScrambledSeas.Main wasn't found: charting from boards is off.");
                return;
            }
            _pluginEnabled = AccessTools.Field(main, "pluginEnabled");
            _hint = AccessTools.Field(main, "destinationHint")?.GetValue(null);
            _cardinal = AccessTools.Field(main, "cardinalPrecisionLevel")?.GetValue(null);
            _coords = AccessTools.Field(main, "coordinatePrecisionLevel")?.GetValue(null);
            _hideDistance = AccessTools.Field(main, "hideMissionDistance")?.GetValue(null);
            _installed = true;
            CrewDebugLog.Info(Phase, "Scrambled Seas found: hint " + Hint + ", " + Sectors + " points, " + CoordDecimals
                + " decimals" + (HideDistance ? ", distances hidden" : "") + ".");
        }

        private static object Value(object entry) => entry is ConfigEntryBase e ? e.BoxedValue : null;

        /// <summary>"None", "Heading" or "Coords".</summary>
        internal static string Hint => Value(_hint)?.ToString() ?? "None";
        internal static int Sectors => Value(_cardinal) is int i && i > 0 ? i : 16;
        internal static int CoordDecimals => Value(_coords) is int i ? Math.Max(0, i) : 0;
        internal static bool HideDistance => Value(_hideDistance) is bool b && b;

        // ------------------------------------------------------------------ copying boards

        private void Update()
        {
            try { CollectPencils(); StartNext(); CollectRefined(); }
            catch (Exception e) { CrewDebugLog.Warn(Phase, "Collecting pencils failed: " + e.Message); }
            if (Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + 2f;
            try { ChartsAboard.Check(); }
            catch (Exception e) { CrewDebugLog.Warn(Phase, "Looking over the charts aboard failed: " + e.Message); }
            try { OfferCopy(); }
            catch (Exception e) { CrewDebugLog.Warn(Phase, "Board check failed: " + e.Message); }
            try { LookoutBearings.Check(); }
            catch (Exception e) { CrewDebugLog.Warn(Phase, "Lookout bearings failed: " + e.Message); }
            try { Prewarm(); }
            catch (Exception e) { CrewDebugLog.Warn(Phase, "Solving ahead failed: " + e.Message); }
        }

        /// <summary>
        /// Moored by a port with an awake navigator aboard: offer to copy its board when the last copy is stale. A fresh
        /// copy is looked over again each new day, when a reputation level rises and when the Captain opens the mission
        /// list (traders bring price reports, and a port offers missions wherever it knows the prices); then only the
        /// destinations the book lacks are copied.
        /// </summary>
        private void OfferCopy()
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null || !GameState.playing || !Active || mgr.IsPanicActive
                || !mgr.Crew.Any(c => c.Role == ShipRole.Navigator) || !VirtualCrewManager.IsCurrentBoatMooredOrAnchored())
                return;
            // Economy Overhaul puts the day's price reports up at midnight: give it until the next check to do so.
            bool dayTurned = _lastCheckDay != GameState.day;
            _lastCheckDay = GameState.day;
            if (dayTurned) return;
            // Economy Overhaul shows the Captain's own trade book in place of the port's prices while it is open.
            if (EconomyUI.instance && EconomyUI.instance.uiActive) return;
            var port = NearestPort();
            if (port == null || mgr.Tasks.OfType<CopyBoardTask>().Any(t => t.Port == port))
                return;
            int index = port.portIndex;
            // More reputation reaches further and unlocks goods, so a board copied (or found empty) earlier may have grown.
            bool lookAgain = RepRoseSinceCheck(index) | _lookAgain.Remove(index);
            if (lookAgain) _emptyBoardDay.Remove(index);
            bool fresh = Ledger.IsFresh(index, GameState.day, RefreshDays);
            if (fresh && !lookAgain && _boardReadDay.TryGetValue(index, out int readDay) && readDay == GameState.day)
                return;
            // A board can be empty (prices unknown, bare warehouse, too little reputation). Copying it records
            // nothing, so the ledger would still look stale and the copy would be offered again every check.
            if (_emptyBoardDay.TryGetValue(index, out int emptyDay) && emptyDay == GameState.day)
                return;
            var board = ReadBoard(port, "Board");
            _boardReadDay[index] = GameState.day;
            if (board.Count == 0)
            {
                _emptyBoardDay[index] = GameState.day;
                CrewDebugLog.Debug(Phase, port.GetPortName() + "'s board is empty today; not copying it.");
                return;
            }
            var entries = Ledger.ToCopy(board, index, GameState.day, RefreshDays);
            if (entries.Count == 0) return;
            mgr.Tasks.Submit(new CopyBoardTask(port, entries));
            CrewDebugLog.Debug(Phase, "Offered to copy " + port.GetPortName() + "'s board: " + entries.Count
                + (fresh ? " new destination(s) of " : " of ") + board.Count + ".");
        }

        /// <summary>At least a day: with none, a board just copied would be offered again at once.</summary>
        internal static int RefreshDays => Math.Max(1, BoardRefreshDays?.Value ?? 3);

        /// <summary>The game day at the last check.</summary>
        private static int _lastCheckDay = int.MinValue;
        /// <summary>Port index to the game day its board was last read.</summary>
        private static readonly Dictionary<int, int> _boardReadDay = new Dictionary<int, int>();
        /// <summary>Ports whose board is to be read again at the next check, whatever the day.</summary>
        private static readonly HashSet<int> _lookAgain = new HashSet<int>();

        /// <summary>Read the port's board again at the next check there: the Captain opened it, or a copy was cut short.</summary>
        internal static void LookAgain(Port port)
        {
            if (port) _lookAgain.Add(port.portIndex);
        }

        /// <summary>Another save was loaded: what was seen of the boards this session no longer holds.</summary>
        internal static void ForgetChecks()
        {
            _lastCheckDay = int.MinValue;
            _boardReadDay.Clear();
            _lookAgain.Clear();
            _emptyBoardDay.Clear();
            _repAtCheck.Clear();
            _repBaseline = null;
            if (Instance == null) return;
            // Its solutions too: they would offer the other game's islands until the first solve of this one lands.
            Instance._wanted.Clear();
            Instance._solving.Clear();
            Instance._solved.Clear();
            Instance._latest.Clear();
            Instance._refining.Clear();
            Instance._refined.Clear();
            Instance._latestRefined.Clear();
        }

        /// <summary>Port index to the reputation level of each region when its board was last considered.</summary>
        private static readonly Dictionary<int, int[]> _repAtCheck = new Dictionary<int, int[]>();
        /// <summary>The levels at the first check of the session: what a port not yet considered is compared with.</summary>
        private static int[] _repBaseline;

        /// <summary>
        /// Some region's reputation level is higher than when this port's board was last considered (or, for a port not
        /// yet considered, than at the session's first check). The origin's level sets how far its missions reach; each
        /// destination's level sets which goods it takes.
        /// </summary>
        private static bool RepRoseSinceCheck(int portIndex)
        {
            var now = new int[4];
            try { for (int i = 0; i < now.Length; i++) now[i] = PlayerReputation.GetRepLevel(i); }
            catch { return false; }
            if (_repBaseline == null) _repBaseline = now;
            var then = _repAtCheck.TryGetValue(portIndex, out var seen) ? seen : _repBaseline;
            _repAtCheck[portIndex] = now;
            return now.Where((lvl, i) => lvl > then[i]).Any();
        }

        /// <summary>The port with a trade office within <see cref="BoardRangeMeters"/> of the boat, if any.</summary>
        internal static Port NearestPort()
        {
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!boat || Port.ports == null) return null;
            Port best = null;
            float bestD = BoardRangeMeters;
            foreach (var p in Port.ports)
            {
                if (!p || !p.GetComponent<IslandMissionOffice>()) continue;
                float d = Vector3.Distance(p.transform.position, boat.position);
                if (d <= bestD) { bestD = d; best = p; }
            }
            return best;
        }

        /// <summary>Every destination on the port's board (local and world tabs, every page), as the trader shows them.</summary>
        internal static List<BoardSightingSaveData> ReadBoard(Port port, string source)
        {
            var result = new List<BoardSightingSaveData>();
            if (!port) return result;
            var seen = new HashSet<int>();
            foreach (bool world in new[] { false, true })
                foreach (var m in EconomyOverhaulOffers(port, world) ?? PagedOffers(port, world))
                    if (m?.destinationPort != null && seen.Add(m.destinationPort.portIndex))
                        result.Add(Entry(m, source));
            return result;
        }

        private static List<Mission> PagedOffers(Port port, bool world)
        {
            var all = new List<Mission>();
            for (int page = 0; page < 40; page++)
            {
                Mission[] missions;
                try { missions = port.GetMissions(page, world); }
                catch (Exception e) { CrewDebugLog.Warn(Phase, "Reading " + port.GetPortName() + "'s board failed: " + e.Message); break; }
                if (missions == null || missions.All(m => m == null)) break;
                all.AddRange(missions);
            }
            return all;
        }

        private static bool _offersSought;
        private static MethodInfo _eoVanilla, _eoBuild;

        /// <summary>
        /// A tab of the board as Economy Overhaul would draw it up now. Its pages come from a list kept since the mission
        /// list was last opened, and show only the region the Captain has it filtered to. Null when the mod isn't
        /// there, leaves this port to the game, or has changed: read the pages then.
        /// </summary>
        private static List<Mission> EconomyOverhaulOffers(Port port, bool world)
        {
            if (!_offersSought)
            {
                _offersSought = true;
                var missions = AccessTools.TypeByName("EconomyOverhaul.Missions");
                if (missions != null)
                {
                    _eoVanilla = AccessTools.Method(missions, "Vanilla", new[] { typeof(IslandMissionOffice) });
                    _eoBuild = AccessTools.Method(missions, "Build", new[] { typeof(IslandMissionOffice), typeof(bool) });
                    if (_eoVanilla == null || _eoBuild == null)
                        CrewDebugLog.Warn(Phase, "Economy Overhaul's mission list has changed: boards are read as last opened, with its region filter.");
                }
            }
            if (_eoVanilla == null || _eoBuild == null) return null;
            try
            {
                var office = port.GetComponent<IslandMissionOffice>();
                if (!office || (bool)_eoVanilla.Invoke(null, new object[] { office })) return null;
                return _eoBuild.Invoke(null, new object[] { office, world }) as List<Mission>;
            }
            catch (Exception e)
            {
                _eoBuild = null;
                CrewDebugLog.Warn(Phase, "Reading Economy Overhaul's mission list failed: " + (e.InnerException ?? e).Message
                    + ". Boards are read as last opened, with its region filter.");
                return null;
            }
        }

        /// <summary>What the board says of one mission's destination: computed as Scrambled Seas computes what it shows.</summary>
        internal static BoardSightingSaveData Entry(Mission m, string source)
        {
            var o = m.originPort;
            var d = m.destinationPort;
            float timescale = Sun.sun != null && Sun.sun.initialTimescale > 0 ? Sun.sun.initialTimescale : 0.008f;
            float metresPerMile = 0.514444f / timescale;
            var e = new BoardSightingSaveData
            {
                originPort = o.portIndex, destinationPort = d.portIndex, originName = o.GetPortName(), destinationName = d.GetPortName(),
                day = GameState.day, source = source, hint = Hint, metresPerMile = metresPerMile,
                miles = HideDistance ? -1 : Mathf.RoundToInt(m.distance * 100f / metresPerMile),
            };
            if (e.hint == "Heading")
            {
                Vector3 a = o.transform.position, b = d.transform.position;
                // CompassRose.GetHeadingDegrees: the bearing from origin to destination, 0 north (+z), 90 east (+x).
                double deg = Math.Atan2(b.x - a.x, b.z - a.z) * 180 / Math.PI;
                if (deg < 0) deg += 360;
                e.sectors = Sectors;
                e.sector = BoardLedger.SectorOf(deg, e.sectors);
            }
            else if (e.hint == "Coords")
            {
                var g = FloatingOriginManager.instance.GetGlobeCoords(d.transform);
                e.decimals = CoordDecimals;
                e.longitude = (float)Math.Round(g.x, e.decimals);
                e.latitude = (float)Math.Round(g.z, e.decimals);
            }
            return e;
        }

        internal static void Record(IEnumerable<BoardSightingSaveData> entries)
        {
            foreach (var e in entries) Ledger.Record(e);
        }

        /// <summary>The Captain read a mission at a trader: noted when a navigator is aboard.</summary>
        internal static void NoteCaptainRead(Mission m)
        {
            if (m?.originPort == null || m.destinationPort == null || !Active || (CaptainNotes != null && !CaptainNotes.Value)) return;
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null || !mgr.Crew.Any(c => c.Role == ShipRole.Navigator)) return;
            var e = Entry(m, "CaptainNotes");
            var known = Ledger.Entries.FirstOrDefault(x => x.originPort == e.originPort && x.destinationPort == e.destinationPort);
            if (known != null && known.source == "Board" && known.day >= e.day) return;
            Ledger.Record(e);
        }

        // ------------------------------------------------------------------ islands of ports

        /// <summary>The island key of a port (its <see cref="LookoutVisibility"/> key), or a stand-in until the island is found.</summary>
        internal string KeyOf(int portIndex)
        {
            if (_portKeys.TryGetValue(portIndex, out var key)) return key;
            var tracker = IslandDistanceTracker.instance;
            if (tracker?.islands != null)
                foreach (var island in tracker.islands)
                    if (island != null && IslandNaming.TryGetPort(island, out var p) && p)
                        _portKeys[p.portIndex] = LookoutVisibility.GetIslandKey(island);
            return _portKeys.TryGetValue(portIndex, out key) ? key : "port:" + portIndex;
        }

        private IEnumerable<KeyValuePair<string, string>> PortIslands()
        {
            if (!HasEvidence) return Enumerable.Empty<KeyValuePair<string, string>>();
            return ChartNames(true);
        }

        private string FromKey(BoardSightingSaveData e) => BoardLedger.FromKey(e, KeyOf);
        private string ToKey(BoardSightingSaveData e) => BoardLedger.ToKey(e, KeyOf, Identified);

        // Islands a lookout has called that nobody aboard can name yet, by island key. Looked up again when the book
        // changes and every couple of seconds (the Captain lands somewhere, the navigator takes sights there).
        private static HashSet<string> _unidentified = new HashSet<string>();
        private static int _identityLedgerRevision = -1;
        private static int _identityRevision;
        private static float _nextIdentityCheck;

        /// <summary>
        /// The crew know which island this is: the Captain has been there, the navigator has taken sights there, or the
        /// ship has lain there. Only then may a bearing on it be joined to what the boards say of it.
        /// </summary>
        private static bool Identified(string key)
        {
            RefreshIdentity();
            return !_unidentified.Contains(key);
        }

        private static void RefreshIdentity()
        {
            if (Instance == null || (_identityLedgerRevision == Ledger.Revision && Time.unscaledTime < _nextIdentityCheck)) return;
            _identityLedgerRevision = Ledger.Revision;
            _nextIdentityCheck = Time.unscaledTime + 2f;
            var now = new HashSet<string>();
            if (Ledger.LookoutCount > 0)
            {
                var lainAt = Ledger.LainAt(Instance.KeyOf);
                foreach (var e in Ledger.Entries)
                    if (BoardLedger.IsLookout(e) && !lainAt.Contains(e.destinationIsland) && !now.Contains(e.destinationIsland)
                        && !KnownToCaptain(e.destinationIsland))
                        now.Add(e.destinationIsland);
            }
            if (now.SetEquals(_unidentified)) return;
            _unidentified = now;
            _identityRevision++;
        }

        /// <summary>
        /// The island whose waters a key of <see cref="PortIslands"/> is listed under: land seen but not identified goes
        /// with the port it was seen from (its own waters would give it away).
        /// </summary>
        internal static string WatersKey(string key)
        {
            if (Instance == null || !BoardLedger.IsSightedKey(key)) return key;
            return Ledger.Entries.Where(BoardLedger.IsLookout).OrderBy(e => e.day)
                .FirstOrDefault(e => Instance.ToKey(e) == key)?.originIsland ?? key;
        }

        /// <summary>The Captain has been to the island: a port they visited, or one the navigator has taken sights at.</summary>
        internal static bool KnownToCaptain(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            var log = VirtualCrewManager.Instance?.NavigatorLog;
            if (log != null && log.Islands.TryGetValue(key, out var logged) && logged.Sights.Count > 0) return true;
            var island = IslandNaming.FindByKey(key);
            return island != null && LookoutIslandKnowledge.HasPlayerVisitedIsland(island);
        }

        /// <summary>
        /// The names of the islands in the usable entries, by key. A board names its ports; an island known only from a
        /// lookout's bearing goes by "???" until the Captain has been there (in the Island Log, with the bearing it was
        /// seen on, so several can be told apart), under a key of its own, so no board's name reaches it.
        /// </summary>
        private Dictionary<string, string> ChartNames(bool forLog)
        {
            var names = new Dictionary<string, string>();
            var named = new HashSet<string>();
            var known = new Dictionary<string, bool>();
            bool Known(string k)
            {
                if (!known.TryGetValue(k, out bool v)) known[k] = v = !BoardLedger.IsSightedKey(k) && KnownToCaptain(k);
                return v;
            }
            // A lookout's entry keeps the name the island had when the bearing was called, often "Island #N" from before
            // the Captain landed: name it as it is now, keeping the recorded name when the island has none yet.
            var live = new Dictionary<string, string>();
            string Named(string k, string recorded)
            {
                if (!live.TryGetValue(k, out string n))
                {
                    var island = IslandNaming.FindByKey(k);
                    live[k] = n = island != null ? IslandNaming.NameOf(island) : null;
                }
                return string.IsNullOrEmpty(n) ? recorded : n;
            }
            foreach (var e in Ledger.Entries.Where(Use).OrderByDescending(BoardLedger.IsOwn).ThenBy(e => e.day))
            {
                string a = FromKey(e), b = ToKey(e);
                if (a == null || b == null) continue;
                if (!BoardLedger.IsOwn(e))
                {
                    names[a] = e.originName;
                    names[b] = e.destinationName;
                    named.Add(a);
                    named.Add(b);
                    continue;
                }
                // The origin is the port we lay at when the bearing was called: been there.
                if (!names.ContainsKey(a) || !named.Contains(a)) { names[a] = Named(a, e.originName); named.Add(a); }
                if (named.Contains(b)) continue;
                if (Known(b)) { names[b] = Named(b, e.destinationName); named.Add(b); }
                else if (!names.ContainsKey(b))
                    names[b] = forLog ? "??? (" + CompassWords.Point16(e.sector * 360.0 / Math.Max(1, e.sectors))
                        + " of " + e.originName + ")" : "???";
            }
            foreach (var p in ChartsAboard.Places)
                if (!named.Contains(p.Key)) names[p.Key] = p.Name;
            return names;
        }

        // ------------------------------------------------------------------ solving

        /// <summary>
        /// One solution of the board book, from one reference (docs/ScrambledSeasCharting.md 10b): on the one sheet
        /// (<see cref="ChartSheet"/>), whatever chart draws it. Its sheet is measured in chart miles east and north of
        /// (<see cref="Lat0"/>, <see cref="Lon0"/>) when absolute, else of the reference.
        /// </summary>
        internal sealed class PencilLayer
        {
            public ChartSolution Solution;
            public ChartSolverInput Input;
            public string Reference;
            /// <summary>The sheet's origin: chart miles are measured east and north of here (an absolute solution).</summary>
            public double Lat0, Lon0;
            public Dictionary<string, string> Names = new Dictionary<string, string>();
            /// <summary>The names as the Island Log has them, telling lands seen but not identified apart.</summary>
            public Dictionary<string, string> LogNames = new Dictionary<string, string>();
            /// <summary>Islands the world map gives exactly.</summary>
            public HashSet<string> Printed = new HashSet<string>();
            /// <summary>The islands held to one zone, and its middle: what the First Officer can make for.</summary>
            public Dictionary<string, ZoneCentre> Zones = new Dictionary<string, ZoneCentre>();
            /// <summary>The cartouche's note on what the pencil can't yet say (null: nothing to add).</summary>
            public string Note;
            /// <summary>False until a fix or a coordinate box ties the boards to the chart: then nothing is pencilled.</summary>
            public bool Placed;
            internal int SolveMilliseconds;
            /// <summary>Counts up as solves are started: a later one was worked out from fresher data.</summary>
            internal int Order;
        }

        /// <summary>Solutions by reference and data revision, the newest landed per reference, and those being worked out.</summary>
        private readonly Dictionary<string, PencilLayer> _solved = new Dictionary<string, PencilLayer>();
        private readonly Dictionary<string, PencilLayer> _latest = new Dictionary<string, PencilLayer>();
        private readonly Dictionary<string, System.Threading.Tasks.Task<PencilLayer>> _solving = new Dictionary<string, System.Threading.Tasks.Task<PencilLayer>>();
        /// <summary>References to solve when their turn comes: one solve runs at a time.</summary>
        private readonly SolveQueue _wanted = new SolveQueue();
        private static int _pencilsSolved;
        private int _solvesStarted;

        /// <summary>Changes whenever the boards or the island sights change, or land seen from port is identified.</summary>
        private static int DataRevision
        {
            get
            {
                if (!HasEvidence) return 0;
                var log = VirtualCrewManager.Instance?.NavigatorLog;
                int sights = 0;
                if (log != null)
                    foreach (var i in log.Islands.Values) sights += i.Revision + i.Sights.Count * 7919;
                RefreshIdentity();
                return Ledger.Revision * 92821 + ChartsAboard.Revision * 32452843 + _identityRevision * 15485863 + sights + 1;
            }
        }

        /// <summary>Changes when the boards or sights change, and when a solution lands: a pencilled chart is redrawn then.</summary>
        internal static int PencilRevision => DataRevision * 31 + _pencilsSolved;

        private string HereKey()
        {
            var here = NearestPort();
            return here ? KeyOf(here.portIndex) : null;
        }

        /// <summary>
        /// The island a sketch drawn now is centred on, as the solver would pick it: the port we lie at when the boards
        /// link from it or a printed chart has it, else the first island they link from, else one on the world map. Null when there's nothing to pencil.
        /// </summary>
        internal static string SketchReferenceHere()
        {
            if (Instance == null || !HasEvidence || VirtualCrewManager.Instance == null) return null;
            var input = new ChartSolverInput();
            Ledger.AddTo(input, Instance.KeyOf, 0, 0, Use, Identified);
            string here = Instance.HereKey();
            if (here != null && (input.Links.Any(l => l.From == here) || ChartsAboard.Has(here))) return here;
            return input.Links.Count > 0 ? input.Links[0].From : ChartsAboard.Places.FirstOrDefault()?.Key;
        }

        /// <summary>
        /// The newest solution to take destinations from: the one from here, else (while that is being worked out) any other
        /// tied to the chart. Null when there is none yet.
        /// </summary>
        internal static PencilLayer DestinationLayer()
        {
            string reference = SketchReferenceHere();
            if (reference == null) return null;
            var layer = Instance.Solved(reference);
            return layer ?? Instance._latest.Values.Where(l => l.Placed).OrderByDescending(l => l.Order).FirstOrDefault();
        }

        /// <summary>
        /// The solution from <paramref name="reference"/>. Worked out off the main thread (seconds, with a full book), one
        /// reference at a time; until it lands this gives the reference's previous solution (or null). Never wait for
        /// one on the main thread: that froze the game for as long as the solve took. <paramref name="first"/>: the
        /// Captain is waiting for it (<see cref="Solving"/>), so it goes ahead of the charts'.
        /// </summary>
        private PencilLayer Solved(string reference, bool first = false)
        {
            if (reference == null) return null;
            string key = reference + "|" + DataRevision;
            if (_solved.TryGetValue(key, out var done)) return done;
            if (!_solving.ContainsKey(key) && key != _failed) _wanted.Want(reference, first);
            return _latest.TryGetValue(reference, out var stale) ? stale : null;
        }

        /// <summary>The solve that last failed (reference and data revision): the same again would fail too.</summary>
        private string _failed;

        /// <summary>
        /// Asks for the solution from the port the ship lies at; whether it is still being worked out. While a board is
        /// being copied the previous solution does: the book changes every few seconds.
        /// </summary>
        private bool Solving(string hereKey)
        {
            if (hereKey == null || !HasEvidence) return false;
            var latest = Solved(hereKey, true);
            string key = hereKey + "|" + DataRevision;
            return !_solved.ContainsKey(key) && key != _failed && !(latest != null && CopyingBoard);
        }

        /// <summary>A navigator is copying a board now: the book changes every few seconds until they are done.</summary>
        private static bool CopyingBoard => VirtualCrewManager.Instance != null
            && VirtualCrewManager.Instance.Tasks.OfType<CopyBoardTask>().Any(t => t.Status == CrewTaskStatus.Working);

        /// <summary>
        /// Starts the next solve wanted, from the data as it is now, once the one before has landed. Each entry of a
        /// copied board once started solves of its own for every chart in view, and the dozens at once stalled the game.
        /// </summary>
        private void StartNext()
        {
            if (_wanted.Count == 0 || _solving.Count > 0 || !HasEvidence || VirtualCrewManager.Instance == null) return;
            string reference = _wanted.Next(false, CopyingBoard, _latest.ContainsKey);
            if (reference == null) return;
            string key = reference + "|" + DataRevision;
            if (!_solved.ContainsKey(key)) _solving[key] = Start(reference);
        }

        /// <summary>Builds the input here, on the main thread; the solver is pure code and touches nothing else.</summary>
        private System.Threading.Tasks.Task<PencilLayer> Start(string reference)
        {
            var log = VirtualCrewManager.Instance.NavigatorLog;
            // The sheet's centre: the reference's own fix, else the fixes' mean, else a coordinate box; a sketch ignores it.
            var keys = new HashSet<string>();
            foreach (var e in Ledger.Entries.Where(Use)) { keys.Add(FromKey(e)); keys.Add(ToKey(e)); }
            var printed = ChartsAboard.Places;
            foreach (var p in printed) keys.Add(p.Key);
            var fixedIslands = log.Islands.Values.Where(i => i.HasPosition && keys.Contains(i.Key)).ToList();
            double lat0 = 0, lon0 = 0;
            var printedHere = printed.FirstOrDefault(p => p.Key == reference);
            if (printedHere != null) { lat0 = printedHere.Latitude; lon0 = printedHere.Longitude; }
            else if (log.Islands.TryGetValue(reference, out var here) && here.HasPosition && keys.Contains(reference)) { lat0 = here.Latitude; lon0 = here.Longitude; }
            else if (fixedIslands.Count > 0) { lat0 = fixedIslands.Average(i => i.Latitude); lon0 = fixedIslands.Average(i => i.Longitude); }
            else if (printed.Count > 0) { lat0 = printed.Average(p => p.Latitude); lon0 = printed.Average(p => p.Longitude); }
            else
            {
                var box = Ledger.Entries.Where(Use).FirstOrDefault(e => e.hint == "Coords");
                if (box != null) { lat0 = box.latitude; lon0 = box.longitude; }
            }
            var input = new ChartSolverInput { PreferredReference = reference, TrueSheet = printed.Count > 0 };
            Ledger.AddTo(input, KeyOf, lat0, lon0, Use, Identified);
            var layer = new PencilLayer { Reference = reference, Input = input, Lat0 = lat0, Lon0 = lon0, Names = ChartNames(false), LogNames = ChartNames(true), Order = ++_solvesStarted };
            foreach (var i in fixedIslands)
            {
                input.Fixes[i.Key] = new SolverFix
                {
                    X = (i.Longitude - lon0) * BoardLedger.ChartMilesPerDegree, Y = (i.Latitude - lat0) * BoardLedger.ChartMilesPerDegree,
                    Half = i.TrustDegrees * BoardLedger.ChartMilesPerDegree + PortOffsetMiles,
                };
                if (!string.IsNullOrEmpty(i.Name)) layer.Names[i.Key] = i.Name;
            }
            // The world map's islands stand exactly where it has them, whatever our sights say; a regional map's within a
            // small zone, which our own sights there may narrow.
            foreach (var p in printed)
            {
                double x = (p.Longitude - lon0) * BoardLedger.ChartMilesPerDegree, y = (p.Latitude - lat0) * BoardLedger.ChartMilesPerDegree;
                if (p.Exact)
                {
                    input.Fixes[p.Key] = new SolverFix { X = x, Y = y };
                    layer.Printed.Add(p.Key);
                }
                else
                    input.Boxes[p.Key] = SolverBox.Around(x, y, PrintedCharts.ZoneDegrees * BoardLedger.ChartMilesPerDegree);
            }
            ChartSheet.Apply(input, reference);
            // A fix whose box leaves even the widest sheet would empty its island's region: leave it out (it only loosens).
            double half = input.X1;
            foreach (var k in input.Fixes.Where(kv => Math.Abs(kv.Value.X) + kv.Value.Half > half || Math.Abs(kv.Value.Y) + kv.Value.Half > half)
                .Select(kv => kv.Key).ToList())
                input.Fixes.Remove(k);
            return System.Threading.Tasks.Task.Run(() =>
            {
                var t0 = DateTime.UtcNow;
                var sol = ChartSolver.Solve(input);
                layer.Solution = sol;
                layer.Placed = sol.Absolute;
                layer.Zones = ChartSolver.ZoneCentres(sol, input);
                layer.Note = Note(sol);
                layer.SolveMilliseconds = (int)(DateTime.UtcNow - t0).TotalMilliseconds;
                return layer;
            });
        }

        /// <summary>
        /// The cartouche's note on the pencil: how far our fixes may have all of it off (one error, shared, so it isn't
        /// drawn into each zone), and what turns it to north and how surely.
        /// </summary>
        private static string Note(ChartSolution sol)
        {
            if (!sol.Absolute) return "Pencil: boards not yet tied to a fix.";
            var lines = new List<string>();
            double off = Math.Round(sol.PlacementError / 5) * 5;
            if (off >= 5) lines.Add("Pencil: may all be off together by " + off.ToString("0") + " miles.");
            if (!sol.NorthKnown) lines.Add("Turned about our fix; north unknown" + (sol.MayBeMirrored ? ", may be mirrored." : "."));
            else if (sol.NorthByBearing || sol.NorthByFixes)
                lines.Add("North by " + (sol.NorthByBearing ? "the lookout's bearings" : "our fixes")
                    + (sol.TurnError >= 1 ? ", to " + Math.Ceiling(sol.TurnError).ToString("0") + "°" : "") + (sol.MayBeMirrored ? "; may be mirrored." : "."));
            return lines.Count > 0 ? string.Join("\n", lines) : null;
        }

        /// <summary>Takes in the solutions worked out since last frame (main thread): keep them, and let the charts redraw.</summary>
        private void CollectPencils()
        {
            if (_solving.Count == 0) return;
            foreach (var kv in _solving.Where(p => p.Value.IsCompleted).ToList())
            {
                _solving.Remove(kv.Key);
                if (kv.Value.IsFaulted || kv.Value.IsCanceled)
                {
                    _failed = kv.Key;
                    CrewDebugLog.Warn(Phase, "Solving the board book failed: " + kv.Value.Exception?.GetBaseException().Message);
                    continue;
                }
                var layer = kv.Value.Result;
                var sol = layer.Solution;
                // Overtaken by a solve from fresher data.
                if (_latest.TryGetValue(layer.Reference, out var newer) && newer.Order > layer.Order) continue;
                // One revision kept per reference: an older one is never asked for again.
                foreach (var old in _solved.Keys.Where(k => k.StartsWith(layer.Reference + "|", StringComparison.Ordinal)).ToList())
                    _solved.Remove(old);
                if (_solved.Count > 16) _solved.Clear();
                _solved[kv.Key] = layer;
                _latest[layer.Reference] = layer;
                _pencilsSolved++;
                CrewDebugLog.Debug(Phase, "Solved the board book about " + layer.Reference + ": " + sol.Regions.Count + " islands, "
                    + layer.Input.Fixes.Count + " fixes, sheet ±" + layer.Input.X1 + " mi, " + layer.SolveMilliseconds + " ms"
                    + (sol.CantSolve.Count > 0 ? "; can't solve " + sol.CantSolve.Count : "") + ".");
                Announce(sol, layer.Names);
            }
        }

        /// <summary>The Island Log's guess from port: null when the boards say nothing of either island.</summary>
        private IslandGuessInput Guess(string hereKey, string toKey)
        {
            if (!HasEvidence) return null;
            var layer = Solved(hereKey);
            var sol = layer?.Solution;
            if (sol == null || !sol.Regions.ContainsKey(toKey) || !sol.Regions.ContainsKey(hereKey)) return null;
            return ChartSolver.GuessFrom(sol, layer.Input, hereKey, toKey);
        }

        /// <summary>
        /// How far east and north (degrees) an island lies of another going by the boards' solution from
        /// <paramref name="from"/>; its middle for one that could be anywhere in an area. False while that is still being
        /// worked out, and when the boards don't say.
        /// </summary>
        internal static bool TryOffset(string from, string to, out double east, out double north)
        {
            east = north = 0;
            if (Instance == null || !HasEvidence || VirtualCrewManager.Instance == null) return false;
            var regions = Instance.Solved(from)?.Solution?.Regions;
            if (regions == null || !TryMiddle(regions, from, out var a) || !TryMiddle(regions, to, out var b)) return false;
            east = (b.X - a.X) / BoardLedger.ChartMilesPerDegree;
            north = (b.Y - a.Y) / BoardLedger.ChartMilesPerDegree;
            return true;
        }

        private static bool TryMiddle(Dictionary<string, RegionSummary> regions, string island, out RegionSummary middle)
        {
            if (!regions.TryGetValue(island, out middle) || middle == null) return false;
            // Either of two places, as far from the reference: one will do.
            if (middle.Kind == RegionKind.Twin && middle.A != null) middle = middle.A;
            else if (middle.Kind == RegionKind.Unknown || middle.Kind == RegionKind.Off || middle.Kind == RegionKind.CantSolve) return false;
            return true;
        }

        /// <summary>Lying at a port with something to solve: work out the view from here ahead of the Island Log.</summary>
        private void Prewarm()
        {
            if (!HasEvidence || VirtualCrewManager.Instance == null) return;
            Solved(HereKey());
        }

        // ------------------------------------------------------------------ the pencil layer

        /// <summary>
        /// What a chart pencils in: the solution from the chart's own reference, the port it was first drawn at (kept
        /// on the chart, so a chart keeps its perspective wherever it is looked at). Null when there is nothing to
        /// pencil yet; the previous solution while a fresher one is worked out (<see cref="PencilRevision"/> changes
        /// when it lands).
        /// </summary>
        internal static PencilLayer Pencil(NavigatorMapSaveData map)
        {
            if (map == null || Instance == null || !HasEvidence || VirtualCrewManager.Instance == null) return null;
            if (string.IsNullOrEmpty(map.sketchReference))
                map.sketchReference = SketchReferenceHere();
            var coarse = Instance.Solved(map.sketchReference);
            return coarse == null ? null : Instance.Refined(coarse, map);
        }

        /// <summary>Window solutions by coarse key and window, the newest landed per reference and window, and those being worked out.</summary>
        private readonly Dictionary<string, PencilLayer> _refined = new Dictionary<string, PencilLayer>();
        private readonly Dictionary<string, PencilLayer> _latestRefined = new Dictionary<string, PencilLayer>();
        private readonly Dictionary<string, System.Threading.Tasks.Task<PencilLayer>> _refining = new Dictionary<string, System.Threading.Tasks.Task<PencilLayer>>();

        /// <summary>
        /// The pencil a chart draws: when the one sheet is coarser than <see cref="ChartSheet.Cell"/> (the boards reach
        /// far) and the chart shows a narrower view, the sheet solved again over just that view at the fine cell
        /// (<see cref="ChartSolver.Refine"/>), so a harbour chart keeps its detail. Until that lands: the previous
        /// one for the same view, else the coarse sheet.
        /// </summary>
        private PencilLayer Refined(PencilLayer coarse, NavigatorMapSaveData map)
        {
            var sol = coarse.Solution;
            if (sol == null || map.spanDegrees <= 0f) return coarse;
            double mpd = BoardLedger.ChartMilesPerDegree;
            // The view in sheet miles: an absolute chart where its centre falls on the sheet; a sketch about its reference.
            double cx = 0, cy = 0;
            if (sol.Absolute)
            {
                cx = (map.centerLongitude - coarse.Lon0) * mpd;
                cy = (map.centerLatitude - coarse.Lat0) * mpd;
            }
            double halfW = NavigatorMapRules.LongitudeSpan(map) * 0.5 * mpd, halfH = map.spanDegrees * 0.5 * mpd;
            var input = coarse.Input;
            if (!ChartSheet.Window(input.X0, input.X1, input.Y0, input.Y1, input.Cell, cx, cy, halfW, halfH,
                    out double x0, out double x1, out double y0, out double y1))
                return coarse;
            string view = coarse.Reference + "|" + x0 + "," + y0 + "," + x1 + "," + y1;
            string key = view + "|" + DataRevision;
            if (_refined.TryGetValue(key, out var done)) return done;
            // Refine only the coarse solution of the current data; a stale coarse one is still being replaced.
            if (_solved.ContainsKey(coarse.Reference + "|" + DataRevision) && !_refining.ContainsKey(key))
            {
                var layer = new PencilLayer
                {
                    Reference = coarse.Reference, Input = coarse.Input, Lat0 = coarse.Lat0, Lon0 = coarse.Lon0,
                    Names = coarse.Names, LogNames = coarse.LogNames, Printed = coarse.Printed, Zones = coarse.Zones, Note = coarse.Note, Placed = coarse.Placed,
                };
                _refining[key] = System.Threading.Tasks.Task.Run(() =>
                {
                    var t0 = DateTime.UtcNow;
                    layer.Solution = ChartSolver.Refine(sol, input, x0, x1, y0, y1, ChartSheet.Cell);
                    layer.SolveMilliseconds = (int)(DateTime.UtcNow - t0).TotalMilliseconds;
                    return layer;
                });
            }
            return _latestRefined.TryGetValue(view, out var stale) ? stale : coarse;
        }

        private void CollectRefined()
        {
            if (_refining.Count == 0) return;
            foreach (var kv in _refining.Where(p => p.Value.IsCompleted).ToList())
            {
                _refining.Remove(kv.Key);
                if (kv.Value.IsFaulted || kv.Value.IsCanceled)
                {
                    CrewDebugLog.Warn(Phase, "Refining a chart's pencil failed: " + kv.Value.Exception?.GetBaseException().Message);
                    continue;
                }
                var layer = kv.Value.Result;
                string view = kv.Key.Substring(0, kv.Key.LastIndexOf('|'));
                foreach (var old in _refined.Keys.Where(k => k.StartsWith(view + "|", StringComparison.Ordinal)).ToList())
                    _refined.Remove(old);
                if (_refined.Count > 32) _refined.Clear();
                if (_latestRefined.Count > 64) _latestRefined.Clear();
                _refined[kv.Key] = layer;
                _latestRefined[view] = layer;
                _pencilsSolved++;
                var s = layer.Solution;
                CrewDebugLog.Debug(Phase, "Refined the pencil about " + layer.Reference + " over x " + s.X0 + ".." + (s.X0 + s.NX * s.Cell)
                    + ", y " + s.Y0 + ".." + (s.Y0 + s.NY * s.Cell) + " at " + s.Cell + " mi, " + layer.SolveMilliseconds + " ms.");
            }
        }

        private readonly HashSet<string> _announced = new HashSet<string>();

        /// <summary>
        /// The navigator owns up once a session to each island beyond the sums (solutions from different references
        /// can disagree at the edges, so a name isn't forgotten and repeated).
        /// </summary>
        private void Announce(ChartSolution sol, Dictionary<string, string> names)
        {
            var fresh = sol.CantSolve.Where(k => !_announced.Contains(k)).ToList();
            if (fresh.Count == 0) return;
            foreach (var k in fresh) _announced.Add(k);
            var nav = VirtualCrewManager.Instance?.Crew.FirstOrDefault(c => c.Role == ShipRole.Navigator);
            if (nav == null) return;
            var list = fresh.Select(k => names != null && names.TryGetValue(k, out var n) && !string.IsNullOrEmpty(n) ? n : k).ToList();
            string joined = list.Count == 1 ? list[0] : string.Join(", ", list.Take(list.Count - 1)) + " and " + list[list.Count - 1];
            ChatterSystem.TrySay(nav, "nav.cantsolve", CrewChats.Situation().Set("island", joined), 1.0, null, 0, force: true);
            CrewDebugLog.Info(Phase, "Can't solve " + joined + ".");
        }

        // ------------------------------------------------------------------ harness

        internal static string Describe()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Scrambled Seas: " + (Active ? "active" : "inactive") + ", hint " + Hint + ", " + Sectors + " points, " + CoordDecimals + " decimals"
                + (HideDistance ? ", distances hidden" : ""));
            foreach (var e in Ledger.Entries.OrderBy(e => e.originName).ThenBy(e => e.destinationName))
                sb.AppendLine("  " + e.originName + " -> " + e.destinationName + ": " + (e.miles >= 0 ? e.miles + " mi" : "-") + " " + e.hint
                    + (e.hint == "Heading" ? " " + e.sector + "/" + e.sectors : e.hint == "Coords" ? " " + e.latitude + "," + e.longitude : "")
                    + " day " + e.day + " (" + e.source + ")");
            return sb.ToString();
        }
    }

    /// <summary>The Captain's notes: a mission read at a trader while Scrambled Seas is active.</summary>
    [HarmonyPatch(typeof(MissionDetailsUI), "UpdateMap")]
    internal static class MissionDetailsCaptainNotesPatch
    {
        private static void Postfix(Mission ___currentMission)
        {
            try { ScrambledSeasCharting.NoteCaptainRead(___currentMission); }
            catch (Exception e) { CrewDebugLog.Warn("ScrambledSeas", "Captain's notes failed: " + e.Message); }
        }
    }

    /// <summary>The Captain opens a port's mission list: the navigator looks the board over again.</summary>
    [HarmonyPatch(typeof(MissionListUI), "EnablePortMissionUI")]
    internal static class MissionListOpenedPatch
    {
        private static void Postfix(PortDude dude)
        {
            try { if (dude) ScrambledSeasCharting.LookAgain(dude.GetPort()); }
            catch (Exception e) { CrewDebugLog.Warn("ScrambledSeas", "Noting the open mission list failed: " + e.Message); }
        }
    }
}
