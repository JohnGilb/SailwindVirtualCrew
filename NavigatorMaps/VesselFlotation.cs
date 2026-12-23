using System;
using System.Collections.Generic;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// How deep the vessel would lie in flat water with no wind, as she is loaded now (docs/NavigatorMaps.md 12.4).
    /// Read from what the game floats her by, so neither the swell nor her heave and heel enter it: the force points and
    /// multiplier of Crest's BoatProbes (BoatDamage lowers the multiplier as she floods) and the mass and centre of mass
    /// BoatMass keeps on the rigidbody (hull, fitted parts, sails, cargo, the Captain). <see cref="RestingTrim"/> solves it.
    /// </summary>
    internal sealed class VesselFlotation
    {
        private const string Phase = "NavigatorMaps";
        private Rigidbody _body;
        private RestingTrim _trim;

        internal string Summary { get; private set; }

        /// <summary>Her heel at rest, degrees, + to starboard.</summary>
        internal float StarboardList => -Mathf.Asin(Mathf.Clamp(_trim.UpX, -1f, 1f)) * Mathf.Rad2Deg;

        // Looking a type up by name goes through every loaded assembly: once.
        private static Type _probes;

        internal static bool TrySolve(Transform boat, out VesselFlotation flotation)
        {
            flotation = null;
            try
            {
                var type = _probes ?? (_probes = AccessTools.TypeByName("Crest.BoatProbes"));
                var probes = type != null && boat ? boat.GetComponentInParent(type) : null;
                var body = probes ? probes.GetComponent<Rigidbody>() : null;
                if (!body || !(AccessTools.Field(type, "_forcePoints").GetValue(probes) is Array floats))
                {
                    CrewDebugLog.Warn(Phase, "No float points on " + (boat ? boat.name : "the vessel") + ".");
                    return false;
                }
                float multiplier = (float)AccessTools.Field(type, "_forceMultiplier").GetValue(probes);
                // The points hang from the probes' own centre of mass height, not the rigidbody's (BoatProbes.UpdateWaterQueries).
                float lift = ((Vector3)AccessTools.Field(type, "_centerOfMass").GetValue(probes)).y;
                var points = new List<float[]>();
                foreach (object f in floats)
                {
                    var offset = (Vector3)AccessTools.Field(f.GetType(), "_offsetPosition").GetValue(f);
                    var at = ToBody(body, probes.transform.TransformPoint(offset + Vector3.up * lift));
                    points.Add(new[] { at.x, at.y, at.z, (float)AccessTools.Field(f.GetType(), "_weight").GetValue(f) });
                }
                var com = ToBody(body, body.worldCenterOfMass);
                var trim = RestingTrim.Solve(body.mass, new[] { com.x, com.y, com.z }, points, multiplier);
                if (trim == null)
                {
                    CrewDebugLog.Warn(Phase, "No resting state: mass " + body.mass.ToString("0") + ", " + points.Count + " float points, multiplier " + multiplier.ToString("0.000") + ".");
                    return false;
                }
                flotation = new VesselFlotation
                {
                    _body = body,
                    _trim = trim,
                    Summary = "at rest: mass " + body.mass.ToString("0") + ", waterline " + trim.Waterline.ToString("0.00") + ", lean " + trim.LeanDegrees.ToString("0.0") + " deg",
                };
                return true;
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Couldn't work out the resting state: " + e.Message);
                return false;
            }
        }

        /// <summary>How deep a point of the hull, given by where it is in the world now, lies at rest; negative above water.</summary>
        internal float Depth(Vector3 world)
        {
            var p = ToBody(_body, world);
            return _trim.Depth(p.x, p.y, p.z);
        }

        // The hull's own axes in metres from its origin (the transforms, not the interpolated body, as the points are).
        private static Vector3 ToBody(Rigidbody body, Vector3 world) =>
            Quaternion.Inverse(body.transform.rotation) * (world - body.transform.position);
    }
}
