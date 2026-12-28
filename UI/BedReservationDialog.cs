using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// "Reserve for...": who a bed aboard is kept for (<see cref="BedReservations"/>). The Captain first, then the crew who
    /// serve on this ship or are with the Captain, and last anyone. Opened by the reserve-bed key looking at a bed.
    /// </summary>
    internal sealed class BedReservationDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "Beds";

        private static BedReservationDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._open;

        private bool _open;
        private Component _bed;
        private List<Crewman> _crew = new List<Crewman>();
        private int _choice;
        private int _openedFrame;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private List<KitButton> _buttons;
        private int _shape;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "BedReservationDialog", this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        /// <summary>Who the bed is kept for, as the look prompt says it ("you", "Ana"); null when it is anyone's.</summary>
        internal static string OwnerName(Component bed)
        {
            if (BedReservations.IsReserved(bed))
                return "you";
            string id = VirtualCrewManager.Instance?.BedCrew(bed);
            return id == null ? null : VirtualCrewManager.Instance.Roster.All.FirstOrDefault(c => c.Id == id)?.Name;
        }

        internal static string OpenFor(Component bed) => _instance == null ? "no dialog" : _instance.Open(bed);

        private string Open(Component bed)
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null || _open || !ConversationRules.CanBegin)
                return "busy";
            if (!BedReservations.CanToggle(bed))
                return "not a bed aboard";
            _bed = bed;
            // Posted to this ship, or to none (with the Captain); this ship's own first.
            _crew = mgr.Roster.All.Where(mgr.Roster.IsWithFlagship).OrderBy(c => c.RoleInfo.DisplayName).ThenBy(c => c.Name).ToList();
            string owner = mgr.BedCrew(bed);
            int at = _crew.FindIndex(c => c.Id == owner);
            _choice = at >= 0 ? at + 1 : 0;
            _open = true;
            _openedFrame = Time.frameCount;
            _controls.Take();
            _shape++;
            _window.Show();
            return State();
        }

        private void Close()
        {
            _controls.GiveBack();
            _open = false;
            _bed = null;
            _buttons = null;
            _crew = new List<Crewman>();
            if (_window) _window.Hide();
        }

        private void Update()
        {
            if (!_open)
                return;
            if (ConversationRules.MustEnd || ConversationRules.Leaving || !BedReservations.CanToggle(_bed))
            {
                Close();
                return;
            }
            // The key that opened it answers nothing.
            if (Time.frameCount <= _openedFrame)
                return;
            _choice = ConversationRules.Moved(_choice, _crew.Count + 2);
            if (ConversationRules.Answering())
                Answer(_choice);
            else if (ConversationRules.GoingBack())
                Close();
        }

        private void Answer(int choice)
        {
            var bed = _bed;
            var crewman = choice >= 1 && choice <= _crew.Count ? _crew[choice - 1] : null;
            Close();
            // Let go while the question was up: nobody to keep it for.
            if (crewman != null && !VirtualCrewManager.Instance.Roster.All.Contains(crewman))
                return;
            BedReservations.Reserve(bed, crewman, forCaptain: choice == 0);
        }

        private List<string> Options()
        {
            var options = new List<string> { "The Captain" };
            options.AddRange(_crew.Select(Describe));
            options.Add("Anyone");
            return options;
        }

        // "Ana, Navigator, day watch": and whether another bed is already theirs, which this one would replace.
        private static string Describe(Crewman c)
        {
            string shift = c.Shift == CrewShift.Day ? "day shift" : c.Shift == CrewShift.Night ? "night shift" : "ad hoc";
            return c.Name + ", " + c.RoleInfo.DisplayName + ", " + shift
                + (VirtualCrewManager.Instance.Vessels.HasOwnBed(c.Id) ? " (has a bed)" : "");
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => "Reserve for...";
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 460f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => "Wheel or arrows to choose · Enter or click · Esc to leave it as it is";

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            if (!_open)
                return;
            string owner = OwnerName(_bed);
            window.Question(body, owner == null ? "Anyone may sleep in this bed." : "This bed is kept for " + owner + ".");
            _buttons = window.Options(body, Options(), Answer);
        }

        void IConversationView.Refresh(ConversationWindow window) => window.Choose(_buttons, _choice);

        void IConversationView.CloseClicked() => Close();

        // ------------------------------------------------------------------ harness

        internal static string State() =>
            !IsOpen ? "closed" : "choice " + _instance._choice + ": " + string.Join(" | ", _instance.Options().ToArray());

        internal static string HarnessAnswer(int choice)
        {
            if (IsOpen) _instance.Answer(choice);
            return State();
        }
    }
}
