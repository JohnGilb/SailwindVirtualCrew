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
        private KitLabel _heelStatus, _heelThoughts, _autoTrimLeft;
        private KitButton _standingOrdersButton, _destinationButton;
        private KitLabel _destination;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        // Rebuilt when the number of officers changes or the destination order becomes possible.
        protected override int StructureVersion =>
            Manager.FirstOfficers.Count * 2 + (Manager.CanSetFirstOfficerDestination ? 1 : 0);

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
            if (manager.CanSetFirstOfficerDestination)
            {
                _destination = body.Label("");
                _destinationButton = body.Button("Set Destination", () => GetComponent<FirstOfficerDestinationWindow>()?.ToggleWindow());
            }
        }

        protected override void Refresh()
        {
            var manager = Manager;
            var officers = manager.FirstOfficers;
            bool any = officers.Count > 0;
            for (int i = 0; i < officers.Count && i < _officers.Count; i++)
                _officers[i].Set("First Officer: " + officers[i].Name + "  [" + officers[i].FatigueTag + "]");

            _autoTrim.Interactable = any;
            _standingOrders.Interactable = any;
            _autoTrim.Value = any && manager.FirstOfficerAutoTrimEnabled;
            _standingOrders.Value = any && manager.FirstOfficerStandingOrdersEnabled;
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
