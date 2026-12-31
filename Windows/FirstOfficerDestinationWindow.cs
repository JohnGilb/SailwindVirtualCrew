using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    // Lists the Navigator's plotted islands and those the charts place (ChartDestinations), and the land the Lookout is tracking; picking one has the First
    // Officer send the Pilot a destination to steer for.
    public sealed class FirstOfficerDestinationWindow : KitWindow
    {
        public override string WindowKey => "FirstOfficerDestinationWindow";
        protected override string Title => "Set Destination";
        protected override Rect DefaultRect => new Rect(860, 340, 340, 420);
        protected override float RefreshSeconds => 0.5f;

        private KitPanel _currentRow;
        private KitLabel _current, _fix;
        private KitButton _markButton;
        private readonly List<ChartDestination> _builtIslands = new List<ChartDestination>();
        private readonly List<KitButton> _islandButtons = new List<KitButton>();

        /// <summary>The island picked, while the Captain says when command is to come back.</summary>
        private Core.ChartIsland _picked;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        // Rebuilt when the order becomes possible or impossible; Refresh rebuilds when the plotted islands change.
        protected override int StructureVersion => (Manager.CanSetLookoutDestination ? 1 : 0) + (_picked != null ? 2 : 0) + (Manager.CanSetFirstOfficerDestination ? 4 : 0);

        protected override void Build(KitPanel body)
        {
            _currentRow = null;
            _current = _fix = null;
            _markButton = null;
            _builtIslands.Clear();
            _islandButtons.Clear();

            body.Space(4);
            var manager = Manager;

            if (!manager.CanSetLookoutDestination)
            {
                body.Label("Requires a First Officer, a Pilot, and a Navigator or a Lookout on watch.");
            }
            else if (_picked != null)
            {
                var island = _picked;
                body.Label(island.DisplayName + ": when shall we return command to you, " + CrewSpeech.Title + "?");
                foreach (var goal in DockingSurvey.HandBacks(island.Key))
                {
                    var dock = goal;
                    body.Button(DockingSurvey.HandBackName(dock), () => SendDestination(Manager, Autopilot.Instance, island, dock));
                }
                body.Button("Back", () => _picked = null);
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

                _markButton = body.Button("", SendToMark);

                _fix = body.Label("");

                if (manager.CanSetFirstOfficerDestination)
                    _builtIslands.AddRange(ChartDestinations.All(manager.NavigatorLog));
                if (!manager.CanSetFirstOfficerDestination)
                {
                    body.Label("Plotted islands require a Navigator.");
                }
                else if (_builtIslands.Count == 0)
                {
                    body.Label("No islands plotted yet. The Navigator plots an island when taking a fix while moored or anchored there, and reads others off a world map.");
                }
                else
                {
                    body.Label("Plotted islands");
                    foreach (var island in _builtIslands)
                    {
                        var target = island.Island;
                        _islandButtons.Add(body.Button("", () => Pick(target)));
                    }
                }
            }

            body.Button("Close", () =>
            {
                _picked = null;
                SetVisible(false);
            });
        }

        protected override void Refresh()
        {
            if (_fix == null)
                return;
            var manager = Manager;

            var islands = manager.CanSetFirstOfficerDestination ? ChartDestinations.All(manager.NavigatorLog) : new List<ChartDestination>();
            if (!SameIslands(islands))
            {
                RequestRebuild();
                return;
            }

            var pilotingWindow = Autopilot.Instance;
            bool hasDestination = pilotingWindow != null && pilotingWindow.HasDestination;
            _currentRow.Visible = hasDestination;
            if (hasDestination)
            {
                string docking = DockingOrder.Current?.Describe();
                _current.Set("Current: " + pilotingWindow.DestinationName + (docking == null ? "" : ", " + docking));
            }

            var mark = LookoutMark.Current();
            _markButton.Interactable = mark != null;
            _markButton.Set(mark != null ? "What the Lookout is tracking: " + mark.Description
                : manager.Lookout != null ? "The Lookout isn't tracking any land" : "No Lookout on watch");

            _fix.Visible = manager.CanSetFirstOfficerDestination;
            bool hasFix = manager.TryGetNavigatorPosition(out float fixLatitude, out float fixLongitude, out bool reckoned);
            _fix.Set(hasFix
                ? (reckoned ? "Reckoned position: " : "Last fix: ") + NavigationResult.FormatLat(fixLatitude) + ", " + NavigationResult.FormatLon(fixLongitude)
                : "No full Navigator fix yet (latitude and longitude). Only islands the Lookout has in sight can be set.");

            for (int i = 0; i < _islandButtons.Count; i++)
            {
                var island = _builtIslands[i].Island;
                bool sighted = manager.TryGetLookoutSightedIsland(island.Key, out _);
                _islandButtons[i].Interactable = hasFix || sighted;
                _islandButtons[i].Set(island.DisplayName + "   "
                    + NavigationResult.FormatLat(island.Latitude) + ", "
                    + NavigationResult.FormatLon(island.Longitude)
                    + (_builtIslands[i].Zone ? "   (estimated, within " + (island.TrustDegrees * BoardLedger.ChartMilesPerDegree).ToString("0") + " miles)" : "")
                    + (sighted ? "   (in sight)" : ""));
            }
        }

        private bool SameIslands(List<ChartDestination> islands)
        {
            if (islands.Count != _builtIslands.Count)
                return false;
            for (int i = 0; i < islands.Count; i++)
                if (!ReferenceEquals(islands[i].Island, _builtIslands[i].Island))
                    return false;
            return true;
        }

        private void SendToMark()
        {
            var mark = LookoutMark.Current();
            if (mark == null)
                return;
            // Made fast, they put to sea first.
            if (FirstOfficerDestinationDialog.PutToSeaFirst(mark, () => SendToMark(mark)))
                SetVisible(false);
            else
                SendToMark(mark);
        }

        private void SendToMark(LookoutMark mark)
        {
            var source = SailwindVirtualCrew.Core.CommandSource.Player("Set Destination");
            if (Manager.ActivePilotTask == null)
                CrewCommands.PostPilot(source, Manager.FreshestCrewman(ShipRole.Pilot));
            if (CrewCommands.SetDestinationMark(source, mark.Key, mark.DestinationName))
                SetVisible(false);
        }

        // Where the Captain's soundings show a place to dock, they are asked when command is to come back.
        private void Pick(Core.ChartIsland island)
        {
            if (DockingSurvey.HandBacks(island.Key).Count < 2)
                SendDestination(Manager, Autopilot.Instance, island, null);
            else
                _picked = island;
        }

        private void SendDestination(VirtualCrewManager manager, Autopilot pilotingWindow,
                                     Core.ChartIsland island, DockingGoal? dock)
        {
            _picked = null;
            if (pilotingWindow == null)
                return;

            // Made fast, they put to sea first.
            if (FirstOfficerDestinationDialog.PutToSeaFirst(island, dock, () => SendNow(manager, island, dock)))
                SetVisible(false);
            else
                SendNow(manager, island, dock);
        }

        private void SendNow(VirtualCrewManager manager, Core.ChartIsland island, DockingGoal? dock)
        {
            // Put the freshest pilot on the helm if nobody is steering yet.
            if (manager.ActivePilotTask == null)
                CrewCommands.PostPilot(SailwindVirtualCrew.Core.CommandSource.Player("Set Destination"), manager.FreshestCrewman(ShipRole.Pilot));

            if (CrewCommands.SetDestination(SailwindVirtualCrew.Core.CommandSource.Player("Set Destination"), island.Key, island.DisplayName, island.Latitude, island.Longitude, dock))
            {
                CrewDebugLog.Debug("Piloting", "First Officer set destination '" + island.DisplayName + "'.");
                SetVisible(false);
            }
        }
    }
}
