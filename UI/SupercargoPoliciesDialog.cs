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
    /// The Supercargo's standing policies, set in person (as <see cref="FirstOfficerPoliciesDialog"/> for the First
    /// Officer, on the same key). Looking at a Supercargo offers the key ("policies"). Cargo Load Direction: which end of
    /// each painted cargo area the stowing starts from, fore to aft (the default) or aft to fore
    /// (<see cref="SupercargoSettings.LoadDirection"/>). It orders the spots for cargo loaded from then on. Buying by the
    /// Plan: moored where the noted trade plan has goods to buy, wait for the Captain's word (the default) or buy and load
    /// them without asking (<see cref="SupercargoSettings.TradeAutomatic"/>, <see cref="TradeErrand"/>).
    /// Selling by the Plan: the same for the cargo a plan bought, moored at the port it is to be sold at
    /// (<see cref="SupercargoSettings.SellAutomatic"/>).
    /// Salary Reserve: how many days' pay buying by the plan leaves alone (<see cref="SupercargoSettings.SalaryReserveDays"/>).
    /// </summary>
    internal sealed class SupercargoPoliciesDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "Policies";

        private enum Policy { LoadDirection, BuyByPlan, SellByPlan, SalaryReserve }

        private static readonly Policy[] Policies = { Policy.LoadDirection, Policy.BuyByPlan, Policy.SellByPlan, Policy.SalaryReserve };

        private static readonly CargoLoadDirection[] Directions = { CargoLoadDirection.ForeToAft, CargoLoadDirection.AftToFore };

        private static readonly string[] Buying = { "Wait for my word.", "Buy them and load them without asking." };

        private static readonly string[] Selling = { "Wait for my word.", "Sell them without asking." };

        private static int[] Reserves => SupercargoSettings.SalaryReserveChoices;

        private static SupercargoPoliciesDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._supercargo != null;

        private Crewman _supercargo;
        private Policy? _policy;
        private int _choice;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;
        private List<KitButton> _buttons;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "SupercargoPoliciesDialog", this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        private static KeyboardShortcut Key => CrewKeys.Secondary;
        private static string KeyName => Key.MainKey == KeyCode.None ? "?" : Key.MainKey.ToString();

        private static SupercargoSettings Settings => VirtualCrewManager.Instance.Settings.Supercargo;

        // ------------------------------------------------------------------ look and key

        private void Update()
        {
            if (_supercargo == null)
            {
                TickLook();
                return;
            }
            if (ConversationRules.MustEnd || !RemoteCrew.IsAbout(_supercargo))
            {
                Close();
                return;
            }
            if (ConversationRules.Leaving)
            {
                Cancel();
                return;
            }
            int n = Options.Count;
            if (n == 0)
                return;
            _choice = ConversationRules.Moved(_choice, n);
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
            var c = CrewChats.LookedAt(mgr);
            if (c == null || c.Role != ShipRole.Supercargo || (c.CurrentTask?.IsRest ?? false))
                return;
            CrewLookHint.Show(c, KeyName, "policies", () => Ask(c));
            if (Key.MainKey != KeyCode.None && Key.IsDown())
                Ask(c);
        }

        // ------------------------------------------------------------------ open and close

        /// <summary>The Captain asks <paramref name="supercargo"/> about policies. Returns what happened, for logs and the harness.</summary>
        internal static string AskFor(Crewman supercargo) => _instance == null ? "no dialog" : _instance.Ask(supercargo);

        private string Ask(Crewman supercargo)
        {
            if (supercargo == null || _supercargo != null || !ConversationRules.CanBegin)
                return "busy";
            _supercargo = supercargo;
            _policy = null;
            _choice = 0;
            _controls.Take();
            Changed();
            Say(supercargo, "supercargo.policy.ask", CrewChats.Situation());
            CrewDebugLog.Debug(Phase, "Asking " + supercargo.Name + " about policies.");
            return "asking policy";
        }

        private void Close()
        {
            _controls.GiveBack();
            _supercargo = null;
            _policy = null;
            _buttons = null;
            if (_window) _window.Hide();
        }

        private void Cancel()
        {
            var supercargo = _supercargo;
            Close();
            if (supercargo != null)
                Say(supercargo, "supercargo.policy.cancel", CrewChats.Situation());
        }

        private void Changed()
        {
            _shape++;
            if (_window) _window.Show();
        }

        // ------------------------------------------------------------------ asking

        private static string PolicyName(Policy policy) =>
            policy == Policy.BuyByPlan ? "Buying by the Plan" : policy == Policy.SellByPlan ? "Selling by the Plan" : policy == Policy.SalaryReserve ? "Salary Reserve" : "Cargo Load Direction";

        private string Question =>
            _policy == null ? "Which policy, " + CrewSpeech.Title + "?"
            : _policy == Policy.BuyByPlan ? "When we moor where our plan has goods to buy, shall I wait for you?"
            : _policy == Policy.SellByPlan ? "When we moor where our plan's goods are to be sold, shall I wait for you?"
            : _policy == Policy.SalaryReserve ? "How many days' pay shall I leave alone when I buy cargo?"
            : "Which end of the hold shall we stow from first?";

        private static string DirectionAnswer(CargoLoadDirection direction) =>
            direction == CargoLoadDirection.ForeToAft
                ? "Fore to aft - start at the bow and work back."
                : "Aft to fore - start at the stern and work forward.";

        internal static string DirectionName(CargoLoadDirection direction) =>
            direction == CargoLoadDirection.ForeToAft ? "fore to aft" : "aft to fore";

        private static string ReserveName(int days) => days <= 0 ? "no reserve" : days + " days' pay";

        private static string ReserveAnswer(int days) => days <= 0 ? "No reserve." : days + " days.";

        private List<string> Options
        {
            get
            {
                if (_policy == null)
                    return Policies.Select(PolicyName).ToList();
                if (_policy == Policy.BuyByPlan)
                    return Buying.Select((b, i) => b + (i == 1 == Settings.TradeAutomatic ? "  (current)" : "")).ToList();
                if (_policy == Policy.SellByPlan)
                    return Selling.Select((b, i) => b + (i == 1 == Settings.SellAutomatic ? "  (current)" : "")).ToList();
                if (_policy == Policy.SalaryReserve)
                    return Reserves.Select(d => ReserveAnswer(d) + (d == Settings.SalaryReserveDays ? "  (current)" : "")).ToList();
                var current = Settings.LoadDirection;
                return Directions.Select(d => DirectionAnswer(d) + (d == current ? "  (current)" : "")).ToList();
            }
        }

        private void Answer(int choice)
        {
            if (_policy == null)
            {
                if (choice < 0 || choice >= Policies.Length) return;
                _policy = Policies[choice];
                bool buying = _policy == Policy.BuyByPlan, selling = _policy == Policy.SellByPlan, reserve = _policy == Policy.SalaryReserve;
                _choice = buying ? (Settings.TradeAutomatic ? 1 : 0)
                    : selling ? (Settings.SellAutomatic ? 1 : 0)
                    : Math.Max(0, reserve ? Array.IndexOf(Reserves, Settings.SalaryReserveDays) : Array.IndexOf(Directions, Settings.LoadDirection));
                Changed();
                Say(_supercargo, buying ? "supercargo.policy.buy.ask" : selling ? "supercargo.policy.sell.ask" : reserve ? "supercargo.policy.reserve.ask" : "supercargo.policy.load.ask", CrewChats.Situation());
                return;
            }

            if (choice < 0 || choice >= Options.Count) return;
            var by = _supercargo;
            var policy = _policy;
            Close();
            if (policy == Policy.BuyByPlan) SetAutomatic(by, choice == 1);
            else if (policy == Policy.SellByPlan) SetSellAutomatic(by, choice == 1);
            else if (policy == Policy.SalaryReserve) SetReserve(by, Reserves[choice]);
            else SetLoadDirection(by, Directions[choice]);
        }

        private void Back()
        {
            if (_policy == null)
            {
                Cancel();
                return;
            }
            _choice = Math.Max(0, Array.IndexOf(Policies, _policy.Value));
            _policy = null;
            Changed();
        }

        private static string SetLoadDirection(Crewman supercargo, CargoLoadDirection direction)
        {
            var s = Settings;
            var was = s.LoadDirection;
            s.LoadDirection = direction;
            CrewDebugLog.Info(Phase, supercargo.Name + ": Cargo Load Direction " + DirectionName(was) + " -> " + DirectionName(direction) + ".");
            var ctx = CrewChats.Situation()
                .Set("aft_first", direction == CargoLoadDirection.AftToFore ? "yes" : "no")
                .Set("changed", direction == was ? "no" : "yes");
            return Say(supercargo, "supercargo.policy.load.set", ctx);
        }

        private static string SetAutomatic(Crewman supercargo, bool automatic)
        {
            bool was = Settings.TradeAutomatic;
            Settings.TradeAutomatic = automatic;
            CrewDebugLog.Info(Phase, supercargo.Name + ": Buying by the Plan " + (automatic ? "without asking" : "on the Captain's word") + (was == automatic ? " (as before)." : "."));
            return Say(supercargo, "supercargo.policy.buy.set", CrewChats.Situation()
                .Set("unasked", automatic ? "yes" : "no").Set("changed", automatic == was ? "no" : "yes"));
        }

        private static string SetSellAutomatic(Crewman supercargo, bool automatic)
        {
            bool was = Settings.SellAutomatic;
            Settings.SellAutomatic = automatic;
            CrewDebugLog.Info(Phase, supercargo.Name + ": Selling by the Plan " + (automatic ? "without asking" : "on the Captain's word") + (was == automatic ? " (as before)." : "."));
            return Say(supercargo, "supercargo.policy.sell.set", CrewChats.Situation()
                .Set("unasked", automatic ? "yes" : "no").Set("changed", automatic == was ? "no" : "yes"));
        }

        private static string SetReserve(Crewman supercargo, int days)
        {
            int was = Settings.SalaryReserveDays;
            Settings.SalaryReserveDays = days;
            CrewDebugLog.Info(Phase, supercargo.Name + ": Salary Reserve " + ReserveName(was) + " -> " + ReserveName(days) + ".");
            return Say(supercargo, "supercargo.policy.reserve.set", CrewChats.Situation()
                .Set("reserve_days", days).Set("days", days).Set("changed", days == was ? "no" : "yes"));
        }

        private static string Say(Crewman c, string key, LineContext ctx)
        {
            if (c == null) return "nobody";
            string result = ChatterSystem.TrySay(c, key, ctx, 1.0, null, 0, force: true, loud: true);
            CrewDebugLog.Debug(Phase, key + " " + c.Name + ": " + result);
            return result;
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => ConversationRules.Title(_supercargo, "Supercargo", "Policies");
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 520f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            if (_supercargo == null)
                return;
            window.Question(body, Question);
            _buttons = window.Options(body, Options, i =>
            {
                _choice = i;
                Answer(i);
            });
        }

        void IConversationView.Refresh(ConversationWindow window) => window.Choose(_buttons, _choice);

        void IConversationView.CloseClicked() => Cancel();

        // ------------------------------------------------------------------ harness

        internal static string State() =>
            _instance == null ? "no dialog" :
            _instance._supercargo == null ? "closed" :
            (_instance._policy == null ? "policy" : PolicyName(_instance._policy.Value)) + " (choice " + _instance._choice + "): "
                + string.Join(", ", _instance.Options.ToArray());

        internal static string HarnessAsk() => AskFor(VirtualCrewManager.Instance?.FreshestCrewman(ShipRole.Supercargo));

        internal static string HarnessAnswer(int choice)
        {
            if (_instance == null || _instance._supercargo == null) return State();
            _instance._choice = choice;
            _instance.Answer(choice);
            return State();
        }

        internal static string HarnessCancel()
        {
            _instance?.Cancel();
            return State();
        }
    }
}
