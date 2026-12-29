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
    /// has the same choice as a checkbox. Ships in Reports and Report All, or the Nearest: what goes in a report
    /// (<see cref="LookoutSettings.LeaveShipsOut"/>, <see cref="LookoutSettings.NearestOnly"/>). After them, a row per kind of sighting other mods registered (docs/CrewApi.md,
    /// Lookout: sighting sources): ring the bell, call it out, or leave it be.
    /// </summary>
    internal sealed class LookoutPoliciesDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "Policies";

        // A yes-or-no of the lookout's own. The answers are the Captain's, as said aloud: on, then off.
        private sealed class Choice
        {
            internal string Name, Question, Ask, Set;
            internal string[] Answers;
            internal Func<LookoutSettings, bool> Get;
            internal Action<LookoutSettings, bool> Put;
        }

        private static readonly Choice[] Choices =
        {
            new Choice
            {
                Name = "Ship Bell", Question = "Shall I ring the bell when I sight another ship?",
                Answers = new[] { "Yes, ring for any new sail.", "No, the bell's for land." },
                Ask = "lookout.policy.bell.ask", Set = "lookout.policy.bell.set",
                Get = s => s.RingBellForShips, Put = (s, on) => s.RingBellForShips = on,
            },
            new Choice
            {
                Name = "Ships in Reports", Question = "When you ask what's in sight, shall I tell you of ships as well as land?",
                Answers = new[] { "Yes, ships too.", "No, only the land." },
                Ask = "lookout.policy.ships.ask", Set = "lookout.policy.ships.set",
                Get = s => !s.LeaveShipsOut, Put = (s, on) => s.LeaveShipsOut = !on,
            },
            new Choice
            {
                Name = "Nearest Only", Question = "Shall I tell you only of the nearest: one island, one ship?",
                Answers = new[] { "Yes, only the nearest of each.", "No, everything in sight." },
                Ask = "lookout.policy.nearest.ask", Set = "lookout.policy.nearest.set",
                Get = s => s.NearestOnly, Put = (s, on) => s.NearestOnly = on,
            },
        };

        // A row: one of the lookout's own choices, or a mod's kind of sighting.
        private sealed class Policy
        {
            internal Api.ISightingSource Source;
            internal Choice Own;
            internal string Name => Own != null ? Own.Name : Source.DisplayName;
        }

        private List<Policy> _policies = new List<Policy>();

        private static List<Policy> CurrentPolicies() =>
            Choices.Select(c => new Policy { Own = c }).Concat(Api.CrewLookout.Sources.Select(s => new Policy { Source = s })).ToList();

        private static LookoutPoliciesDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._lookout != null;

        private Crewman _lookout;
        private Policy _policy;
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

        private static KeyboardShortcut Key => CrewKeys.Secondary;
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
            CrewLookHint.Show(c, KeyName, "policies", () => Ask(c));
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
            _policies = CurrentPolicies();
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

        private static string PolicyName(Policy policy) => policy.Name;

        private string Question =>
            _policy == null ? "Which policy, " + CrewSpeech.Title + "?"
            : _policy.Own != null ? _policy.Own.Question
            : "What shall I do when I sight " + _policy.Name + "?";

        // For a mod's kind, in order: bell, call, ignore.
        private static readonly string[] SightAnswers = { "Ring the bell for them.", "Call them out, no bell.", "Leave them be." };
        private static readonly Api.SightingPolicy[] SightPolicies = { Api.SightingPolicy.Bell, Api.SightingPolicy.Call, Api.SightingPolicy.Ignore };

        private int Standing
        {
            get
            {
                var settings = VirtualCrewManager.Instance.Settings.Lookout;
                if (_policy?.Source == null)
                    return _policy?.Own != null && _policy.Own.Get(settings) ? 0 : 1;
                var source = _policy.Source;
                return Array.IndexOf(SightPolicies, settings.SightingPolicy(source.Kind, ModSightings.SafeImportance(source)));
            }
        }

        private string[] CurrentAnswers => _policy?.Own != null ? _policy.Own.Answers : SightAnswers;

        private List<string> Options
        {
            get
            {
                if (_policy == null)
                    return _policies.Select(PolicyName).ToList();
                int standing = Standing;
                return CurrentAnswers.Select((a, i) => a + (i == standing ? "  (current)" : "")).ToList();
            }
        }

        private void Answer(int choice)
        {
            if (_policy == null)
            {
                if (choice < 0 || choice >= _policies.Count) return;
                _policy = _policies[choice];
                // Start on the standing value.
                _choice = Math.Max(0, Standing);
                Changed();
                if (_policy.Own != null)
                    Say(_lookout, _policy.Own.Ask, CrewChats.Situation());
                else
                    Say(_lookout, "lookout.policy.sight.ask", CrewChats.Situation().Set("kind_name", _policy.Name));
                return;
            }

            if (choice < 0 || choice >= CurrentAnswers.Length) return;
            var by = _lookout;
            var policy = _policy;
            Close();
            if (policy.Own != null)
                SetOwn(by, policy.Own, choice == 0);
            else
                SetSightPolicy(by, policy, SightPolicies[choice]);
        }

        private void Back()
        {
            if (_policy == null)
            {
                Cancel();
                return;
            }
            _choice = Math.Max(0, _policies.IndexOf(_policy));
            _policy = null;
            Changed();
        }

        private static string SetOwn(Crewman lookout, Choice policy, bool on)
        {
            var settings = VirtualCrewManager.Instance.Settings.Lookout;
            bool was = policy.Get(settings);
            policy.Put(settings, on);
            CrewDebugLog.Info(Phase, lookout.Name + ": " + policy.Name + " " + (was ? "on" : "off") + " -> " + (on ? "on" : "off") + ".");
            return Say(lookout, policy.Set, CrewChats.Situation()
                .Set("ship_bell", on ? "yes" : "no") // the bell's lines, players' own among them, know it by this
                .Set("wanted", on ? "yes" : "no")
                .Set("changed", on == was ? "no" : "yes"));
        }

        private static string SetSightPolicy(Crewman lookout, Policy row, Api.SightingPolicy policy)
        {
            var settings = VirtualCrewManager.Instance.Settings.Lookout;
            var source = row.Source;
            var was = settings.SightingPolicy(source.Kind, ModSightings.SafeImportance(source));
            settings.SetSightingPolicy(source.Kind, policy);
            CrewDebugLog.Info(Phase, lookout.Name + ": " + source.Kind + " " + was + " -> " + policy + ".");
            return Say(lookout, "lookout.policy.sight.set", CrewChats.Situation()
                .Set("kind_name", row.Name)
                .Set("sight_policy", policy.ToString().ToLowerInvariant())
                .Set("changed", policy == was ? "no" : "yes"));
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
            (_instance._policy == null ? "policy" : PolicyName(_instance._policy)) + " (choice " + _instance._choice + "): "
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
