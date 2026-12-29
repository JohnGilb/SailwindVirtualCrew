using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Asking after crew of a particular trade (docs/CrewSearch.md), of two men who aren't crew: the one who deals in rumors at a
    /// tavern (Crew - Primary), who knows where one waits or can be paid to remember, and a port's trader (Crew - Secondary), who
    /// sends for one at a price.
    /// </summary>
    internal sealed class CrewSearchDialog : MonoBehaviour, IConversationView
    {
        private enum Stage { Closed, Trade, Told, Forgotten, Price }

        private const string Phase = "CrewSearch";
        private const string Thanks = "Thank you.", LetItLie = "Let it lie.", NotNow = "Not now.";

        private static CrewSearchDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._stage != Stage.Closed;

        /// <summary>The rumor man the Captain is standing by (the game shows his balloon then), or null.</summary>
        internal static TavernRumorsDude RumorMan;

        private Stage _stage;
        /// <summary>The trader is asked, not the rumor man.</summary>
        private bool _trader;
        private Port _port;
        private List<RoleDefinition> _roles = new List<RoleDefinition>();
        private RoleDefinition _role;
        private string _says;
        private int _choice;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;
        private List<KitButton> _buttons;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "CrewSearchDialog", this);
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
            if (ConversationRules.MustEnd || ConversationRules.Leaving || !_port)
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
            if (!ConversationRules.CanOffer(mgr))
                return;
            if (RumorMan)
                Offer(mgr, Feet(RumorMan), CrewKeys.Primary, "ask about crew", trader: false);
            var trader = PortRecruits.Trader();
            if (trader)
                Offer(mgr, trader.position, CrewKeys.Secondary, "commission crew", trader: true);
        }

        private void Offer(VirtualCrewManager mgr, Vector3 feet, KeyboardShortcut key, string what, bool trader)
        {
            if (key.MainKey == KeyCode.None || !DispatchDialog.LooksAt(feet) || PortRecruits.AnyLookedAt() || CrewChats.LookedAt(mgr) != null)
                return;
            CrewLookHint.Show(feet, key.MainKey.ToString(), what, () => Ask(trader));
            if (key.IsDown())
                Ask(trader);
        }

        internal static Vector3 Feet(TavernRumorsDude man)
        {
            var body = man.transform.Find("Modular NPC") ?? (man.transform.parent ? man.transform.parent.Find("Modular NPC") : null);
            return body ? body.position : man.transform.position;
        }

        // ------------------------------------------------------------------ asking

        private string Ask(bool trader)
        {
            if (IsOpen || !ConversationRules.CanBegin)
                return "busy";
            _port = trader ? DispatchOffice.Here(out var here, out _) ? here : null
                : RumorMan && RumorMan.portIndex >= 0 && RumorMan.portIndex < Port.ports.Length ? Port.ports[RumorMan.portIndex] : null;
            _roles = CrewSearch.Roles();
            if (!GamePorts.IsReal(_port) || _roles.Count == 0)
                return "nobody to ask";
            _trader = trader;
            _role = null;
            _controls.Take();
            Show(Stage.Trade, trader ? "commission.ask" : "rumor.crew.ask");
            return "asking";
        }

        private void Close()
        {
            _controls.GiveBack();
            _stage = Stage.Closed;
            _buttons = null;
            if (_window) _window.Hide();
        }

        private void Show(Stage stage, string key, Port where = null)
        {
            _stage = stage;
            _choice = stage == Stage.Trade && _role != null ? Mathf.Max(0, _roles.IndexOf(_role)) : 0;
            _says = Line(key, where);
            _shape++;
            if (_window) _window.Show();
        }

        // What he says (Lines/recruits.txt).
        private string Line(string key, Port where)
        {
            var ctx = new LineContext().Set("port", where ? where.GetPortName() : _port.GetPortName())
                .Set("price", CrewSearch.PriceText(_trader ? CrewSearch.CommissionPrice : CrewSearch.MemoryPrice, _port));
            if (_role != null)
                ctx.Set("role_name", _role.DisplayName).Set("a_role", RecruitPitch.WithArticle(_role.DisplayName));
            return CrewSpeech.Picker.Pick(key, ctx)?.Text ?? key;
        }

        private List<string> Options()
        {
            switch (_stage)
            {
                case Stage.Trade: return _roles.Select(r => r.DisplayName).ToList();
                case Stage.Told: return new List<string> { Thanks };
                case Stage.Forgotten: return new List<string> { "Help them remember  (" + CrewSearch.PriceText(CrewSearch.MemoryPrice, _port) + ")", LetItLie };
                case Stage.Price: return new List<string> { "Send for them  (" + CrewSearch.PriceText(CrewSearch.CommissionPrice, _port) + ")", NotNow };
                default: return new List<string>();
            }
        }

        // What can't be paid for can't be chosen.
        private bool Allowed(int choice) =>
            choice != 0 || (_stage == Stage.Forgotten ? CrewSearch.CanPay(CrewSearch.MemoryPrice, _port)
                : _stage != Stage.Price || CrewSearch.CanPay(CrewSearch.CommissionPrice, _port) && PortRecruits.HasRoom);

        private void Answer(int choice)
        {
            if (choice < 0 || choice >= Options().Count || !Allowed(choice))
                return;
            switch (_stage)
            {
                case Stage.Trade:
                    _role = _roles[choice];
                    if (_trader)
                    {
                        Show(Stage.Price, PortRecruits.HasRoom ? "commission.offer" : "commission.full");
                        return;
                    }
                    var known = CrewSearch.Nearby(_role.Id, _port);
                    if (known == null) Show(Stage.Forgotten, "rumor.crew.forgot");
                    else Show(Stage.Told, known.Port == _port ? "rumor.crew.here" : "rumor.crew.known", known.Port);
                    return;
                case Stage.Forgotten:
                    if (choice == 0 && CrewSearch.TryPay(CrewSearch.MemoryPrice, _port))
                        Show(Stage.Told, "rumor.crew.remembered", CrewSearch.Remember(_role.Id, _port).Port);
                    else
                        Close();
                    return;
                case Stage.Price:
                    if (choice == 0 && CrewSearch.TryPay(CrewSearch.CommissionPrice, _port))
                    {
                        CrewSearch.Commission(_role.Id, _port);
                        Show(Stage.Told, "commission.sent");
                    }
                    else
                        Close();
                    return;
                default:
                    Close();
                    return;
            }
        }

        private void Back()
        {
            if (_stage == Stage.Forgotten || _stage == Stage.Price)
                Show(Stage.Trade, _trader ? "commission.ask" : "rumor.crew.ask");
            else
                Close();
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => (_trader ? "The trader at " : "Rumors at ") + (_port ? _port.GetPortName() : "port") + " · Crew";
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 560f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            if (_stage == Stage.Closed)
                return;
            window.Question(body, _says);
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
            : _instance._stage + " (choice " + _instance._choice + "): " + _instance._says + " | " + string.Join(" | ", _instance.Options().ToArray());

        internal static string HarnessAsk(bool trader) => _instance == null ? "no dialog" : _instance.Ask(trader);

        internal static string HarnessAnswer(int choice)
        {
            if (IsOpen)
                _instance.Answer(choice);
            return State();
        }
    }

    /// <summary>Which rumor man the Captain stands by.</summary>
    [HarmonyPatch(typeof(TavernRumorsDude))]
    internal static class RumorManPatch
    {
        [HarmonyPostfix, HarmonyPatch("OnTriggerEnter")]
        private static void Came(TavernRumorsDude __instance, Collider other)
        {
            if (other.CompareTag("Player"))
                CrewSearchDialog.RumorMan = __instance;
        }

        [HarmonyPostfix, HarmonyPatch("OnTriggerExit")]
        private static void Went(TavernRumorsDude __instance, Collider other)
        {
            if (other.CompareTag("Player") && CrewSearchDialog.RumorMan == __instance)
                CrewSearchDialog.RumorMan = null;
        }
    }
}
