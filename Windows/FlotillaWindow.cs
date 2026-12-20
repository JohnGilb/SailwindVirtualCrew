using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>The Captain's other ships (docs/Flotilla.md): where each is, what she is doing, and orders for her.</summary>
    public sealed class FlotillaWindow : KitWindow
    {
        private const float HeadingStep = 5f;
        private const float StateSeconds = 0.5f;

        private sealed class Row
        {
            internal string Key;
            internal KitLabel Name, State, Why;
            internal KitButton Hold, Follow, Stop;
        }

        public override string WindowKey => "FlotillaWindow";
        protected override string Title => "Flotilla";
        protected override Rect DefaultRect => new Rect(560, 300, 380, 430);

        private readonly List<Row> _rows = new List<Row>();
        private List<string> _keys = new List<string>();
        private KitSlider _headingSlider;
        private float _heading;
        private int _days = FlotillaOrderRules.DefaultDays;
        private int _shape;
        private float _nextLook, _nextRefresh;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        protected override int StructureVersion
        {
            get
            {
                if (Time.unscaledTime >= _nextLook)
                {
                    _nextLook = Time.unscaledTime + 1f;
                    var keys = VesselIdentity.OwnedVessels().Select(VesselIdentity.KeyFor)
                        .Where(k => !string.IsNullOrEmpty(k) && k != Manager.CurrentVesselKey).Distinct().ToList();
                    if (!keys.SequenceEqual(_keys))
                    {
                        _keys = keys;
                        _shape++;
                    }
                }
                return _shape;
            }
        }

        protected override void Build(KitPanel body)
        {
            _rows.Clear();
            _nextRefresh = 0f;
            _headingSlider = null;
            if (_keys.Count == 0)
            {
                body.Label("You have no other ship.");
                return;
            }
            _headingSlider = body.Slider("Heading", 0f, 360f / HeadingStep - 1f, _heading / HeadingStep,
                v => _heading = Mathf.Round(v) * HeadingStep, v => Degrees(v * HeadingStep), wholeNumbers: true);
            body.Button("Same heading as this ship", () =>
            {
                var ship = CrewBoatContextResolver.GetActiveTopBoat();
                if (ship)
                    _headingSlider.Value = (_heading = Mathf.Round(ship.eulerAngles.y / HeadingStep) * HeadingStep % 360f) / HeadingStep;
            });
            body.Slider("For", FlotillaOrderRules.MinDays, FlotillaOrderRules.MaxDays, _days,
                v => _days = Mathf.RoundToInt(v), v => Mathf.RoundToInt(v) == 1 ? "1 day" : Mathf.RoundToInt(v) + " days", wholeNumbers: true);
            foreach (string key in _keys)
            {
                string ship = key;
                body.Space(6);
                var row = new Row { Key = key, Name = body.Label(""), State = body.Label("") };
                var buttons = body.Row();
                row.Hold = buttons.Button("", () => Order(ship, FlotillaOrderKind.HoldHeading));
                row.Follow = buttons.Button("Follow me", () => Order(ship, FlotillaOrderKind.Follow));
                row.Stop = buttons.Button("Stop", () => Order(ship, FlotillaOrderKind.Stop));
                row.Why = body.Label("");
                _rows.Add(row);
            }
        }

        private void Order(string key, FlotillaOrderKind kind)
        {
            if (!CrewCommands.FlotillaOrder(CommandSource.Player("Flotilla"), key, kind, _heading, _days, out string reason))
                NotificationUi.instance?.ShowNotification(reason);
            _nextRefresh = 0f;
        }

        protected override void Refresh()
        {
            foreach (var row in _rows)
                row.Hold.Set("Hold " + Degrees(_heading));
            if (Time.unscaledTime < _nextRefresh)
                return;
            _nextRefresh = Time.unscaledTime + StateSeconds;
            foreach (var row in _rows)
            {
                row.Name.Set(NameAndType(row.Key) + Where(row.Key));
                var order = FlotillaService.OrderOf(row.Key);
                string state = "Orders: " + FlotillaService.Describe(order);
                int? left = FlotillaOrderRules.DaysLeft(order, CrewReactions.GameHoursNow);
                if (left.HasValue)
                    state += ", " + (left == 1 ? "1 day" : left + " days") + " left";
                string doing = order != null ? FlotillaService.CaptainOf(row.Key)?.Doing : null;
                if (!string.IsNullOrEmpty(doing))
                    state += "\nNow: " + doing;
                row.State.Set(state);
                bool answers = FlotillaService.Answers(row.Key, out string why);
                row.Hold.Interactable = row.Follow.Interactable = row.Stop.Interactable = answers;
                row.Why.Visible = !answers;
                if (!answers)
                    row.Why.Set(why);
            }
        }

        // Two ships may have the same name. "BOAT dhow medium (20)" is a dhow medium.
        private static string NameAndType(string key)
        {
            string name = Manager.Vessels.DisplayName(key);
            var ship = FlotillaShips.Find(key);
            string type = ship ? ship.name.Replace("BOAT ", "").Split('(')[0].Trim() : "";
            return type.Length == 0 || type == name ? name : name + " (" + type + ")";
        }

        private static string Where(string key)
        {
            var ship = FlotillaShips.Find(key);
            var captain = Camera.main;
            if (!ship || !captain)
                return "";
            Vector3 off = ship.position - captain.transform.position;
            float bearing = RemoteCourse.Compass(Mathf.Atan2(off.x, off.z) * Mathf.Rad2Deg);
            float metres = off.magnitude;
            return ": " + (metres < 1000f ? Mathf.RoundToInt(metres / 10f) * 10 + " m " : (metres / 1000f).ToString("F1") + " km ") + CompassWords.Point16(bearing);
        }

        private static string Degrees(float heading) => Mathf.RoundToInt(heading).ToString("000") + "°";
    }
}
