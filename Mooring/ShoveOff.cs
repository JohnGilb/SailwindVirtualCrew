using System.Collections;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Shove Off: the hands push the ship bodily away from the dock on one side for two seconds, so she has room to set
    /// sail and gather way without sliding along what she was tied to. Offered beside bollards, once every line is off.
    /// </summary>
    internal static class ShoveOff
    {
        private static Rigidbody _pushed;

        /// <summary>A push is under way.</summary>
        internal static bool Active => _pushed;

        /// <summary>Which sides have a bollard close enough beside the hull, with her free to go.</summary>
        internal static void Offered(out bool port, out bool starboard)
        {
            port = starboard = false;
            if (Blocked() != null || !MooringLocator.TryScan(out var scan) || WhyHeld(scan) != null)
                return;
            port = IsBeside(scan, MooringSide.Port);
            starboard = IsBeside(scan, MooringSide.Starboard);
        }

        /// <summary>Starts the push away from whatever lies on <paramref name="side"/>; false, and why, when it can't be done.</summary>
        internal static bool TryStart(MooringSide side, out string why)
        {
            why = Blocked();
            if (why != null)
                return false;
            if (!MooringLocator.TryScan(out var scan))
            {
                why = "this vessel has no mooring lines";
                return false;
            }
            why = WhyHeld(scan);
            if (why != null)
                return false;
            if (!IsBeside(scan, side))
            {
                why = "no bollard close by to " + side.ToString().ToLowerInvariant();
                return false;
            }

            _pushed = scan.Context.Rigidbody;
            Plugin.Instance.StartCoroutine(Push(scan, side));
            return true;
        }

        // What the crew are doing that a shove would undo.
        private static string Blocked()
        {
            var mgr = VirtualCrewManager.Instance;
            if (Active) return "she is already being shoved off";
            if (KedgeOperation.Current != null && !KedgeOperation.Current.Over) return "she is being kedged";
            if (DockingOrder.Current != null && DockingOrder.Current.Now >= DockingOrder.Stage.Sailing) return "she is being brought in to dock";
            if (mgr.HasPendingMooringRequest(MooringSide.Port) || mgr.HasPendingMooringRequest(MooringSide.Starboard)) return "the lines are being worked";
            return null;
        }

        private static string WhyHeld(MooringScan scan)
        {
            if (scan.Ropes.Any(r => r.IsMoored)) return "she is still made fast";
            var body = scan.Context.Rigidbody;
            return !body || body.isKinematic ? "she isn't afloat and free" : null;
        }

        private static bool IsBeside(MooringScan scan, MooringSide side)
        {
            var map = scan.SideMap;
            float Along(Vector3 local) => map.Axis == MooringBeamAxis.LocalX ? local.z : local.x;
            float sign = (side == MooringSide.Port) == map.PortPositive ? 1f : -1f;
            var leads = scan.Ropes.Where(r => r.Side == side).Select(r => r.AnchorLocal).ToList();
            if (leads.Count == 0)
                return false;
            float outboard = leads.Max(l => map.AxisValue(l) * sign);
            float min = leads.Min(Along), max = leads.Max(Along);
            return scan.Docks.Any(d => ShoveOffRules.IsBeside(map.AxisValue(d.LocalPosition) * sign, Along(d.LocalPosition), outboard, min, max));
        }

        private static IEnumerator Push(MooringScan scan, MooringSide side)
        {
            var body = _pushed;
            var hull = scan.Context.WorldBoat;
            // From this side toward the other, square to the keel as she lies now and level, so she isn't driven down or over.
            bool positive = (side == MooringSide.Port) == scan.SideMap.PortPositive;
            Vector3 beam = scan.SideMap.Axis == MooringBeamAxis.LocalX ? Vector3.right : Vector3.forward;
            Vector3 away = HeaveInSurvey.Flat(hull.TransformDirection(positive ? -beam : beam));

            var step = new WaitForFixedUpdate();
            float elapsed = 0f;
            try
            {
                while (elapsed < ShoveOffRules.Seconds)
                {
                    yield return step;
                    // Loaded another game, or a line was made fast again: stop pushing.
                    if (!body || body.isKinematic || scan.Ropes.Any(r => r.Rope && r.Rope.IsMoored()))
                        yield break;
                    elapsed += Time.fixedDeltaTime;
                    float a = ShoveOffRules.Acceleration(elapsed, Vector3.Dot(body.velocity, away), Time.fixedDeltaTime);
                    body.AddForce(away * a, ForceMode.Acceleration);
                }
                CrewDebugLog.Debug("ShoveOff", "Shoved off from " + side + ": " + Vector3.Dot(body.velocity, away).ToString("0.00") + " m/s away");
            }
            finally
            {
                _pushed = null;
            }
        }
    }
}
