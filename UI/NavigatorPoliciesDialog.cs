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
    /// The Navigator's standing policies, set in person (as <see cref="FirstOfficerPoliciesDialog"/> for the First Officer,
    /// but on a key of its own: a navigator's L is the Island Log). Allowed Instruments: which of the instruments the
    /// ship has they use when the First Officer asks for a reading (<see cref="NavigatorSettings"/>); choosing one turns
    /// it on or off, "That's all" ends it. The Captain's own orders use any instrument.
    /// </summary>
    internal sealed class NavigatorPoliciesDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "Policies";
        private const string Done = "That's all.";

        private enum Policy { AllowedInstruments }

        private static readonly Policy[] Policies = { Policy.AllowedInstruments };

        private static NavigatorPoliciesDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._navigator != null;

        private Crewman _navigator;
        private Policy? _policy;
        // The instruments to hand when the topic was opened: finding them searches the whole scene.
        private List<NavigationMethod> _instruments = new List<NavigationMethod>();
        private bool _changed;
        private int _choice;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;
        private List<KitButton> _buttons;

        private static NavigatorSettings Settings => VirtualCrewManager.Instance.Settings.Navigator;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "NavigatorPoliciesDialog", this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        private static KeyboardShortcut Key => Plugin.NavigatorPoliciesKey != null ? Plugin.NavigatorPoliciesKey.Value : new KeyboardShortcut(KeyCode.O);

        // ------------------------------------------------------------------ look and key

        private void Update()
        {
            if (_navigator == null)
            {
                TickLook();
                return;
            }
            if (ConversationRules.MustEnd || !VirtualCrewManager.Instance.Crew.Contains(_navigator))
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
            if (c == null || c.Role != ShipRole.Navigator || (c.CurrentTask?.IsRest ?? false))
                return;
            CrewLookHint.Show(c, Key.MainKey.ToString(), "policies");
            if (Key.IsDown())
                Ask(c);
        }

        // ------------------------------------------------------------------ open and close

        /// <summary>The Captain asks <paramref name="navigator"/> about policies. Returns what happened, for logs and the harness.</summary>
        internal static string AskFor(Crewman navigator) => _instance == null ? "no dialog" : _instance.Ask(navigator);

        private string Ask(Crewman navigator)
        {
            if (navigator == null || _navigator != null || !ConversationRules.CanBegin)
                return "busy";
            _navigator = navigator;
            _policy = null;
            _changed = false;
            _controls.Take();
            Show(0);
            Say(navigator, "nav.policy.ask");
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
            _navigator = null;
            _policy = null;
            _buttons = null;
            if (_window) _window.Hide();
        }

        private void Finish()
        {
            var navigator = _navigator;
            bool changed = _changed;
            Close();
            if (navigator != null)
                Say(navigator, changed ? "nav.policy.set" : "nav.policy.cancel");
        }

        private void Back()
        {
            if (_policy == null)
            {
                Finish();
                return;
            }
            int row = Math.Max(0, Array.IndexOf(Policies, _policy.Value));
            _policy = null;
            Show(row);
        }

        // ------------------------------------------------------------------ asking

        private static string PolicyName(Policy policy) => "Allowed Instruments";

        private string Question =>
            _policy == null ? "Which policy, Captain?"
            : _instruments.Count == 0 ? "We've no instruments aboard, Captain."
            : "Which instruments shall I use when the First Officer asks for a reading?";

        private List<string> Options
        {
            get
            {
                if (_policy == null)
                    return Policies.Select(PolicyName).ToList();
                var rows = _instruments.Select(m => NavigationRules.ToolLabel(m) + ":  "
                    + (Settings.IsAllowed(m) ? "allowed" : "only on your order")).ToList();
                rows.Add(Done);
                return rows;
            }
        }

        private void Answer(int choice)
        {
            if (choice < 0 || choice >= Options.Count)
                return;
            if (_policy == null)
            {
                _policy = Policies[choice];
                var mgr = VirtualCrewManager.Instance;
                _instruments = ((NavigationMethod[])Enum.GetValues(typeof(NavigationMethod))).Where(mgr.HasNavigationTool).ToList();
                Show(0);
                Say(_navigator, _instruments.Count == 0 ? "nav.policy.tools.none" : "nav.policy.tools.ask");
                return;
            }
            if (choice >= _instruments.Count)
            {
                Finish();
                return;
            }
            var method = _instruments[choice];
            bool allowed = !Settings.IsAllowed(method);
            Settings.SetAllowed(method, allowed);
            _changed = true;
            CrewDebugLog.Info(Phase, _navigator.Name + ": " + NavigationRules.ToolLabel(method) + " -> "
                + (allowed ? "allowed" : "only on the Captain's order") + ".");
            Show(choice);
        }

        private static void Say(Crewman c, string key)
        {
            string result = ChatterSystem.TrySay(c, key, CrewChats.Situation(), 1.0, null, 0, force: true, loud: true);
            CrewDebugLog.Debug(Phase, key + " " + c.Name + ": " + result);
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => ConversationRules.Title(_navigator, "Navigator", "Policies");
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 520f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            if (_navigator == null)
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
            _instance == null ? "no dialog" : _instance._navigator == null ? "closed"
            : _instance.Question + " " + string.Join(" / ", _instance.Options.ToArray());

        internal static string HarnessAnswer(int choice)
        {
            if (IsOpen) _instance.Answer(choice);
            return State();
        }
    }
}
