using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    public sealed class FirstOfficerWindow : KitWindow
    {
        public override string WindowKey => "FirstOfficerWindow";
        protected override string Title => "First Officer";
        protected override Rect DefaultRect => new Rect(520, 340, 330, 450);

        private readonly List<KitLabel> _officers = new List<KitLabel>();
        private KitToggle _autoTrim, _standingOrders, _wear;
        private KitSlider _windPoints, _maxHeel;
        private KitLabel _heelStatus, _heelThoughts, _autoTrimLeft, _standingOrdersStoodDown;
        private KitButton _standingOrdersButton, _destinationButton;
        private KitLabel _destination;
        // Operations (docs/CrewApi.md, First officer: operations): those running, with Stop; those mods offer, with Start.
        private readonly List<KitLabel> _runningLabels = new List<KitLabel>();
        private readonly List<KitButton> _offered = new List<KitButton>();
        // A running operation's orders: (operation index, order index, button).
        private readonly List<KeyValuePair<int, KeyValuePair<int, KitButton>>> _orders = new List<KeyValuePair<int, KeyValuePair<int, KitButton>>>();
        private readonly Dictionary<KitButton, string> _orderWhy = new Dictionary<KitButton, string>();
        private KitLabel _operationsNote;
        private string _operationsNoteText;
        private float _nextWhyCheck;
        private readonly Dictionary<string, string> _whyNot = new Dictionary<string, string>();

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        // Rebuilt when the number of officers changes or the destination order becomes possible.
        protected override int StructureVersion =>
            Manager.FirstOfficers.Count * 2 + (Manager.CanSetLookoutDestination ? 1 : 0) + (Manager.Operations?.Shape ?? 0) * 8;

        protected override void Build(KitPanel body)
        {
            _officers.Clear();
            var manager = Manager;
            int count = manager.FirstOfficers.Count;
            if (count == 0)
                _officers.Add(body.Label("No First Officer aboard."));
            for (int i = 0; i < count; i++)
                _officers.Add(body.Label(""));

            _autoTrim = body.Toggle("Enable auto-trim", false, v => Manager.SetFirstOfficerAutoTrimEnabled(v));
            _autoTrimLeft = body.Label("");
            _standingOrders = body.Toggle("Enforce Standing Orders", false, v => Manager.SetFirstOfficerStandingOrdersEnabled(v));
            _standingOrdersStoodDown = body.Label("Off while docked; on again when you cast off.");

            // Destination Navigation policy (also set in person: the Policies conversation).
            _windPoints = body.Slider("Closest to the wind", FirstOfficerSettings.MinDestinationWindPoints,
                FirstOfficerSettings.MaxDestinationWindPoints, Manager.FirstOfficerDestinationWindPoints,
                v => Manager.SetFirstOfficerDestinationWindPoints(Mathf.RoundToInt(v)), FormatPoints, wholeNumbers: true);
            // Changing Tack policy: off tacks through the wind (the default), on wears round the long way.
            _wear = body.Toggle("Wear instead of tacking", false, v => Manager.SetFirstOfficerDestinationWear(v));
            // Automatic Trim policy: Max heel, in 5-degree steps; 0 is off (also set in person: the Policies conversation).
            _maxHeel = body.Slider("Max heel", 0f, FirstOfficerSettings.MaxMaxHeel / FirstOfficerSettings.MaxHeelStep,
                Manager.FirstOfficerMaxHeelDegrees / FirstOfficerSettings.MaxHeelStep,
                v => Manager.SetFirstOfficerMaxHeelDegrees(Mathf.Round(v) * FirstOfficerSettings.MaxHeelStep), FormatHeel, wholeNumbers: true);
            _heelStatus = body.Label("");
            _heelThoughts = body.Label("");

            _standingOrdersButton = body.Button("Show Standing Orders", () => GetComponent<StandingOrdersWindow>()?.ToggleWindow());

            _destination = null;
            _destinationButton = null;
            if (manager.CanSetLookoutDestination)
            {
                _destination = body.Label("");
                _destinationButton = body.Button("Set Destination", () => GetComponent<FirstOfficerDestinationWindow>()?.ToggleWindow());
            }

            BuildOperations(body, manager.Operations);
        }

        private void BuildOperations(KitPanel body, OperationRunner runner)
        {
            _runningLabels.Clear();
            _offered.Clear();
            _orders.Clear();
            _orderWhy.Clear();
            _operationsNote = null;
            if (runner == null || runner.Definitions.Count == 0 && runner.Running.Count == 0)
                return;
            body.Space(6);
            body.Label("Operations");
            for (int i = 0; i < runner.Running.Count; i++)
            {
                int index = i;
                var row = body.Row();
                _runningLabels.Add(row.Label(""));
                var commands = runner.Running[i].Commands;
                for (int c = 0; c < commands.Count; c++)
                {
                    int order = c;
                    var button = row.Button(commands[c].Label, () => GiveOrder(index, order));
                    _orders.Add(new KeyValuePair<int, KeyValuePair<int, KitButton>>(index, new KeyValuePair<int, KitButton>(order, button)));
                }
                row.Button("Stop", () =>
                {
                    var running = Manager.Operations?.Running;
                    if (running != null && index < running.Count)
                        running[index].Stop("stopped by the Captain");
                });
            }
            foreach (var definition in runner.Definitions)
            {
                string id = definition.Id;
                _offered.Add(body.Button(definition.DisplayName, () => StartOperation(id)));
            }
            _operationsNote = body.Label("");
        }

        private void GiveOrder(int operation, int order)
        {
            var runner = Manager.Operations;
            if (runner == null || operation >= runner.Running.Count)
                return;
            var op = runner.Running[operation];
            if (order >= op.Commands.Count)
                return;
            string why = runner.Give(op, op.Commands[order].Id, CommandSource.Player("first officer window"));
            _operationsNoteText = why == null ? null : op.Commands[order].Label + ": " + why;
            _nextWhyCheck = 0f;
        }

        private void StartOperation(string id)
        {
            var runner = Manager.Operations;
            if (runner == null)
                return;
            var op = runner.Start(id, CommandSource.Player("first officer window"), out string why);
            _operationsNoteText = op != null ? null : runner.Definition(id)?.DisplayName + ": " + why;
            _nextWhyCheck = 0f;
        }

        private void RefreshOperations(OperationRunner runner)
        {
            if (runner == null)
                return;
            for (int i = 0; i < _runningLabels.Count && i < runner.Running.Count; i++)
            {
                var op = runner.Running[i];
                _runningLabels[i].Set(op.Label + (op.Stage != null ? ": " + op.Stage : "")
                    + (op.Progress.HasValue ? " (" + Mathf.RoundToInt((float)(op.Progress.Value * 100)) + "%)" : ""));
            }
            // A mod's CanStart is asked once a second at most, not every frame.
            if (Time.unscaledTime >= _nextWhyCheck)
            {
                _nextWhyCheck = Time.unscaledTime + 1f;
                _whyNot.Clear();
                foreach (var d in runner.Definitions)
                    _whyNot[d.Id] = runner.WhyNot(d.Id, CommandSource.Player("first officer window"));
                _orderWhy.Clear();
                foreach (var entry in _orders)
                {
                    if (entry.Key >= runner.Running.Count) continue;
                    var op = runner.Running[entry.Key];
                    if (entry.Value.Key >= op.Commands.Count) continue;
                    _orderWhy[entry.Value.Value] = runner.WhyNotCommand(op, op.Commands[entry.Value.Key]);
                }
            }
            foreach (var entry in _orders)
            {
                if (entry.Key >= runner.Running.Count) continue;
                var commands = runner.Running[entry.Key].Commands;
                if (entry.Value.Key >= commands.Count) continue;
                _orderWhy.TryGetValue(entry.Value.Value, out string orderWhy);
                entry.Value.Value.Interactable = orderWhy == null;
                entry.Value.Value.Set(commands[entry.Value.Key].Label + (orderWhy != null ? "  (" + orderWhy + ")" : ""));
            }
            for (int i = 0; i < _offered.Count && i < runner.Definitions.Count; i++)
            {
                var d = runner.Definitions[i];
                _whyNot.TryGetValue(d.Id, out string why);
                _offered[i].Interactable = why == null;
                _offered[i].Set(d.DisplayName + (why != null ? "  (" + why + ")" : ""));
            }
            if (_operationsNote != null)
            {
                _operationsNote.Visible = _operationsNoteText != null;
                if (_operationsNoteText != null) _operationsNote.Set(_operationsNoteText);
            }
        }

        protected override void Refresh()
        {
            var manager = Manager;
            RefreshOperations(manager.Operations);
            var officers = manager.FirstOfficers;
            bool any = officers.Count > 0;
            for (int i = 0; i < officers.Count && i < _officers.Count; i++)
                _officers[i].Set("First Officer: " + officers[i].Name + "  [" + officers[i].FatigueTag + "]");

            _autoTrim.Interactable = any;
            _standingOrders.Interactable = any;
            _autoTrim.Value = any && manager.FirstOfficerAutoTrimEnabled;
            _standingOrders.Value = any && manager.FirstOfficerStandingOrdersEnabled;
            _standingOrdersStoodDown.Visible = any && manager.Settings.FirstOfficer.StandingOrdersStoodDown;
            _windPoints.Interactable = any;
            _windPoints.Value = manager.FirstOfficerDestinationWindPoints;
            _wear.Interactable = any;
            _wear.Value = manager.FirstOfficerDestinationWear;
            _maxHeel.Interactable = any;
            float? left = manager.FirstOfficerHeelWatchSecondsLeft;
            _autoTrimLeft.Visible = left.HasValue;
            if (left.HasValue)
                _autoTrimLeft.Set("Minding the heel: " + Mathf.CeilToInt(left.Value) + " s left");
            _maxHeel.Value = manager.FirstOfficerMaxHeelDegrees / FirstOfficerSettings.MaxHeelStep;
            _heelStatus.Visible = manager.FirstOfficerMaxHeelDegrees > 0f;
            if (_heelStatus.Visible)
                _heelStatus.Set("Heel limit: " + manager.HeelTrim.Status);
            // Diagnostic: where the heel limit's loop stands and what its last plan decided.
            _heelThoughts.Visible = _heelStatus.Visible;
            if (_heelThoughts.Visible)
                _heelThoughts.Set("Thinking: " + manager.HeelTrim.Thoughts);

            var standing = GetComponent<StandingOrdersWindow>();
            _standingOrdersButton.Visible = standing != null;
            if (standing != null)
                _standingOrdersButton.Set(standing.IsVisible ? "Hide Standing Orders" : "Show Standing Orders");

            if (_destinationButton != null)
            {
                var autopilot = Autopilot.Instance;
                bool hasDestination = autopilot != null && autopilot.HasDestination;
                _destination.Visible = hasDestination;
                if (hasDestination)
                    _destination.Set("Destination: " + autopilot.DestinationName);
                var destinationWindow = GetComponent<FirstOfficerDestinationWindow>();
                _destinationButton.Visible = destinationWindow != null;
                if (destinationWindow != null)
                    _destinationButton.Set(destinationWindow.IsVisible ? "Hide Set Destination" : "Set Destination");
            }
        }

        // "15°", or "Off" at 0: the slider runs in 5-degree steps.
        private static string FormatHeel(float v)
        {
            int degrees = Mathf.RoundToInt(v) * (int)FirstOfficerSettings.MaxHeelStep;
            return degrees <= 0 ? "Off" : degrees + "°";
        }

        // "3 points (34 deg)": how close the pilot points to the wind when the destination lies upwind.
        private static string FormatPoints(float v)
        {
            int points = Mathf.RoundToInt(v);
            return points + (points == 1 ? " point" : " points") + " ("
                + Mathf.RoundToInt(points * FirstOfficerSettings.DegreesPerPoint) + "°)";
        }
    }
}
