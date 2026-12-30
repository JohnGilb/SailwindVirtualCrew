using System.Collections.Generic;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Notices when the scanned ship's sails have moved to other winches outside a shipyard, as the Swan's do some
    /// seconds after a load when she takes up the rig in her save. Nothing is polled: the game hangs every sail's ropes on its
    /// winches in Mast.UpdateControllerAttachments, so that is what is listened to, and an order that finds no rope is
    /// the fallback. Once a change has settled, the mapped winches are checked, and only a map that is out of date asks
    /// for a scan.
    /// </summary>
    internal static class RigWatch
    {
        private const float QuietSeconds = 1f;
        private const float LongestSeconds = 10f;
        private const float FallbackSeconds = 30f;
        /// <summary>A standing order missed longer ago than this is not made up for.</summary>
        private const float MissedOrderSeconds = 15f;

        private static readonly SettleTimer Settle = new SettleTimer(QuietSeconds, LongestSeconds);
        private static readonly Dictionary<Sail, KeyValuePair<StandingOrderWindState, float>> Missed =
            new Dictionary<Sail, KeyValuePair<StandingOrderWindState, float>>();
        private static Transform _ship;
        private static float _nextFallback;

        /// <summary>For the harness: rope changes heard on the scanned ship, checks made, and scans asked for.</summary>
        internal static int Changes, Checks, Rescans;

        /// <summary>The ship was just mapped: whatever changed before is in the map.</summary>
        internal static void OnScanned(Transform topBoat)
        {
            _ship = topBoat;
            Settle.Clear();
        }

        internal static void OnRopesHung(Mast mast)
        {
            if (!_ship || !mast.shipRigidbody || mast.shipRigidbody.transform != _ship)
                return;
            Changes++;
            Settle.Changed(Time.unscaledTime);
        }

        /// <summary>An order found no winch or no rope.</summary>
        internal static void OnRopeMissing()
        {
            float now = Time.unscaledTime;
            if (now < _nextFallback)
                return;
            _nextFallback = now + FallbackSeconds;
            Settle.Changed(now);
        }

        /// <summary>A standing order for this sail was lost for want of a rope; it is given again after a rescan.</summary>
        internal static void OnStandingOrderMissed(Sail sail, StandingOrderWindState state)
        {
            if (sail)
                Missed[sail] = new KeyValuePair<StandingOrderWindState, float>(state, Time.unscaledTime);
        }

        /// <summary>The standing orders lost lately, once.</summary>
        internal static List<KeyValuePair<Sail, StandingOrderWindState>> TakeMissed()
        {
            var taken = new List<KeyValuePair<Sail, StandingOrderWindState>>();
            foreach (var m in Missed)
                if (m.Key && Time.unscaledTime - m.Value.Value <= MissedOrderSeconds)
                    taken.Add(new KeyValuePair<Sail, StandingOrderWindState>(m.Key, m.Value.Key));
            Missed.Clear();
            return taken;
        }

        /// <summary>Every frame: true when the ship must be scanned again.</summary>
        internal static bool NeedsScan()
        {
            if (!Settle.Pending || !Settle.Due(Time.unscaledTime))
                return false;
            // The game switches ships off beyond 10 km, and a scan would find nothing: wait until she is back.
            if (_ship && !_ship.gameObject.activeInHierarchy)
                return false;
            Settle.Clear();
            Checks++;
            string why = _ship ? OutOfDate(VirtualCrewManager.Instance?.AllSails) : null;
            if (why == null)
            {
                Missed.Clear();
                return false;
            }
            Rescans++;
            CrewDebugLog.Info("VesselScan", "The rigging has changed (" + why + "): rescanning the vessel");
            return true;
        }

        /// <summary>The first thing in the map that no longer holds, or null.</summary>
        internal static string OutOfDate(IReadOnlyList<ICommonSailActions> sails)
        {
            if (sails == null)
                return null;
            foreach (var sail in sails)
            {
                if (sail is StowedSail)
                    continue;
                var real = sail.getRealSail();
                if (!real)
                    return sail.getSailName() + " is gone";
                var ropes = real.GetComponent<SailConnections>();
                var mast = real.GetComponentInParent<Mast>();
                if (!ropes || !mast)
                    continue;
                if (Moved(sail.getHalyardWinch(), ropes.reefController, mast.reefWinch))
                    return sail.getSailName() + "'s halyard is on another winch";
                bool sheets = sail is SimpleSail simple
                    ? Moved(simple.getSheetWinch(), ropes.angleControllerMid, mast.midAngleWinch)
                    : sail is DualSheetSail dual
                        && (Moved(dual.getPortSheetWinch(), ropes.angleControllerLeft, mast.leftAngleWinch)
                            || Moved(dual.getStarboardSheetWinch(), ropes.angleControllerRight, mast.rightAngleWinch));
                if (sheets)
                    return sail.getSailName() + "'s sheet is on another winch";
            }
            return null;
        }

        // Only when another winch in use has the rope, so a scan is sure to do better: a sail with no winch of its own (a
        // topsail braced with the course below) is not out of date.
        private static bool Moved(GPButtonRopeWinch mapped, RopeController rope, GPButtonRopeWinch[] winches)
        {
            if (!rope || winches == null || InUse(mapped, rope))
                return false;
            foreach (var winch in winches)
                if (InUse(winch, rope))
                    return true;
            return false;
        }

        private static bool InUse(GPButtonRopeWinch winch, RopeController rope) =>
            winch && winch.rope == rope && winch.gameObject.activeInHierarchy;
    }

    /// <summary>The one place the game hangs sails' ropes on winches: loading, fitting, removing and moving a sail.</summary>
    [HarmonyPatch(typeof(Mast), nameof(Mast.UpdateControllerAttachments))]
    internal static class MastRopesPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Mast __instance) => RigWatch.OnRopesHung(__instance);
    }
}
