using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// "Where will I be working?" (docs/Flotilla.md, Hiring): asked by a recruit being hired in person when another of the
    /// Captain's ships is in reach. The ships are the answers, the flagship first; one too far away, or with no room for
    /// their role, can't be chosen. Leaving hires nobody.
    /// </summary>
    internal sealed class HiringDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "Recruits";

        private static HiringDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._recruit != null;

        private Crewman _recruit;
        private List<FlotillaShips.HireChoice> _ships = new List<FlotillaShips.HireChoice>();
        private int _choice;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;
        private List<KitButton> _buttons;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "HiringDialog", this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        /// <summary>Asks, if there is anything to ask. False: hire them as ever, with no question.</summary>
        internal static bool Ask(Crewman recruit)
        {
            if (_instance == null || recruit == null || !ConversationRules.CanBegin || !FlotillaShips.AsksWhere)
                return false;
            _instance.Open(recruit);
            return true;
        }

        private void Open(Crewman recruit)
        {
            _ships = FlotillaShips.HireChoices(recruit.Role);
            if (_ships.Count == 0)
                return;
            _recruit = recruit;
            _choice = Mathf.Max(0, _ships.FindIndex(s => s.Refusal == null));
            _controls.Take();
            _shape++;
            if (_window) _window.Show();
        }

        private void Close()
        {
            _controls.GiveBack();
            _recruit = null;
            _buttons = null;
            if (_window) _window.Hide();
        }

        private void Update()
        {
            if (_recruit == null)
                return;
            if (ConversationRules.MustEnd || ConversationRules.Leaving || ConversationRules.GoingBack())
            {
                Close();
                return;
            }
            _choice = ConversationRules.Moved(_choice, _ships.Count);
            if (ConversationRules.Answering())
                Answer(_choice);
        }

        private void Answer(int choice)
        {
            if (choice < 0 || choice >= _ships.Count || _ships[choice].Refusal != null)
                return;
            var recruit = _recruit;
            string ship = _ships[choice].Key;
            Close();
            PortRecruits.HireFor(recruit, ship);
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => ConversationRules.Title(_recruit, _recruit?.RoleInfo.DisplayName ?? "", "Hiring");
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 560f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            if (_recruit == null)
                return;
            window.Question(body, "Where will I be working?");
            _buttons = window.Options(body, _ships.Select(s => s.Label).ToList(), i =>
            {
                _choice = i;
                Answer(i);
            });
            for (int i = 0; i < _buttons.Count; i++)
                _buttons[i].Interactable = _ships[i].Refusal == null;
        }

        void IConversationView.Refresh(ConversationWindow window) => window.Choose(_buttons, _choice);

        void IConversationView.CloseClicked() => Close();

        // ------------------------------------------------------------------ harness

        internal static string State() => _instance == null ? "no dialog" : _instance._recruit == null ? "closed"
            : "asking (choice " + _instance._choice + "): " + string.Join(" | ", _instance._ships.Select(s => s.Label).ToArray());

        internal static string HarnessAnswer(int choice)
        {
            if (IsOpen)
                _instance.Answer(choice);
            return State();
        }
    }
}
