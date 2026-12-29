using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The Captain's other ships under orders (docs/Flotilla.md): takes the orders, keeps a <see cref="RemoteCaptain"/> for each
    /// ship that has one, and hands her over when the Captain boards. The orders themselves live in the ships' records.
    /// </summary>
    internal static class FlotillaService
    {
        /// <summary>The heel limit goes this slowly once the Captain is aboard.</summary>
        private const float FadeSeconds = 10f;
        private const float HandOverSeconds = 15f;

        private static readonly Dictionary<string, RemoteCaptain> Captains = new Dictionary<string, RemoteCaptain>();
        private static string _flagship;
        private static float _nextLook, _nextPassing;
        private static RemoteCaptain _boarded;
        private static float _boardedAt;
        // The course the autopilot is to go on with, once her crew are about.
        private static string _handOver;
        private static float _handOverHeading;
        private static string _handOverPlace;

        /// <summary>Whether the flagship berths, for the ships that follow her; and at which port, null when it is none.</summary>
        internal static FlagshipBerth FlagshipBerth { get; private set; } = new FlagshipBerth();
        internal static string FlagshipPort { get; private set; }
        private static Transform _berthOf;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;
        private static double Now => CrewReactions.GameHoursNow;

        internal static RemoteCaptain CaptainOf(string key) => key != null && Captains.TryGetValue(key, out var c) ? c : null;

        /// <summary>Every ship that has a captain now.</summary>
        internal static IEnumerable<RemoteCaptain> All => Captains.Values;

        internal static RemoteCaptain CaptainOf(Transform top)
        {
            if (top)
                foreach (var c in Captains.Values)
                    if (c.Top == top)
                        return c;
            return null;
        }

        /// <summary>The thing is aboard a ship that has a captain (anywhere under her hull). Cheap enough to ask every frame.</summary>
        internal static bool Aboard(Transform thing)
        {
            if (Captains.Count == 0 || !thing)
                return false;
            foreach (var c in Captains.Values)
                if (c.Top && thing.IsChildOf(c.Top))
                    return true;
            return false;
        }

        /// <summary>She is frozen and being reckoned: the game is not to let her go.</summary>
        internal static bool Holds(Transform top)
        {
            var captain = Captains.Count == 0 ? null : CaptainOf(top);
            return captain != null && captain.Holds;
        }

        /// <summary>The Captain can see her, and she the Captain (docs/Flotilla.md, Who can be ordered).</summary>
        internal static bool InSight(string key)
        {
            var captain = CaptainOf(key);
            if (captain != null && captain.InSight)
                return true;
            var ship = captain != null ? captain.Top : FlotillaShips.Find(key);
            return ship && SightRules.InSight(false, DistanceTo(ship));
        }

        internal static FlotillaOrderSaveData OrderOf(string key) =>
            key != null && Manager.Vessels.All.TryGetValue(key, out var d) ? d?.flotillaOrder : null;

        // ------------------------------------------------------------------ orders

        /// <summary>Whether she would take an order now; if not, the reason is for the Captain.</summary>
        internal static bool Answers(string key, out string reason)
        {
            reason = null;
            string name = Manager.Vessels.DisplayName(key);
            var ship = FlotillaShips.Find(key);
            if (!ship)
                reason = "She is not one of your ships.";
            else if (key == Manager.CurrentVesselKey)
                reason = name + " is the ship you are on.";
            else if (!InSight(key))
                reason = name + " is out of sight.";
            else if (ship.GetComponent<BoatDamage>() is BoatDamage damage && damage && damage.sunk)
                reason = name + " has sunk.";
            else
                Crewed(key, FlotillaShips.HourAt(ship), out reason);
            return reason == null;
        }

        /// <summary>She has crew enough to take an order at the hour it is where she lies.</summary>
        internal static bool Crewed(string key, float hour, out string reason) =>
            FlotillaCrewRules.Answers(FlotillaShips.SizeOf(key), FlotillaShips.PostedTo(key).Select(c => c.Role), hour, Manager.Vessels.DisplayName(key), out reason);

        internal static bool Give(string key, FlotillaOrderSaveData order, out string reason)
        {
            if (!Answers(key, out reason))
                return false;
            string name = Manager.Vessels.DisplayName(key);
            if (FlotillaOrderRules.IsVoyage(order) && IslandNaming.FindByKey(order.placeKey) == null)
            {
                reason = order.kind == FlotillaOrderKind.ReturnHome ? name + " has no home port yet." : "There is no such place.";
                return false;
            }
            // At a port near by they find their own way out; she is asked to be cast off anywhere else.
            var ship = FlotillaShips.Find(key);
            if (FlotillaOrderRules.UnderWay(order) && RemoteCaptain.Moored(ship.GetComponent<BoatMooringRopes>()) && !RemoteCaptain.PortAbout(ship))
            {
                reason = name + " is moored. Cast off her lines first.";
                return false;
            }
            DispatchOffice.Overtaken(key);
            Take(key, order);
            Say(name + ": " + Describe(order) + ", aye.");
            CrewDebugLog.Info("Flotilla", name + " ordered: " + Describe(order) + ".");
            return true;
        }

        private static void Take(string key, FlotillaOrderSaveData order)
        {
            var record = Manager.Vessels.GetOrCreate(key);
            record.flotillaOrder = order;
            if (record.flotillaState != null)
                record.flotillaState.lostAtHours = 0;
            _nextLook = 0f;
        }

        /// <summary>A dispatch has come, and somebody has read it.</summary>
        internal static void Read(DispatchSaveData dispatch)
        {
            if (dispatch.vesselKey == Manager.CurrentVesselKey)
                return;
            string name = Manager.Vessels.DisplayName(dispatch.vesselKey);
            var order = MakeOrder(dispatch.vesselKey, dispatch.kind, dispatch.heading, dispatch.days, dispatch.placeKey, Now);
            Take(dispatch.vesselKey, order);
            CrewDebugLog.Info("Flotilla", name + " has read dispatch " + dispatch.number + ": " + Describe(order) + ".");
            if (InSight(dispatch.vesselKey) && !GameState.sleeping)
                Say(name + " has your dispatch: " + Describe(order) + ".");
        }

        internal static FlotillaOrderSaveData MakeOrder(string key, FlotillaOrderKind kind, float heading, int days, string place, double now)
        {
            switch (kind)
            {
                case FlotillaOrderKind.HoldHeading: return FlotillaOrderRules.HoldHeading(heading, days, now);
                case FlotillaOrderKind.Follow: return FlotillaOrderRules.Follow(NextPlace(key));
                case FlotillaOrderKind.GoTo: return FlotillaOrderRules.GoTo(place, FlotillaPorts.IsPort(place), days, now);
                case FlotillaOrderKind.ReturnHome: return FlotillaOrderRules.ReturnHome(FlotillaHomes.Of(key));
                default: return FlotillaOrderRules.Stop(days, now);
            }
        }

        private static string PlaceName(string placeKey)
        {
            var island = IslandNaming.FindByKey(placeKey);
            return island ? IslandNaming.DisplayName(island) : "a place nobody knows";
        }

        /// <summary>Where other ships of the flotilla lie at anchor, or mean to.</summary>
        internal static IEnumerable<SeaPoint> BerthsTaken(RemoteCaptain but)
        {
            foreach (var c in Captains.Values)
                if (c != but && c.BerthTaken.HasValue)
                    yield return c.BerthTaken.Value;
            foreach (var ship in FlotillaSea.Ships)
                if (ship != null && ship.Root && ship.Root != but.Top && ship.Root.GetComponent<BoatRefs>() && SeaRules.Far(ship.Ship.VelocityX, ship.Ship.VelocityZ) < 0.3f)
                    yield return new SeaPoint(ship.Ship.X, ship.Ship.Z);
        }

        /// <summary>
        /// For the harness: hulls that count as lying in the harbour, in world x, z (<see cref="Core.Docking.MooredVessel"/>), so a
        /// scenario can fill a port's berths without bringing ships in. Empty in play.
        /// </summary>
        internal static readonly List<SailwindVirtualCrew.Core.Docking.MooredVessel> HarnessTaken = new List<SailwindVirtualCrew.Core.Docking.MooredVessel>();

        /// <summary>The berths other ships of the flotilla, and the flagship, are on their way to, measured from <paramref name="origin"/>.</summary>
        internal static IEnumerable<SailwindVirtualCrew.Core.Docking.MooredVessel> DocksTaken(RemoteCaptain but, Vector3 origin)
        {
            foreach (var v in HarnessTaken)
                yield return new SailwindVirtualCrew.Core.Docking.MooredVessel { X = v.X - origin.x, Z = v.Z - origin.z, Heading = v.Heading, HalfLength = v.HalfLength, HalfWidth = v.HalfWidth };
            foreach (var c in Captains.Values)
                if (c != but && c.DockTaken(origin) is SailwindVirtualCrew.Core.Docking.MooredVessel taken)
                    yield return taken;
            var flagship = DockingOrder.Current?.BerthAhead(origin);
            if (flagship.HasValue)
                yield return flagship.Value;
        }

        internal static string Describe(FlotillaOrderSaveData order)
        {
            if (order == null || order.kind == FlotillaOrderKind.None) return "no orders";
            if (order.kind == FlotillaOrderKind.HoldHeading) return "hold " + Mathf.RoundToInt(order.heading).ToString("000") + "°";
            if (FlotillaOrderRules.BerthsWithFlagship(order))
                return "follow you, " + (order.docked ? "made fast" : order.arrived ? "lying" : "berthing") + (order.placeKey == null ? " where you are" : " at " + PlaceName(order.placeKey)) + " until you leave" + Tide(order);
            if (order.kind == FlotillaOrderKind.Follow)
                return Formation == FlotillaFormation.Wedge ? "follow you, " + FormationRules.Where(order.place) + (Folded ? " (in line near land)" : "")
                    : order.place > 1 ? "follow you, " + Ordinal(order.place) + " in line" : "follow you";
            if (FlotillaOrderRules.IsVoyage(order))
                return (order.arrived ? "lie at " : order.kind == FlotillaOrderKind.ReturnHome ? "return home to " : "go to ") + PlaceName(order.placeKey) + Tide(order);
            return order.finished ? "waiting for orders" : "stop";
        }

        // Waiting for the tide to berth.
        private static string Tide(FlotillaOrderSaveData order) => order.docksAtHours > 0 ? ", docking " + SailwindVirtualCrew.Core.Docking.TideWait.In(order.docksAtHours - Now) : "";

        private static string Ordinal(int place) => place == 2 ? "second" : place == 3 ? "third" : place + "th";

        /// <summary>The place in the line astern she would get: the one she has, or the last.</summary>
        internal static int NextPlace(string key)
        {
            var order = OrderOf(key);
            return order != null && order.kind == FlotillaOrderKind.Follow ? order.place : Line().Count + 1;
        }

        private static List<RemoteCaptain> Line() =>
            Captains.Values.Where(c => c.Order != null && c.Order.kind == FlotillaOrderKind.Follow).OrderBy(c => c.Order.place).ToList();

        /// <summary>The longest ship of the line, the flagship's included (metres).</summary>
        internal static float LongestInLine { get; private set; }

        // ------------------------------------------------------------------ formation (docs/Formations.md)

        /// <summary>The wedge's water ahead is looked over this often (seconds).</summary>
        private const float FoldLookSeconds = 2f;
        /// <summary>Less water than this anywhere in the wedge's way, and it folds into line (metres).</summary>
        private const float FoldDepth = 8f;
        /// <summary>Soundings for the wedge's way are this far apart (metres).</summary>
        private const float FoldStep = 100f;

        /// <summary>The Captain's choice of formation.</summary>
        internal static FlotillaFormation Formation => Manager?.Settings.Flotilla.Formation ?? FlotillaFormation.Line;
        /// <summary>The line the wedge is laid out along.</summary>
        internal static readonly FormationAxis Axis = new FormationAxis();
        private static readonly FormationFold Fold = new FormationFold();
        /// <summary>The wedge sails as a line just now, for land ahead.</summary>
        internal static bool Folded => Formation == FlotillaFormation.Wedge && Fold.Folded;
        /// <summary>The followers keep their places in the wedge just now.</summary>
        internal static bool InWedge => Formation == FlotillaFormation.Wedge && !Fold.Folded;
        private static bool _wasWedge;
        private static int _axisTurns = -1, _flagshipsTaken = -1;
        private static float _lastDress, _nextFoldLook;
        private static string _lineKeys = "";

        /// <summary>The Captain chose another formation: the places are given out afresh for it.</summary>
        internal static void SetFormation(FlotillaFormation formation)
        {
            if (Manager == null || Manager.Settings.Flotilla.Formation == formation)
                return;
            Manager.Settings.Flotilla.Formation = formation;
            Fold.Reset();
            _nextPassing = 0f;
            CrewDebugLog.Info("Flotilla", "Formation: " + FormationRules.Name(formation) + ".");
        }

        // ------------------------------------------------------------------ keeping together (docs/Flotilla.md)

        /// <summary>The speed the flagship would hold for her followers (whatever the policy says: it is shown either way).</summary>
        internal static readonly FlotillaPace Pace = new FlotillaPace();
        private static float _lastPace;
        private static string _waitedFor;

        /// <summary>The First Officer's Followers policy: the flagship waits for stragglers.</summary>
        internal static bool KeepTogether => Manager?.Settings.Flotilla.KeepTogether ?? false;

        internal static void SetKeepTogether(bool keep)
        {
            if (Manager == null || Manager.Settings.Flotilla.KeepTogether == keep)
                return;
            Manager.Settings.Flotilla.KeepTogether = keep;
            CrewDebugLog.Info("Flotilla", "Followers: " + (keep ? "keep together" : "leave stragglers") + ".");
        }

        /// <summary>Any of the Captain's ships is following the flagship.</summary>
        internal static bool HasFollowers => Captains.Values.Any(c => c.Order != null && c.Order.kind == FlotillaOrderKind.Follow);

        /// <summary>
        /// The flagship is being docked (from looking the island over on) or put to sea: her sails are the order's, and the
        /// flotilla is not waited for.
        /// </summary>
        internal static bool FlagshipManoeuvring =>
            (DockingOrder.Current?.Now ?? DockingOrder.Stage.None) > DockingOrder.Stage.Underway || (PutToSeaOrder.Current?.Active ?? false);

        /// <summary>
        /// The speed the flagship is to hold so her followers catch up (m/s); null when the policy is off, nobody lags, or she
        /// is docking or putting to sea.
        /// </summary>
        internal static float? PaceWanted => KeepTogether && HasFollowers && !FlagshipManoeuvring ? Pace.Wanted : null;

        /// <summary>The ship the flagship waits for most, by name; null when none.</summary>
        internal static string WaitedFor => PaceWanted.HasValue ? _waitedFor : null;

        private static void KeepPace()
        {
            float dt = _lastPace > 0f ? Mathf.Clamp(Time.time - _lastPace, 0f, 10f) : 1f;
            _lastPace = Time.time;
            var line = Line();
            var followers = line.Select(c => new PaceFollower
            {
                Key = c.Key,
                Behind = c.Behind,
                Speed = c.Speed,
                Spare = c.Sails?.Spare ?? false,
                Following = c.Top && !c.InPassage && (c.Following == FollowState.Track || c.Following == FollowState.Cut
                    || c.Following == FollowState.Join || c.Following == FollowState.Station),
            }).ToList();
            bool was = Pace.Waiting;
            Pace.Update(followers, dt, FlotillaSea.FlagshipSpeed);
            _waitedFor = Pace.WaitingFor >= 0 ? Manager.Vessels.DisplayName(line[Pace.WaitingFor].Key) : null;
            if (Pace.Waiting != was && KeepTogether)
                CrewDebugLog.Info("Flotilla", Pace.Waiting
                    ? "Keeping together: waiting for " + _waitedFor + " (" + line[Pace.WaitingFor].Behind.ToString("F0") + " m short of her station); the flagship holds "
                      + Pace.Wanted.Value.ToString("F1") + " m/s."
                    : "Keeping together: all in their places.");
        }

        /// <summary>The spacing between places now.</summary>
        internal static float Spacing => FollowRules.Spacing(FlotillaSea.FlagshipSpeed, LongestInLine);

        // When a ship leaves the line the others move up; once a minute one who has got ahead of the next takes her place.
        // In the wedge the places go by where the ships are (docs/Formations.md, section 3).
        private static void DressLine()
        {
            var line = Line();
            float dt = _lastDress > 0f ? Mathf.Clamp(Time.time - _lastDress, 0f, 10f) : 1f;
            _lastDress = Time.time;
            string keys = string.Join(",", line.Select(c => c.Key).OrderBy(k => k).ToArray());
            bool joined = keys != _lineKeys;
            _lineKeys = keys;
            if (Formation == FlotillaFormation.Line || !InWedge && !joined)
                for (int i = 0; i < line.Count; i++)
                    line[i].Order.place = i + 1;
            float longest = FlotillaSea.Flagship?.Ship.HalfLength ?? 0f;
            foreach (var c in line)
                longest = Mathf.Max(longest, FlotillaSea.Find(c.Top)?.Ship.HalfLength ?? 0f);
            LongestInLine = 2f * longest;
            if (Formation == FlotillaFormation.Wedge)
            {
                DressWedge(line, joined, dt);
                return;
            }
            if (_wasWedge && line.Count > 0 && FlotillaSea.Flagship != null)
            {
                // Out of the wedge into line: the places by where they are along the track.
                float spacing = Spacing, heading = FlotillaSea.Flagship.Ship.Heading;
                Give(line, FormationRules.Assign(line.Select(c => Where(c).x).ToList(), line.Select(c => Where(c).y).ToList(), (int place, out float px, out float pz) =>
                    FlotillaSea.Track.At(FlotillaSea.Track.Sailed - place * spacing, heading, out px, out pz)));
            }
            _wasWedge = false;
            if (Time.time < _nextPassing)
                return;
            _nextPassing = Time.time + 60f;
            float half = FollowRules.Spacing(FlotillaSea.FlagshipSpeed, LongestInLine) / 2f;
            for (int i = 0; i + 1 < line.Count; i++)
                if (line[i].Along is float before && line[i + 1].Along is float after && after > before + half)
                {
                    line[i].Order.place = i + 2;
                    line[i + 1].Order.place = i + 1;
                    break;
                }
        }

        private static void DressWedge(List<RemoteCaptain> line, bool joined, float dt)
        {
            var flagship = FlotillaSea.Flagship;
            if (flagship == null)
                return;
            float spacing = Spacing;
            if (FlotillaSea.FlagshipsTaken != _flagshipsTaken)
            {
                _flagshipsTaken = FlotillaSea.FlagshipsTaken;
                Axis.Start(flagship.Ship.Heading);
                Fold.Reset();
                joined = true;
            }
            var ship = flagship.Ship;
            float course = ship.Speed > FormationAxis.Moving ? SeaRules.Bearing(ship.VelocityX, ship.VelocityZ) : ship.Heading;
            Axis.Update(course, FlotillaSea.FlagshipSpeed, FormationRules.Reach(line.Count, spacing), dt);
            if (Time.time >= _nextFoldLook)
            {
                _nextFoldLook = Time.time + FoldLookSeconds;
                bool was = Fold.Folded;
                Fold.Update(LandAhead(line.Count, spacing), FoldLookSeconds);
                if (Fold.Folded != was)
                    CrewDebugLog.Info("Flotilla", Fold.Folded ? "Land ahead: the wedge falls into line." : "Clear water: the wedge spreads out again.");
            }
            if (line.Count == 0)
                return;
            List<float> x = line.Select(c => Where(c).x).ToList(), z = line.Select(c => Where(c).y).ToList();
            if (!InWedge)
            {
                // Folded: in line, the places by where they are along the track, once on folding and as ships come and go.
                if (_wasWedge || joined)
                    Give(line, FormationRules.Assign(x, z, (int place, out float px, out float pz) =>
                        FlotillaSea.Track.At(FlotillaSea.Track.Sailed - place * spacing, ship.Heading, out px, out pz)));
                _wasWedge = false;
                return;
            }
            FormationRules.PlaceAt station = (int place, out float px, out float pz) => FormationRules.Station(ship.X, ship.Z, Axis.Heading, place, spacing, out px, out pz);
            if (!_wasWedge || joined || Axis.Turns != _axisTurns)
                Give(line, FormationRules.Assign(x, z, station));
            else if (Time.time >= _nextPassing)
            {
                // Once a minute, if a ship is held up behind another on her way to her place.
                _nextPassing = Time.time + 60f;
                var better = FormationRules.Better(x, z, line.Select(c => c.Order.place).ToList(), station);
                if (better != null)
                    Give(line, better);
            }
            _wasWedge = true;
            _axisTurns = Axis.Turns;
        }

        private static Vector2 Where(RemoteCaptain c)
        {
            var contact = FlotillaSea.Find(c.Top);
            return contact != null ? new Vector2(contact.Ship.X, contact.Ship.Z) : FlotillaSea.Place(c.Top.position);
        }

        private static void Give(List<RemoteCaptain> line, int[] places)
        {
            for (int i = 0; i < line.Count; i++)
                if (line[i].Order.place != places[i])
                {
                    CrewDebugLog.Debug("Flotilla", line[i].Key + " takes place " + places[i] + " (" + FormationRules.Name(Formation) + ").");
                    line[i].Order.place = places[i];
                    line[i].Replaced();
                }
        }

        // Shoal water or land anywhere in the wedge's way, from astern of its last rank to well ahead of the flagship.
        private static bool LandAhead(int ships, float spacing)
        {
            var flagship = FlotillaSea.Flagship;
            if (ships == 0 || flagship == null || !flagship.Root)
                return false;
            float reach = FormationRules.Reach(ships, spacing), half = FormationRules.Width(ships, spacing) / 2f + FoldStep;
            if (!SeaBed.LandNear(flagship.Root.position, FormationRules.FoldLook + reach + half))
                return false;
            float sin = Mathf.Sin(Axis.Heading * Mathf.Deg2Rad), cos = Mathf.Cos(Axis.Heading * Mathf.Deg2Rad);
            for (float ahead = -reach; ahead <= FormationRules.FoldLook; ahead += FoldStep)
                for (float side = -half; side <= half; side += FoldStep)
                {
                    Vector3 at = FlotillaSea.World(flagship.Ship.X + ahead * sin + side * cos, flagship.Ship.Z + ahead * cos - side * sin);
                    if (SeaBed.Depth(at.x, at.z) < FoldDepth)
                        return true;
                }
            return false;
        }

        /// <summary>Whether the first of two ships under way is the one to keep clear: the one further back, or the later by name.</summary>
        internal static bool GivesWay(RemoteCaptain a, RemoteCaptain b)
        {
            int Rank(RemoteCaptain c) => c.Order != null && c.Order.kind == FlotillaOrderKind.Follow ? c.Order.place : int.MaxValue;
            int x = Rank(a), y = Rank(b);
            return x != y ? x > y : string.CompareOrdinal(a.Key, b.Key) > 0;
        }

        /// <summary>She can't go on with her order: she stops, and the Captain is told why.</summary>
        internal static void GiveUp(string key, string why)
        {
            var given = OrderOf(key);
            var waiting = FlotillaOrderRules.Waiting(Now, given?.kind ?? FlotillaOrderKind.None, why);
            waiting.place = given?.place ?? 0;
            Manager.Vessels.GetOrCreate(key).flotillaOrder = waiting;
            if (CaptainOf(key)?.Tells("she stopped, as " + why) != false)
                Say(Manager.Vessels.DisplayName(key) + " has stopped: " + why + ".");
            CrewDebugLog.Info("Flotilla", Manager.Vessels.DisplayName(key) + " gave up her order: " + why + ".");
        }

        /// <summary>Something for the Captain: now if she is in sight, else when she is next.</summary>
        internal static void Tell(string key, string what)
        {
            if (CaptainOf(key)?.Tells(what) != false)
                Say(Manager.Vessels.DisplayName(key) + ": " + what + ".");
            CrewDebugLog.Info("Flotilla", Manager.Vessels.DisplayName(key) + ": " + what + ".");
        }

        internal static float DistanceTo(Transform ship)
        {
            var captain = Camera.main;
            return captain ? Vector3.Distance(ship.position, captain.transform.position) : float.MaxValue;
        }

        /// <summary>She is sailing under orders and can't spare them.</summary>
        internal static bool Needs(Crewman c, string key)
        {
            var order = OrderOf(key);
            if (c == null || order == null || !FlotillaOrderRules.UnderWay(order) || key == Manager.CurrentVesselKey)
                return false;
            var left = FlotillaShips.PostedTo(key).Where(x => x != c).Select(x => x.Role);
            return FlotillaCrewRules.Missing(FlotillaShips.SizeOf(key), left).Count > 0;
        }

        internal static void Say(string text) => NotificationUi.instance?.ShowNotification(text);

        // ------------------------------------------------------------------ the loop

        internal static void Tick()
        {
            if (!GameState.playing || GameState.currentlyLoading || Manager == null)
                return;
            // Boarding is seen at once, before the crew's own scan of her.
            var aboard = GameState.currentBoat ? GameState.currentBoat.parent : null;
            if (Time.time >= _nextLook || aboard && Captains.Values.Any(c => c.Top == aboard))
            {
                _nextLook = Time.time + 1f;
                Look();
            }
            if (Captains.Count > 0 && FlotillaSea.Tick())
            {
                SeaBed.Tick(Captains.Values.Where(c => c.Top).Select(c => c.Top.position).ToList());
                DressLine();
                KeepPace();
                WatchBerth();
            }
            else if (Captains.Count == 0)
            {
                Pace.Reset();
                // Nobody watches the flagship now: she may leave this berth and make fast at another port before anybody follows her
                // again, who would then look for a berth at the first.
                if (_berthOf)
                {
                    _berthOf = null;
                    FlagshipBerth = new FlagshipBerth();
                    FlagshipPort = null;
                }
            }
            // One ship plans her sails at a time.
            RemoteCaptain planning = Captains.Values.FirstOrDefault(c => c.Sails.Planning);
            foreach (var captain in Captains.Values)
            {
                captain.Tick(captain == planning);
                RemoteLog.Tick(captain);
            }
        }

        private static void WatchBerth()
        {
            var flagship = FlotillaSea.Flagship;
            if (flagship == null || !flagship.Root)
                return;
            if (_berthOf != flagship.Root)
            {
                _berthOf = flagship.Root;
                FlagshipBerth = new FlagshipBerth();
            }
            if (GameState.currentShipyard)
            {
                FlagshipBerth.InShipyard();
                return;
            }
            bool docking = DockingOrder.Current?.BerthAhead(Vector3.zero) != null, joined = FlagshipBerth.Joins;
            FlagshipBerth.Update(Time.time, docking, FlotillaSea.FlagshipMoored, PutToSeaOrder.Current?.Active ?? false, flagship.Ship.X, flagship.Ship.Z);
            if (FlagshipBerth.Joins && !joined)
                FlagshipPort = FlotillaPorts.Near(flagship.Root.position);
        }

        /// <summary>One after another: those before her in the line are to be out of the port first.</summary>
        internal static bool WaitsToLeave(RemoteCaptain captain) => Captains.Values.Any(c => c != captain && c.LeavingPort && c.Order != null && c.Order.place < captain.Order.place
            && Vector3.Distance(c.Top.position, captain.Top.position) < FlotillaPorts.DocksWithin);

        internal static void FixedTick()
        {
            foreach (var captain in Captains.Values)
                captain.FixedTick();
            RemoteWeight.FixedTick();
            if (_boarded == null)
                return;
            float left = 1f - (Time.time - _boardedAt) / FadeSeconds;
            if (left <= 0f || !_boarded.Body)
                _boarded = null;
            else if (!_boarded.Body.isKinematic)
                RemoteCaptain.HoldHeel(_boarded.Top, _boarded.Body, left * 0.99f);
        }

        private static void Look()
        {
            var top = CrewBoatContextResolver.GetActiveTopBoat();
            string flagship = VesselIdentity.KeyFor(top);
            if (flagship != null && flagship != _flagship)
            {
                string left = _flagship;
                _flagship = flagship;
                Board(flagship);
                if (left != null)
                    Leave(left);
            }
            HandOver();
            RemoteWeight.Tick(_flagship);
            FlotillaHomes.Tick();
            DispatchOffice.Tick();

            foreach (var pair in Manager.Vessels.All.ToList())
            {
                var order = pair.Value?.flotillaOrder;
                if (order == null || pair.Key == _flagship)
                    continue;
                MindOrder(pair.Key, pair.Value, order);
                if (!Captains.ContainsKey(pair.Key))
                    Appoint(pair.Key);
            }
            foreach (var captain in Captains.Values.ToList())
                if (!captain.Top || captain.Order == null || captain.Key == _flagship || !VesselIdentity.IsOwned(captain.Top))
                    Dismiss(captain);
        }

        // Her time is up, or she had to give up: she waits, makes for home, or takes it up again.
        private static void MindOrder(string key, VesselSaveData record, FlotillaOrderSaveData order)
        {
            switch (OutOfSightRules.Next(order, InSight(key), record.flotillaState?.seenAtHours ?? 0, FlotillaHomes.Known(key), Now))
            {
                case NextStep.WaitForOrders:
                    record.flotillaOrder = FlotillaOrderRules.Waiting(Now);
                    if (CaptainOf(key)?.Tells("her time was up, and she waits for orders") != false)
                        Say(Manager.Vessels.DisplayName(key) + " has finished her order, and waits for the next.");
                    break;
                case NextStep.GoHome:
                    record.flotillaOrder = FlotillaOrderRules.ReturnHome(FlotillaHomes.Of(key));
                    Tell(key, "with no orders she could carry out, she made for home");
                    break;
                case NextStep.TakeUpAgain:
                    record.flotillaOrder = FlotillaOrderRules.Follow(order.place > 0 ? order.place : Line().Count + 1);
                    Tell(key, "she sees you again, and follows");
                    break;
            }
        }

        private static void Appoint(string key)
        {
            var ship = FlotillaShips.Find(key);
            if (!ship || !ship.GetComponent<Rigidbody>())
                return;
            // The game may have switched her off, 10 km away.
            if (!ship.gameObject.activeSelf)
                ship.gameObject.SetActive(true);
            var rig = VesselScanner.Read(ship, CrewBoatContextResolver.ResolveWorldBoatFromTopBoat(ship));
            if (rig != null)
                Captains[key] = new RemoteCaptain(key, ship, rig);
        }

        private static void Dismiss(RemoteCaptain captain)
        {
            captain.Release();
            Captains.Remove(captain.Key);
        }

        // ------------------------------------------------------------------ boarding and leaving

        private static void Board(string key)
        {
            DispatchOffice.Overtaken(key);
            var captain = CaptainOf(key);
            var order = OrderOf(key);
            // Among the quays she is left to the Captain.
            bool inHarbour = captain != null && captain.InHarbourWaters;
            if (captain != null)
            {
                Dismiss(captain);
                _boarded = captain;
                _boardedAt = Time.time;
            }
            if (order == null)
                return;
            var record = Manager.Vessels.GetOrCreate(key);
            record.flotillaOrder = null;
            record.flotillaState = record.flotillaState?.Boarded();
            if (captain == null || inHarbour || !FlotillaOrderRules.UnderWay(order) || order.kind == FlotillaOrderKind.Follow)
                return;
            _handOver = key;
            _handOverPlace = FlotillaOrderRules.IsVoyage(order) ? order.placeKey : null;
            _handOverHeading = _handOverPlace != null ? captain.Heading : order.heading;
        }

        // The pilot goes on with her heading, once the crew have been counted aboard.
        private static void HandOver()
        {
            if (_handOver == null)
                return;
            if (_handOver != _flagship || Time.time - _boardedAt > HandOverSeconds)
            {
                _handOver = null;
                return;
            }
            var pilot = Autopilot.Instance;
            if (Manager.CurrentVesselKey != _handOver || pilot == null || Manager.AllSails.Count == 0)
                return;
            if (Manager.ActivePilotTask == null)
                Manager.StartPilot(Manager.FreshestCrewman(ShipRole.Pilot));
            if (Manager.ActivePilotTask == null)
                return;
            _handOver = null;
            // Her own officers go on to the place, if it is on the chart and there are officers to do it.
            if (_handOverPlace != null && Manager.CanSetFirstOfficerDestination
                && IslandNaming.Destinations(Manager.NavigatorLog).FirstOrDefault(i => i.Key == _handOverPlace) is ChartIsland chart
                && CrewCommands.SetDestination(CommandSource.Crew("Flotilla"), chart.Key, chart.DisplayName, chart.Latitude, chart.Longitude))
                return;
            // The autopilot counts its headings from the hull's side (Autopilot.GetCompassHeading).
            pilot.SetPlayerTarget(_handOverHeading - 90f);
            pilot.Engage();
        }

        // The ship left behind lies to, if there are hands enough to do it. One made fast or at anchor is safe as she is.
        private static void Leave(string key)
        {
            var ship = FlotillaShips.Find(key);
            var ropes = ship ? ship.GetComponent<BoatMooringRopes>() : null;
            if (!ship || ropes && ropes.AnyRopeMoored() || OrderOf(key) != null
                || FlotillaCrewRules.Missing(FlotillaShips.SizeOf(key), FlotillaShips.PostedTo(key).Select(c => c.Role)).Count > 0)
                return;
            Manager.Vessels.GetOrCreate(key).flotillaOrder = FlotillaOrderRules.Stop(FlotillaOrderRules.DefaultDays, Now);
            Say(Manager.Vessels.DisplayName(key) + " lies to, waiting for orders.");
        }

        /// <summary>A load, or the mod stopping: every ship is let go. The orders stay in their records.</summary>
        internal static void Reset()
        {
            foreach (var captain in Captains.Values.ToList())
                Dismiss(captain);
            _flagship = _handOver = null;
            _boarded = null;
            _nextLook = _nextPassing = 0f;
            Axis.Reset();
            Fold.Reset();
            _wasWedge = false;
            _axisTurns = _flagshipsTaken = -1;
            _lastDress = _nextFoldLook = 0f;
            _lineKeys = "";
            _berthOf = null;
            FlagshipBerth = new FlagshipBerth();
            FlagshipPort = null;
            RemoteCaptain.Charts.Clear();
            RemoteCrew.Clear();
            FlotillaSea.Reset();
            SeaBed.Reset();
            RemoteWeight.Reset();
            LandSurvey.Reset();
            TurnStowedCargo.Prune();
        }
    }

    /// <summary>Gives the flotilla its physics steps.</summary>
    internal sealed class FlotillaPhysics : MonoBehaviour
    {
        private void FixedUpdate() => FlotillaService.FixedTick();
    }
}
