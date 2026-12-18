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
    /// What the quartermaster buys at a resupply, set in person (as <see cref="StewardPoliciesDialog"/> for the steward,
    /// on the same key): automatic resupply and the supplies as they stand. Choosing that, water, alcohol, light or oakum turns it on or
    /// off; choosing food, firewood or hooks asks how much. "That's all" ends it.
    /// </summary>
    internal sealed class QuartermasterPoliciesDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "Policies";
        private const string Done = "That's all.";

        // The list: automatic resupply, the fills, the amounts, "That's all".
        private const int FirstFill = 1;
        internal static readonly SupplyFill[] Fills = { SupplyFill.Water, SupplyFill.Alcohol, SupplyFill.Light, SupplyFill.Oakum };
        internal static readonly SupplyAmount[] Amounts = { SupplyAmount.Food, SupplyAmount.Firewood, SupplyAmount.Hooks };

        private static QuartermasterPoliciesDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._quartermaster != null;

        private Crewman _quartermaster;
        // The supply whose amount is being asked; null on the list.
        private SupplyAmount? _asking;
        // The same for another mod's store (Api.CrewStores).
        private Api.StockKind _askingStore;
        private static IReadOnlyList<Api.StockKind> Stores => Api.CrewStores.StockKinds;
        private bool _changed;
        private int _choice;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;
        private List<KitButton> _buttons;

        private static QuartermasterSettings Settings => VirtualCrewManager.Instance.Settings.Quartermaster;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "QuartermasterPoliciesDialog", this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        private static KeyboardShortcut Key => Plugin.FirstOfficerPoliciesKey != null ? Plugin.FirstOfficerPoliciesKey.Value : new KeyboardShortcut(KeyCode.L);

        // ------------------------------------------------------------------ names, shared with the window

        internal static string NameOf(SupplyFill supply) => supply == SupplyFill.Light ? "Oil and candles" : supply.ToString();

        internal static string NameOf(SupplyAmount supply) =>
            supply == SupplyAmount.Food ? "Captain's food" : supply == SupplyAmount.Hooks ? "Fishing hooks" : supply.ToString();

        internal static string AmountText(SupplyAmount supply, int amount) =>
            amount <= 0 ? "off" : supply == SupplyAmount.Food ? amount + " days" : amount.ToString();

        internal static string StoreText(int amount) => amount <= 0 ? "off" : amount.ToString();

        // ------------------------------------------------------------------ look and key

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
                Finish();
                return;
            }
            _choice = ConversationRules.Moved(_choice, Options.Count);
            if (ConversationRules.Answering())
                Answer(_choice);
            else if (ConversationRules.GoingBack())
                Back();
        }

        private void TickLook()
        {
            var mgr = VirtualCrewManager.Instance;
            if (Key.MainKey == KeyCode.None || !ConversationRules.CanOffer(mgr))
                return;
            var c = CrewChats.LookedAt(mgr);
            if (c == null || c.Role != ShipRole.Quartermaster || (c.CurrentTask?.IsRest ?? false))
                return;
            CrewLookHint.Show(c, Key.MainKey.ToString(), "policies");
            if (Key.IsDown())
                Ask(c);
        }

        // ------------------------------------------------------------------ open and close

        internal static string AskFor(Crewman quartermaster) => _instance == null ? "no dialog" : _instance.Ask(quartermaster);

        private string Ask(Crewman quartermaster)
        {
            if (quartermaster == null || _quartermaster != null || !ConversationRules.CanBegin)
                return "busy";
            _quartermaster = quartermaster;
            _asking = null;
            _askingStore = null;
            _changed = false;
            _controls.Take();
            Show(0);
            Say(quartermaster, "qm.policy.ask");
            return "asking policy";
        }

        private void Show(int choice)
        {
            _choice = choice;
            _shape++;
            if (_window) _window.Show();
        }

        private void Close()
        {
            _controls.GiveBack();
            _quartermaster = null;
            _asking = null;
            _askingStore = null;
            _buttons = null;
            if (_window) _window.Hide();
        }

        private void Finish()
        {
            var quartermaster = _quartermaster;
            bool changed = _changed;
            Close();
            if (quartermaster != null)
                Say(quartermaster, changed ? "qm.policy.set" : "qm.policy.cancel");
        }

        private void Back()
        {
            if (_askingStore != null)
            {
                int at = FirstFill + Fills.Length + Amounts.Length + Math.Max(0, Stores.ToList().IndexOf(_askingStore));
                _askingStore = null;
                Show(at);
                return;
            }
            if (_asking == null)
            {
                Finish();
                return;
            }
            int row = FirstFill + Fills.Length + Array.IndexOf(Amounts, _asking.Value);
            _asking = null;
            Show(row);
        }

        // ------------------------------------------------------------------ asking

        private string Question =>
            _askingStore != null ? "How many " + _askingStore.DisplayName.ToLowerInvariant() + " shall I keep?"
            : _asking == null ? "What shall I keep us stocked with, Captain?"
            : _asking == SupplyAmount.Food ? "How many days of your food shall I keep?"
            : "How many " + (_asking == SupplyAmount.Hooks ? "fishing hooks" : "pieces of firewood") + " shall I keep?";

        private List<string> Options
        {
            get
            {
                var s = Settings;
                if (_askingStore != null)
                    return _askingStore.Amounts
                        .Select(a => (a == 0 ? "None" : a.ToString()) + (a == Api.CrewStores.AmountToKeep(_askingStore) ? "  (current)" : "")).ToList();
                if (_asking is SupplyAmount asking)
                    return QuartermasterSettings.Choices(asking)
                        .Select(a => (a == 0 ? "None" : AmountText(asking, a)) + (a == s.Amount(asking) ? "  (current)" : "")).ToList();
                var rows = new List<string> { "Buy without asking when we moor:  " + (s.Automatic ? "on" : "off") };
                rows.AddRange(Fills.Select(f => NameOf(f) + ":  " + (s.IsKept(f) ? "keep full" : "off")));
                rows.AddRange(Amounts.Select(a => NameOf(a) + ":  " + AmountText(a, s.Amount(a))));
                rows.AddRange(Stores.Select(k => k.DisplayName + ":  " + StoreText(Api.CrewStores.AmountToKeep(k))));
                rows.Add(Done);
                return rows;
            }
        }

        private void Answer(int choice)
        {
            if (choice < 0 || choice >= Options.Count)
                return;
            var s = Settings;
            if (_askingStore != null)
            {
                int kept = _askingStore.Amounts[choice];
                if (kept != Api.CrewStores.AmountToKeep(_askingStore))
                {
                    Api.CrewStores.SetAmount(_askingStore, kept);
                    _changed = true;
                    CrewDebugLog.Info(Phase, _quartermaster.Name + ": " + _askingStore.Id + " -> " + StoreText(kept) + ".");
                }
                Back();
                return;
            }
            if (_asking is SupplyAmount asking)
            {
                int amount = QuartermasterSettings.Choices(asking)[choice];
                if (amount != s.Amount(asking))
                {
                    s.Set(asking, amount);
                    _changed = true;
                    CrewDebugLog.Info(Phase, _quartermaster.Name + ": " + NameOf(asking) + " -> " + AmountText(asking, amount) + ".");
                }
                Back();
                return;
            }
            if (choice < FirstFill)
            {
                s.Automatic = !s.Automatic;
                _changed = true;
                CrewDebugLog.Info(Phase, _quartermaster.Name + ": automatic resupply -> " + (s.Automatic ? "on" : "off") + ".");
                Show(choice);
                return;
            }
            if (choice < FirstFill + Fills.Length)
            {
                var supply = Fills[choice - FirstFill];
                s.SetKept(supply, !s.IsKept(supply));
                _changed = true;
                CrewDebugLog.Info(Phase, _quartermaster.Name + ": " + NameOf(supply) + " -> " + (s.IsKept(supply) ? "kept full" : "off") + ".");
                Show(choice);
                return;
            }
            if (choice < FirstFill + Fills.Length + Amounts.Length)
            {
                var supply = Amounts[choice - FirstFill - Fills.Length];
                _asking = supply;
                Show(Math.Max(0, QuartermasterSettings.Choices(supply).ToList().IndexOf(s.Amount(supply))));
                return;
            }
            int store = choice - FirstFill - Fills.Length - Amounts.Length;
            if (store < Stores.Count)
            {
                _askingStore = Stores[store];
                Show(Math.Max(0, _askingStore.Amounts.ToList().IndexOf(Api.CrewStores.AmountToKeep(_askingStore))));
                return;
            }
            Finish();
        }

        private static void Say(Crewman c, string key)
        {
            string result = ChatterSystem.TrySay(c, key, CrewChats.Situation(), 1.0, null, 0, force: true, loud: true);
            CrewDebugLog.Debug(Phase, key + " " + c.Name + ": " + result);
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => ConversationRules.Title(_quartermaster, "Quartermaster", "Policies");
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 460f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            if (_quartermaster == null)
                return;
            window.Question(body, Question);
            _buttons = window.Options(body, Options, i =>
            {
                _choice = i;
                Answer(i);
            });
        }

        void IConversationView.Refresh(ConversationWindow window) => window.Choose(_buttons, _choice);

        void IConversationView.CloseClicked() => Finish();

        // ------------------------------------------------------------------ harness

        internal static string State() =>
            _instance == null ? "no dialog" : _instance._quartermaster == null ? "closed"
            : _instance.Question + " " + string.Join(" / ", _instance.Options.ToArray());

        internal static string HarnessAnswer(int choice)
        {
            if (IsOpen) _instance.Answer(choice);
            return State();
        }
    }
}
