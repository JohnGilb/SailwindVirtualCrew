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
    /// The Steward's standing policies, set in person (as <see cref="FirstOfficerPoliciesDialog"/> for the First Officer,
    /// on the same key). Meals: when the Captain is hungry, a soup first or a single item first
    /// (<see cref="StewardSettings.PreferSoup"/>). Dining Style: for each kind of thing served, set before the
    /// Captain or offered with a hail and taken with a click (<see cref="StewardSettings.IsHailed"/>); a list of
    /// switches, each answer flipping one, until "That's all".
    /// </summary>
    internal sealed class StewardPoliciesDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "Policies";

        private enum Policy { Meals, DiningStyle }

        private static readonly Policy[] Policies = { Policy.Meals, Policy.DiningStyle };

        private static StewardPoliciesDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._steward != null;

        private Crewman _steward;
        private Policy? _policy;
        private int _choice;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;
        private List<KitButton> _buttons;
        private bool _diningChanged;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "StewardPoliciesDialog", this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        private static KeyboardShortcut Key => Plugin.FirstOfficerPoliciesKey != null ? Plugin.FirstOfficerPoliciesKey.Value : new KeyboardShortcut(KeyCode.L);
        internal static string KeyName => Key.MainKey == KeyCode.None ? null : Key.MainKey.ToString();

        private static StewardSettings Settings => VirtualCrewManager.Instance.Settings.Steward;

        // ------------------------------------------------------------------ look and key

        private void Update()
        {
            if (_steward == null)
            {
                TickLook();
                return;
            }
            if (ConversationRules.MustEnd || !VirtualCrewManager.Instance.Crew.Contains(_steward))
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

        // The look hint ("policies") is shown with the refreshments one (StewardOrderDialog); the key is ours.
        private void TickLook()
        {
            var mgr = VirtualCrewManager.Instance;
            if (!ConversationRules.CanOffer(mgr))
                return;
            var c = CrewChats.LookedAt(mgr);
            if (c == null || c.Role != ShipRole.Steward || (c.CurrentTask?.IsRest ?? false))
                return;
            if (Key.MainKey != KeyCode.None && Key.IsDown())
                Ask(c);
        }

        // ------------------------------------------------------------------ open and close

        internal static string AskFor(Crewman steward) => _instance == null ? "no dialog" : _instance.Ask(steward);

        private string Ask(Crewman steward)
        {
            if (steward == null || _steward != null || !ConversationRules.CanBegin)
                return "busy";
            _steward = steward;
            _policy = null;
            _choice = 0;
            _controls.Take();
            Changed();
            Say(steward, "steward.policy.ask", CrewChats.Situation());
            CrewDebugLog.Debug(Phase, "Asking " + steward.Name + " about policies.");
            return "asking policy";
        }

        private void Close()
        {
            _controls.GiveBack();
            _steward = null;
            _policy = null;
            _buttons = null;
            if (_window) _window.Hide();
        }

        private void Cancel()
        {
            var steward = _steward;
            bool dining = _policy == Policy.DiningStyle && _diningChanged;
            Close();
            if (steward == null)
                return;
            if (dining)
                SayDiningSet(steward);
            else
                Say(steward, "steward.policy.cancel", CrewChats.Situation());
        }

        private void Changed()
        {
            _shape++;
            if (_window) _window.Show();
        }

        // ------------------------------------------------------------------ asking

        private static string PolicyName(Policy policy) => policy == Policy.Meals ? "Meals" : "Dining Style";

        private string Question =>
            _policy == null ? "Which policy, Captain?"
            : _policy == Policy.Meals ? "When you're hungry, a soup or something to eat?"
            : "How shall I serve things? Set before you, or offered for you to take?";

        private static string MealsAnswer(bool soup) =>
            soup ? "Soup - cook one to fill me up." : "Single items - just bring me something to eat.";

        private static string DiningRow(DiningCategory category, bool hailed) =>
            SoupRules.CategoryName(category) + ":  " + (hailed ? "offered - I'll take it myself" : "set before me");

        private const string Done = "That's all.";

        private List<string> Options
        {
            get
            {
                if (_policy == null)
                    return Policies.Select(PolicyName).ToList();
                var s = Settings;
                if (_policy == Policy.Meals)
                    return new List<string>
                    {
                        MealsAnswer(true) + (s.PreferSoup ? "  (current)" : ""),
                        MealsAnswer(false) + (!s.PreferSoup ? "  (current)" : ""),
                    };
                var rows = SoupRules.Categories.Select(c => DiningRow(c, s.IsHailed(c))).ToList();
                rows.Add(Done);
                return rows;
            }
        }

        private void Answer(int choice)
        {
            var s = Settings;
            if (_policy == null)
            {
                if (choice < 0 || choice >= Policies.Length) return;
                _policy = Policies[choice];
                if (_policy == Policy.Meals)
                {
                    _choice = s.PreferSoup ? 0 : 1;
                    Changed();
                    Say(_steward, "steward.policy.soup.ask", CrewChats.Situation());
                    return;
                }
                _choice = 0;
                _diningChanged = false;
                Changed();
                Say(_steward, "steward.policy.dining.ask", CrewChats.Situation());
                return;
            }

            if (_policy == Policy.Meals)
            {
                if (choice < 0 || choice > 1) return;
                var by = _steward;
                Close();
                SetMeals(by, choice == 0);
                return;
            }

            // Dining Style: each answer flips one; "That's all" ends it.
            if (choice >= 0 && choice < SoupRules.Categories.Length)
            {
                var category = SoupRules.Categories[choice];
                bool hailed = !s.IsHailed(category);
                s.SetHailed(category, hailed);
                _diningChanged = true;
                CrewDebugLog.Info(Phase, _steward.Name + ": Dining Style, " + SoupRules.CategoryName(category) + " -> "
                    + (hailed ? "offered" : "set before the Captain") + ".");
                Changed();
                return;
            }
            if (choice == SoupRules.Categories.Length)
            {
                var by = _steward;
                Close();
                SayDiningSet(by);
            }
        }

        private void Back()
        {
            if (_policy == null)
            {
                Cancel();
                return;
            }
            if (_policy == Policy.DiningStyle && _diningChanged)
            {
                var by = _steward;
                Close();
                SayDiningSet(by);
                return;
            }
            _choice = Math.Max(0, Array.IndexOf(Policies, _policy.Value));
            _policy = null;
            Changed();
        }

        private static string SetMeals(Crewman steward, bool soup)
        {
            var s = Settings;
            bool was = s.PreferSoup;
            s.PreferSoup = soup;
            CrewDebugLog.Info(Phase, steward.Name + ": Meals " + (was ? "soup" : "single items") + " -> " + (soup ? "soup" : "single items") + ".");
            var ctx = CrewChats.Situation()
                .Set("soup", soup ? "yes" : "no")
                .Set("changed", soup == was ? "no" : "yes");
            return Say(steward, "steward.policy.soup.set", ctx);
        }

        private static string SayDiningSet(Crewman steward) =>
            Say(steward, "steward.policy.dining.set", CrewChats.Situation());

        private static string Say(Crewman c, string key, LineContext ctx)
        {
            if (c == null) return "nobody";
            string result = ChatterSystem.TrySay(c, key, ctx, 1.0, null, 0, force: true, loud: true);
            CrewDebugLog.Debug(Phase, key + " " + c.Name + ": " + result);
            return result;
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => ConversationRules.Title(_steward, "Steward", "Policies");
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 520f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            if (_steward == null)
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
            _instance._steward == null ? "closed" :
            (_instance._policy == null ? "policy" : PolicyName(_instance._policy.Value)) + " (choice " + _instance._choice + "): "
                + string.Join(", ", _instance.Options.ToArray());

        internal static string HarnessAsk() => AskFor(VirtualCrewManager.Instance?.FreshestCrewman(ShipRole.Steward));

        internal static string HarnessAnswer(int choice)
        {
            if (_instance == null || _instance._steward == null) return State();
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
