using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Orders sent on paper to ships out of sight (docs/Flotilla.md, Dispatches): where one can be sent from, to whom, when it
    /// should arrive, and its delivery. Each is free, and nobody writes back.
    /// </summary>
    internal static class DispatchOffice
    {
        /// <summary>The flagship lies this near the trader (metres).</summary>
        private const float TraderWithin = 1000f;

        private static readonly DispatchBook Book = new DispatchBook();
        private static PortDude _trader;
        private static float _nextTrader;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;
        private static double Now => CrewReactions.GameHoursNow;
        // Not the sun's own rate: that is raised while the Captain sleeps.
        private static double MetresAnHour => DispatchBook.MetresAnHour(1.0 / 125);
        private static Vector3 Real(Vector3 world) => FloatingOriginManager.instance.ShiftingPosToRealPos(world);

        internal struct Addressed
        {
            internal string Key, Name;
            /// <summary>Why no dispatch can be sent to her; null: one can.</summary>
            internal string Refusal;
        }

        // ------------------------------------------------------------------ sending

        /// <summary>The port whose trader takes dispatches now, the flagship lying there; else why not.</summary>
        internal static bool Here(out Port port, out string reason)
        {
            port = null;
            var ship = CrewBoatContextResolver.GetActiveTopBoat();
            var trader = ship ? Trader(ship.position) : null;
            if (!trader)
                reason = "Dispatches are sent from a port.";
            else if (!MooringLocator.IsCurrentBoatMooredFast() && !MooringLocator.IsCurrentBoatAnchoredFast())
                reason = "Moor or anchor first.";
            else
            {
                reason = null;
                port = trader.GetPort();
            }
            return reason == null;
        }

        private static PortDude Trader(Vector3 ship)
        {
            if (Time.unscaledTime >= _nextTrader)
            {
                _nextTrader = Time.unscaledTime + 1f;
                _trader = Object.FindObjectsOfType<PortDude>().Where(d => d && GamePorts.IsReal(d.GetPort()))
                    .OrderBy(d => (d.transform.position - ship).sqrMagnitude).FirstOrDefault();
            }
            return _trader && Vector3.Distance(_trader.transform.position, ship) <= TraderWithin ? _trader : null;
        }

        /// <summary>The Captain's other ships, those that can be written to first.</summary>
        internal static List<Addressed> Ships() =>
            VesselIdentity.OwnedVessels().Select(VesselIdentity.KeyFor).Where(k => !string.IsNullOrEmpty(k) && k != Manager.CurrentVesselKey).Distinct()
                .Select(k =>
                {
                    CanWriteTo(k, out string why);
                    return new Addressed { Key = k, Name = FlotillaWindow.NameAndType(k), Refusal = why };
                }).OrderBy(a => a.Refusal != null).ThenBy(a => a.Name).ToList();

        private static bool CanWriteTo(string key, out string reason)
        {
            reason = null;
            var ship = FlotillaShips.Find(key);
            var damage = ship ? ship.GetComponent<BoatDamage>() : null;
            if (!ship || key == Manager.CurrentVesselKey) reason = "not one of your other ships";
            else if (FlotillaService.InSight(key)) reason = "in sight: signal her yourself";
            else if (damage && damage.sunk) reason = "has sunk";
            else if (FlotillaShips.PostedTo(key).Count == 0) reason = "has no crew";
            // Whoever is on watch when it comes: enough for a day will do.
            else if (!FlotillaService.Crewed(key, 12f, out _)) reason = "is short of crew";
            return reason == null;
        }

        /// <summary>The dispatch as it would be sent now, with the time it should take; null, and why not.</summary>
        internal static DispatchSaveData Draft(string key, FlotillaOrderKind kind, bool join, float heading, string place, int days, out string reason)
        {
            if (!Here(out var port, out reason))
                return null;
            string name = Manager.Vessels.DisplayName(key);
            if (!CanWriteTo(key, out reason))
            {
                reason = name + ": " + reason + ".";
                return null;
            }
            if (join)
            {
                kind = FlotillaOrderKind.GoTo;
                place = LookoutVisibility.GetIslandKey(FlotillaHomes.IslandOf(port));
            }
            if (kind == FlotillaOrderKind.Follow || kind == FlotillaOrderKind.None)
                reason = "She can't follow a ship she doesn't see.";
            else if (kind == FlotillaOrderKind.GoTo && IslandNaming.FindByKey(place) == null)
                reason = "There is no such place.";
            else if (kind == FlotillaOrderKind.ReturnHome && !FlotillaHomes.Known(key))
                reason = name + " has no home port yet.";
            if (reason != null)
                return null;
            Vector3 from = Real(_trader.transform.position), seen = Real(FlotillaShips.Find(key).position);
            // Only what the Captain knows: where she was last seen, and what she was told then.
            var kindThen = FlotillaOrderKind.None;
            IslandHorizon bound = null;
            if (Manager.Vessels.All.TryGetValue(key, out var record) && record?.flotillaState is FlotillaStateSaveData state && state.seenAtHours > 0)
            {
                seen = new Vector3(state.seenX, 0f, state.seenZ);
                kindThen = state.seenKind;
                bound = IslandNaming.FindByKey(state.seenPlace);
            }
            Vector3 to = bound ? Real(bound.GetPosition()) : Vector3.zero;
            return new DispatchSaveData
            {
                vesselKey = key, kind = kind, join = join, heading = RemoteCourse.Compass(heading), placeKey = kind == FlotillaOrderKind.GoTo ? place : null,
                days = FlotillaOrderRules.ClampDays(days), fromPort = port.GetPortName(), x = from.x, z = from.z,
                expectedAtHours = Now + DispatchRules.Hours(from.x, from.z, seen.x, seen.z, bound ? to.x : (double?)null, bound ? to.z : (double?)null, MetresAnHour),
                expectedIsEarliest = DispatchRules.IsEarliest(kindThen),
            };
        }

        internal static void Send(DispatchSaveData dispatch)
        {
            Book.Send(dispatch, Now);
            string name = Manager.Vessels.DisplayName(dispatch.vesselKey);
            FlotillaService.Say("Dispatch sent to " + name + ".\n" + DispatchRules.Expected(dispatch, Now));
            CrewDebugLog.Info("Flotilla", "Dispatch " + dispatch.number + " sent to " + name + " from " + dispatch.fromPort + ": " + Describe(dispatch) + ".");
        }

        /// <summary>What it says: "hold 090° for 30 days".</summary>
        internal static string Describe(DispatchSaveData d)
        {
            if (d.join)
                return "join you at " + d.fromPort;
            var order = FlotillaService.MakeOrder(d.vesselKey, d.kind, d.heading, d.days, d.placeKey, 0);
            return FlotillaService.Describe(order) + (order.endsAtHours > 0 ? " for " + (d.days == 1 ? "a day" : d.days + " days") : "");
        }

        /// <summary>The line about the last one sent to her, the same whether or not it has come; null: none.</summary>
        internal static string Line(string key)
        {
            var d = Book.Shown(key);
            if (d == null)
                return null;
            double ago = Now - d.sentAtHours;
            return "Dispatch sent from " + d.fromPort + (ago < 1 ? " just now" : " " + DispatchRules.Span(ago) + " ago") + ": " + Describe(d) + ". " + DispatchRules.Expected(d, Now);
        }

        // ------------------------------------------------------------------ delivery

        internal static void Overtaken(string key) => Book.Overtaken(key);

        /// <summary>Once a second.</summary>
        internal static void Tick()
        {
            if (Book.All.Count == 0 || GameState.waitingForShift || !FloatingOriginManager.instance)
                return;
            foreach (string key in Book.All.Select(d => d.vesselKey).Distinct().ToList())
                if (FlotillaService.InSight(key) && !GameState.sleeping)
                    Book.Seen(key);
            foreach (var d in Book.Advance(Now, MetresAnHour, Find))
                FlotillaService.Read(d);
        }

        private static Addressee Find(string key)
        {
            var ship = FlotillaShips.Find(key);
            if (!ship)
                return default(Addressee);
            Vector3 at = Real(ship.position);
            var damage = ship.GetComponent<BoatDamage>();
            return new Addressee
            {
                State = damage && damage.sunk ? AddresseeState.Sunk : AddresseeState.Sailing, X = at.x, Z = at.z,
                Answers = FlotillaService.Crewed(key, FlotillaShips.HourAt(ship), out _),
            };
        }

        internal static List<DispatchSaveData> Capture() => Book.Capture();
        internal static void Restore(List<DispatchSaveData> saved) => Book.Restore(saved);
    }
}
