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
    /// The Pilot's standing policies, set in person (as <see cref="FirstOfficerPoliciesDialog"/> for the First Officer,
    /// on the same key). Looking at a pilot offers the key ("policies"). Wind Response: how close to the wind
    /// she is sailed, 1 to 8 points (<see cref="PilotSettings.WindResponsePoints"/>), by the First Officer too: beating for a
    /// destination, docking, putting to sea. A heading held on the autopilot is kept as far off when the wind comes round onto
    /// it, or held whatever the wind does (0). It only defends a heading that stood clear of the limit; the Captain may still
    /// order her up into the wind.
    /// </summary>
    internal sealed class PilotPoliciesDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "Policies";

        private enum Policy { WindResponse }

        private static readonly Policy[] Policies = { Policy.WindResponse };

        private static PilotPoliciesDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._pilot != null;

        private Crewman _pilot;
        private Policy? _policy;
        private int _choice;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;
        private List<KitButton> _buttons;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "PilotPoliciesDialog", this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        private static KeyboardShortcut Key => CrewKeys.Secondary;
        private static string KeyName => Key.MainKey == KeyCode.None ? "?" : Key.MainKey.ToString();

        // ------------------------------------------------------------------ look and key

        private void Update()
        {
            if (_pilot == null)
            {
                TickLook();
                return;
            }
            if (ConversationRules.MustEnd || !VirtualCrewManager.Instance.Crew.Contains(_pilot))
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
            if (c == null || c.Role != ShipRole.Pilot || (c.CurrentTask?.IsRest ?? false))
                return;
            CrewLookHint.Show(c, KeyName, "policies", () => Ask(c));
            if (Key.MainKey != KeyCode.None && Key.IsDown())
                Ask(c);
        }

        // ------------------------------------------------------------------ open and close

        /// <summary>The Captain asks <paramref name="pilot"/> about policies. Returns what happened, for logs and the harness.</summary>
        internal static string AskFor(Crewman pilot) => _instance == null ? "no dialog" : _instance.Ask(pilot);

        private string Ask(Crewman pilot)
        {
            if (pilot == null || _pilot != null || !ConversationRules.CanBegin)
                return "busy";
            _pilot = pilot;
            _policy = null;
            _choice = 0;
            _controls.Take();
            Changed();
            Say(pilot, "pilot.policy.ask", CrewChats.Situation());
            CrewDebugLog.Debug(Phase, "Asking " + pilot.Name + " about policies.");
            return "asking policy";
        }

        private void Close()
        {
            _controls.GiveBack();
            _pilot = null;
            _policy = null;
            _buttons = null;
            if (_window) _window.Hide();
        }

        private void Cancel()
        {
            var pilot = _pilot;
            Close();
            if (pilot != null)
                Say(pilot, "pilot.policy.cancel", CrewChats.Situation());
        }

        private void Changed()
        {
            _shape++;
            if (_window) _window.Show();
        }

        // ------------------------------------------------------------------ asking

        private static string PolicyName(Policy policy) => "Wind Response";

        private string Question =>
            _policy == null ? "Which policy, " + CrewSpeech.Title + "?"
            : "How close to the wind should I sail her?";

        private static string Points(int points) => points + (points == 1 ? " point" : " points");

        // The Captain's answer for a Wind Response, as said aloud.
        private static string WindAnswer(int points) =>
            points <= PilotSettings.WindResponseIgnore ? "Hold the headings I give you, whatever the wind. (" + Points(PilotSettings.DefaultClosestWindPoints) + " when you pick the course.)"
            : "Stay " + Points(points) + " off the wind.";

        /// <summary>The policy's value for logs and the window: "ignore the wind" or "3 points".</summary>
        internal static string WindResponseName(int points) =>
            points <= PilotSettings.WindResponseIgnore ? "ignore the wind" : Points(points);

        private List<string> Options
        {
            get
            {
                if (_policy == null)
                    return Policies.Select(PolicyName).ToList();
                int current = VirtualCrewManager.Instance.PilotWindResponsePoints;
                var options = new List<string>();
                for (int p = PilotSettings.WindResponseIgnore; p <= PilotSettings.MaxWindResponsePoints; p++)
                    options.Add(WindAnswer(p) + (p == current ? "  (current)" : ""));
                return options;
            }
        }

        private void Answer(int choice)
        {
            if (_policy == null)
            {
                if (choice < 0 || choice >= Policies.Length) return;
                _policy = Policies[choice];
                // Start on the standing value.
                _choice = VirtualCrewManager.Instance.PilotWindResponsePoints - PilotSettings.WindResponseIgnore;
                Changed();
                Say(_pilot, "pilot.policy.wind.ask", CrewChats.Situation());
                return;
            }

            int points = PilotSettings.WindResponseIgnore + choice;
            if (points < PilotSettings.WindResponseIgnore || points > PilotSettings.MaxWindResponsePoints) return;
            var by = _pilot;
            Close();
            SetWindResponse(by, points);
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

        private static string SetWindResponse(Crewman pilot, int points)
        {
            var mgr = VirtualCrewManager.Instance;
            int was = mgr.PilotWindResponsePoints;
            mgr.SetPilotWindResponsePoints(points);
            CrewDebugLog.Info(Phase, pilot.Name + ": Wind Response " + WindResponseName(was) + " -> " + WindResponseName(points)
                + (points > 0 ? " (" + (points * FirstOfficerSettings.DegreesPerPoint).ToString("0.##") + " degrees)" : "") + ".");

            var ctx = CrewChats.Situation()
                .Set("points", Points(points))
                .Set("closeness", points <= 0 ? "off" : points <= 2 ? "tight" : points <= 4 ? "close" : "free")
                .Set("changed", points == was ? "no" : "yes");
            return Say(pilot, "pilot.policy.wind.set", ctx);
        }

        private static string Say(Crewman c, string key, LineContext ctx)
        {
            if (c == null) return "nobody";
            string result = ChatterSystem.TrySay(c, key, ctx, 1.0, null, 0, force: true, loud: true);
            CrewDebugLog.Debug(Phase, key + " " + c.Name + ": " + result);
            return result;
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => ConversationRules.Title(_pilot, "Pilot", "Policies");
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 520f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            if (_pilot == null)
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
            _instance._pilot == null ? "closed" :
            (_instance._policy == null ? "policy" : PolicyName(_instance._policy.Value)) + " (choice " + _instance._choice + "): "
                + string.Join(", ", _instance.Options.ToArray());

        internal static string HarnessAsk() => AskFor(VirtualCrewManager.Instance?.FreshestCrewman(ShipRole.Pilot));

        internal static string HarnessAnswer(int choice)
        {
            if (_instance == null || _instance._pilot == null) return State();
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
