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
        /// <summary>Further off than this the game stops sailing her (metres).</summary>
        internal const float SailingReach = 1000f;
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

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;
        private static double Now => CrewReactions.GameHoursNow;

        internal static RemoteCaptain CaptainOf(string key) => key != null && Captains.TryGetValue(key, out var c) ? c : null;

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
            else if (DistanceTo(ship) > SailingReach)
                reason = name + " is too far away.";
            else if (ship.GetComponent<BoatDamage>() is BoatDamage damage && damage && damage.sunk)
                reason = name + " has sunk.";
            else
                FlotillaCrewRules.Answers(FlotillaShips.SizeOf(key), FlotillaShips.PostedTo(key).Select(c => c.Role),
                    Sun.sun ? Mathf.Repeat(Sun.sun.localTime, 24f) : 12f, name, out reason);
            return reason == null;
        }

        internal static bool Give(string key, FlotillaOrderSaveData order, out string reason)
        {
            if (!Answers(key, out reason))
                return false;
            string name = Manager.Vessels.DisplayName(key);
            if (FlotillaOrderRules.UnderWay(order.kind) && RemoteCaptain.Moored(FlotillaShips.Find(key).GetComponent<BoatMooringRopes>()))
            {
                reason = name + " is moored. Cast off her lines first.";
                return false;
            }
            Manager.Vessels.GetOrCreate(key).flotillaOrder = order;
            _nextLook = 0f;
            Say(name + ": " + Describe(order) + ", aye.");
            CrewDebugLog.Info("Flotilla", name + " ordered: " + Describe(order) + ".");
            return true;
        }

        internal static string Describe(FlotillaOrderSaveData order)
        {
            if (order == null || order.kind == FlotillaOrderKind.None) return "no orders";
            if (order.kind == FlotillaOrderKind.HoldHeading) return "hold " + Mathf.RoundToInt(order.heading).ToString("000") + "°";
            if (order.kind == FlotillaOrderKind.Follow) return order.place > 1 ? "follow you, " + Ordinal(order.place) + " in line" : "follow you";
            return order.finished ? "waiting for orders" : "stop";
        }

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

        // When a ship leaves the line the others move up; once a minute one who has got ahead of the next takes her place.
        private static void DressLine()
        {
            var line = Line();
            for (int i = 0; i < line.Count; i++)
                line[i].Order.place = i + 1;
            float longest = FlotillaSea.Flagship?.Ship.HalfLength ?? 0f;
            foreach (var c in line)
                longest = Mathf.Max(longest, FlotillaSea.Find(c.Top)?.Ship.HalfLength ?? 0f);
            LongestInLine = 2f * longest;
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
            Manager.Vessels.GetOrCreate(key).flotillaOrder = FlotillaOrderRules.Waiting();
            Say(Manager.Vessels.DisplayName(key) + " has stopped: " + why + ".");
            CrewDebugLog.Info("Flotilla", Manager.Vessels.DisplayName(key) + " gave up her order: " + why + ".");
        }

        internal static void Report(string key, string what)
        {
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
            if (c == null || order == null || !FlotillaOrderRules.UnderWay(order.kind) || key == Manager.CurrentVesselKey)
                return false;
            var left = FlotillaShips.PostedTo(key).Where(x => x != c).Select(x => x.Role);
            return FlotillaCrewRules.Missing(FlotillaShips.SizeOf(key), left).Count > 0;
        }

        private static void Say(string text) => NotificationUi.instance?.ShowNotification(text);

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
                SeaBed.Tick();
                DressLine();
            }
            // One ship plans her sails at a time.
            RemoteCaptain planning = Captains.Values.FirstOrDefault(c => c.Sails.Planning);
            foreach (var captain in Captains.Values)
                captain.Tick(captain == planning);
        }

        internal static void FixedTick()
        {
            foreach (var captain in Captains.Values)
                captain.FixedTick();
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

            foreach (var pair in Manager.Vessels.All.ToList())
            {
                var order = pair.Value?.flotillaOrder;
                if (order == null || pair.Key == _flagship)
                    continue;
                if (FlotillaOrderRules.Expired(order, Now))
                {
                    pair.Value.flotillaOrder = FlotillaOrderRules.Waiting();
                    Say(Manager.Vessels.DisplayName(pair.Key) + " has finished her order, and waits for the next.");
                }
                if (!Captains.ContainsKey(pair.Key))
                    Appoint(pair.Key);
            }
            foreach (var captain in Captains.Values.ToList())
                if (!captain.Top || captain.Order == null || captain.Key == _flagship || !VesselIdentity.IsOwned(captain.Top))
                    Dismiss(captain);
        }

        private static void Appoint(string key)
        {
            var ship = FlotillaShips.Find(key);
            if (!ship || !ship.GetComponent<Rigidbody>())
                return;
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
            var captain = CaptainOf(key);
            var order = OrderOf(key);
            if (captain != null)
            {
                Dismiss(captain);
                _boarded = captain;
                _boardedAt = Time.time;
            }
            if (order == null)
                return;
            Manager.Vessels.GetOrCreate(key).flotillaOrder = null;
            if (captain == null || order.kind != FlotillaOrderKind.HoldHeading)
                return;
            _handOver = key;
            _handOverHeading = order.heading;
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
            FlotillaSea.Reset();
            SeaBed.Reset();
        }
    }

    /// <summary>Gives the flotilla its physics steps.</summary>
    internal sealed class FlotillaPhysics : MonoBehaviour
    {
        private void FixedUpdate() => FlotillaService.FixedTick();
    }
}
