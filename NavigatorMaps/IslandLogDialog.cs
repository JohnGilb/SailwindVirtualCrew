using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The Island Log (docs/ScrambledSeasCharting.md 9), the navigator's My Records conversation: looking at a navigator,
    /// the Crew - Secondary key (K) opens it, and it needs no charting kit. While land the Captain set foot on awaits a
    /// name, that comes first (<see cref="NameIslandDialog"/>) and the log follows once it is recorded. The Captain may make an
    /// entry of their own, a latitude, a longitude or both, or ask after an island. For an island the navigator asks which waters, then which island, and reports on it: at sea, from
    /// the sights in the log and our last fix; moored at a port, their best guess from that port (from the two
    /// islands' sights, or the Scrambled Seas boards when <see cref="PortGuess"/> knows more). Then they read back the
    /// island's sights, newest first, and the Captain may strike out the ones not worth keeping.
    /// </summary>
    internal sealed class IslandLogDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "IslandLog";

        private enum Stage { Closed, Menu, Entry, Region, Island, Report }

        /// <summary>An island the navigator can talk about: one with sights, or (in port) one the boards mention.</summary>
        internal sealed class Entry
        {
            public string Key;
            public string Name;
            public ChartRegion Region;
        }

        /// <summary>
        /// What the navigator can say of island <c>to</c> from the port <c>here</c> (keys), beyond the sights; null to use
        /// the sights alone. Set by the Scrambled Seas charting when it is active.
        /// </summary>
        internal static Func<string, string, IslandGuessInput> PortGuess;

        /// <summary>
        /// Whether what <see cref="PortGuess"/> goes by, from the port <c>here</c>, is still being worked out (asking
        /// also sets that going): the report waits for it, and the game doesn't.
        /// </summary>
        internal static Func<string, bool> PortSolving;

        /// <summary>Further islands the navigator can talk about in port (the boards' ports), by key and name.</summary>
        internal static Func<IEnumerable<KeyValuePair<string, string>>> PortIslands;

        private static IslandLogDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._stage != Stage.Closed;

        private Stage _stage;
        private Crewman _navigator;
        private List<Entry> _entries = new List<Entry>();
        private List<ChartRegion> _regions = new List<ChartRegion>();
        private ChartRegion _region;
        private Entry _island;
        private string _hereKey, _hereName;
        private string _report;
        // The report waits for the boards to be worked out.
        private bool _working;
        private int _choice;
        private int _sight = -1;
        private int _confirm = -1;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;
        private string _hint;
        // The Captain's entry, as typed.
        private const string InputContext = "IslandLogDialog";
        private readonly string[] _typed = { "", "" };
        private readonly KitField[] _fields = new KitField[2];
        private KitLabel _reads;
        private int _focus = -1;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "IslandLogDialog", this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        private static KeyboardShortcut Key => CrewKeys.Secondary;
        private static string KeyName => CrewKeys.Name(Key);

        // The log, to open once naming is done (the frame after, so the key that recorded the name answers nothing here).
        private Crewman _after;
        private int _afterFrame;

        // ------------------------------------------------------------------ look and key

        private void Update()
        {
            _hint = null;
            if (_stage == Stage.Closed)
            {
                if (_after != null && Time.frameCount > _afterFrame)
                {
                    var navigator = _after;
                    _after = null;
                    if (VirtualCrewManager.Instance != null && VirtualCrewManager.Instance.Crew.Contains(navigator))
                        Open(navigator, quietIfEmpty: true);
                    return;
                }
                TickLook();
                return;
            }
            if (ConversationRules.MustEnd || _navigator == null || !VirtualCrewManager.Instance.Crew.Contains(_navigator))
            {
                Close();
                return;
            }
            if (ConversationRules.Leaving)
            {
                Bye();
                return;
            }
            TickKeys();
            if (_working && _stage == Stage.Report && !Working())
            {
                Report();
                Changed();
            }
        }

        private void TickLook()
        {
            var mgr = VirtualCrewManager.Instance;
            if (!ConversationRules.CanOffer(mgr))
                return;
            var c = CrewChats.LookedAt(mgr);
            if (c == null || c.Role != ShipRole.Navigator || (c.CurrentTask?.IsRest ?? false))
                return;
            _hint = KeyName + " my records";
            CrewLookHint.Show(c, KeyName, "my records", () => Records(c));
            if (CrewKeys.Down(Key))
                Records(c);
        }

        // ------------------------------------------------------------------ open and close

        internal static string OpenFor(Crewman navigator) => _instance == null ? "no dialog" : _instance.Open(navigator);

        /// <summary>
        /// The My Records conversation: land awaiting a name is named first (<see cref="NameIslandDialog"/>), and only
        /// once it is recorded does the Island Log follow; with none awaiting, straight to the log.
        /// </summary>
        internal static string RecordsFor(Crewman navigator) => _instance == null ? "no dialog" : _instance.Records(navigator);

        private string Records(Crewman navigator)
        {
            if (navigator == null || _stage != Stage.Closed || !ConversationRules.CanBegin)
                return "busy";
            if (IslandNaming.AwaitingNames().Count > 0)
                return NameIslandDialog.OpenFor(navigator, named => { _after = named; _afterFrame = Time.frameCount; });
            return Open(navigator);
        }

        private string Open(Crewman navigator, bool quietIfEmpty = false)
        {
            if (navigator == null || _stage != Stage.Closed || !ConversationRules.CanBegin)
                return "busy";
            FindHere();
            _entries = Known();
            // Just after naming, an empty log goes unmentioned: the navigator has said their piece.
            if (_entries.Count == 0 && quietIfEmpty)
                return "nothing logged";
            _regions = ChartRegions.Present(_entries, e => e.Region);
            _navigator = navigator;
            _choice = 0;
            _controls.Take();
            _stage = Stage.Menu;
            Say(navigator, "nav.log.ask.what", Ctx());
            Changed();
            CrewDebugLog.Debug(Phase, "My Records with " + navigator.Name + ": " + _entries.Count + " islands in " + _regions.Count
                + " regions" + (_hereName != null ? ", at " + _hereName : "") + ".");
            return "asking what";
        }

        private void AskIsland()
        {
            var navigator = _navigator;
            if (_entries.Count == 0)
            {
                Say(navigator, _hereKey != null ? "nav.log.empty.port" : "nav.log.empty", Ctx());
                return;
            }
            _choice = 0;
            if (_regions.Count == 1)
            {
                _region = _regions[0];
                _stage = Stage.Island;
                Say(navigator, "nav.log.ask.island", Ctx().Set("region", ChartRegions.Name(_region)));
            }
            else
            {
                _stage = Stage.Region;
                Say(navigator, "nav.log.ask.region", Ctx());
            }
            Changed();
        }

        // ------------------------------------------------------------------ the Captain's entry

        private void AskEntry()
        {
            _stage = Stage.Entry;
            _typed[0] = _typed[1] = "";
            TextInputHotkeySuppressor.SetActive(InputContext, true);
            Say(_navigator, "nav.log.entry.ask", Ctx());
            Changed();
        }

        private float? Read(int field) => CoordinateText.TryParse(_typed[field], field == 0, out float degrees) ? degrees : (float?)null;

        // How the navigator reads what is typed; what they can't read is left out of the log.
        private string ReadsAs()
        {
            float? lat = Read(0), lon = Read(1);
            if (!lat.HasValue && !lon.HasValue)
                return "Nothing to write yet.";
            return "To write: " + (lat.HasValue ? NavigationResult.FormatLat(lat.Value, 1) : "no latitude") + ", "
                + (lon.HasValue ? NavigationResult.FormatLon(lon.Value, 1) : "no longitude");
        }

        private void RecordEntry()
        {
            float? lat = Read(0), lon = Read(1);
            if (!lat.HasValue && !lon.HasValue)
            {
                Say(_navigator, "nav.log.entry.unreadable", Ctx());
                _focus = 0;
                return;
            }
            if (!VirtualCrewManager.Instance.RecordCaptainsEntry(lat, lon, out string island))
            {
                CrewDebugLog.Warn(Phase, "The Captain's entry was not recorded: no ship.");
                return;
            }
            CrewDebugLog.Info(Phase, "The Captain's entry: " + ReadsAs() + (island != null ? ", at " + island : "") + ".");
            var ctx = Ctx();
            if (island != null) ctx.Set("island", island);
            var navigator = _navigator;
            Close();
            Say(navigator, island != null ? "nav.log.entry.island" : "nav.log.entry.done", ctx);
        }

        // The fields have the keys: Enter records, Tab goes to the other field, the right button goes back.
        private void TickEntry()
        {
            bool typing = _fields.Any(f => f != null && f.IsFocused);
            for (int i = 0; i < 2; i++)
                if (_fields[i] != null) _typed[i] = _fields[i].Text;
            if (Input.GetKeyDown(KeyCode.Tab))
                _focus = _fields[0] != null && _fields[0].IsFocused ? 1 : 0;
            else if (ConversationRules.Answering(typing: true))
                RecordEntry();
            else if (ConversationRules.GoingBack(typing))
                BackToMenu();
        }

        private void BackToMenu()
        {
            StopTyping();
            _choice = _stage == Stage.Entry ? 0 : 1;
            _stage = Stage.Menu;
            Changed();
        }

        private void StopTyping()
        {
            TextInputHotkeySuppressor.SetActive(InputContext, false);
            TextInputHotkeySuppressor.SetTyping(InputContext, false);
            _fields[0] = _fields[1] = null;
            _reads = null;
        }

        private void Close()
        {
            _controls.GiveBack();
            StopTyping();
            _stage = Stage.Closed;
            _navigator = null;
            _island = null;
            _working = false;
            _entries = new List<Entry>();
            _regions = new List<ChartRegion>();
            _confirm = -1;
            _sight = -1;
            _buttons = null;
            _sightRows = null;
            if (_window) _window.Hide();
        }

        private void Bye()
        {
            var navigator = _navigator;
            Close();
            if (navigator != null) Say(navigator, "nav.log.bye", Ctx());
        }

        /// <summary>The conversation moved on: the window shows the new question or report.</summary>
        private void Changed()
        {
            _shape++;
            if (_window) _window.Show();
        }

        // ------------------------------------------------------------------ what the navigator knows

        /// <summary>The port island we're moored at, if any.</summary>
        private void FindHere()
        {
            _hereKey = _hereName = null;
            if (!VirtualCrewManager.IsCurrentBoatMooredOrAnchored() || !VirtualCrewManager.TryFindNearbyIsland(out var island) || island == null)
                return;
            _hereKey = LookoutVisibility.GetIslandKey(island);
            _hereName = IslandNaming.DisplayName(island);
        }

        private List<Entry> Known()
        {
            var log = VirtualCrewManager.Instance.NavigatorLog;
            var byKey = new Dictionary<string, Entry>();
            foreach (var i in log.Islands.Values)
                if (i.Sights.Count > 0 || i.Exact)
                    byKey[i.Key] = new Entry { Key = i.Key, Name = i.DisplayName };
            if (_hereKey != null && PortIslands != null)
            {
                try
                {
                    foreach (var kv in PortIslands())
                        if (!string.IsNullOrEmpty(kv.Key) && !byKey.ContainsKey(kv.Key))
                            byKey[kv.Key] = new Entry { Key = kv.Key, Name = kv.Value };
                }
                catch (Exception e)
                {
                    CrewDebugLog.Warn(Phase, "Port islands failed: " + e.Message);
                }
            }
            foreach (var e in byKey.Values)
                e.Region = FirstOfficerDestinationDialog.RegionOf(ScrambledSeasCharting.WatersKey(e.Key));
            return byKey.Values.OrderBy(e => e.Name).ToList();
        }

        private ChartIsland Logged(string key) =>
            key != null && VirtualCrewManager.Instance.NavigatorLog.Islands.TryGetValue(key, out var i) ? i : null;

        private LineContext Ctx()
        {
            var ctx = CrewChats.Situation();
            if (_hereName != null) ctx.Set("here", _hereName);
            if (_island != null) ctx.Set("island", _island.Name);
            return ctx;
        }

        // ------------------------------------------------------------------ the report

        /// <summary>The navigator's report on the chosen island: spoken, and shown in the dialog.</summary>
        private void Report()
        {
            _working = Working();
            if (_working)
            {
                _report = "One moment, " + CrewSpeech.Title + ". I'm working it out from the boards...";
                return;
            }
            var parts = new List<string>();
            var said = new List<string>();
            var ctx = Ctx();
            string key = _hereKey != null ? PortKey(ctx) : null;
            if (key == null)
                key = SightsKey(ctx);
            Pick(key, ctx, parts);
            var logged = Logged(_island.Key);
            if (logged != null && logged.Sights.Count > 0 && !logged.Exact && logged.SightsDisagree)
                Pick("nav.log.disagree", ctx, parts);
            if (_hereKey != null && key.StartsWith("nav.log.port.") && logged != null && logged.Sights.Count > 0)
                Pick("nav.log.port.sights", ctx.Set("count", IslandGuessRules.Count(logged.Sights.Count))
                    .Set("sights", logged.Sights.Count == 1 ? "sight" : "sights"), parts);
            _report = string.Join(" ", parts.ToArray());
            if (parts.Count > 0 && ChatterSystem.CanTalk(_navigator))
                ChatterSystem.SayParts(_navigator, parts, key, 0f);
            CrewDebugLog.Debug(Phase, _navigator.Name + " [" + key + "]: " + _report);
        }

        private bool Working()
        {
            if (_hereKey == null || _island == null || _island.Key == _hereKey || PortSolving == null) return false;
            try { return PortSolving(_hereKey); }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Working out the boards failed: " + e.Message);
                return false;
            }
        }

        private void Pick(string key, LineContext ctx, List<string> parts)
        {
            var line = CrewSpeech.Picker.Pick(key, ctx.WithSpeaker(_navigator, CrewSpeech.IsFemale(_navigator)));
            if (line != null)
                parts.AddRange(line.Parts);
            else
                CrewDebugLog.Debug(Phase, "No line in [" + key + "] fits.");
        }

        /// <summary>From the sights and our last fix: the key, with the context filled.</summary>
        private string SightsKey(LineContext ctx)
        {
            var island = Logged(_island.Key);
            if (island == null || (island.Sights.Count == 0 && !island.Exact))
                return "nav.log.report.none";
            float error = island.TrustDegrees;
            if (!island.Exact)
                ctx.Set("count", IslandGuessRules.Count(island.Sights.Count))
                   .Set("sights", island.Sights.Count == 1 ? "sight" : "sights")
                   .Set("day", island.Sights[0].Day);
            if (!island.HasPosition)
            {
                bool lat = island.HasLatitude;
                ctx.Set("position", NavigatorMapRules.SayCoordinate(lat ? island.Latitude : island.Longitude, lat, error, island.DialMinutes));
                return lat ? "nav.log.report.lat" : "nav.log.report.lon";
            }
            ctx.Set("position", NavigatorMapRules.SayCoordinate(island.Latitude, true, error, island.DialMinutes) + " "
                + NavigatorMapRules.SayCoordinate(island.Longitude, false, error, island.DialMinutes));
            if (VirtualCrewManager.Instance.TryGetLastNavigatorFix(out float lat0, out float lon0))
            {
                double miles = NavigatorMapRules.DistanceMiles(lat0, lon0, island.Latitude, island.Longitude);
                ctx.Set("has_fix", "yes").Set("distance", IslandGuessRules.Miles(miles))
                   .Set("direction", IslandGuessRules.Points16[IslandGuessRules.Sector(island.Longitude - lon0, island.Latitude - lat0)]);
            }
            else
                ctx.Set("has_fix", "no");
            return island.Exact ? "nav.log.report.exact" : "nav.log.report";
        }

        /// <summary>The guess from the port we lie at, or null when there's nothing to go on but the sights.</summary>
        private string PortKey(LineContext ctx)
        {
            IslandGuessInput input = null;
            if (_island.Key == _hereKey)
                input = new IslandGuessInput { Same = true };
            else if (PortGuess != null)
            {
                try { input = PortGuess(_hereKey, _island.Key); }
                catch (Exception e) { CrewDebugLog.Warn(Phase, "Port guess failed: " + e.Message); }
            }
            if (input == null)
                input = SightsGuess();
            if (input == null)
                return null;
            var guess = IslandGuessRules.Describe(input);
            guess.Fill(ctx, input);
            return guess.LineKey;
        }

        /// <summary>Without boards: both islands' sights give one bearing and distance.</summary>
        private IslandGuessInput SightsGuess()
        {
            var here = Logged(_hereKey);
            var there = Logged(_island.Key);
            if (here == null || !here.HasPosition || there == null || !there.HasPosition)
                return null;
            double m = NavigatorMapRules.MilesPerDegree;
            return new IslandGuessInput
            {
                Compact = true, Fixes = 2,
                Offsets = new List<KeyValuePair<double, double>>
                {
                    new KeyValuePair<double, double>((there.Longitude - here.Longitude) * m, (there.Latitude - here.Latitude) * m),
                },
            };
        }

        // ------------------------------------------------------------------ choosing

        private string Question =>
            _stage == Stage.Menu ? "What shall it be, " + CrewSpeech.Title + "?" :
            _stage == Stage.Region ? "Which waters, " + CrewSpeech.Title + "?" :
            _stage == Stage.Island ? ChartRegions.Name(_region) + ". Which island?" : _report;

        private List<Entry> Islands() => _entries.Where(e => e.Region == _region).ToList();

        private List<string> Options =>
            _stage == Stage.Menu ? new List<string> { "I'd like to make an entry in the log.", "What do we know of an island?" } :
            _stage == Stage.Region ? _regions.Select(ChartRegions.Name).ToList() :
            _stage == Stage.Island ? Islands().Select(e => e.Name).ToList() : new List<string>();

        private void TickKeys()
        {
            if (_stage == Stage.Entry)
            {
                TickEntry();
                return;
            }
            int step = ConversationRules.Step();
            bool up = step < 0;
            bool down = step > 0;
            bool enter = ConversationRules.Answering();
            bool back = ConversationRules.GoingBack();
            if (_stage == Stage.Report)
            {
                var sights = Logged(_island?.Key)?.Sights;
                int n = sights?.Count ?? 0;
                if (_confirm >= 0)
                {
                    if (enter || Input.GetKeyDown(KeyCode.Y)) Strike(_confirm);
                    else if (back || Input.GetKeyDown(KeyCode.N)) _confirm = -1;
                    return;
                }
                if (n > 0 && up) _sight = _sight <= 0 ? n - 1 : _sight - 1;
                if (n > 0 && down) _sight = (_sight + 1) % n;
                if ((Input.GetKeyDown(KeyCode.Delete) || enter) && _sight >= 0 && _sight < n) _confirm = _sight;
                else if (back) BackToIslands();
                return;
            }
            int count = Options.Count;
            if (count == 0) return;
            if (up) _choice = (_choice + count - 1) % count;
            if (down) _choice = (_choice + 1) % count;
            if (enter) Answer(_choice);
            else if (back) Back();
        }

        private void Answer(int choice)
        {
            if (_stage == Stage.Menu)
            {
                if (choice == 0) AskEntry();
                else if (choice == 1) AskIsland();
                return;
            }
            if (_stage == Stage.Region)
            {
                if (choice < 0 || choice >= _regions.Count) return;
                _region = _regions[choice];
                _stage = Stage.Island;
                _choice = 0;
                Changed();
                Say(_navigator, "nav.log.ask.island", Ctx().Set("region", ChartRegions.Name(_region)));
                return;
            }
            if (_stage != Stage.Island) return;
            var islands = Islands();
            if (choice < 0 || choice >= islands.Count) return;
            _island = islands[choice];
            _stage = Stage.Report;
            _sight = -1;
            _confirm = -1;
            Report();
            Changed();
        }

        private void Back()
        {
            if (_stage == Stage.Island && _regions.Count > 1)
            {
                _choice = Math.Max(0, _regions.IndexOf(_region));
                _stage = Stage.Region;
                Changed();
                return;
            }
            if (_stage == Stage.Menu) Bye();
            else BackToMenu();
        }

        private void BackToIslands()
        {
            _stage = Stage.Island;
            _working = false;
            _choice = Math.Max(0, Islands().IndexOf(_island));
            _confirm = -1;
            Changed();
        }

        private void Strike(int index)
        {
            var log = VirtualCrewManager.Instance.NavigatorLog;
            var island = Logged(_island.Key);
            var s = island != null && index >= 0 && index < island.Sights.Count ? island.Sights[index] : null;
            _confirm = -1;
            if (s == null || !log.StrikeSight(_island.Key, index))
                return;
            CrewDebugLog.Info(Phase, "Struck the day " + s.Day + " sight of " + _island.Name + " (" + (s.Navigator ?? "?") + ").");
            Say(_navigator, "nav.log.strike", Ctx());
            // Charts already inked keep the island where they drew it (updates only add); a redraw or a new chart
            // uses the new fix.
            _sight = Math.Min(_sight, island.Sights.Count - 1);
            Report();
            Changed();
        }

        private static string Say(Crewman c, string key, LineContext ctx)
        {
            if (c == null) return "nobody";
            string result = ChatterSystem.TrySay(c, key, ctx, 1.0, null, 0, force: true);
            CrewDebugLog.Debug(Phase, key + " " + c.Name + ": " + result);
            return result;
        }

        // ------------------------------------------------------------------ the window

        private sealed class SightRow
        {
            public KitButton Line;
            public KitButton Strike;
            public KitLabel Ask;
            public KitButton Yes, No;
        }

        private List<KitButton> _buttons;
        private List<SightRow> _sightRows;

        string IConversationView.Title => ConversationRules.Title(_navigator, "Navigator", _stage == Stage.Island || _stage == Stage.Region || _stage == Stage.Report ? "My Records · Island Log" : "My Records");
        int IConversationView.Shape => _shape;
        float IConversationView.Width => _stage == Stage.Report ? 700f : 520f;
        bool IConversationView.Centered => false;

        string IConversationView.Help => _stage == Stage.Entry
            ? "Such as 31° 15' N, 31 15 or 31.25 · one is enough · Tab for the other · Enter to record · right-click to go back · Esc to leave"
            : _stage != Stage.Report ? ConversationRules.ChooseHelp
            : "Arrows pick a sight · Enter or Delete to strike it (Y or N to be sure) · Backspace for another island · Esc to leave";

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            _sightRows = null;
            if (_stage == Stage.Closed)
                return;
            if (_stage == Stage.Entry)
            {
                window.Question(body, "Where do you make us, " + CrewSpeech.Title + "?");
                for (int i = 0; i < 2; i++)
                {
                    int field = i;
                    var line = body.Row();
                    line.Label(i == 0 ? "Latitude" : "Longitude", KitTextStyle.Plain).Size(width: 110f);
                    _fields[i] = window.TextField(line, _typed[i], v => _typed[field] = v, i == 0 ? "31° 15' N" : "4° 30' E");
                    _fields[i].Input.characterLimit = 24;
                    _fields[i].Size(height: 30f, flexibleWidth: 1f);
                }
                _reads = body.Label("", KitTextStyle.Small);
                _focus = 0;
                var answers = body.Row();
                window.Option(answers, "Write it down", RecordEntry);
                window.Option(answers, "Never mind", BackToMenu);
                return;
            }
            if (_stage != Stage.Report)
            {
                window.Question(body, Question);
                _buttons = window.Options(body, Options, i =>
                {
                    _choice = i;
                    Answer(i);
                });
                return;
            }

            window.Subject(body, _island?.Name ?? "");
            window.Question(body, _report ?? "");
            var logged = Logged(_island?.Key);
            var sights = logged?.Sights;
            if (sights != null && sights.Count > 0)
            {
                body.Label(logged.Exact ? "Sights, newest first (not used: the world map has her exactly):"
                    : "Sights, newest first (the share each has of latitude / longitude):", KitTextStyle.Small);
                _sightRows = new List<SightRow>(sights.Count);
                for (int i = 0; i < sights.Count; i++)
                    _sightRows.Add(SightLine(body, sights, i, logged.Exact));
            }
            var row = body.Row();
            window.Option(row, "Another island", BackToIslands);
            window.Option(row, "That's all", Bye);
        }

        private SightRow SightLine(KitPanel body, IReadOnlyList<IslandSight> sights, int i, bool unused)
        {
            var s = sights[i];
            string where = (s.HasLatitude ? NavigatorMapRules.FormatCoordinate(s.Latitude, true) : "no latitude") + "  "
                + (s.HasLongitude ? NavigatorMapRules.FormatCoordinate(s.Longitude, false) : "no longitude");
            string share = unused ? "" : Pct(IslandSightRules.Share(sights, s, true), s.HasLatitude) + " / " + Pct(IslandSightRules.Share(sights, s, false), s.HasLongitude);
            string who = (s.Day > 0 ? "Day " + s.Day : "Earlier") + " · " + (s.Navigator ?? "?") + (s.Method != null ? " · " + s.Method : "");

            var row = body.Row();
            var line = new SightRow();
            line.Line = row.Button(who + "   " + where + "   " + share, () => { _sight = i; _confirm = -1; });
            line.Line.Text.alignment = TextAnchor.MiddleLeft;
            line.Line.Text.fontSize = 13;
            line.Strike = row.Button("Strike", () => { _sight = i; _confirm = i; }, 70f);
            line.Ask = row.Label("Strike it out?", KitTextStyle.Plain);
            line.Ask.Size(width: 116f);
            line.Ask.Text.alignment = TextAnchor.MiddleRight;
            line.Yes = row.Button("Yes", () => Strike(i), 46f);
            line.No = row.Button("No", () => _confirm = -1, 46f);
            return line;
        }

        void IConversationView.Refresh(ConversationWindow window)
        {
            if (_stage == Stage.Entry)
            {
                _reads?.Set(ReadsAs());
                if (_focus >= 0 && _fields[_focus] != null && _fields[_focus].Go.activeInHierarchy)
                {
                    _fields[_focus].Input.Select();
                    _fields[_focus].Input.ActivateInputField();
                    _focus = -1;
                }
                return;
            }
            if (_stage != Stage.Report)
            {
                window.Choose(_buttons, _choice);
                return;
            }
            if (_sightRows == null)
                return;
            for (int i = 0; i < _sightRows.Count; i++)
            {
                var row = _sightRows[i];
                bool asking = _confirm == i;
                row.Line.Selected = i == _sight;
                row.Strike.Visible = !asking;
                row.Ask.Visible = row.Yes.Visible = row.No.Visible = asking;
            }
            if (_sight >= 0 && _sight < _sightRows.Count)
                window.Reveal(_sightRows[_sight].Line);
        }

        void IConversationView.CloseClicked() => Bye();

        private static string Pct(double share, bool has) => has ? Mathf.RoundToInt((float)share * 100f) + "%" : "–";

        // ------------------------------------------------------------------ harness

        /// <summary>Harness: where the conversation is, and the report and sights when one is up.</summary>
        internal static string State()
        {
            if (_instance == null) return "no dialog";
            var d = _instance;
            if (d._stage == Stage.Closed) return "closed" + (d._hint != null ? " (hint: " + d._hint + ")" : "");
            if (d._stage == Stage.Entry) return "entry: \"" + d._typed[0] + "\", \"" + d._typed[1] + "\"; " + d.ReadsAs();
            if (d._stage != Stage.Report)
                return d._stage.ToString().ToLowerInvariant() + " (choice " + d._choice + "): " + string.Join(", ", d.Options.ToArray());
            var sights = d.Logged(d._island?.Key)?.Sights;
            return "report on " + d._island?.Name + (d._hereName != null ? " at " + d._hereName : "") + ": " + d._report
                + (sights == null ? "" : "\n" + string.Join("\n", sights.Select((s, i) => i + ". day " + s.Day + " " + (s.Navigator ?? "?") + " "
                    + (s.HasLatitude ? NavigatorMapRules.FormatCoordinate(s.Latitude, true) : "-") + " "
                    + (s.HasLongitude ? NavigatorMapRules.FormatCoordinate(s.Longitude, false) : "-")).ToArray()));
        }

        internal static string HarnessOpen() => OpenFor(VirtualCrewManager.Instance?.Navigator);

        /// <summary>Harness: the My Records conversation, as the key opens it (naming first when land awaits a name).</summary>
        internal static string HarnessRecords() => RecordsFor(VirtualCrewManager.Instance?.Navigator);

        internal static string HarnessAnswer(int choice)
        {
            if (_instance == null || _instance._stage == Stage.Closed) return State();
            _instance._choice = choice;
            _instance.Answer(choice);
            return State();
        }

        /// <summary>Harness: types the Captain's entry and records it.</summary>
        internal static string HarnessEntry(string latitude, string longitude)
        {
            if (_instance == null || _instance._stage != Stage.Entry) return State();
            _instance._typed[0] = latitude;
            _instance._typed[1] = longitude;
            _instance.RecordEntry();
            return State();
        }

        internal static string HarnessStrike(int index)
        {
            if (_instance == null || _instance._stage != Stage.Report) return State();
            _instance.Strike(index);
            return State();
        }

        internal static string HarnessClose()
        {
            _instance?.Bye();
            return State();
        }
    }
}
