using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    public sealed class WorkstationCustomizerWindow : KitWindow
    {
        private static readonly Color FailedColor = new Color(1f, 0.35f, 0.35f);
        private static readonly Color CustomColor = new Color(0.55f, 1f, 0.65f);

        private string _selectedKey;
        private GameObject _marker;
        private string _markerKey;
        private bool _markerProjected;

        // What the widgets were built for: the station count and whether one is selected.
        private int _builtKey = int.MinValue;
        private IReadOnlyList<CrewStation> _stations;
        private readonly List<KitButton> _rows = new List<KitButton>();
        private readonly List<int> _rowTints = new List<int>();
        private KitLabel _summary, _selectedName, _selectedStatus, _selectedNote;
        private KitButton _clearCustom;

        public override string WindowKey => "WorkstationCustomizerWindow";
        protected override string Title => "Workstation Customizer";
        protected override Rect DefaultRect => new Rect(1240, 20, 420, 520);

        protected override void Update()
        {
            base.Update();
            // Hiding the window (its close button, the harness, Developer Tools) removes the marker, as before.
            if (!showWindow && (object)_marker != null)
                ClearMarker();
        }

        protected override void OnDestroy()
        {
            ClearMarker();
            base.OnDestroy();
        }

        private static int KeyFor(IReadOnlyList<CrewStation> stations, CrewStation selected) =>
            stations == null ? -1 : stations.Count * 2 + (selected != null ? 1 : 0);

        private CrewStation FindSelected(IReadOnlyList<CrewStation> stations)
        {
            if (stations == null || _selectedKey == null)
                return null;
            for (int i = 0; i < stations.Count; i++)
                if (stations[i].StableKey == _selectedKey)
                    return stations[i];
            return null;
        }

        protected override void Build(KitPanel body)
        {
            _rows.Clear();
            _rowTints.Clear();
            _summary = _selectedName = _selectedStatus = _selectedNote = null;
            _clearCustom = null;

            var stations = CrewNavigationCoordinator.Instance.GetWorkstations();
            _stations = stations;
            var selected = FindSelected(stations);
            _builtKey = KeyFor(stations, selected);

            if (stations == null || stations.Count == 0)
            {
                body.Label("No workstations scanned.");
                body.Button("Scan Workstations", Rescan);
                return;
            }

            _summary = body.Label("");
            body.Button("Rescan Workstations", Rescan);

            if (selected == null)
            {
                body.Label("Select a workstation to edit.");
            }
            else
            {
                body.Space(6);
                _selectedName = body.Label("");
                _selectedStatus = body.Label("");
                _selectedNote = body.Label("");
                body.Button("Set Custom Work Location", () =>
                {
                    var station = FindSelected(CrewNavigationCoordinator.Instance.GetWorkstations());
                    if (station != null)
                        SetCustomWorkLocation(station);
                });
                _clearCustom = body.Button("Clear Custom Work Location", () =>
                {
                    var station = FindSelected(CrewNavigationCoordinator.Instance.GetWorkstations());
                    if (station != null && station.HasCustomLocation)
                        ClearCustomWorkLocation(station);
                });
            }

            body.Space(6);
            body.Label("Stations");
            for (int i = 0; i < stations.Count; i++)
            {
                int index = i;
                _rows.Add(body.Button("", () => ClickRow(index)));
                _rowTints.Add(0);
            }
        }

        protected override void Refresh()
        {
            var stations = CrewNavigationCoordinator.Instance.GetWorkstations();
            var selected = FindSelected(stations);

            // The marker follows the selection, as it did on every IMGUI frame.
            if (stations == null || stations.Count == 0 || selected == null)
                ClearMarker();
            else
                ShowMarker(selected);

            if (KeyFor(stations, selected) != _builtKey)
            {
                RequestRebuild();
                return;
            }
            _stations = stations;
            if (stations == null || stations.Count == 0)
                return;

            int failed = stations.Count(s => !s.Projected);
            int custom = stations.Count(s => s.HasCustomLocation);
            _summary.Set("Workstations: " + stations.Count + "  Failed: " + failed + "  Custom: " + custom);

            if (selected != null)
            {
                _selectedName.Set("Selected: " + selected.Id);
                _selectedStatus.Set((selected.HasCustomLocation ? "Custom" : selected.Projected ? "Projected" : "Failed")
                    + "  " + Format(selected.Projected ? selected.ProjectedLocalStand : selected.RequestedLocalStand));
                string note = !selected.Projected ? "Projection failed; red marker shows attempted location."
                    : selected.HasCustomLocation ? "Using custom work location."
                    : null;
                _selectedNote.Visible = note != null;
                if (note != null)
                    _selectedNote.Set(note);
                _clearCustom.Interactable = selected.HasCustomLocation;
            }

            for (int i = 0; i < _rows.Count && i < stations.Count; i++)
            {
                var station = stations[i];
                bool isSelected = station.StableKey == _selectedKey;
                string prefix = isSelected ? "> " : "  ";
                string status = station.HasCustomLocation ? "custom" : station.Projected ? "ok" : "failed";
                _rows[i].Set(prefix + station.Id + "  [" + station.TypeName + "]  " + status);
                // Failed rows red, custom rows green (the IMGUI rows were tinted the same way).
                int tint = !station.Projected ? 1 : station.HasCustomLocation ? 2 : 3;
                if (_rowTints[i] != tint)
                {
                    _rowTints[i] = tint;
                    _rows[i].TextColor = tint == 1 ? FailedColor : tint == 2 ? CustomColor : (Color?)null;
                }
            }
        }

        private void Rescan()
        {
            CrewNavigationCoordinator.Instance.RebuildWorkstations();
            RequestRebuild();
        }

        private void ClickRow(int index)
        {
            if (_stations == null || index >= _stations.Count)
                return;
            var station = _stations[index];
            bool selected = station.StableKey == _selectedKey;
            _selectedKey = selected ? null : station.StableKey;
            if (_selectedKey == null)
                ClearMarker();
            else
                ShowMarker(station);
            RequestRebuild();
        }

        private void SetCustomWorkLocation(CrewStation station)
        {
            var context = CrewBoatContextResolver.ResolveAndLog();
            if (context == null || Refs.observerMirror == null)
                return;

            var mapper = new CrewSpaceMapper(context);
            Transform player = Refs.observerMirror.transform;
            Vector3 localPosition = mapper.WorldBoatLocalFromWorld(player.position);
            Vector3 localForward = context.WorldBoat.InverseTransformDirection(player.forward);
            localForward.y = 0f;
            if (localForward.sqrMagnitude < 0.001f)
                localForward = Vector3.forward;

            Quaternion localRotation = Quaternion.LookRotation(localForward.normalized, Vector3.up);
            CrewNavigationCoordinator.Instance.ApplyCustomWorkstationLocation(station, localPosition, localRotation);
            CrewDebugLog.Debug("RuntimeNav", "Set custom workstation location key='" + station.StableKey + "' local=" + Format(localPosition));
            ShowMarker(station);
        }

        private void ClearCustomWorkLocation(CrewStation station)
        {
            string key = station.StableKey;
            CrewNavigationCoordinator.Instance.ClearCustomWorkstationLocation(station);
            var refreshed = CrewNavigationCoordinator.Instance.GetWorkstations().FirstOrDefault(s => s.StableKey == key);
            _selectedKey = refreshed?.StableKey;
            if (refreshed == null)
                ClearMarker();
            else
                ShowMarker(refreshed);
        }

        private void ShowMarker(CrewStation station)
        {
            var context = CrewBoatContextResolver.Resolve();
            if (context == null)
            {
                ClearMarker();
                return;
            }

            bool projected = station.Projected;
            if (_marker == null || _markerKey != station.StableKey || _markerProjected != projected || _marker.transform.parent != context.WorldBoat)
            {
                ClearMarker();
                _marker = GameObject.CreatePrimitive(projected ? PrimitiveType.Cylinder : PrimitiveType.Sphere);
                _marker.name = projected ? "VC_Workstation_Customizer_" + station.Id : "VC_Workstation_Customizer_Failed_" + station.Id;
                _marker.transform.SetParent(context.WorldBoat, false);
                var collider = _marker.GetComponent<Collider>();
                if (collider)
                    Destroy(collider);
                _markerKey = station.StableKey;
                _markerProjected = projected;
            }

            _marker.transform.localPosition = projected ? station.ProjectedLocalStand : station.RequestedLocalStand;
            _marker.transform.localRotation = projected ? station.LocalRotation : Quaternion.identity;
            _marker.transform.localScale = projected ? new Vector3(0.55f, 0.1f, 0.55f) : Vector3.one * 0.4f;

            var renderer = _marker.GetComponent<Renderer>();
            if (renderer)
                renderer.material.color = GetMarkerColor(station);
        }

        private void ClearMarker()
        {
            if (_marker)
                Destroy(_marker);

            _marker = null;
            _markerKey = null;
            _markerProjected = false;
        }

        private static Color GetMarkerColor(CrewStation station)
        {
            if (!station.Projected)
                return Color.red;
            if (station.HasCustomLocation)
                return new Color(0.4f, 1f, 0.45f);
            if (station.TypeName == "helm")
                return Color.green;
            if (station.TypeName == "rope")
                return Color.yellow;
            return Color.cyan;
        }

        private static string Format(Vector3 value)
        {
            return "(" + value.x.ToString("0.000") + ", " + value.y.ToString("0.000") + ", " + value.z.ToString("0.000") + ")";
        }
    }
}
