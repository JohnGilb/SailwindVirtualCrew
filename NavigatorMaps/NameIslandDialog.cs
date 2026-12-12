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
    /// Naming uncharted land. While an island the Captain has set foot on has no name yet (Terra Incognita's islands go
    /// by their type, "Atoll", until named), looking at a navigator offers the Name Island key (U). The navigator asks
    /// which island when there are several, then what to record; the answer, prefilled with what it goes by now, may
    /// be anything the Captain types. From then on the charts, the lookout and the crew's lines use it.
    /// </summary>
    internal sealed class NameIslandDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "NameIsland";
        private const string InputContext = "NameIslandDialog";

        private enum Stage { Closed, Island, Name }

        private static NameIslandDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._stage != Stage.Closed;

        private Stage _stage;
        private Crewman _navigator;
        private List<IslandHorizon> _islands = new List<IslandHorizon>();
        private IslandHorizon _island;
        private string _typed = "";
        private int _choice;
        private bool _focusField;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;
        private List<KitButton> _buttons;
        private KitField _field;
        private string _hint;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, InputContext, this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        private static KeyboardShortcut Key => Plugin.NameIslandKey != null ? Plugin.NameIslandKey.Value : new KeyboardShortcut(KeyCode.U);
        private static string KeyName => Key.MainKey == KeyCode.None ? "?" : Key.MainKey.ToString();

        // ------------------------------------------------------------------ look and key

        private void Update()
        {
            _hint = null;
            if (_stage == Stage.Closed)
            {
                TickLook();
                return;
            }
            if (ConversationRules.MustEnd || _navigator == null || !VirtualCrewManager.Instance.Crew.Contains(_navigator))
            {
                Close();
                return;
            }
            if (ConversationRules.Leaving)
            {
                Cancel();
                return;
            }
            if (_stage == Stage.Island)
                TickChoosing();
            else
                TickNaming();
        }

        private void TickLook()
        {
            var mgr = VirtualCrewManager.Instance;
            if (!ConversationRules.CanOffer(mgr))
                return;
            var c = CrewChats.LookedAt(mgr);
            if (c == null || c.Role != ShipRole.Navigator || (c.CurrentTask?.IsRest ?? false))
                return;
            if (IslandNaming.AwaitingNames().Count == 0)
                return;
            _hint = KeyName + " name island";
            CrewLookHint.Show(c, KeyName, "name island");
            if (Key.MainKey != KeyCode.None && Key.IsDown())
                Open(c);
        }

        // ------------------------------------------------------------------ open and close

        internal static string OpenFor(Crewman navigator) => _instance == null ? "no dialog" : _instance.Open(navigator);

        private string Open(Crewman navigator)
        {
            if (navigator == null || _stage != Stage.Closed || !ConversationRules.CanBegin)
                return "busy";
            _islands = Nearest(IslandNaming.AwaitingNames());
            if (_islands.Count == 0)
                return "nothing to name";
            _navigator = navigator;
            _controls.Take();
            TextInputHotkeySuppressor.SetActive(InputContext, true);
            if (_islands.Count == 1)
                AskName(_islands[0]);
            else
            {
                _stage = Stage.Island;
                _choice = 0;
                Changed();
                Say("nav.name.ask.island", Ctx(null));
            }
            CrewDebugLog.Debug(Phase, "Naming with " + navigator.Name + ": " + _islands.Count + " island(s) await a name.");
            return _stage == Stage.Island ? "asking island" : "asking name";
        }

        private void AskName(IslandHorizon island)
        {
            _island = island;
            _typed = IslandNaming.DisplayName(island);
            _stage = Stage.Name;
            _focusField = true;
            Changed();
            Say("nav.name.ask", Ctx(island));
        }

        private void Record()
        {
            var island = _island;
            if (island == null)
                return;
            if (!VirtualCrewManager.Instance.GiveIslandName(island, _typed))
            {
                // Nothing usable typed: the field goes back to what it goes by now.
                _typed = IslandNaming.DisplayName(island);
                if (_field != null) _field.Input.text = _typed;
                _focusField = true;
                return;
            }
            string name = IslandNaming.DisplayName(island);
            CrewDebugLog.Info(Phase, "The Captain named " + LookoutVisibility.GetIslandKey(island) + " \"" + name + "\".");
            Say("nav.name.done", Ctx(island));
            Close();
        }

        private void Cancel()
        {
            Say("nav.name.cancel", Ctx(_island));
            Close();
        }

        private void Close()
        {
            _controls.GiveBack();
            TextInputHotkeySuppressor.SetActive(InputContext, false);
            TextInputHotkeySuppressor.SetTyping(InputContext, false);
            _stage = Stage.Closed;
            _navigator = null;
            _island = null;
            _islands = new List<IslandHorizon>();
            _buttons = null;
            _field = null;
            if (_window) _window.Hide();
        }

        /// <summary>The conversation moved on: the window shows the new question.</summary>
        private void Changed()
        {
            _shape++;
            if (_window) _window.Show();
        }

        /// <summary>Back a step: from the name to the islands when there are several, else out.</summary>
        private void Back()
        {
            if (_stage == Stage.Name && _islands.Count > 1)
            {
                _stage = Stage.Island;
                _choice = Math.Max(0, _islands.IndexOf(_island));
                _island = null;
                Changed();
                return;
            }
            Cancel();
        }

        // ------------------------------------------------------------------ islands

        // Nearest the Captain first: most likely the one just landed on.
        private static List<IslandHorizon> Nearest(List<IslandHorizon> islands)
        {
            var cam = Camera.main;
            if (!cam)
                return islands;
            Vector3 at = cam.transform.position;
            return islands.OrderBy(i => (i.GetPosition() - at).sqrMagnitude).ToList();
        }

        /// <summary>"Atoll, to the north-northwest", or "Atoll, here" when the Captain stands on it.</summary>
        private static string Describe(IslandHorizon island)
        {
            string name = IslandNaming.DisplayName(island);
            if (IslandLandings.IslandUnderfoot() == island)
                return name + ", here";
            var cam = Camera.main;
            if (!cam)
                return name;
            Vector3 to = island.GetPosition() - cam.transform.position;
            to.y = 0f;
            return to.sqrMagnitude < 1f ? name : name + ", to the " + CompassWords.Point16(ShipWatch.Bearing(to));
        }

        private LineContext Ctx(IslandHorizon island)
        {
            var ctx = CrewChats.Situation();
            if (island != null)
            {
                ctx.Set("island", IslandNaming.DisplayName(island));
                string type = IslandNames.TerraIncognitaType(island.gameObject.name);
                if (type != null) ctx.Set("type", type);
            }
            return ctx;
        }

        private void Say(string key, LineContext ctx)
        {
            if (_navigator == null) return;
            string result = ChatterSystem.TrySay(_navigator, key, ctx, 1.0, null, 0, force: true);
            CrewDebugLog.Debug(Phase, key + " " + _navigator.Name + ": " + result);
        }

        // ------------------------------------------------------------------ choosing an island

        private void TickChoosing()
        {
            int count = _islands.Count;
            if (count == 0) return;
            _choice = ConversationRules.Moved(_choice, count);
            if (ConversationRules.Answering())
                AskName(_islands[_choice]);
            else if (ConversationRules.GoingBack())
                Back();
        }

        // The field has the keys: Enter records (the field has already ended its edit), the right button goes back.
        private void TickNaming()
        {
            bool typing = _field != null && _field.IsFocused;
            if (_field != null) _typed = _field.Text;
            if (ConversationRules.Answering(typing: true))
                Record();
            else if (ConversationRules.GoingBack(typing))
                Back();
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => ConversationRules.Title(_navigator, "Navigator", "Name Island");
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 540f;
        bool IConversationView.Centered => false;

        string IConversationView.Help => _stage == Stage.Name
            ? "Type any name · Enter to record it · right-click to go back · Esc to leave it for now"
            : ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            _field = null;
            if (_stage == Stage.Island)
            {
                window.Question(body, "Which island are we naming, Captain?");
                _buttons = window.Options(body, _islands.Select(Describe).ToList(), i =>
                {
                    _choice = i;
                    AskName(_islands[i]);
                });
                return;
            }
            if (_stage != Stage.Name)
                return;
            window.Subject(body, _island != null ? Describe(_island) : "");
            window.Question(body, "What shall I record it as, Captain?");
            _field = window.TextField(body, _typed ?? "", v => _typed = v);
            _field.Input.characterLimit = IslandNames.MaxGivenNameLength * 2;
            _field.Input.textComponent.fontSize = ConversationWindow.QuestionFontSize;
            _field.Size(height: 32f);
            _focusField = true;
            var row = body.Row();
            window.Option(row, "Record it", Record);
            window.Option(row, "Not now", Cancel);
        }

        void IConversationView.Refresh(ConversationWindow window)
        {
            if (_stage == Stage.Island)
            {
                window.Choose(_buttons, _choice);
                return;
            }
            // Focused (all of it selected, so typing replaces it) once the field is up.
            if (_focusField && _field != null && _field.Go.activeInHierarchy)
            {
                _focusField = false;
                _field.Input.Select();
                _field.Input.ActivateInputField();
            }
        }

        void IConversationView.CloseClicked() => Cancel();

        // ------------------------------------------------------------------ harness

        /// <summary>Harness: where the conversation is.</summary>
        internal static string State()
        {
            if (_instance == null) return "no dialog";
            var d = _instance;
            if (d._stage == Stage.Closed) return "closed" + (d._hint != null ? " (hint: " + d._hint + ")" : "");
            if (d._stage == Stage.Island) return "island (choice " + d._choice + "): " + string.Join(", ", d._islands.Select(Describe).ToArray());
            return "name for " + (d._island != null ? LookoutVisibility.GetIslandKey(d._island) : "?") + ": \"" + d._typed + "\"";
        }

        internal static string HarnessOpen() => OpenFor(VirtualCrewManager.Instance?.Navigator);

        internal static string HarnessChoose(int choice)
        {
            if (_instance == null || _instance._stage != Stage.Island || choice < 0 || choice >= _instance._islands.Count) return State();
            _instance._choice = choice;
            _instance.AskName(_instance._islands[choice]);
            return State();
        }

        internal static string HarnessRecord(string name)
        {
            if (_instance == null || _instance._stage != Stage.Name) return State();
            _instance._typed = name;
            _instance.Record();
            return State();
        }
    }
}
