using System.Collections;
using System.Linq;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;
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

        /// <summary>The side she lies made fast with, if a bollard is close enough there to shove her off from.</summary>
        internal static MooringSide? QuaySide()
        {
            if (!MooringLocator.TryScan(out var scan)) return null;
            return new[] { MooringSide.Port, MooringSide.Starboard }.Where(side => IsBeside(scan, side))
                .OrderByDescending(side => scan.Ropes.Count(r => r.IsMoored && r.Side == side)).Select(side => (MooringSide?)side).FirstOrDefault();
        }

        /// <summary>Starts the push away from whatever lies on <paramref name="side"/>; false, and why, when it can't be done.</summary>
        internal static bool TryStart(MooringSide side, out string why)
        {
            why = PutToSeaOrder.Current != null && PutToSeaOrder.Current.Active ? "the crew are putting to sea" : Blocked();
            return why == null && TryStart(side, null, out why);
        }

        /// <summary>
        /// The crew's own shove on the way out to sea (docs/Departure.md): further off, and her bow swung out when
        /// <paramref name="leaving"/> says so.
        /// </summary>
        internal static bool TryStart(MooringSide side, DepartureRoute leaving, out string why)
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
            Plugin.Instance.StartCoroutine(leaving == null ? Push(scan, side) : Swing(scan, side, leaving));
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

        // From this side toward the other, square to the keel as she lies now and level, so she isn't driven down or over.
        private static Vector3 Away(MooringScan scan, MooringSide side)
        {
            bool positive = (side == MooringSide.Port) == scan.SideMap.PortPositive;
            Vector3 beam = scan.SideMap.Axis == MooringBeamAxis.LocalX ? Vector3.right : Vector3.forward;
            return HeaveInSurvey.Flat(scan.Context.WorldBoat.TransformDirection(positive ? -beam : beam));
        }

        private static IEnumerator Push(MooringScan scan, MooringSide side)
        {
            var body = _pushed;
            Vector3 away = Away(scan, side);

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

        private static IEnumerator Swing(MooringScan scan, MooringSide side, DepartureRoute leaving)
        {
            var body = _pushed;
            var top = scan.Context.TopBoat;
            Vector3 away = Away(scan, side);
            var to = leaving.Start;
            float yaw = top.eulerAngles.y, end = leaving.Ship.Stern, halfBeam = leaving.Ship.HalfBeam;

            var step = new WaitForFixedUpdate();
            float elapsed = 0f, gained = 0f, swung = 0f;
            try
            {
                while (!DepartureShove.Over(elapsed, gained, to.Off, swung, to.Swing))
                {
                    yield return step;
                    if (!body || !top || body.isKinematic || scan.Ropes.Any(r => r.Rope && r.Rope.IsMoored()))
                        yield break;
                    float dt = Time.fixedDeltaTime;
                    elapsed += dt;
                    // Her own speed is added up, not her place: the world's origin may shift meanwhile.
                    float speed = Vector3.Dot(body.GetPointVelocity(top.position), away);
                    gained += speed * dt;
                    swung = Mathf.DeltaAngle(yaw, top.eulerAngles.y);
                    if (gained < to.Off)
                        body.AddForce(away * ShoveOffRules.Acceleration(elapsed, speed, dt), ForceMode.Acceleration);
                    float turn = DepartureShove.Turn(DepartureShove.MaySwing(to.Swing, gained, end, halfBeam), swung, body.angularVelocity.y * Mathf.Rad2Deg, dt);
                    body.AddTorque(Vector3.up * (turn * Mathf.Deg2Rad), ForceMode.Acceleration);
                }
                CrewDebugLog.Info("ShoveOff", "Shoved off from " + side + " to put to sea: " + gained.ToString("0.0") + " of " + to.Off.ToString("0.0") + " m, swung "
                    + swung.ToString("0") + " of " + to.Swing.ToString("0") + " degrees in " + elapsed.ToString("0.0") + " s");
            }
            finally
            {
                _pushed = null;
            }
        }
    }
}
