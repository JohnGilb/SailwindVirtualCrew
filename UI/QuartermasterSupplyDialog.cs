using System.Collections.Generic;
using BepInEx.Configuration;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Resupplying through the quartermaster (docs/SuppliesRefresh.md, 6). Looking at one while the ship is held near a
    /// trader offers the key ("resupply"); the Quartermaster window's button asks the same. They take any free water
    /// due, say what the rest costs and what can't be had, and buy it on the Captain's word
    /// (<see cref="SuppliesService"/>).
    /// </summary>
    internal sealed class QuartermasterSupplyDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "Supplies";
        private const string Approve = "I approve the expense.", Decline = "No resupply for now.", Dismiss = "Very well.";
        // Whether the ship is held near a trader is a search, so the look hint asks only now and then.
        private const float EligibleSeconds = 1f;

        private static QuartermasterSupplyDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._quartermaster != null;

        private Crewman _quartermaster;
        private SuppliesQuote _quote;
        private bool _requoted;
        private int _choice;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;
        private List<KitButton> _buttons;
        private bool _eligible;
        private float _nextEligible;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "QuartermasterSupplyDialog", this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        private static KeyboardShortcut Key => Plugin.QuartermasterSupplyKey != null ? Plugin.QuartermasterSupplyKey.Value : new KeyboardShortcut(KeyCode.J);

        private bool CanBuy => _quote != null && _quote.HasAnything && _quote.CanPay;

        private List<string> Options => CanBuy ? new List<string> { Approve, Decline } : new List<string> { Dismiss };

        private void Update()
        {
            if (_quartermaster == null)
            {
                TickLook();
                return;
            }
            if (ConversationRules.MustEnd || !VirtualCrewManager.Instance.Crew.Contains(_quartermaster))
            {
                Close();
                return;
            }
            if (ConversationRules.Leaving)
            {
                Cancel();
                return;
            }
            _choice = ConversationRules.Moved(_choice, Options.Count);
            if (ConversationRules.Answering())
                Answer(_choice);
            else if (ConversationRules.GoingBack())
                Cancel();
        }

        private void TickLook()
        {
            var mgr = VirtualCrewManager.Instance;
            if (Key.MainKey == KeyCode.None || !ConversationRules.CanOffer(mgr))
                return;
            var c = CrewChats.LookedAt(mgr);
            if (c == null || c.Role != ShipRole.Quartermaster || (c.CurrentTask?.IsRest ?? false) || !Eligible())
                return;
            CrewLookHint.Show(c, Key.MainKey.ToString(), "resupply");
            if (Key.IsDown())
                CrewCommands.Resupply(CommandSource.Player("Quartermaster"), c);
        }

        private bool Eligible()
        {
            if (Time.unscaledTime >= _nextEligible)
            {
                _nextEligible = Time.unscaledTime + EligibleSeconds;
                _eligible = SuppliesService.WhyNot(out _) == null;
            }
            return _eligible;
        }

        // ------------------------------------------------------------------ open and close

        /// <summary>Opens the conversation; null, or why it can't be had.</summary>
        internal static string AskFor(Crewman quartermaster) => _instance == null ? "no dialog" : _instance.Ask(quartermaster);

        private string Ask(Crewman quartermaster)
        {
            if (quartermaster == null)
                return "no quartermaster is free";
            string why = SuppliesService.WhyNot(out var trader);
            if (why != null)
                return why;
            if (_quartermaster != null || !ConversationRules.CanBegin)
                return FreeMouseMode.OtherMenuHoldsCursor || FreeMouseMode.InventoryOpen ? "close the menu first" : "the Captain is busy";
            _quartermaster = quartermaster;
            _requoted = false;
            _controls.Take();
            TakeQuote(trader);
            return null;
        }

        private void TakeQuote(PortDude trader)
        {
            _quote = SuppliesService.QuoteAfterFreeWater(trader);
            _choice = 0;
            _shape++;
            if (_window) _window.Show();
            Say(_quartermaster, !_quote.Wanted ? "qm.supply.nothing" : !_quote.HasAnything ? "qm.supply.none_here"
                : _quote.CanPay ? "qm.supply.quote" : "qm.supply.cannot_pay");
        }

        private void Close()
        {
            _controls.GiveBack();
            _quartermaster = null;
            _quote = null;
            _buttons = null;
            if (_window) _window.Hide();
        }

        private void Cancel()
        {
            var quartermaster = _quartermaster;
            bool declined = CanBuy;
            Close();
            if (quartermaster != null && declined)
                Say(quartermaster, "qm.supply.declined");
        }

        private void Answer(int choice)
        {
            if (choice < 0 || choice >= Options.Count)
                return;
            if (!CanBuy || choice == 1)
            {
                Cancel();
                return;
            }
            var quartermaster = _quartermaster;
            if (SuppliesService.Buy(_quote) == SuppliesService.Result.Bought)
            {
                Close();
                Say(quartermaster, "qm.supply.bought");
                return;
            }
            // Something moved or the purse shrank while they talked: a new quote, or the end of it.
            if (SuppliesService.WhyNot(out var trader) != null)
            {
                Close();
                return;
            }
            _requoted = true;
            TakeQuote(trader);
        }

        private static void Say(Crewman c, string key)
        {
            string result = ChatterSystem.TrySay(c, key, CrewChats.Situation(), 1.0, null, 0, force: true, loud: true);
            CrewDebugLog.Debug(Phase, key + " " + c.Name + ": " + result);
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => ConversationRules.Title(_quartermaster, "Quartermaster", "Resupply");
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 520f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            if (_quartermaster == null || _quote == null)
                return;
            window.Question(body, (_requoted ? "Things have changed, Captain. " : "") + _quote.Text);
            _buttons = window.Options(body, Options, i =>
            {
                _choice = i;
                Answer(i);
            });
        }

        void IConversationView.Refresh(ConversationWindow window) => window.Choose(_buttons, _choice);

        void IConversationView.CloseClicked() => Cancel();

        // ------------------------------------------------------------------ harness

        internal static SuppliesQuote CurrentQuote => _instance?._quote;

        internal static string State() =>
            _instance == null ? "no dialog" : _instance._quartermaster == null ? "closed"
            : _instance._quote.Text + " [" + string.Join(" / ", _instance.Options.ToArray()) + "]";

        internal static string HarnessAnswer(int choice)
        {
            if (IsOpen) _instance.Answer(choice);
            return State();
        }
    }
}
