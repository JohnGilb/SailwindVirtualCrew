using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    public sealed class SkullingWindow : KitWindow
    {
        public override string WindowKey => "SkullingWindow";
        protected override string Title => "Skulling";
        protected override Rect DefaultRect => new Rect(880, 340, 260, 320);
        // The oar pad's buttons are fixed-size: only the height (for the status lines) is worth changing.
        protected override KitResize Resizable => KitResize.Vertical;

        private const float ButtonWidth = 76f;
        private const float ButtonHeight = 28f;
        private const float ButtonSpacing = 4f;
        private const float WideButtonWidth = (3f * ButtonWidth + ButtonSpacing) / 2f;
        // Counting oars walks every ShipItemOar in the scene, so it runs on its own slower timer.
        private const float OarScanSeconds = 2f;

        private string lastMessage = "";

        private KitLabel _state, _counts, _status, _message;
        private KitPanel _messageBlock, _dismissBlock;
        private int _oars;
        private float _nextOarScan;

        // Last values shown, so an unchanged status builds no strings.
        private int _shownStateKind = int.MinValue;
        private SkullingCommand _shownCommand;
        private int _shownCrew = -1, _shownStations = -1, _shownOars = -1;
        private string _shownStatusMessage;
        private string _shownLastMessage;

        // Fixed set of widgets; status lines and the message are shown or hidden, never rebuilt.
        protected override int StructureVersion => 0;

        protected override void Build(KitPanel body)
        {
            _shownStateKind = int.MinValue;
            _shownCrew = _shownStations = _shownOars = -1;
            _shownStatusMessage = null;
            _shownLastMessage = null;

            body.Space(4);
            _state = body.Label("");
            _counts = body.Label("");
            _status = body.Label("");
            body.Space(6);

            var ahead = FixedRow(body);
            Spacer(ahead, ButtonWidth + ButtonSpacing);
            CommandButton(ahead, "Ahead", SkullingCommand.Ahead);

            var middle = FixedRow(body);
            CommandButton(middle, "Port", SkullingCommand.Port);
            CommandButton(middle, "Stop", SkullingCommand.Stop);
            CommandButton(middle, "Stbd", SkullingCommand.Starboard);

            var aback = FixedRow(body);
            Spacer(aback, ButtonWidth + ButtonSpacing);
            CommandButton(aback, "Aback", SkullingCommand.Aback);

            body.Space(8);
            var turns = FixedRow(body);
            // Two buttons spanning the width of the three-button row above, so the longer labels fit.
            CommandButton(turns, "Turn Port", SkullingCommand.TurnPort, WideButtonWidth);
            CommandButton(turns, "Turn Stbd", SkullingCommand.TurnStarboard, WideButtonWidth);

            // Stop only rests the oars, so letting the rowers go has a button of its own. Shown while there are any.
            _dismissBlock = body.Column(0f);
            _dismissBlock.Space(8);
            _dismissBlock.Button("Dismiss rowers", () =>
            {
                VirtualCrewManager.Instance.DismissSkulling();
                lastMessage = "Rowers dismissed.";
            }).Size(height: ButtonHeight);
            _dismissBlock.Visible = false;

            _messageBlock = body.Column(0f);
            _messageBlock.Space(6);
            _message = _messageBlock.Label("");
            _messageBlock.Visible = false;
        }

        protected override void Refresh()
        {
            float now = Time.unscaledTime;
            if (now >= _nextOarScan)
            {
                _nextOarScan = now + OarScanSeconds;
                _oars = LocatorUtils.FindOarsOnCurrentVessel().Count;
            }

            var request = VirtualCrewManager.Instance.ActiveSkullingTask;
            _dismissBlock.Visible = request != null;
            if (request == null)
            {
                if (_shownStateKind != -1 || _shownOars != _oars)
                {
                    _shownStateKind = -1;
                    _shownOars = _oars;
                    _shownCrew = _shownStations = -1;
                    _shownStatusMessage = null;
                    _state.Set("Idle");
                    _state.Color = null;
                    _counts.Set("Oars: " + _oars);
                    _status.Visible = false;
                }
            }
            else
            {
                int stateKind = request.IsWaiting ? 0
                    : request.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Positioning ? 1
                    : request.IsForceBurstActive ? 2 : 3;
                var command = request.Command;
                if (stateKind != _shownStateKind || command != _shownCommand)
                {
                    _shownStateKind = stateKind;
                    _shownCommand = command;
                    string state = stateKind == 1 ? "Moving" : stateKind == 2 ? "Rowing" : "Recovering";
                    _state.Set(stateKind == 0 ? "Holding at the oars" : state + ": " + SkullingTask.GetCommandLabel(command));
                    // Stands out: the boat looks idle now, but these crew are still taken.
                    _state.Color = stateKind == 0 ? Color.yellow : (Color?)null;
                }

                int crew = request.AssignedCrewCount;
                int stations = request.ActiveStationCount;
                if (crew != _shownCrew || stations != _shownStations || _oars != _shownOars)
                {
                    _shownCrew = crew;
                    _shownStations = stations;
                    _shownOars = _oars;
                    _counts.Set("Crew: " + crew + "  Stations: " + stations + "  Oars: " + _oars);
                }

                string statusMessage = request.StatusMessage;
                if (!ReferenceEquals(statusMessage, _shownStatusMessage))
                {
                    _shownStatusMessage = statusMessage;
                    bool show = !string.IsNullOrEmpty(statusMessage);
                    _status.Visible = show;
                    if (show)
                        _status.Set(statusMessage);
                }
            }

            if (!ReferenceEquals(lastMessage, _shownLastMessage))
            {
                _shownLastMessage = lastMessage;
                bool show = !string.IsNullOrEmpty(lastMessage);
                _messageBlock.Visible = show;
                if (show)
                    _message.Set(lastMessage);
            }
        }

        private void CommandButton(KitPanel row, string label, SkullingCommand command, float width = ButtonWidth)
        {
            var button = row.Button(label, () =>
            {
                string reason;
                VirtualCrewManager.Instance.StartSkulling(command, out reason);
                lastMessage = reason;
            }, width);
            button.Size(height: ButtonHeight);
        }

        private static KitPanel FixedRow(KitPanel body)
        {
            var row = body.Row(ButtonSpacing);
            row.Go.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
            return row;
        }

        private static void Spacer(KitPanel row, float width)
        {
            var rect = KitElement.NewRect("Spacer", row.Go.transform);
            var layout = rect.gameObject.AddComponent<LayoutElement>();
            layout.minWidth = layout.preferredWidth = width - ButtonSpacing;
            layout.flexibleWidth = 0f;
        }
    }
}
