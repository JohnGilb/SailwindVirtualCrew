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
    /// (<see cref="SupercargoSettings.LoadDirection"/>). It orders the spots for cargo loaded from then on.
    /// </summary>
    internal sealed class SupercargoPoliciesDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "Policies";

        private enum Policy { LoadDirection }

        private static readonly Policy[] Policies = { Policy.LoadDirection };

        private static readonly CargoLoadDirection[] Directions = { CargoLoadDirection.ForeToAft, CargoLoadDirection.AftToFore };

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

        private static KeyboardShortcut Key => Plugin.FirstOfficerPoliciesKey != null ? Plugin.FirstOfficerPoliciesKey.Value : new KeyboardShortcut(KeyCode.L);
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
            if (ConversationRules.MustEnd || !VirtualCrewManager.Instance.Crew.Contains(_supercargo))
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
            CrewLookHint.Show(c, KeyName, "policies");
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

        private static string PolicyName(Policy policy) => "Cargo Load Direction";

        private string Question =>
            _policy == null ? "Which policy, Captain?"
            : "Which end of the hold shall we stow from first?";

        private static string DirectionAnswer(CargoLoadDirection direction) =>
            direction == CargoLoadDirection.ForeToAft
                ? "Fore to aft - start at the bow and work back."
                : "Aft to fore - start at the stern and work forward.";

        internal static string DirectionName(CargoLoadDirection direction) =>
            direction == CargoLoadDirection.ForeToAft ? "fore to aft" : "aft to fore";

        private List<string> Options
        {
            get
            {
                if (_policy == null)
                    return Policies.Select(PolicyName).ToList();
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
                _choice = Math.Max(0, Array.IndexOf(Directions, Settings.LoadDirection));
                Changed();
                Say(_supercargo, "supercargo.policy.load.ask", CrewChats.Situation());
                return;
            }

            if (choice < 0 || choice >= Directions.Length) return;
            var by = _supercargo;
            Close();
            SetLoadDirection(by, Directions[choice]);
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
