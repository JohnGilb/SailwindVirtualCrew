using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A dispatch to a ship out of sight (docs/Flotilla.md, Dispatches), taken down by the port's trader: which ship, what she is to
    /// do, and when it should reach her. Asked by looking at the trader, or from the Flotilla window aboard.
    /// </summary>
    internal sealed class DispatchDialog : MonoBehaviour, IConversationView
    {
        private enum Stage { Closed, Ship, Order, Heading, Region, Place, Days, Confirm }

        private const string Phase = "Dispatch";
        private const float LookRange = 3.5f, LookWithin = 0.45f, CoverMargin = 0.8f;
        private const string Join = "Join me here.", GoTo = "Go to...", Hold = "Hold a heading...", StopThere = "Stop where you are...", Home = "Return home.";
        private const string SendIt = "Send it.", Never = "Never mind.";
        private static readonly int[] DayChoices = { 1, 3, 7, 14, 30, 60, 90 };

        private static DispatchDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._stage != Stage.Closed;

        private Stage _stage;
        private readonly Stack<Stage> _asked = new Stack<Stage>();
        private List<DispatchOffice.Addressed> _ships = new List<DispatchOffice.Addressed>();
        private List<FlotillaWindow.Place> _places = new List<FlotillaWindow.Place>();
        private string _ship, _place;
        private ChartRegion _region;
        private FlotillaOrderKind _kind;
        private bool _join;
        private float _heading;
        private int _days;
        private DispatchSaveData _draft;
        private string _why;
        private int _choice;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;
        private List<KitButton> _buttons;

        private static KeyboardShortcut Key => CrewKeys.Primary;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "DispatchDialog", this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        // ------------------------------------------------------------------ look and key

        private void Update()
        {
            if (_stage == Stage.Closed)
            {
                TickLook();
                return;
            }
            if (ConversationRules.MustEnd || ConversationRules.Leaving)
            {
                Close();
                return;
            }
            _choice = ConversationRules.Moved(_choice, Options().Count);
            if (ConversationRules.Answering())
                Answer(_choice);
            else if (ConversationRules.GoingBack())
                Back();
        }

        private void TickLook()
        {
            var mgr = VirtualCrewManager.Instance;
            var trader = PortRecruits.Trader();
            if (!trader || Key.MainKey == KeyCode.None || !ConversationRules.CanOffer(mgr) || !LooksAt(trader.position)
                || PortRecruits.AnyLookedAt() || CrewChats.LookedAt(mgr) != null || !VesselIdentity.OwnedVessels().Any(v => VesselIdentity.KeyFor(v) != mgr.CurrentVesselKey))
                return;
            CrewLookHint.Show(trader.position, Key.MainKey.ToString(), "send a dispatch", () => Ask(null));
            if (Key.IsDown())
                Ask(null);
        }

        // The view passes close by a man standing there, with nothing solid well in front of him.
        internal static bool LooksAt(Vector3 feet)
        {
            var cam = Camera.main;
            if (!cam || GameState.sleeping)
                return false;
            Vector3 eye = cam.transform.position, forward = cam.transform.forward;
            if ((feet - eye).sqrMagnitude > (LookRange + 1f) * (LookRange + 1f))
                return false;
            for (float height = 0.3f; height < 1.9f; height += 0.2f)
            {
                Vector3 to = feet + Vector3.up * height - eye;
                float ahead = Vector3.Dot(to, forward);
                if (ahead <= 0f || ahead > LookRange || (to - forward * ahead).magnitude > LookWithin)
                    continue;
                if (!Physics.Raycast(eye, to.normalized, out var hit, to.magnitude, CrewLookTargeting.SightMask, QueryTriggerInteraction.Ignore)
                    || hit.distance >= to.magnitude - CoverMargin)
                    return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ asking

        /// <summary>For one ship (the window's button), or null to ask which. Returns what happened, for the harness.</summary>
        internal static string AskFor(string key) => _instance == null ? "no dialog" : _instance.Ask(key);

        private string Ask(string ship)
        {
            if (IsOpen || !ConversationRules.CanBegin)
                return "busy";
            if (!DispatchOffice.Here(out _, out string why))
            {
                FlotillaService.Say(why);
                return why;
            }
            _ships = DispatchOffice.Ships();
            _asked.Clear();
            _controls.Take();
            _ship = ship;
            Go(ship == null ? Stage.Ship : Stage.Order);
            if (ship == null)
                _choice = Mathf.Max(0, _ships.FindIndex(s => s.Refusal == null));
            return "asking";
        }

        private void Close()
        {
            _controls.GiveBack();
            _stage = Stage.Closed;
            _buttons = null;
            _draft = null;
            if (_window) _window.Hide();
        }

        private void Go(Stage stage)
        {
            if (_stage != Stage.Closed)
                _asked.Push(_stage);
            Show(stage);
        }

        private void Back()
        {
            if (_asked.Count == 0) Close();
            else Show(_asked.Pop());
        }

        private void Show(Stage stage)
        {
            _stage = stage;
            _choice = stage == Stage.Days ? System.Array.IndexOf(DayChoices, FlotillaOrderRules.DefaultDays) : 0;
            if (stage == Stage.Order)
                _places = FlotillaWindow.Places(home: false);
            if (stage == Stage.Confirm)
                _draft = DispatchOffice.Draft(_ship, _kind, _join, _heading, _place, _days, out _why);
            _shape++;
            if (_window) _window.Show();
        }

        private string Name => VirtualCrewManager.Instance.Vessels.DisplayName(_ship);

        private string Question()
        {
            switch (_stage)
            {
                case Stage.Ship: return _ships.Count == 0 ? "You've no other ship to write to, " + CrewSpeech.Title + "." : "Who is it for, " + CrewSpeech.Title + "?";
                case Stage.Order: return "What is the " + Name + " to do?";
                case Stage.Heading: return "Which heading is she to hold?";
                case Stage.Region: return "Where is she to go?";
                case Stage.Place: return "Where is she to go? (" + ChartRegions.Name(_region) + ")";
                case Stage.Days: return "For how long, from when she reads it?";
                default:
                    return _draft == null ? _why
                        : "To the " + Name + ": " + DispatchOffice.Describe(_draft) + ".\n" + DispatchRules.Expected(_draft, CrewReactions.GameHoursNow) + " Shall I send it?";
            }
        }

        private List<string> Options()
        {
            switch (_stage)
            {
                case Stage.Ship: return _ships.Select(s => s.Name + (s.Refusal == null ? "" : "  -  " + s.Refusal)).ToList();
                case Stage.Order: return new List<string> { Join, GoTo, Hold, StopThere, Home };
                case Stage.Heading: return Enumerable.Range(0, 16).Select(i => (i * 22.5f).ToString("000") + "°  " + CompassWords.Point16(i * 22.5f)).ToList();
                case Stage.Region: return Regions().Select(ChartRegions.Name).ToList();
                case Stage.Place: return InRegion().Select(p => p.Name).ToList();
                case Stage.Days: return DayChoices.Select(d => d == 1 ? "1 day" : d + " days").ToList();
                case Stage.Confirm: return _draft == null ? new List<string> { Never } : new List<string> { SendIt, Never };
                default: return new List<string>();
            }
        }

        private bool Allowed(int choice) =>
            _stage == Stage.Ship ? _ships[choice].Refusal == null
            : _stage != Stage.Order || (choice != 4 || FlotillaHomes.Known(_ship)) && (choice != 1 || _places.Count > 0);

        private List<ChartRegion> Regions() => _places.Select(p => p.Region).Distinct().ToList();
        private List<FlotillaWindow.Place> InRegion() => _places.Where(p => p.Region == _region).ToList();

        private void Answer(int choice)
        {
            if (choice < 0 || choice >= Options().Count || !Allowed(choice))
                return;
            switch (_stage)
            {
                case Stage.Ship:
                    _ship = _ships[choice].Key;
                    Go(Stage.Order);
                    return;
                case Stage.Order:
                    _join = choice == 0;
                    _kind = choice < 2 ? FlotillaOrderKind.GoTo : choice == 2 ? FlotillaOrderKind.HoldHeading : choice == 3 ? FlotillaOrderKind.Stop : FlotillaOrderKind.ReturnHome;
                    _days = FlotillaOrderRules.DefaultDays;
                    _place = null;
                    Go(choice == 1 ? Stage.Region : choice == 2 ? Stage.Heading : choice == 3 ? Stage.Days : Stage.Confirm);
                    return;
                case Stage.Heading:
                    _heading = choice * 22.5f;
                    Go(Stage.Days);
                    return;
                case Stage.Region:
                    _region = Regions()[choice];
                    Go(Stage.Place);
                    return;
                case Stage.Place:
                    _place = InRegion()[choice].Key;
                    Go(FlotillaPorts.IsPort(_place) ? Stage.Confirm : Stage.Days);
                    return;
                case Stage.Days:
                    _days = DayChoices[choice];
                    Go(Stage.Confirm);
                    return;
                case Stage.Confirm:
                    bool send = _draft != null && choice == 0;
                    Close();
                    if (send && !CrewCommands.SendDispatch(CommandSource.Player(Phase), _ship, _kind, _join, _heading, _place, _days, out string why))
                        FlotillaService.Say(why);
                    return;
            }
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => (DispatchOffice.Here(out var port, out _) ? "The trader at " + port.GetPortName() : "The trader") + " · Dispatch";
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 560f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            if (_stage == Stage.Closed)
                return;
            window.Question(body, Question());
            _buttons = window.Options(body, Options(), i =>
            {
                _choice = i;
                Answer(i);
            });
            for (int i = 0; i < _buttons.Count; i++)
                _buttons[i].Interactable = Allowed(i);
        }

        void IConversationView.Refresh(ConversationWindow window) => window.Choose(_buttons, _choice);

        void IConversationView.CloseClicked() => Close();

        // ------------------------------------------------------------------ harness

        internal static string State() => _instance == null ? "no dialog" : !IsOpen ? "closed"
            : _instance._stage + " (choice " + _instance._choice + "): " + _instance.Question() + " | " + string.Join(" | ", _instance.Options().ToArray());

        internal static string HarnessAnswer(int choice)
        {
            if (IsOpen)
                _instance.Answer(choice);
            return State();
        }
    }
}
