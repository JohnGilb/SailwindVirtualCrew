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
            internal KitButton Hold, Follow, Stop, GoTo, Return, Home, Send, Load, Sell, Alongside;
        }

        public override string WindowKey => "FlotillaWindow";
        protected override string Title => "Flotilla";
        protected override Rect DefaultRect => new Rect(560, 300, 380, 430);

        private readonly List<Row> _rows = new List<Row>();
        private List<string> _keys = new List<string>();
        private KitSlider _headingSlider;
        private KitDropdown _formation;
        private float _heading;
        private int _days = FlotillaOrderRules.DefaultDays;
        private int _shape;
        // The ship a place is being chosen for, and whether it is to be her home.
        private string _choosing;
        private bool _choosingHome;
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
            _formation = null;
            if (_choosing != null && !_keys.Contains(_choosing))
                _choosing = null;
            if (_choosing != null)
            {
                BuildPlaces(body);
                return;
            }
            if (_keys.Count == 0)
            {
                body.Label("You have no other ship.");
                return;
            }
            // How those that follow keep company (docs/Formations.md).
            _formation = body.Dropdown("Formation", FormationRules.All.Select(FormationRules.Name).ToList(), (int)FlotillaService.Formation,
                i => CrewCommands.SetFlotillaFormation(CommandSource.Player("Flotilla"), FormationRules.All[i]));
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
                var more = body.Row();
                row.GoTo = more.Button("Go to...", () => Choose(ship, home: false));
                row.Return = more.Button("Return home", () => Order(ship, FlotillaOrderKind.ReturnHome));
                var cargo = body.Row();
                row.Load = cargo.Button("Load", () => WorkCargo(ship, load: true));
                row.Sell = cargo.Button("Sell", () => WorkCargo(ship, load: false));
                // Only while she lies off a port the flagship is berthed at, with no berth of her own.
                row.Alongside = body.Button("Come alongside", () =>
                {
                    if (!CrewCommands.FlotillaComeAlongside(CommandSource.Player("Flotilla"), ship, out string reason))
                        NotificationUi.instance?.ShowNotification(reason);
                    _nextRefresh = 0f;
                });
                row.Home = body.Button("", () => Choose(ship, home: true));
                row.Send = body.Button("Send dispatch...", () => FreeMouseMode.OpenConversation(() => DispatchDialog.AskFor(ship)));
                row.Why = body.Label("");
                _rows.Add(row);
            }
        }

        private void Choose(string key, bool home)
        {
            _choosing = key;
            _choosingHome = home;
            _shape++;
        }

        private void BuildPlaces(KitPanel body)
        {
            string ship = _choosing;
            bool home = _choosingHome;
            body.Label(home ? "Where is " + Manager.Vessels.DisplayName(ship) + " at home?" : "Where shall " + Manager.Vessels.DisplayName(ship) + " go?");
            var places = Places(home);
            if (places.Count == 0)
                body.Label(home ? "You have not been to any port yet." : "There is no land on your charts yet, and you have been to no port.");
            ChartRegion? region = null;
            foreach (var place in places)
            {
                if (region != place.Region)
                {
                    body.Space(4);
                    body.Label(ChartRegions.Name(place.Region));
                    region = place.Region;
                }
                string island = place.Key;
                body.Button(place.Name, () =>
                {
                    if (home)
                        CrewCommands.SetHomePort(CommandSource.Player("Flotilla"), ship, island);
                    else
                        Order(ship, FlotillaOrderKind.GoTo, island);
                    Choose(null, false);
                });
            }
            body.Space(4);
            body.Button("Back", () => Choose(null, false));
        }

        internal struct Place
        {
            internal string Key, Name;
            internal ChartRegion Region;
        }

        // The ports the Captain has been to, and for a voyage the land on their charts too.
        internal static List<Place> Places(bool home)
        {
            var places = FlotillaHomes.Visited().Select(i => new Place { Key = LookoutVisibility.GetIslandKey(i), Name = IslandNaming.DisplayName(i) }).ToList();
            if (!home)
                places.AddRange(IslandNaming.Destinations(Manager.NavigatorLog).Where(i => places.All(p => p.Key != i.Key))
                    .Select(i => new Place { Key = i.Key, Name = i.DisplayName }).ToList());
            for (int i = 0; i < places.Count; i++)
                places[i] = new Place { Key = places[i].Key, Name = places[i].Name, Region = IslandNaming.RegionOf(places[i].Key) };
            return places.OrderBy(p => p.Region).ThenBy(p => p.Name).ToList();
        }

        private void Order(string key, FlotillaOrderKind kind) => Order(key, kind, null);

        private void Order(string key, FlotillaOrderKind kind, string place)
        {
            if (!CrewCommands.FlotillaOrder(CommandSource.Player("Flotilla"), key, kind, _heading, _days, out string reason, place))
                NotificationUi.instance?.ShowNotification(reason);
            _nextRefresh = 0f;
        }

        // Her Supercargo's two buttons; the one for what they are doing now stops it.
        private void WorkCargo(string key, bool load)
        {
            var source = CommandSource.Player("Flotilla");
            string reason;
            bool done = RemoteCargo.Loading(key) == load ? CrewCommands.FlotillaStopCargo(source, key, out reason)
                : load ? CrewCommands.FlotillaLoad(source, key, out reason) : CrewCommands.FlotillaSell(source, key, out reason);
            if (!done)
                NotificationUi.instance?.ShowNotification(reason);
            _nextRefresh = 0f;
        }

        protected override void Refresh()
        {
            // The First Officer may have changed it.
            if (_formation != null && !_formation.Open && _formation.Selected != (int)FlotillaService.Formation)
                _formation.Selected = (int)FlotillaService.Formation;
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
                string seen = LastSeen(row.Key);
                if (seen != null)
                    state = seen;
                else if (!string.IsNullOrEmpty(doing))
                    state += "\nNow: " + doing;
                string cargo = RemoteCargo.Doing(row.Key);
                if (cargo != null)
                    state += "\nCargo: " + cargo;
                var working = RemoteCargo.Loading(row.Key);
                row.Load.Visible = row.Sell.Visible = RemoteCargo.SupercargoOf(row.Key) != null;
                row.Alongside.Visible = FlotillaService.CaptainOf(row.Key)?.MayComeAlongside ?? false;
                row.Load.Set(working == true ? "Stop loading" : "Load");
                row.Sell.Set(working == false ? "Stop selling" : "Sell");
                bool inSight = FlotillaService.InSight(row.Key);
                row.Load.Interactable = inSight && working != false;
                row.Sell.Interactable = inSight && working != true;
                string sent = DispatchOffice.Line(row.Key);
                row.State.Set(sent == null ? state : state + "\n" + sent);
                bool answers = FlotillaService.Answers(row.Key, out string why);
                row.Hold.Interactable = row.Follow.Interactable = row.Stop.Interactable = row.GoTo.Interactable = answers;
                string home = FlotillaHomes.Of(row.Key);
                row.Return.Interactable = answers && home != null;
                row.Home.Set("Home port: " + (IslandNaming.FindByKey(home) is IslandHorizon port ? IslandNaming.DisplayName(port) : "none yet"));
                row.Home.Interactable = answers;
                bool away = !inSight;
                row.Send.Visible = away;
                row.Send.Interactable = away && DispatchOffice.Here(out _, out _);
                row.Why.Visible = !answers;
                if (!answers)
                    row.Why.Set(away && !row.Send.Interactable ? why + " A dispatch can be sent from a port." : why);
            }
        }

        // Two ships may have the same name. "BOAT dhow medium (20)" is a dhow medium.
        internal static string NameAndType(string key)
        {
            string name = Manager.Vessels.DisplayName(key);
            var ship = FlotillaShips.Find(key);
            string type = ship ? ship.name.Replace("BOAT ", "").Split('(')[0].Trim() : "";
            return type.Length == 0 || type == name ? name : name + " (" + type + ")";
        }

        // Out of sight, a ship under orders is only known by when she was last seen. Null: in sight, or never sent anywhere.
        private static string LastSeen(string key)
        {
            var seen = OutOfSight(key);
            if (seen == null)
                return null;
            double hours = CrewReactions.GameHoursNow - seen.seenAtHours;
            return "Out of sight. Last seen " + (hours < 1 ? "less than an hour" : hours < 48 ? Mathf.RoundToInt((float)hours) + " h" : Mathf.RoundToInt((float)hours / 24f) + " days")
                + " ago, with orders to " + seen.seenOrder;
        }

        private static FlotillaStateSaveData OutOfSight(string key)
        {
            var captain = FlotillaService.CaptainOf(key);
            return captain == null || captain.InSight || captain.State.seenAtHours <= 0 ? null : captain.State;
        }

        private static string Where(string key)
        {
            var seen = OutOfSight(key);
            if (seen != null)
                return Towards(FloatingOriginManager.instance.RealPosToShiftingPos(new Vector3(seen.seenX, 0f, seen.seenZ)));
            var ship = FlotillaShips.Find(key);
            return ship ? Towards(ship.position) : "";
        }

        private static string Towards(Vector3 place)
        {
            var captain = Camera.main;
            if (!captain)
                return "";
            Vector3 off = place - captain.transform.position;
            off.y = 0f;
            float bearing = RemoteCourse.Compass(Mathf.Atan2(off.x, off.z) * Mathf.Rad2Deg);
            float metres = off.magnitude;
            return ": " + (metres < 1000f ? Mathf.RoundToInt(metres / 10f) * 10 + " m " : (metres / 1000f).ToString("F1") + " km ") + CompassWords.Point16(bearing);
        }

        private static string Degrees(float heading) => Mathf.RoundToInt(heading).ToString("000") + "°";
    }
}
