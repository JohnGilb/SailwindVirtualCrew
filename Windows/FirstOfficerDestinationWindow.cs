using System.Collections.Generic;
using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    // Lists the Navigator's plotted islands; picking one has the First Officer send the Pilot
    // a destination to steer for.
    public sealed class FirstOfficerDestinationWindow : KitWindow
    {
        public override string WindowKey => "FirstOfficerDestinationWindow";
        protected override string Title => "Set Destination";
        protected override Rect DefaultRect => new Rect(860, 340, 340, 420);
        protected override float RefreshSeconds => 0.5f;

        private KitPanel _currentRow;
        private KitLabel _current, _fix;
        private readonly List<Core.ChartIsland> _builtIslands = new List<Core.ChartIsland>();
        private readonly List<KitButton> _islandButtons = new List<KitButton>();

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        // Rebuilt when the order becomes possible or impossible; Refresh rebuilds when the plotted islands change.
        protected override int StructureVersion => Manager.CanSetFirstOfficerDestination ? 1 : 0;

        protected override void Build(KitPanel body)
        {
            _currentRow = null;
            _current = _fix = null;
            _builtIslands.Clear();
            _islandButtons.Clear();

            body.Space(4);
            var manager = Manager;

            if (!manager.CanSetFirstOfficerDestination)
            {
                body.Label("Requires a First Officer, a Navigator, and a Pilot.");
            }
            else
            {
                _currentRow = body.Row();
                _currentRow.Go.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
                _current = _currentRow.Label("");
                _current.Size(flexibleWidth: 1f);
                _currentRow.Button("Clear",
                    () => CrewCommands.ClearDestination(SailwindVirtualCrew.Core.CommandSource.Player("Set Destination")), 60f);
                _currentRow.Visible = false;

                _fix = body.Label("");

                _builtIslands.AddRange(manager.NavigatorLog.PlottedIslands());
                if (_builtIslands.Count == 0)
                {
                    body.Label("No islands plotted yet. The Navigator plots an island when taking a fix while moored or anchored there.");
                }
                else
                {
                    body.Label("Plotted islands");
                    foreach (var island in _builtIslands)
                    {
                        var target = island;
                        _islandButtons.Add(body.Button("", () => SendDestination(Manager, Autopilot.Instance, target)));
                    }
                }
            }

            body.Button("Close", () => SetVisible(false));
        }

        protected override void Refresh()
        {
            if (_fix == null)
                return;
            var manager = Manager;

            var islands = manager.NavigatorLog.PlottedIslands();
            if (!SameIslands(islands))
            {
                RequestRebuild();
                return;
            }

            var pilotingWindow = Autopilot.Instance;
            bool hasDestination = pilotingWindow != null && pilotingWindow.HasDestination;
            _currentRow.Visible = hasDestination;
            if (hasDestination)
                _current.Set("Current: " + pilotingWindow.DestinationName);

            bool hasFix = manager.TryGetNavigatorPosition(out float fixLatitude, out float fixLongitude, out bool reckoned);
            _fix.Set(hasFix
                ? (reckoned ? "Reckoned position: " : "Last fix: ") + NavigationResult.FormatLat(fixLatitude) + ", " + NavigationResult.FormatLon(fixLongitude)
                : "No full Navigator fix yet (latitude and longitude). Only islands the Lookout has in sight can be set.");

            for (int i = 0; i < _islandButtons.Count; i++)
            {
                var island = _builtIslands[i];
                bool sighted = manager.TryGetLookoutSightedIsland(island.Key, out _);
                _islandButtons[i].Interactable = hasFix || sighted;
                _islandButtons[i].Set(island.DisplayName + "   "
                    + NavigationResult.FormatLat(island.Latitude) + ", "
                    + NavigationResult.FormatLon(island.Longitude)
                    + (sighted ? "   (in sight)" : ""));
            }
        }

        private bool SameIslands(List<Core.ChartIsland> islands)
        {
            if (islands.Count != _builtIslands.Count)
                return false;
            for (int i = 0; i < islands.Count; i++)
                if (!ReferenceEquals(islands[i], _builtIslands[i]))
                    return false;
            return true;
        }

        private void SendDestination(VirtualCrewManager manager, Autopilot pilotingWindow,
                                     Core.ChartIsland island)
        {
            if (pilotingWindow == null)
                return;

            // Put the freshest pilot on the helm if nobody is steering yet.
            if (manager.ActivePilotTask == null)
                CrewCommands.PostPilot(SailwindVirtualCrew.Core.CommandSource.Player("Set Destination"), manager.FreshestCrewman(ShipRole.Pilot));

            if (CrewCommands.SetDestination(SailwindVirtualCrew.Core.CommandSource.Player("Set Destination"), island.Key, island.DisplayName, island.Latitude, island.Longitude))
            {
                CrewDebugLog.Debug("Piloting", "First Officer set destination '" + island.DisplayName + "'.");
                SetVisible(false);
            }
        }
    }
}
