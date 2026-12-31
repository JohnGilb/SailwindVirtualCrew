using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.EventSystems;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The Charts conversation with a navigator, in person (docs/NavigatorMaps.md 2.2-2.4). Looking at a navigator
    /// offers the Crew - Primary key ("charts"); holding a navigator map offers "return the chart" instead.
    /// The conversation pauses the Captain (cursor freed the way the game's menus do it): the navigator asks each
    /// question aloud and the answers are listed under it (wheel or arrows pick, click or Enter answers, Backspace
    /// goes back). The first is what the Captain wants: a navigation chart, a depth chart of one island, or a scroll
    /// case to keep charts in (section 13), handed over at once. A chart needs a charting kit aboard (without one the
    /// navigator says so). After the paper, a navigation chart's questions follow, and the Captain frames it on a live
    /// preview (drag to move, wheel to zoom); a depth chart (section 12) asks for the island (region, then island),
    /// tide and wind instead, its survey is taken first when the vessel lies there and none is kept, and the Captain
    /// frames it the same way (the whole island, or closer, down to a harbour). Last, the Captain may name the chart.
    /// </summary>
    internal sealed class NavigatorMapDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "NavigatorMaps";
        private const float StartSpan = 6f;

        private enum Stage { Closed, Asking, Sounding, Framing, AskingName, Naming }

        private sealed class Question
        {
            public string Id;
            public string Text;
            public string[] Options;
            public Func<NavigatorMapSettings, bool> Applies;
            public Func<NavigatorMapSettings, int> Get;
            public Action<NavigatorMapSettings, int> Set;
        }

        /// <summary>The kind question's last option: no chart, a scroll case to keep charts in (docs/NavigatorMaps.md 13).</summary>
        private const int ScrollCaseOption = 2;

        private static readonly Question[] Questions =
        {
            // What the Captain wants (docs/NavigatorMaps.md 12): a depth chart's questions follow, else the navigation
            // ones (DepthChartRules.Asks decides which kind each question belongs to); or a scroll case, and no chart.
            new Question { Id = "kind", Text = "What can I do for you, " + PlayerTitles.Default + "?", Options = new[] { "A navigation chart", "A depth chart of one island", "A scroll case to keep my charts in" },
                Applies = s => true, Get = s => (int)s.kind, Set = (s, i) => s.kind = (NavigatorMapKind)i },
            new Question { Id = "paper", Text = "How much paper should I use?", Options = new[] { "Half size", "Three-quarter size", "Typical size", "Larger size", "Huge size" },
                Applies = s => true, Get = s => Math.Max(0, Array.IndexOf(NavigatorMapRules.PaperSizes, s.paper)), Set = (s, i) => s.paper = NavigatorMapRules.PaperSizes[i] },
            // The island: a region, then an island in it (its options are the dialog's own, see OptionsOf).
            new Question { Id = "island", Text = "Which island shall I sound?", Options = new string[0],
                Applies = s => true, Get = s => 0, Set = (s, i) => { } },
            new Question { Id = "tide", Text = "At what tide shall I draw it?", Options = new[] { "Low tide", "Mid tide", "High tide" },
                Applies = s => true, Get = s => (int)s.tide, Set = (s, i) => s.tide = (DepthChartTide)i },
            new Question { Id = "wind", Text = "How much wind shall I allow for in the troughs?", Options = new[] { "Light", "Moderate", "Strong", "Storm" },
                Applies = s => true, Get = s => (int)s.wind, Set = (s, i) => s.wind = (DepthChartWind)i },
            new Question { Id = "islands", Text = "Shall I put the islands on it?", Options = new[] { "Yes", "No" },
                Applies = s => true, Get = s => s.islands ? 0 : 1, Set = (s, i) => s.islands = i == 0 },
            new Question { Id = "coast", Text = "Their coastlines too, or a mark for each?", Options = new[] { "Coastlines", "Just a mark" },
                Applies = s => s.islands, Get = s => s.coastlines ? 0 : 1, Set = (s, i) => s.coastlines = i == 0 },
            new Question { Id = "names", Text = "Which names shall I letter?", Options = new[] { "Major ports", "All ports", "All land" },
                Applies = s => s.islands, Get = s => (int)s.names, Set = (s, i) => s.names = (NavigatorMapNames)i },
            new Question { Id = "track", Text = "And our track?", Options = new[] { "Yes", "No" },
                Applies = s => true, Get = s => s.track ? 0 : 1, Set = (s, i) => s.track = i == 0 },
            new Question { Id = "history", Text = "How far back?", Options = new[] { "Since last port", "10 days", "30 days", "All time" },
                Applies = s => s.track, Get = s => (int)s.history, Set = (s, i) => s.history = (NavigatorMapHistory)i },
            new Question { Id = "reckoning", Text = "And my dead reckoning?", Options = new[] { "None", "3 days", "10 days", "30 days" },
                Applies = s => true, Get = s => (int)s.reckoning, Set = (s, i) => s.reckoning = (NavigatorMapReckoning)i },
            new Question { Id = "current", Text = "Shall I keep it current as we go?", Options = new[] { "Yes", "No" },
                Applies = s => s.track || s.reckoning != NavigatorMapReckoning.None, Get = s => s.keepCurrent ? 0 : 1, Set = (s, i) => s.keepCurrent = i == 0 },
            new Question { Id = "grid", Text = "Gridlines?", Options = new[] { "None", "Every degree", "Every quarter degree" },
                Applies = s => true, Get = s => (int)s.grid, Set = (s, i) => s.grid = (NavigatorMapGrid)i },
            new Question { Id = "pencil", Text = "Shall I pencil in the islands we only know from the boards, the printed charts and the lookout's bearings?", Options = new[] { "Yes", "No" },
                Applies = s => ScrambledSeasCharting.Active || ScrambledSeasCharting.HasEvidence, Get = s => s.speculative ? 0 : 1, Set = (s, i) => s.speculative = i == 0 },
        };

        private static NavigatorMapDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._stage != Stage.Closed;

        /// <summary>The Captain is asking this navigator for a chart.</summary>
        internal static bool IsWith(Crewman c) => IsOpen && c != null && _instance._navigator == c;

        private Stage _stage;
        private Crewman _navigator;
        private NavigatorMapSaveData _draft;
        private int _question;
        private int _choice;
        private readonly Stack<int> _asked = new Stack<int>();
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;

        // Naming.
        private const string InputContext = "NavigatorMapDialog";
        private static readonly string[] YesNo = { "Yes", "No" };
        private KitField _field;
        private bool _focusField;
        private string _typed = "";

        // Framing.
        private RenderTexture _preview;
        private bool _previewDirty;
        private float _previewAt;
        private float _previewSize;

        // The look hint.
        private string _hint;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, InputContext, this);
        }

        private void OnDestroy()
        {
            Close(false);
            if (_preview) { _preview.Release(); Destroy(_preview); }
            if (_instance == this) _instance = null;
        }

        private static KeyboardShortcut Key => CrewKeys.Primary;
        internal static string KeyName => CrewKeys.Name(Key);

        // ------------------------------------------------------------------ look and key

        private void Update()
        {
            _hint = null;
            if (_stage == Stage.Closed)
            {
                TickLook();
                return;
            }
            // A game menu took the cursor back (pause, inventory): the conversation ends.
            if (ConversationRules.MustEnd || _navigator == null || !VirtualCrewManager.Instance.Crew.Contains(_navigator))
            {
                Close(false);
                return;
            }
            // Escape opens the game's menu (and pauses it): the conversation ends rather than run underneath.
            if (ConversationRules.Leaving)
            {
                Cancel();
                return;
            }
            if (_stage == Stage.Asking)
                TickAsking();
            else if (_stage == Stage.Sounding)
            {
                if (ConversationRules.GoingBack())
                    Cancel();
            }
            else if (_stage == Stage.Framing)
                TickFraming();
            else if (_stage == Stage.AskingName)
                TickAskingName();
            else
                TickNaming();
        }

        private void TickLook()
        {
            var mgr = VirtualCrewManager.Instance;
            if (!ConversationRules.CanOffer(mgr))
                return;
            var c = CrewChats.LookedAt(mgr);
            if (c == null || c.Role != ShipRole.Navigator || (c.CurrentTask?.IsRest ?? false))
                return;
            var held = NavigatorMapService.HeldMap();
            // Opened without a charting kit too: a scroll case needs none, and asked for a chart the navigator says what they need.
            _hint = KeyName + (held != null ? " return the chart" : " charts");
            CrewLookHint.Show(c, KeyName, _hint.Substring(KeyName.Length + 1), () => Asked(c));
            if (CrewKeys.Down(Key))
                Asked(c);
        }

        /// <summary>The key (or a click on the hint): a chart in hand goes back to the navigator, else the conversation opens.</summary>
        private void Asked(Crewman c)
        {
            var held = NavigatorMapService.HeldMap();
            if (held != null)
            {
                if (NavigatorMapService.Instance.ReturnMap(held))
                    Say(c, "nav.map.return");
            }
            else
                Open(c);
        }

        /// <summary>The scroll case asked for: put in the Captain's hands, if they're free. The conversation ends either way.</summary>
        private void GiveScrollCase()
        {
            var nav = _navigator;
            Close(false);
            var pointer = NavigatorMapService.PlayerPointer();
            if (pointer == null)
                return;
            if (pointer.GetHeldItem() != null)
                Say(nav, "nav.case.handsfull");
            else if (NavigatorMapService.Instance.Cases.GiveToPlayer() != null)
                Say(nav, "nav.case.give");
        }

        // ------------------------------------------------------------------ open and close

        internal static bool OpenFor(Crewman navigator) => _instance != null && _instance.Open(navigator);

        private bool Open(Crewman navigator)
        {
            if (navigator == null || _stage != Stage.Closed || !ConversationRules.CanBegin)
                return false;
            _navigator = navigator;
            // Older maps load with no reckoning; a new one offers three days first.
            _draft = new NavigatorMapSaveData { settings = new NavigatorMapSettings { reckoning = NavigatorMapReckoning.ThreeDays } };
            _asked.Clear();
            _question = 0;
            _tidesInstalled = SimpleTidesBridge.Installed;
            _depthChoices = new List<DepthChoice>();
            _depthRegions = new List<ChartRegion>();
            _depthRegion = null;
            _depthKey = null;
            _depthPick = null;
            _stage = Stage.Asking;
            _controls.Take();
            NavigatorReports.Reset();
            AskCurrent();
            CrewDebugLog.Debug(Phase, "Commissioning a map from " + navigator.Name + ".");
            return true;
        }

        private void Close(bool spokeGoodbye)
        {
            StopTyping();
            if (_window) _window.Hide();
            if (_stage == Stage.Closed)
            {
                _controls.GiveBack();
                return;
            }
            _stage = Stage.Closed;
            _controls.GiveBack();
            _navigator = null;
            _draft = null;
            _buttons = null;
            _previewImage = null;
        }

        /// <summary>The conversation moved on: the window shows the new question or the chart.</summary>
        private void Changed()
        {
            _shape++;
            if (_window) _window.Show();
        }

        private void Cancel()
        {
            var nav = _navigator;
            Close(true);
            if (nav != null) Say(nav, "nav.map.cancel");
        }

        // ------------------------------------------------------------------ asking

        private Question Current => Questions[_question];

        private bool Asks(int index) =>
            Questions[index].Applies(_draft.settings) && DepthChartRules.Asks(_draft.settings, Questions[index].Id, _tidesInstalled);

        private string[] OptionsOf(Question q) => q.Id == "island" ? IslandOptions() : q.Options;

        private string TextOf(Question q) => q.Id == "island" && _depthRegion == null ? "Which waters is the island in, " + CrewSpeech.Title + "?" : q.Text.Replace(PlayerTitles.Default, CrewSpeech.Title);

        private int ChoiceOf(Question q)
        {
            if (q.Id != "island")
                return q.Get(_draft.settings);
            // The island picked before (back from a later question), else the one the vessel lies at: Enter takes it.
            var offered = _depthChoices.FirstOrDefault(c => c.Key == _depthKey) ?? _depthChoices.FirstOrDefault(c => c.MooredHere);
            if (offered == null)
                return 0;
            return Math.Max(0, _depthRegion == null
                ? _depthRegions.IndexOf(offered.Region)
                : DepthIslands(_depthRegion.Value).FindIndex(c => c.Key == offered.Key));
        }

        private void AskCurrent()
        {
            _choice = ChoiceOf(Current);
            Changed();
            Say(_navigator, "nav.map.ask." + Current.Id);
        }

        private void TickAsking()
        {
            int n = OptionsOf(Current).Length;
            if (n == 0)
                return;
            _choice = ConversationRules.Moved(_choice, n);
            if (ConversationRules.Answering())
                Answer(_choice);
            else if (ConversationRules.GoingBack())
                Back();
        }

        private void Answer(int choice)
        {
            if (Current.Id == "kind")
            {
                if (choice == ScrollCaseOption)
                {
                    GiveScrollCase();
                    return;
                }
                if (!NavigatorMapService.HasChartingKitAboard())
                {
                    var nav = _navigator;
                    Close(false);
                    // Loud: the answer must reach the Captain, even where the deck test puts them on another deck.
                    Say(nav, "nav.map.nokit", CrewChats.Situation(), loud: true);
                    return;
                }
            }
            if (Current.Id == "island" && !AnswerIsland(choice))
                return;
            Current.Set(_draft.settings, choice);
            int next = _question + 1;
            while (next < Questions.Length && !Asks(next))
                next++;
            // A depth chart needs an island the crew have been to: with none, the navigator says so and asks again.
            if (next < Questions.Length && Questions[next].Id == "island" && !BuildDepthChoices())
            {
                Say(_navigator, "nav.map.depth.none");
                return;
            }
            _asked.Push(_question);
            if (next >= Questions.Length)
            {
                if (_draft.settings.kind == NavigatorMapKind.IslandDepth)
                    PrepareDepthChart();
                else
                    StartFraming();
                return;
            }
            _question = next;
            AskCurrent();
        }

        private void Back()
        {
            if (_stage == Stage.Naming)
            {
                AskToName();
                return;
            }
            if (_stage == Stage.AskingName)
            {
                _stage = Stage.Framing;
                _previewDirty = true;
                Changed();
                return;
            }
            if (_stage == Stage.Framing)
            {
                _stage = Stage.Asking;
                AskCurrent();
                return;
            }
            // Picking an island: back to the regions first.
            if (Current.Id == "island" && _depthRegion != null)
            {
                _choice = Math.Max(0, _depthRegions.IndexOf(_depthRegion.Value));
                _depthRegion = null;
                Changed();
                return;
            }
            if (_asked.Count == 0)
            {
                Cancel();
                return;
            }
            _question = _asked.Pop();
            _choice = ChoiceOf(Current);
            Changed();
        }

        // ------------------------------------------------------------------ depth charts (docs/NavigatorMaps.md 12)

        private sealed class DepthChoice
        {
            public string Key;
            public string Name;
            public ChartRegion Region;
            public bool MooredHere;
            public bool HasSurvey;
            public IslandHorizon Island;
            public bool Eligible => DepthChartRules.CanChart(MooredHere, HasSurvey);
        }

        private bool _tidesInstalled;
        private List<DepthChoice> _depthChoices = new List<DepthChoice>();
        private List<ChartRegion> _depthRegions = new List<ChartRegion>();
        private ChartRegion? _depthRegion;
        private string _depthKey;

        /// <summary>
        /// The islands offered for a depth chart: those the crew have visited (a port they traded at, land the Captain
        /// set foot on), the one the vessel lies at, and any already surveyed. False when there are none.
        /// </summary>
        private bool BuildDepthChoices()
        {
            _depthChoices = new List<DepthChoice>();
            _depthRegion = null;
            var mgr = VirtualCrewManager.Instance;
            var service = NavigatorMapService.Instance;
            var tracker = IslandDistanceTracker.instance;
            if (mgr == null || service == null || tracker == null || tracker.islands == null)
                return false;
            string hereKey = MooredIslandKey(out _);
            var seen = new HashSet<string>();
            foreach (var island in tracker.islands)
            {
                if (island == null || island.islandIndex <= 0)
                    continue;
                string key = LookoutVisibility.GetIslandKey(island);
                if (string.IsNullOrEmpty(key) || !seen.Add(key))
                    continue;
                bool visited = mgr.NavigatorLog.HasLanded(key)
                    || IslandNaming.TryGetPort(island, out var port) && mgr.NavigatorLog.HasVisitedPort(port.GetPortName());
                bool here = key == hereKey, surveyed = service.HasSurvey(key);
                if (!DepthChartRules.Listed(visited, here, surveyed))
                    continue;
                _depthChoices.Add(new DepthChoice
                {
                    Key = key, Name = IslandNaming.DisplayName(island), Region = IslandNaming.RegionOf(key),
                    MooredHere = here, HasSurvey = surveyed, Island = island,
                });
            }
            _depthRegions = ChartRegions.Present(_depthChoices, c => c.Region);
            return _depthChoices.Count > 0;
        }

        private List<DepthChoice> DepthIslands(ChartRegion region) =>
            _depthChoices.Where(c => c.Region == region).OrderBy(c => c.Name).ToList();

        private string[] IslandOptions() => _depthRegion == null
            ? _depthRegions.Select(ChartRegions.Name).ToArray()
            : DepthIslands(_depthRegion.Value).Select(c => c.Eligible ? c.Name : c.Name + " (moor there first)").ToArray();

        /// <summary>The island question answered: a region opens its islands; an island is taken if it can be charted.</summary>
        private bool AnswerIsland(int choice)
        {
            if (_depthRegion == null)
            {
                if (choice < 0 || choice >= _depthRegions.Count) return false;
                _depthRegion = _depthRegions[choice];
                _choice = ChoiceOf(Current);
                Changed();
                Say(_navigator, "nav.map.ask.island.pick", CrewChats.Situation().Set("region", ChartRegions.Name(_depthRegion.Value)));
                return false;
            }
            var islands = DepthIslands(_depthRegion.Value);
            if (choice < 0 || choice >= islands.Count) return false;
            var pick = islands[choice];
            if (!pick.Eligible)
            {
                Say(_navigator, "nav.map.depth.notmoored", CrewChats.Situation().Set("island", pick.Name));
                return false;
            }
            _depthKey = pick.Key;
            return true;
        }

        /// <summary>The island the vessel is moored or anchored at (the island charting's rule, else a port within 1.5 km), or null.</summary>
        internal static string MooredIslandKey(out IslandHorizon island)
        {
            island = null;
            if (!VirtualCrewManager.IsCurrentBoatMooredOrAnchored())
                return null;
            if (!VirtualCrewManager.TryFindNearbyIsland(out island) || island == null)
            {
                var boat = CrewBoatContextResolver.GetActiveWorldBoat();
                var tracker = IslandDistanceTracker.instance;
                float best = 1500f;
                if (boat && tracker != null && tracker.islands != null)
                    foreach (var i in tracker.islands)
                    {
                        if (i == null || i.islandIndex <= 0) continue;
                        Vector3 d = i.GetPosition() - boat.position;
                        d.y = 0f;
                        if (d.magnitude < best) { best = d.magnitude; island = i; }
                    }
            }
            return island != null ? LookoutVisibility.GetIslandKey(island) : null;
        }

        private DepthChoice _depthPick;
        private LineContext _depthCtx;
        // The survey being framed: its extent in island metres, and the frame height that shows all of it.
        private float _gridX0, _gridZ0, _gridX1, _gridZ1, _fitHeight;

        private bool IsDepth => _draft?.settings != null && _draft.settings.kind == NavigatorMapKind.IslandDepth;

        /// <summary>
        /// The depth chart's questions are answered: the survey is taken first (over a few frames, the dialog waiting)
        /// when none is kept, then the Captain frames the chart. It is drawn for the current vessel, as it is now.
        /// </summary>
        private void PrepareDepthChart()
        {
            var nav = _navigator;
            var draft = _draft;
            var pick = _depthChoices.FirstOrDefault(c => c.Key == _depthKey);
            var service = NavigatorMapService.Instance;
            if (pick == null || service == null)
            {
                Close(false);
                return;
            }
            var ctx = CrewChats.Situation().Set("island", pick.Name);
            bool surveyed = service.HasSurvey(pick.Key);
            string hereKey = MooredIslandKey(out var here);
            bool mooredThere = hereKey == pick.Key;
            if (!DepthChartRules.CanChart(mooredThere, surveyed))
            {
                Close(false);
                Say(nav, "nav.map.depth.notmoored", ctx);
                return;
            }
            if (!VesselHullOutline.TryCapture(out var subject))
            {
                // Without a draft every shallow would be drawn as safe: no chart rather than that one.
                CrewDebugLog.Warn(Phase, "No depth chart: the vessel's hull or draft couldn't be worked out.");
                Close(false);
                Say(nav, "nav.map.depth.nohull", ctx);
                return;
            }
            subject.islandKey = pick.Key;
            subject.islandName = pick.Name;
            draft.depth = subject;
            var s = draft.settings;
            s.kind = NavigatorMapKind.IslandDepth;
            s.islands = s.coastlines = s.track = s.keepCurrent = s.speculative = false;
            s.reckoning = NavigatorMapReckoning.None;
            s.grid = NavigatorMapGrid.None;
            if (!_tidesInstalled)
                s.tide = DepthChartTide.Low;
            _depthPick = pick;
            _depthCtx = ctx;

            // A kept survey is taken again if it is from before caverns were looked for, or missed a shipyard the town has
            // (before Fort Aestrin's keeper could be told by name).
            var kept = surveyed ? service.Survey(pick.Key) : null;
            bool keptCurrent = kept != null && kept.Meta.caverns_read
                && !(mooredThere && !kept.TryPoi("shipyard_npc", out _, out _) && IslandSurveyCapture.ShowsShipyard(here));
            if (!DepthChartRules.NeedsSurvey(mooredThere, surveyed, keptCurrent))
            {
                StartDepthFraming();
                return;
            }
            bool started = IslandSurveyCapture.Begin(here,
                survey =>
                {
                    // Kept whatever the Captain does meanwhile: the island is sounded either way.
                    NavigatorMapService.Instance?.StoreSurvey(pick.Key, survey);
                    if (_stage == Stage.Sounding && _draft == draft)
                        StartDepthFraming();
                },
                why =>
                {
                    // An older survey was to be taken again: it still serves.
                    if (surveyed)
                    {
                        if (_stage == Stage.Sounding && _draft == draft)
                            StartDepthFraming();
                        return;
                    }
                    if (_stage == Stage.Sounding && _draft == draft)
                        Close(false);
                    Say(nav, "nav.map.depth.failed", ctx);
                },
                out string notNow);
            if (!started)
            {
                CrewDebugLog.Debug(Phase, "No survey of " + pick.Key + ": " + notNow);
                if (surveyed)
                {
                    StartDepthFraming();
                    return;
                }
                Close(false);
                Say(nav, "nav.map.depth.failed", ctx);
                return;
            }
            _stage = Stage.Sounding;
            Changed();
            Say(nav, "nav.map.depth.sounding", ctx);
        }

        /// <summary>The survey is in hand: frame the chart, the whole island first.</summary>
        private void StartDepthFraming()
        {
            var survey = NavigatorMapService.Instance?.Survey(_draft.depth.islandKey);
            if (survey == null || survey.Nx < 2 || survey.Nz < 2)
            {
                var nav = _navigator;
                Close(false);
                Say(nav, "nav.map.depth.failed", _depthCtx);
                return;
            }
            _gridX0 = survey.X0;
            _gridZ0 = survey.Z0;
            _gridX1 = survey.X0 + (survey.Nx - 1) * survey.Cell;
            _gridZ1 = survey.Z0 + (survey.Nz - 1) * survey.Cell;
            var d = _draft.depth;
            bool framed = d.frameHeight > 0f;
            // Back here with other paper: the frame's shape differs a little, and the whole island stays the whole island.
            bool whole = !framed || d.frameHeight >= _fitHeight * 0.999f;
            _fitHeight = DepthChartRules.FitFrameHeight(_gridX1 - _gridX0, _gridZ1 - _gridZ0, PreviewFrameAspect);
            if (!framed)
            {
                d.frameX = (_gridX0 + _gridX1) * 0.5f;
                d.frameZ = (_gridZ0 + _gridZ1) * 0.5f;
            }
            d.frameHeight = whole ? _fitHeight : DepthChartRules.ClampFrameHeight(d.frameHeight, _fitHeight);
            _stage = Stage.Framing;
            _previewDirty = true;
            Changed();
            Say(_navigator, "nav.map.ask.depthframe", _depthCtx);
        }

        // The preview is drawn at the chosen paper's own size and shrunk onto the screen: the lettering, key and margins
        // are fixed sizes on the sheet, so at any other size they'd not be as the finished chart has them.
        private float PreviewPaperScale => NavigatorMapRules.PaperScale(_draft.settings.paper);
        private int PreviewHeight => NavigatorMapItem.SheetHeight(PreviewPaperScale);
        // A depth chart's raster is worked out texel by texel: kept coarse here, so dragging stays smooth on any paper.
        private const int PreviewRasterWidth = 1024;

        // The preview's frame inside its margins, wide to high, and its height's share of the preview.
        private float PreviewFrameAspect =>
            (PreviewHeight * NavigatorMapRules.Aspect - 2f * NavigatorMapRenderer.Margin) / (PreviewHeight - 2f * NavigatorMapRenderer.Margin);
        private float PreviewFrameShare => (PreviewHeight - 2f * NavigatorMapRenderer.Margin) / PreviewHeight;

        private void ZoomDepth(float wheel)
        {
            var d = _draft.depth;
            d.frameHeight = DepthChartRules.ClampFrameHeight(d.frameHeight * Mathf.Pow(1.18f, -wheel), _fitHeight);
            _previewDirty = true;
        }

        private void PanDepth(Vector2 pixels)
        {
            var d = _draft.depth;
            float metresPerPixel = d.frameHeight / (_previewSize * PreviewFrameShare);
            // Dragging the chart right shows more of the west; up, more of the south.
            d.frameX = DepthChartRules.ClampFrameCentre(d.frameX - pixels.x * metresPerPixel, _gridX0, _gridX1);
            d.frameZ = DepthChartRules.ClampFrameCentre(d.frameZ - pixels.y * metresPerPixel, _gridZ0, _gridZ1);
            _previewDirty = true;
        }

        private static string Metres(float m) => m >= 1000f ? (m / 1000f).ToString("0.0") + " km" : m.ToString("0") + " m";

        private static void HandOverDepthChart(NavigatorMapSaveData draft, Crewman nav, LineContext ctx)
        {
            if (nav != null && VirtualCrewManager.Instance != null && !VirtualCrewManager.Instance.Crew.Contains(nav))
                nav = null;
            var item = NavigatorMapService.Instance?.CreateMapForPlayer(draft, nav);
            if (item != null && nav != null)
                Say(nav, "nav.map.depth.handover", ctx);
        }

        // ------------------------------------------------------------------ framing

        private void StartFraming()
        {
            var service = NavigatorMapService.Instance;
            var points = service.KnownPoints().ToList();
            var fix = service.LatestFix(needPosition: true);
            if (_draft.spanDegrees <= 0f || _stage != Stage.Framing && _draft.centerLatitude == 0f && _draft.centerLongitude == 0f)
            {
                if (fix != null)
                {
                    _draft.centerLatitude = fix.Latitude;
                    _draft.centerLongitude = fix.Longitude;
                }
                else if (points.Count > 0)
                {
                    _draft.centerLatitude = points.Average(p => p.Key);
                    _draft.centerLongitude = points.Average(p => p.Value);
                }
                _draft.spanDegrees = StartSpan;
            }
            _stage = Stage.Framing;
            _previewDirty = true;
            Changed();
            Say(_navigator, "nav.map.ask.frame");
        }

        private void TickFraming()
        {
            float wheel = Input.mouseScrollDelta.y;
            if (Mathf.Abs(wheel) > 0.01f)
            {
                if (IsDepth) ZoomDepth(wheel);
                else Zoom(wheel);
            }
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
                AskToName();
            else if (ConversationRules.GoingBack())
                Back();
            // A pencil worked out in the background: draw it in.
            int pencil = ScrambledSeasCharting.PencilRevision;
            if (pencil != _previewPencil)
            {
                _previewPencil = pencil;
                _previewDirty = true;
            }
            if (_previewDirty && Time.unscaledTime >= _previewAt)
                RenderPreview();
        }

        private int _previewPencil;

        private void Zoom(float wheel)
        {
            float span = _draft.spanDegrees * Mathf.Pow(1.18f, -wheel);
            // Any width up to the widest chart, whatever the Navigator has seen: a wide frame with little in it just looks sparse.
            _draft.spanDegrees = NavigatorMapRules.ClampSpan(span);
            _previewDirty = true;
        }

        private void Pan(Vector2 pixels)
        {
            if (_draft == null || _previewSize <= 1f)
                return;
            if (IsDepth)
            {
                PanDepth(pixels);
                return;
            }
            // A degree is as many pixels across as up: the preview's height holds the span.
            float degreesPerPixel = _draft.spanDegrees / _previewSize;
            // Screen y grows upwards: dragging the chart down (negative y) shows more of the north.
            _draft.centerLongitude -= pixels.x * degreesPerPixel;
            _draft.centerLatitude -= pixels.y * degreesPerPixel;
            _previewDirty = true;
        }

        private void RenderPreview()
        {
            int height = PreviewHeight, width = NavigatorMapItem.SheetWidth(PreviewPaperScale);
            if (!_preview || !_preview.IsCreated() || _preview.width != width || _preview.height != height)
            {
                if (_preview) { _preview.Release(); Destroy(_preview); }
                _preview = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
                {
                    name = "VC_NavigatorMapPreview", useMipMap = true, autoGenerateMips = true,
                    filterMode = FilterMode.Trilinear, mipMapBias = -0.5f, wrapMode = TextureWrapMode.Clamp,
                };
                _preview.Create();
            }
            var service = NavigatorMapService.Instance;
            if (IsDepth)
            {
                var d = _draft.depth;
                var depthDraw = new NavigatorMapSaveData
                {
                    instanceId = 1,
                    settings = _draft.settings.Clone(),
                    drawnBy = _navigator?.Name,
                    drawnHours = CrewReactions.GameHoursNow,
                    depth = new NavigatorDepthChartSaveData
                    {
                        islandKey = d.islandKey, islandName = d.islandName, vesselName = d.vesselName, draft = d.draft,
                        hullOutline = d.hullOutline, frameX = d.frameX, frameZ = d.frameZ, frameHeight = d.frameHeight,
                    },
                };
                NavigatorMapRenderer.Draw(depthDraw, _preview, 1f, PreviewRasterWidth);
                _previewDirty = false;
                // The raster is redrawn for each frame: a little slower than a sea chart's.
                _previewAt = Time.unscaledTime + 0.12f;
                return;
            }
            var draw = new NavigatorMapSaveData
            {
                instanceId = 1,
                settings = _draft.settings.Clone(),
                centerLatitude = _draft.centerLatitude,
                centerLongitude = _draft.centerLongitude,
                spanDegrees = _draft.spanDegrees,
            };
            service.DrawFully(draw, _navigator?.Name);
            NavigatorMapRenderer.Draw(draw, _preview, 1f);
            _previewDirty = false;
            _previewAt = Time.unscaledTime + 0.08f;
        }

        // ------------------------------------------------------------------ naming

        /// <summary>Framed: the last question, whether to name it.</summary>
        private void AskToName()
        {
            StopTyping();
            _stage = Stage.AskingName;
            _choice = 0;
            Changed();
            Say(_navigator, "nav.map.ask.name");
        }

        private void TickAskingName()
        {
            _choice = ConversationRules.Moved(_choice, YesNo.Length);
            if (ConversationRules.Answering())
                AnswerName(_choice);
            else if (ConversationRules.GoingBack())
                Back();
        }

        private void AnswerName(int choice)
        {
            if (choice != 0)
            {
                _draft.name = null;
                Confirm();
                return;
            }
            _stage = Stage.Naming;
            _typed = NavigatorMapRules.ChartName(_draft);
            _focusField = true;
            TextInputHotkeySuppressor.SetActive(InputContext, true);
            Changed();
            Say(_navigator, "nav.map.ask.name.what");
        }

        private void TickNaming()
        {
            bool typing = _field != null && _field.IsFocused;
            if (_field != null) _typed = _field.Text;
            if (ConversationRules.Answering(typing: true))
                RecordName();
            else if (ConversationRules.GoingBack(typing))
                Back();
        }

        /// <summary>Takes the typed name; nothing typed, or what it goes by anyway, is no name.</summary>
        private void RecordName()
        {
            string name = IslandNames.CleanGivenName(_typed);
            _draft.name = name == NavigatorMapRules.DefaultChartName(_draft) ? null : name;
            Confirm();
        }

        private void StopTyping()
        {
            if (_stage != Stage.Naming)
                return;
            TextInputHotkeySuppressor.SetActive(InputContext, false);
            TextInputHotkeySuppressor.SetTyping(InputContext, false);
            _field = null;
        }

        private void Confirm()
        {
            var nav = _navigator;
            var draft = _draft;
            if (IsDepth)
            {
                var ctx = _depthCtx;
                Close(false);
                HandOverDepthChart(draft, nav, ctx);
                return;
            }
            Close(false);
            var item = NavigatorMapService.Instance?.CreateMapForPlayer(draft, nav);
            if (item != null && nav != null)
                Say(nav, "nav.map.handover");
        }

        // ------------------------------------------------------------------ the window

        private const float SideWidth = 240f;
        private const float SideGap = 10f;
        private List<KitButton> _buttons;
        private KitImage _previewImage;
        private KitLabel _centre, _across;

        // The chart preview's height (its width is that × the chart's aspect): as large as the screen comfortably allows.
        private static float PreviewSize => Mathf.Floor(Mathf.Min(Screen.height * 0.7f, Screen.width * 0.6f / NavigatorMapRules.Aspect));
        private static float PreviewWidth => Mathf.Floor(PreviewSize * NavigatorMapRules.Aspect);

        string IConversationView.Title => ConversationRules.Title(_navigator, "Navigator", "Charts");
        int IConversationView.Shape => _shape;
        float IConversationView.Width => _stage == Stage.Framing ? PreviewWidth + SideGap + SideWidth + 16f : 520f;
        bool IConversationView.Centered => _stage == Stage.Framing;

        string IConversationView.Help => _stage == Stage.Naming
            ? "Type any name · Enter to record it · right-click to go back · Esc to leave"
            : _stage == Stage.Framing
            ? "Drag the chart to move it · wheel to zoom · Enter to draw · Backspace or right-click to go back · Esc to leave"
            : ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            _previewImage = null;
            _centre = _across = null;
            _field = null;
            if (_stage == Stage.AskingName)
            {
                window.Question(body, "Do you want to name this chart?");
                _buttons = window.Options(body, YesNo, i =>
                {
                    _choice = i;
                    AnswerName(i);
                });
                return;
            }
            if (_stage == Stage.Naming)
            {
                window.Question(body, "What shall I call it, " + CrewSpeech.Title + "?");
                _field = window.TextField(body, _typed ?? "", v => _typed = v);
                _field.Input.characterLimit = IslandNames.MaxGivenNameLength;
                _field.Input.textComponent.fontSize = ConversationWindow.QuestionFontSize;
                _field.Size(height: 32f);
                _focusField = true;
                var answers = body.Row();
                window.Option(answers, "Record it", RecordName);
                window.Option(answers, "Back", Back);
                return;
            }
            if (_stage == Stage.Asking)
            {
                window.Question(body, TextOf(Current));
                _buttons = window.Options(body, OptionsOf(Current), i =>
                {
                    _choice = i;
                    Answer(i);
                });
                return;
            }
            if (_stage == Stage.Sounding)
            {
                window.Question(body, "Give me a little while to take the soundings, " + CrewSpeech.Title + ".");
                window.Option(body, "Never mind", Cancel);
                return;
            }
            if (_stage != Stage.Framing)
                return;

            _previewSize = PreviewSize;
            var row = body.Row(SideGap);
            row.Go.GetComponent<UnityEngine.UI.HorizontalLayoutGroup>().childAlignment = TextAnchor.UpperLeft;
            _previewImage = row.Image(_preview, _previewSize);
            _previewImage.Size(height: _previewSize, width: PreviewWidth);
            _previewImage.Raw.raycastTarget = true;
            _previewImage.Go.AddComponent<PreviewDrag>().Dragged = Pan;

            var side = row.Column(6f);
            side.Size(width: SideWidth);
            window.Question(side, "Show me where you want it, " + CrewSpeech.Title + ".");
            side.Space(6f);
            _centre = side.Label("", KitTextStyle.Plain);
            _across = side.Label("", KitTextStyle.Plain);
            side.Space(12f);
            var draw = window.Option(side, "Draw it", AskToName);
            draw.Selected = true;
            window.Option(side, "Back", Back);
            window.Option(side, "Never mind", Cancel);
        }

        void IConversationView.Refresh(ConversationWindow window)
        {
            if (_stage == Stage.Asking || _stage == Stage.AskingName)
            {
                window.Choose(_buttons, _choice);
                return;
            }
            if (_stage == Stage.Naming)
            {
                // Focused (all of it selected, so typing replaces it) once the field is up.
                if (_focusField && _field != null && _field.Go.activeInHierarchy)
                {
                    _focusField = false;
                    _field.Input.Select();
                    _field.Input.ActivateInputField();
                }
                return;
            }
            if (_stage != Stage.Framing || _draft == null)
                return;
            if (_previewImage != null) _previewImage.Texture = _preview;
            if (IsDepth)
            {
                var d = _draft.depth;
                bool whole = d.frameHeight >= _fitHeight * 0.999f;
                _centre?.Set(whole ? "The whole of " + d.islandName : "Part of " + d.islandName);
                _across?.Set("Across " + Metres(d.frameHeight * PreviewFrameAspect) + " × " + Metres(d.frameHeight)
                    + (whole ? " · wheel in for a closer chart" : ""));
                return;
            }
            _centre?.Set("Centre " + NavigatorMapRules.FormatCoordinate(_draft.centerLatitude, true) + " "
                + NavigatorMapRules.FormatCoordinate(_draft.centerLongitude, false));
            float across = NavigatorMapRules.LongitudeSpan(_draft);
            _across?.Set("Across " + (across * NavigatorMapRules.MilesPerDegree).ToString("0") + " × "
                + (_draft.spanDegrees * NavigatorMapRules.MilesPerDegree).ToString("0") + " miles ("
                + across.ToString("0.0") + "° × " + _draft.spanDegrees.ToString("0.0") + "°)");
        }

        void IConversationView.CloseClicked() => Cancel();

        /// <summary>Drags on the chart preview move the frame.</summary>
        private sealed class PreviewDrag : MonoBehaviour, IDragHandler
        {
            internal Action<Vector2> Dragged;
            public void OnDrag(PointerEventData e)
            {
                if (e.button == PointerEventData.InputButton.Left)
                    Dragged?.Invoke(e.delta);
            }
        }

        // ------------------------------------------------------------------ speech

        private static void Say(Crewman c, string key) => Say(c, key, CrewChats.Situation());

        private static void Say(Crewman c, string key, LineContext ctx, bool loud = false)
        {
            if (c == null) return;
            string result = ChatterSystem.TrySay(c, key, ctx, 1.0, null, 0, force: true, loud: loud);
            CrewDebugLog.Debug(Phase, key + " " + c.Name + ": " + result);
        }

        // ------------------------------------------------------------------ harness

        /// <summary>Harness: where the dialog is ("closed", "asking kind (choice 0)", "framing").</summary>
        internal static string State() =>
            _instance == null ? "no dialog" :
            _instance._stage == Stage.Closed ? "closed" + (_instance._hint != null ? " (hint: " + _instance._hint + ")" : "") :
            _instance._stage == Stage.Asking ? "asking " + _instance.Current.Id + " (choice " + _instance._choice + ")" :
            _instance._stage == Stage.Sounding ? "sounding" :
            _instance._stage == Stage.AskingName ? "asking name (choice " + _instance._choice + ")" :
            _instance._stage == Stage.Naming ? "naming \"" + _instance._typed + "\"" :
            _instance.IsDepth ? "framing depth " + _instance._draft.depth.islandKey + " centre " + _instance._draft.depth.frameX.ToString("0") + ","
                + _instance._draft.depth.frameZ.ToString("0") + " height " + _instance._draft.depth.frameHeight.ToString("0") + " (whole " + _instance._fitHeight.ToString("0") + ")" :
            "framing centre " + _instance._draft.centerLatitude.ToString("0.00") + "," + _instance._draft.centerLongitude.ToString("0.00") + " span " + _instance._draft.spanDegrees.ToString("0.00");

        /// <summary>Harness: answer the current question with option <paramref name="choice"/>.</summary>
        internal static string HarnessAnswer(int choice)
        {
            if (_instance == null || _instance._stage != Stage.Asking) return State();
            _instance._choice = choice;
            _instance.Answer(choice);
            return State();
        }

        /// <summary>Harness: the last question, with the chart framed: name it this, or (null) don't. Draws the map.</summary>
        internal static string HarnessName(string name)
        {
            if (_instance == null || _instance._stage != Stage.AskingName) return State();
            _instance.AnswerName(name == null ? 1 : 0);
            if (name == null) return State();
            _instance._typed = name;
            _instance.RecordName();
            return State();
        }

        /// <summary>Harness: set the frame; confirmed, the navigator asks for a name.</summary>
        internal static string HarnessFrame(float lat, float lon, float span, bool confirm)
        {
            if (_instance == null || _instance._stage != Stage.Framing) return State();
            _instance._draft.centerLatitude = lat;
            _instance._draft.centerLongitude = lon;
            _instance._draft.spanDegrees = Mathf.Clamp(span, NavigatorMapRules.MinSpanDegrees, NavigatorMapRules.MaxSpanDegrees);
            _instance._previewDirty = true;
            if (confirm) _instance.AskToName();
            return State();
        }

        /// <summary>Harness: frame a depth chart (island metres; height 0 = the whole island); confirmed, the navigator asks for a name.</summary>
        internal static string HarnessDepthFrame(float x, float z, float height, bool confirm)
        {
            if (_instance == null || _instance._stage != Stage.Framing || !_instance.IsDepth) return State();
            var d = _instance._draft.depth;
            d.frameHeight = height <= 0f ? _instance._fitHeight : DepthChartRules.ClampFrameHeight(height, _instance._fitHeight);
            d.frameX = DepthChartRules.ClampFrameCentre(x, _instance._gridX0, _instance._gridX1);
            d.frameZ = DepthChartRules.ClampFrameCentre(z, _instance._gridZ0, _instance._gridZ1);
            _instance._previewDirty = true;
            if (confirm) _instance.AskToName();
            return State();
        }

        internal static string HarnessCancel()
        {
            _instance?.Cancel();
            return State();
        }
    }
}
