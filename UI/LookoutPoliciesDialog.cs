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
    /// The Lookout's standing policies, set in person (as <see cref="FirstOfficerPoliciesDialog"/> for the First Officer,
    /// on the same key). Looking at a lookout, on watch or off, offers the key ("policies"). Ship Bell: whether they ring
    /// the bell, and wake the Captain, for a new ship (<see cref="LookoutSettings.RingBellForShips"/>); the Lookout window
    /// has the same choice as a checkbox.
    /// </summary>
    internal sealed class LookoutPoliciesDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "Policies";

        private enum Policy { ShipBell }

        private static readonly Policy[] Policies = { Policy.ShipBell };

        private static LookoutPoliciesDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._lookout != null;

        private Crewman _lookout;
        private Policy? _policy;
        private int _choice;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;
        private List<KitButton> _buttons;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "LookoutPoliciesDialog", this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        private static KeyboardShortcut Key => Plugin.FirstOfficerPoliciesKey != null ? Plugin.FirstOfficerPoliciesKey.Value : new KeyboardShortcut(KeyCode.L);
        private static string KeyName => Key.MainKey == KeyCode.None ? "?" : Key.MainKey.ToString();

        // ------------------------------------------------------------------ look and key

        private void Update()
        {
            if (_lookout == null)
            {
                TickLook();
                return;
            }
            if (ConversationRules.MustEnd || !VirtualCrewManager.Instance.Crew.Contains(_lookout))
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
            if (c == null || c.Role != ShipRole.Lookout || (c.CurrentTask?.IsRest ?? false))
                return;
            CrewLookHint.Show(c, KeyName, "policies");
            if (Key.MainKey != KeyCode.None && Key.IsDown())
                Ask(c);
        }

        // ------------------------------------------------------------------ open and close

        /// <summary>The Captain asks <paramref name="lookout"/> about policies. Returns what happened, for logs and the harness.</summary>
        internal static string AskFor(Crewman lookout) => _instance == null ? "no dialog" : _instance.Ask(lookout);

        private string Ask(Crewman lookout)
        {
            if (lookout == null || _lookout != null || !ConversationRules.CanBegin)
                return "busy";
            _lookout = lookout;
            _policy = null;
            _choice = 0;
            _controls.Take();
            Changed();
            Say(lookout, "lookout.policy.ask", CrewChats.Situation());
            CrewDebugLog.Debug(Phase, "Asking " + lookout.Name + " about policies.");
            return "asking policy";
        }

        private void Close()
        {
            _controls.GiveBack();
            _lookout = null;
            _policy = null;
            _buttons = null;
            if (_window) _window.Hide();
        }

        private void Cancel()
        {
            var lookout = _lookout;
            Close();
            if (lookout != null)
                Say(lookout, "lookout.policy.cancel", CrewChats.Situation());
        }

        private void Changed()
        {
            _shape++;
            if (_window) _window.Show();
        }

        // ------------------------------------------------------------------ asking

        private static string PolicyName(Policy policy) => "Ship Bell";

        private string Question =>
            _policy == null ? "Which policy, Captain?"
            : "Shall I ring the bell when I sight another ship?";

        // The Captain's answers, as said aloud, in order: yes, no.
        private static readonly string[] Answers = { "Yes, ring for any new sail.", "No, the bell's for land." };

        private static int Standing => VirtualCrewManager.Instance.Settings.Lookout.RingBellForShips ? 0 : 1;

        private List<string> Options
        {
            get
            {
                if (_policy == null)
                    return Policies.Select(PolicyName).ToList();
                return Answers.Select((a, i) => a + (i == Standing ? "  (current)" : "")).ToList();
            }
        }

        private void Answer(int choice)
        {
            if (_policy == null)
            {
                if (choice < 0 || choice >= Policies.Length) return;
                _policy = Policies[choice];
                // Start on the standing value.
                _choice = Standing;
                Changed();
                Say(_lookout, "lookout.policy.bell.ask", CrewChats.Situation());
                return;
            }

            if (choice < 0 || choice >= Answers.Length) return;
            var by = _lookout;
            Close();
            SetShipBell(by, choice == 0);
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

        private static string SetShipBell(Crewman lookout, bool ring)
        {
            var settings = VirtualCrewManager.Instance.Settings.Lookout;
            bool was = settings.RingBellForShips;
            settings.RingBellForShips = ring;
            CrewDebugLog.Info(Phase, lookout.Name + ": Ship Bell " + (was ? "on" : "off") + " -> " + (ring ? "on" : "off") + ".");
            return Say(lookout, "lookout.policy.bell.set", CrewChats.Situation()
                .Set("ship_bell", ring ? "yes" : "no")
                .Set("changed", ring == was ? "no" : "yes"));
        }

        private static string Say(Crewman c, string key, LineContext ctx)
        {
            if (c == null) return "nobody";
            string result = ChatterSystem.TrySay(c, key, ctx, 1.0, null, 0, force: true, loud: true);
            CrewDebugLog.Debug(Phase, key + " " + c.Name + ": " + result);
            return result;
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => ConversationRules.Title(_lookout, "Lookout", "Policies");
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 520f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            if (_lookout == null)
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
            _instance._lookout == null ? "closed" :
            (_instance._policy == null ? "policy" : PolicyName(_instance._policy.Value)) + " (choice " + _instance._choice + "): "
                + string.Join(", ", _instance.Options.ToArray());

        internal static string HarnessAsk() => AskFor(VirtualCrewManager.Instance?.FreshestCrewman(ShipRole.Lookout));

        internal static string HarnessAnswer(int choice)
        {
            if (_instance == null || _instance._lookout == null) return State();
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
