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
    /// The First Officer's standing policies, set in person (the conversation of <see cref="FirstOfficerDestinationDialog"/>).
    /// Looking at a First Officer offers the key ("policies"). The First Officer asks which policy, then puts that
    /// policy's question: Destination Navigation, how close to the wind (in compass points) the pilot steers when a
    /// destination lies upwind (<see cref="FirstOfficerSettings.DestinationWindPoints"/>); and Changing Tack, whether
    /// the pilot tacks through the wind or wears round the long way (<see cref="FirstOfficerSettings.DestinationWear"/>);
    /// and Automatic Trim, what the First Officer weighs when trimming: all the wind, or keeping her heel under a limit
    /// (<see cref="FirstOfficerSettings.MaxHeelDegrees"/>; 0 is the max-forward trim of old); and Formation, how the
    /// Captain's other ships keep company when they follow (<see cref="FlotillaSettings.Formation"/>, docs/Formations.md); and
    /// Flagship Stance, a list of its own: Followers, whether auto-trim eases her sail so stragglers catch up
    /// (<see cref="FlotillaSettings.KeepTogether"/>, docs/Flotilla.md).
    /// </summary>
    internal sealed class FirstOfficerPoliciesDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "Policies";

        private enum Policy { DestinationNavigation, ChangingTack, AutomaticTrim, Formation, FlagshipStance, Followers }

        private static readonly Policy[] Policies = { Policy.DestinationNavigation, Policy.ChangingTack, Policy.AutomaticTrim, Policy.Formation, Policy.FlagshipStance };

        /// <summary>The policies under Flagship Stance.</summary>
        private static readonly Policy[] Stances = { Policy.Followers };

        private static string FollowersAnswer(bool keep) => keep ? "Yes, keep us together." : "No, leave stragglers behind.";

        private static string FormationAnswer(FlotillaFormation formation) =>
            formation == FlotillaFormation.Wedge ? "In a wedge astern of us." : "In line astern, in our wake.";

        /// <summary>Automatic Trim answers: no heel limit, then 5° steps up to the most allowed.</summary>
        private static int HeelChoices => (int)(FirstOfficerSettings.MaxMaxHeel / FirstOfficerSettings.MaxHeelStep) + 1;

        private static float HeelOfChoice(int choice) => choice * FirstOfficerSettings.MaxHeelStep;

        private static string HeelName(float degrees) => degrees <= 0f ? "No limit" : degrees.ToString("0") + "°";

        private static readonly string[] Numbers = { "zero", "five", "ten", "fifteen", "twenty", "twenty-five", "thirty" };

        // The Captain's answer for a heel limit, as said aloud.
        private static string TrimAnswer(float degrees)
        {
            if (degrees <= 0f) return "Ignore heeling - catch all the wind you can!";
            int n = Mathf.RoundToInt(degrees);
            string words = n % 5 == 0 && n / 5 < Numbers.Length ? Numbers[n / 5] : n.ToString();
            return "Try to keep heeling under " + words + " degrees.";
        }

        private static FirstOfficerPoliciesDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._officer != null;

        private Crewman _officer;
        private Policy? _policy;
        private int _choice;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;
        private List<KitButton> _buttons;
        private string _hint;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "FirstOfficerPoliciesDialog", this);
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
            _hint = null;
            if (_officer == null)
            {
                TickLook();
                return;
            }
            if (ConversationRules.MustEnd || !VirtualCrewManager.Instance.Crew.Contains(_officer))
            {
                Close();
                return;
            }
            if (ConversationRules.Leaving)
            {
                Cancel();
                return;
            }
            TickAsking();
        }

        private void TickLook()
        {
            var mgr = VirtualCrewManager.Instance;
            if (!ConversationRules.CanOffer(mgr))
                return;
            var c = CrewChats.LookedAt(mgr);
            if (c == null || c.Role != ShipRole.ChiefOfficer || (c.CurrentTask?.IsRest ?? false))
                return;
            _hint = KeyName + " policies";
            CrewLookHint.Show(c, KeyName, "policies");
            if (Key.MainKey != KeyCode.None && Key.IsDown())
                Ask(c);
        }

        // ------------------------------------------------------------------ open and close

        /// <summary>The Captain asks <paramref name="officer"/> about policies. Returns what happened, for logs and the harness.</summary>
        internal static string AskFor(Crewman officer) => _instance == null ? "no dialog" : _instance.Ask(officer);

        private string Ask(Crewman officer)
        {
            if (officer == null || _officer != null || !ConversationRules.CanBegin)
                return "busy";
            _officer = officer;
            _policy = null;
            _choice = 0;
            _controls.Take();
            Changed();
            Say(officer, "fo.policy.ask", CrewChats.Situation());
            CrewDebugLog.Debug(Phase, "Asking " + officer.Name + " about policies.");
            return "asking policy";
        }

        private void Close()
        {
            _controls.GiveBack();
            _officer = null;
            _policy = null;
            _buttons = null;
            if (_window) _window.Hide();
        }

        private void Cancel()
        {
            var officer = _officer;
            Close();
            if (officer != null) Say(officer, "fo.policy.cancel", CrewChats.Situation());
        }

        private void Changed()
        {
            _shape++;
            if (_window) _window.Show();
        }

        // ------------------------------------------------------------------ asking

        private static string PolicyName(Policy policy) =>
            policy == Policy.DestinationNavigation ? "Destination Navigation"
            : policy == Policy.ChangingTack ? "Changing Tack"
            : policy == Policy.AutomaticTrim ? "Automatic Trim"
            : policy == Policy.Formation ? "Formation"
            : policy == Policy.FlagshipStance ? "Flagship Stance"
            : policy == Policy.Followers ? "Followers"
            : policy.ToString();

        private static string TackName(bool wear) => wear ? "Wear (turn the long way round)" : "Tack (turn through the wind)";

        private static string Points(int points) => points + (points == 1 ? " point" : " points");

        private string Question =>
            _policy == null ? "Which policy, Captain?"
            : _policy == Policy.ChangingTack ? "When we change tack for a destination, how should we come round?"
            : _policy == Policy.AutomaticTrim ? "When I'm adjusting the sails, what should we consider?"
            : _policy == Policy.Formation ? "When the others follow us, how should they keep company?"
            : _policy == Policy.FlagshipStance ? "Our stance as flagship, Captain? Which part?"
            : _policy == Policy.Followers ? "Should I moderate our speed to keep the Flotilla together when trimming the sails?"
            : "How close should we approach the wind?";

        private List<string> Options
        {
            get
            {
                if (_policy == null)
                    return Policies.Select(PolicyName).ToList();
                if (_policy == Policy.ChangingTack)
                {
                    bool wear = VirtualCrewManager.Instance.FirstOfficerDestinationWear;
                    return new List<string>
                    {
                        TackName(false) + (!wear ? "  (current)" : ""),
                        TackName(true) + (wear ? "  (current)" : ""),
                    };
                }
                if (_policy == Policy.FlagshipStance)
                    return Stances.Select(PolicyName).ToList();
                if (_policy == Policy.Followers)
                {
                    bool keep = FlotillaService.KeepTogether;
                    return new List<string>
                    {
                        FollowersAnswer(false) + (!keep ? "  (current)" : ""),
                        FollowersAnswer(true) + (keep ? "  (current)" : ""),
                    };
                }
                if (_policy == Policy.Formation)
                {
                    var now = FlotillaService.Formation;
                    return FormationRules.All.Select(f => FormationAnswer(f) + (f == now ? "  (current)" : "")).ToList();
                }
                if (_policy == Policy.AutomaticTrim)
                {
                    float heel = VirtualCrewManager.Instance.FirstOfficerMaxHeelDegrees;
                    var heels = new List<string>();
                    for (int i = 0; i < HeelChoices; i++)
                        heels.Add(TrimAnswer(HeelOfChoice(i)) + (Mathf.Approximately(HeelOfChoice(i), heel) ? "  (current)" : ""));
                    return heels;
                }
                int current = VirtualCrewManager.Instance.FirstOfficerDestinationWindPoints;
                var options = new List<string>();
                for (int p = FirstOfficerSettings.MinDestinationWindPoints; p <= FirstOfficerSettings.MaxDestinationWindPoints; p++)
                    options.Add(Points(p) + (p == current ? "  (current)" : ""));
                return options;
            }
        }

        private void TickAsking()
        {
            int n = Options.Count;
            if (n == 0)
                return;
            _choice = ConversationRules.Moved(_choice, n);
            if (ConversationRules.Answering())
                Answer(_choice);
            else if (ConversationRules.GoingBack())
                Back();
        }

        private void Answer(int choice)
        {
            if (_policy == null)
            {
                if (choice < 0 || choice >= Policies.Length) return;
                _policy = Policies[choice];
                var mgr = VirtualCrewManager.Instance;
                // Start on the standing value.
                if (_policy == Policy.ChangingTack)
                {
                    _choice = mgr.FirstOfficerDestinationWear ? 1 : 0;
                    Changed();
                    Say(_officer, "fo.policy.tack.ask", CrewChats.Situation());
                    return;
                }
                if (_policy == Policy.FlagshipStance)
                {
                    _choice = 0;
                    Changed();
                    Say(_officer, "fo.policy.stance.ask", CrewChats.Situation());
                    return;
                }
                if (_policy == Policy.Formation)
                {
                    _choice = Array.IndexOf(FormationRules.All, FlotillaService.Formation);
                    Changed();
                    Say(_officer, "fo.policy.formation.ask", CrewChats.Situation());
                    return;
                }
                if (_policy == Policy.AutomaticTrim)
                {
                    _choice = Mathf.RoundToInt(mgr.FirstOfficerMaxHeelDegrees / FirstOfficerSettings.MaxHeelStep);
                    Changed();
                    Say(_officer, "fo.policy.heel.ask", CrewChats.Situation());
                    return;
                }
                _choice = mgr.FirstOfficerDestinationWindPoints - FirstOfficerSettings.MinDestinationWindPoints;
                Changed();
                Say(_officer, "fo.policy.wind.ask", CrewChats.Situation());
                return;
            }

            if (_policy == Policy.FlagshipStance)
            {
                if (choice < 0 || choice >= Stances.Length) return;
                _policy = Stances[choice];
                _choice = FlotillaService.KeepTogether ? 1 : 0;
                Changed();
                Say(_officer, "fo.policy.followers.ask", CrewChats.Situation());
                return;
            }

            if (_policy == Policy.Followers)
            {
                if (choice < 0 || choice > 1) return;
                var by = _officer;
                Close();
                SetKeepTogether(by, choice == 1);
                return;
            }

            if (_policy == Policy.ChangingTack)
            {
                if (choice < 0 || choice > 1) return;
                var by = _officer;
                Close();
                SetWear(by, choice == 1);
                return;
            }

            if (_policy == Policy.Formation)
            {
                if (choice < 0 || choice >= FormationRules.All.Length) return;
                var by = _officer;
                Close();
                SetFormation(by, FormationRules.All[choice]);
                return;
            }

            if (_policy == Policy.AutomaticTrim)
            {
                if (choice < 0 || choice >= HeelChoices) return;
                var by = _officer;
                Close();
                SetMaxHeel(by, HeelOfChoice(choice));
                return;
            }

            int points = FirstOfficerSettings.MinDestinationWindPoints + choice;
            if (points > FirstOfficerSettings.MaxDestinationWindPoints) return;
            var officer = _officer;
            Close();
            SetWindPoints(officer, points);
        }

        private void Back()
        {
            if (_policy == null)
            {
                Cancel();
                return;
            }
            if (Array.IndexOf(Stances, _policy.Value) >= 0)
            {
                _choice = Array.IndexOf(Stances, _policy.Value);
                _policy = Policy.FlagshipStance;
                Changed();
                return;
            }
            _choice = Math.Max(0, Array.IndexOf(Policies, _policy.Value));
            _policy = null;
            Changed();
        }

        private static string SetWindPoints(Crewman officer, int points)
        {
            var mgr = VirtualCrewManager.Instance;
            int was = mgr.FirstOfficerDestinationWindPoints;
            mgr.SetFirstOfficerDestinationWindPoints(points);
            CrewDebugLog.Info(Phase, officer.Name + ": Destination Navigation, closest to the wind " + Points(was) + " -> " + Points(points)
                + " (" + (points * FirstOfficerSettings.DegreesPerPoint).ToString("0.##") + " degrees).");

            var ctx = CrewChats.Situation()
                .Set("points", Points(points))
                .Set("closeness", points <= 2 ? "tight" : points <= 4 ? "close" : "free")
                .Set("changed", points == was ? "no" : "yes");
            return Say(officer, "fo.policy.wind.set", ctx);
        }

        private static string SetWear(Crewman officer, bool wear)
        {
            var mgr = VirtualCrewManager.Instance;
            bool was = mgr.FirstOfficerDestinationWear;
            mgr.SetFirstOfficerDestinationWear(wear);
            CrewDebugLog.Info(Phase, officer.Name + ": Changing Tack, " + (was ? "wear" : "tack") + " -> " + (wear ? "wear" : "tack") + ".");

            var ctx = CrewChats.Situation()
                .Set("how", wear ? "wear" : "tack")
                .Set("changed", wear == was ? "no" : "yes");
            return Say(officer, "fo.policy.tack.set", ctx);
        }

        private static string SetFormation(Crewman officer, FlotillaFormation formation)
        {
            var was = FlotillaService.Formation;
            CrewCommands.SetFlotillaFormation(CommandSource.Crew("first officer"), formation);
            CrewDebugLog.Info(Phase, officer.Name + ": Formation, " + FormationRules.Name(was) + " -> " + FormationRules.Name(formation) + ".");
            var ctx = CrewChats.Situation()
                .Set("formation", formation == FlotillaFormation.Wedge ? "wedge" : "line")
                .Set("changed", formation == was ? "no" : "yes");
            return Say(officer, "fo.policy.formation.set", ctx);
        }

        private static string SetKeepTogether(Crewman officer, bool keep)
        {
            bool was = FlotillaService.KeepTogether;
            CrewCommands.SetFlotillaKeepTogether(CommandSource.Crew("first officer"), keep);
            CrewDebugLog.Info(Phase, officer.Name + ": Followers, " + (was ? "keep together" : "leave stragglers") + " -> " + (keep ? "keep together" : "leave stragglers") + ".");
            var ctx = CrewChats.Situation()
                .Set("keep", keep ? "yes" : "no")
                .Set("changed", keep == was ? "no" : "yes");
            return Say(officer, "fo.policy.followers.set", ctx);
        }

        private static string SetMaxHeel(Crewman officer, float degrees)
        {
            var mgr = VirtualCrewManager.Instance;
            float was = mgr.FirstOfficerMaxHeelDegrees;
            mgr.SetFirstOfficerMaxHeelDegrees(degrees);
            float now = mgr.FirstOfficerMaxHeelDegrees;
            CrewDebugLog.Info(Phase, officer.Name + ": Automatic Trim, heel limit " + HeelName(was) + " -> " + HeelName(now) + ".");

            var ctx = CrewChats.Situation()
                .Set("degrees", HeelName(now))
                .Set("heel", now <= 0f ? "off" : now <= 10f ? "gentle" : now <= 20f ? "moderate" : "hard")
                .Set("changed", Mathf.Approximately(now, was) ? "no" : "yes");
            return Say(officer, "fo.policy.heel.set", ctx);
        }

        private static string Say(Crewman c, string key, LineContext ctx)
        {
            if (c == null) return "nobody";
            string result = ChatterSystem.TrySay(c, key, ctx, 1.0, null, 0, force: true, loud: true);
            CrewDebugLog.Debug(Phase, key + " " + c.Name + ": " + result);
            return result;
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => ConversationRules.Title(_officer, "First Officer", "Policies");
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 520f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            if (_officer == null)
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

        /// <summary>Harness: where the dialog is ("closed", "policy (choice 0): Destination Navigation", "wind ...").</summary>
        internal static string State() =>
            _instance == null ? "no dialog" :
            _instance._officer == null ? "closed" + (_instance._hint != null ? " (hint: " + _instance._hint + ")" : "") :
            (_instance._policy == null ? "policy" : _instance._policy == Policy.ChangingTack ? "tack" : _instance._policy == Policy.AutomaticTrim ? "heel"
                : _instance._policy == Policy.Formation ? "formation" : _instance._policy == Policy.FlagshipStance ? "stance"
                : _instance._policy == Policy.Followers ? "followers" : "wind") + " (choice " + _instance._choice + "): "
                + string.Join(", ", _instance.Options.ToArray());

        internal static string HarnessAsk() => AskFor(VirtualCrewManager.Instance?.FirstOfficer);

        internal static string HarnessAnswer(int choice)
        {
            if (_instance == null || _instance._officer == null) return State();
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
