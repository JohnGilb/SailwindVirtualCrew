using System.Collections.Generic;
using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    public sealed class NavigatorMapWindow : KitWindow
    {
        private const float WindowWidth = 620f;
        private const float DefaultHeight = 520f;
        private const int MaxShipDays = 20;

        public override string WindowKey => "NavigatorMapWindow";
        protected override string Title => "Navigator Map";
        protected override Rect DefaultRect => new Rect(500, 80, WindowWidth, DefaultHeight);
        // The chart's data changes a few times a game day; the view (zoom, pan) redraws as soon as it changes.
        protected override float RefreshSeconds => 0.5f;

        private bool _showShipLocations = true;
        private int _recentShipDays = MaxShipDays;

        private KitLabel _counts;
        private KitButton _zoomToShip, _showShips;
        private KitSlider _shipDays;
        private KitNavigatorChart _chart;
        private KitCustom _chartElement;
        private float _chartHeight = -1f;

        // What the chart shows, rebuilt only when the ship log, the charted islands or the ship filter change.
        private bool _hasSignature;
        private int _dataSignature;
        private readonly List<NavigatorShipLogEntrySaveData> _allShipFixes = new List<NavigatorShipLogEntrySaveData>();
        private readonly List<Core.ChartIsland> _islands = new List<Core.ChartIsland>();
        private readonly List<KitNavigatorChart.ShipPoint> _shipPoints = new List<KitNavigatorChart.ShipPoint>();
        private readonly List<KitNavigatorChart.IslandPoint> _islandPoints = new List<KitNavigatorChart.IslandPoint>();

        protected override void Build(KitPanel body)
        {
            var toolbar = body.Row();
            FixedWidths(toolbar);
            _counts = toolbar.Label("", KitTextStyle.Plain);
            _counts.Text.fontSize = 13;
            _counts.Size(flexibleWidth: 1f);
            toolbar.Button("Ship Log", ToggleShipLogWindow).Short("Log").Prefer(82f);
            _zoomToShip = toolbar.Button("Zoom to Ship", ZoomToShip).Short("Zoom Ship", "Zoom").Prefer(110f);
            toolbar.Button("Fit All", () => _chart?.FitAll()).Short("Fit").Prefer(70f);

            var filter = body.Row();
            FixedWidths(filter);
            _showShips = filter.Button("Hide Ships", () => _showShipLocations = !_showShipLocations, 86f);
            _shipDays = filter.Slider("Ship days", 1f, MaxShipDays, _recentShipDays, v =>
            {
                _recentShipDays = Mathf.Clamp(Mathf.RoundToInt(v), 1, MaxShipDays);
                AfterInput();
            }, v => v.ToString("0"), wholeNumbers: true);
            // Its usual width when there is room, narrower when the window is.
            _shipDays.Size(width: 242f);
            var daysLayout = _shipDays.Go.GetComponent<LayoutElement>();
            daysLayout.minWidth = 120f;
            daysLayout.flexibleWidth = 1f;

            _chart = null;
            _chartElement = body.Add(parent =>
            {
                _chart = KitNavigatorChart.Create(parent);
                return new KitCustom(_chart.gameObject, _chart.ApplyTheme);
            });
            _chartHeight = -1f;
            _hasSignature = false;
        }

        protected override void Refresh()
        {
            var manager = VirtualCrewManager.Instance;
            var shipLog = manager.NavigatorShipLog;
            var islands = manager.NavigatorLog.Islands;
            int signature = DataSignature(shipLog, islands);
            if (!_hasSignature || signature != _dataSignature)
            {
                _hasSignature = true;
                _dataSignature = signature;
                RebuildData(shipLog, islands);
            }

            _showShips.Set(_showShipLocations ? "Hide Ships" : "Show Ships");
            _zoomToShip.Interactable = _allShipFixes.Count > 0;
            _shipDays.Value = _recentShipDays;
            UpdateChartHeight();
        }

        private static void FixedWidths(KitPanel row)
        {
            var group = row.Go.GetComponent<HorizontalLayoutGroup>();
            if (group != null)
                group.childForceExpandWidth = false;
        }

        protected override void OnResized() => UpdateChartHeight();

        // The chart fills the window below the toolbar, whatever its shape (it pans and zooms within any rectangle).
        private void UpdateChartHeight()
        {
            if (_chartElement == null)
                return;
            const float ToolbarHeight = 26f + 40f + 2f * 4f + 4f; // the two toolbar rows, spacing, the body's padding
            float height = Mathf.Floor(Mathf.Max(160f, BodyHeight - ToolbarHeight));
            if (Mathf.Approximately(height, _chartHeight))
                return;
            _chartHeight = height;
            _chartElement.Size(height: height, flexibleWidth: 1f);
        }

        private int DataSignature(IReadOnlyList<NavigatorShipLogEntrySaveData> shipLog,
                                  IReadOnlyDictionary<string, Core.ChartIsland> islands)
        {
            unchecked
            {
                int h = 17;
                h = h * 31 + (_showShipLocations ? 1 : 0);
                h = h * 31 + _recentShipDays;
                h = h * 31 + shipLog.Count;
                for (int i = 0; i < shipLog.Count; i++)
                {
                    var e = shipLog[i];
                    if (e == null) { h *= 31; continue; }
                    h = h * 31 + e.localDay;
                    h = h * 31 + e.latitudeCount;
                    h = h * 31 + e.longitudeCount;
                    h = h * 31 + e.latitudeSum.GetHashCode();
                    h = h * 31 + e.longitudeSum.GetHashCode();
                }
                h = h * 31 + islands.Count;
                foreach (var pair in islands)
                {
                    var island = pair.Value;
                    if (island == null) { h *= 31; continue; }
                    h = h * 31 + island.Revision;
                    h = h * 31 + island.Sights.Count;
                    h = h * 31 + (island.Name != null ? island.Name.GetHashCode() : 0);
                }
                return h;
            }
        }

        private void RebuildData(IReadOnlyList<NavigatorShipLogEntrySaveData> shipLog,
                                 IReadOnlyDictionary<string, Core.ChartIsland> islands)
        {
            // Every fix with a position, oldest first (a stable sort, as OrderBy was).
            _allShipFixes.Clear();
            for (int i = 0; i < shipLog.Count; i++)
            {
                var e = shipLog[i];
                if (e != null && e.HasPosition)
                    _allShipFixes.Add(e);
            }
            for (int i = 1; i < _allShipFixes.Count; i++)
            {
                var item = _allShipFixes[i];
                int j = i - 1;
                while (j >= 0 && Core.NavigationRules.FixHours(_allShipFixes[j]) > Core.NavigationRules.FixHours(item))
                {
                    _allShipFixes[j + 1] = _allShipFixes[j];
                    j--;
                }
                _allShipFixes[j + 1] = item;
            }

            // The last N days of them, when ships are shown.
            _shipPoints.Clear();
            if (_showShipLocations && _allShipFixes.Count > 0)
            {
                int newestDay = _allShipFixes[_allShipFixes.Count - 1].localDay;
                int earliestDay = newestDay - _recentShipDays + 1;
                foreach (var fix in _allShipFixes)
                    if (fix.localDay >= earliestDay)
                        _shipPoints.Add(new KitNavigatorChart.ShipPoint { Lon = fix.Longitude, Lat = fix.Latitude, Label = Core.NavigationRules.TrackLabel(fix) });
            }

            // Charted islands with a position, by name.
            _islands.Clear();
            foreach (var pair in islands)
                if (pair.Value != null && pair.Value.HasPosition)
                    _islands.Add(pair.Value);
            var names = Comparer<string>.Default;
            for (int i = 1; i < _islands.Count; i++)
            {
                var item = _islands[i];
                int j = i - 1;
                while (j >= 0 && names.Compare(_islands[j].Name, item.Name) > 0)
                {
                    _islands[j + 1] = _islands[j];
                    j--;
                }
                _islands[j + 1] = item;
            }
            _islandPoints.Clear();
            foreach (var island in _islands)
                _islandPoints.Add(new KitNavigatorChart.IslandPoint { Lon = island.Longitude, Lat = island.Latitude, Label = island.DisplayName });

            _counts.Set("Ship fixes: " + _shipPoints.Count + "/" + _allShipFixes.Count + "   Islands: " + _islandPoints.Count);
            _chart?.SetData(_shipPoints, _islandPoints);
        }

        private void ToggleShipLogWindow()
        {
            var logWindow = GetComponent<NavigatorShipLogWindow>();
            if (logWindow != null)
                logWindow.ToggleVisible();
        }

        private void ZoomToShip()
        {
            if (_allShipFixes.Count == 0 || _chart == null)
                return;
            var fix = _allShipFixes[_allShipFixes.Count - 1];
            if (fix == null || !fix.HasPosition)
                return;
            _chart.ZoomTo(fix.Longitude, fix.Latitude);
        }
    }
}
