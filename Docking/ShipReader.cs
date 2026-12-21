using System;
using System.Collections.Generic;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Fills a <see cref="ShipModel"/> from the vessel herself: her hull's drag, her rudder and every sail set, whatever their
    /// number and rig. Nothing has to be set up for it, and nothing is moved.
    /// </summary>
    internal static class ShipReader
    {
        /// <summary>Less hoisted than this, a sail counts as furled.</summary>
        internal const float Set = 0.05f;
        private const float HingeStep = 4f;

        // Crest isn't referenced by the mod: its floating hull is read by name.
        private static readonly Type Probes = AccessTools.TypeByName("Crest.BoatProbes");

        private static float Hull(Component probes, string field) => (float)AccessTools.Field(Probes, field).GetValue(probes);

        /// <summary>What the water takes from a ship at each speed; null when she has no hull in it.</summary>
        internal static SpeedKeeper Keeper(Rigidbody body)
        {
            var probes = body && Probes != null ? body.GetComponent(Probes) : null;
            if (!probes) return null;
            bool hull = body.GetComponent<HullDrag>();
            return new SpeedKeeper(body.drag, hull ? Hull(probes, "_dragInWaterForward") : 0f, hull ? 0f : Hull(probes, "addedHullDrag"));
        }

        /// <summary>
        /// Null when she has no hull in the water or no rudder: <paramref name="why"/> says which. <paramref name="planned"/>: the
        /// sails she is about to set, counted as fully hoisted though they are furled now.
        /// </summary>
        internal static ShipModel Read(CrewBoatContext context, out string why, ICollection<Sail> planned = null)
        {
            why = null;
            var body = context.Rigidbody;
            var probes = body && Probes != null ? body.GetComponent(Probes) : null;
            if (!probes) { why = "no floating hull"; return null; }
            var ship = body.transform;
            var centre = body.centerOfMass;
            var m = new ShipModel
            {
                Mass = body.mass, BodyDrag = body.drag, YawDrag = body.angularDrag, YawInertia = AboutUp(body),
                SideDrag = Hull(probes, "_dragInWaterRight"), SideDragAhead = -centre.z,
            };
            if (body.GetComponent<HullDrag>()) m.HullDrag = Hull(probes, "_dragInWaterForward");
            else m.FixedDrag = Hull(probes, "addedHullDrag");
            var wind = body.GetComponent<BoatWind>();
            if (wind && wind.enabled)
            {
                m.WindFront = wind.frontForce;
                m.WindSide = wind.sideForce;
                m.WindAhead = wind.forceOffset.z - centre.z;
            }
            // Every rudder that is shipped: the pilot's wheel turns them all.
            foreach (var rudder in body.GetComponentsInChildren<Rudder>())
            {
                var hinge = rudder.GetComponent<HingeJoint>();
                if (rudder.shipRigidbody != body || !hinge) continue;
                m.RudderPower += rudder.rudderPower;
                m.RudderDrag = Mathf.Max(m.RudderDrag, rudder.dragPower);
                m.MostRudder = Mathf.Max(m.MostRudder, hinge.limits.max);
            }
            if (m.RudderPower <= 0f || m.MostRudder <= 0f) { why = "no rudder"; return null; }

            float bare = Debugger.instance ? Debugger.instance.debugYardMult : 0f;
            foreach (var sail in body.GetComponentsInChildren<Sail>())
            {
                if (sail.shipRigidbody != body || !sail.windcenter || sail.GetRealSailPower() <= 0f) continue;
                float hoist = planned != null && planned.Contains(sail) ? 1f : sail.currentUnroll;
                if (hoist >= Set) m.Sails.Add(FullSail(sail, ship, centre), hoist);
                Add(sail, ship, centre, bare, false, m.Furled);
            }
            return m;
        }

        // A sail's push at full hoist is the same whatever its trim now, and takes milliseconds to work out: once is enough, until
        // its size changes.
        private static readonly Dictionary<Sail, KeyValuePair<float, SailPush>> Known = new Dictionary<Sail, KeyValuePair<float, SailPush>>();

        /// <summary>What this one sail pushes at full hoist, trimmed its best, as <see cref="Read"/> counts it.</summary>
        internal static SailPush Alone(Sail sail, Rigidbody body) => FullSail(sail, body.transform, body.centerOfMass);

        private static SailPush FullSail(Sail sail, Transform ship, Vector3 centre)
        {
            float power = sail.GetRealSailPower();
            if (Known.TryGetValue(sail, out var known) && known.Key == power) return known.Value;
            if (Known.Count > 50) Known.Clear();
            var push = new SailPush();
            Add(sail, ship, centre, 1f, true, push);
            Known[sail] = new KeyValuePair<float, SailPush>(power, push);
            return push;
        }

        // Her resistance to being turned about the upright through her centre of mass.
        private static float AboutUp(Rigidbody body)
        {
            var axis = Quaternion.Inverse(body.inertiaTensorRotation) * Vector3.up;
            var t = body.inertiaTensor;
            return axis.x * axis.x * t.x + axis.y * axis.y * t.y + axis.z * axis.z * t.z;
        }

        /// <summary>
        /// Adds what one sail pushes with the apparent wind from all round, by the game's own formula (Sail.UpdateWindForceOnSail
        /// and ApplyForce). Trimmed, it swings about its hinge to wherever it drives her best; furled, it stays where it is.
        /// Where no pose its sheets allow spills the wind (a square yard braced as far as it goes, close-hauled), the best of
        /// them still has the wind on its back and drags her astern: that is counted, not taken as nothing.
        /// </summary>
        private static void Add(Sail sail, Transform ship, Vector3 centre, float hoist, bool trimmed, SailPush into)
        {
            if (hoist <= 0f) return;
            var t = sail.transform;
            var hinge = sail.GetComponent<HingeJoint>();
            Func<Vector3, Vector3> local = ship.InverseTransformDirection;
            bool square = sail.squareSail;
            Vector3 chord = local(square ? sail.windcenter.up : sail.windcenter.right), normal = local(square ? t.right : t.up), upright = local(sail.windcenter.forward);
            Vector3 pivot = ship.InverseTransformPoint(hinge ? t.TransformPoint(hinge.anchor) : t.position), push = ship.InverseTransformPoint(sail.windcenter.position) - pivot;
            Vector3 axis = hinge ? local(t.TransformDirection(hinge.axis)).normalized : Vector3.up;
            float swing = Mathf.Max(Mathf.Abs(sail.minAngle), Mathf.Abs(sail.maxAngle));
            if (swing < 1f || swing > 89f) swing = 89f;

            // The poses its sheets allow: a fore-and-aft sail up to so far off the centreline, a yard so far off square.
            var poses = new List<Quaternion>();
            for (float a = -180f; trimmed && hinge && a < 180f; a += HingeStep)
            {
                var q = Quaternion.AngleAxis(a, axis);
                var flat = q * chord;
                flat.y = 0f;
                float offCentreline = Vector3.Angle(flat, flat.z < 0f ? Vector3.back : Vector3.forward);
                if ((square ? 90f - offCentreline : offCentreline) <= swing) poses.Add(q);
            }
            if (poses.Count == 0) poses.Add(Quaternion.identity);

            float height = Mathf.Lerp(0.8f, 1.4f, Mathf.InverseLerp(0f, 22f, sail.windcenter.position.y));
            float gain = hoist * height * sail.GetRealSailPower() * Gain(sail);
            for (int i = 0; i < SailPush.Count; i++)
            {
                var wind = Quaternion.Euler(0f, i * SailPush.Step, 0f) * Vector3.back;
                float best = float.MinValue, aside = 0f;
                var pose = Quaternion.identity;
                foreach (var q in poses)
                {
                    float ahead = Force(q * chord, q * normal, q * upright, wind, sail.upwindEfficiency, out float side);
                    if (ahead <= best) continue;
                    best = ahead;
                    aside = side;
                    pose = q;
                }
                if (best == float.MinValue) continue;
                var at = pivot + pose * push - centre;
                float forward = best * gain, sideways = aside * gain * SailPlanBuilder.SideAmplification;
                into.Forward[i] += forward;
                into.Side[i] += sideways;
                into.Turn[i] += sideways * at.z - forward * at.x;
            }
        }

        /// <summary>Newtons for each unit of the game's sail power and force (Sail.ApplyForce).</summary>
        internal static float Gain(Sail sail) =>
            50f * (sail.category == SailCategory.junk ? 0.75f : sail.category == SailCategory.gaff ? 0.85f : 1f);

        // Forward and side force for a wind of 1 m/s, in the ship's frame.
        private static float Force(Vector3 chord, Vector3 normal, Vector3 upright, Vector3 wind, float upwind, out float side)
        {
            side = 0f;
            float angle = Acute(wind, chord), lean = Acute(wind, upright);
            angle *= (lean - (90f - lean) * 0.44f) / 90f;
            float force = Mathf.Lerp(upwind, 1f, angle / 90f) * Mathf.InverseLerp(13f, 16f, angle);
            if (force <= 0f) return 0f;
            if (Vector3.Dot(wind, normal) < 0f) normal = -normal;
            float off = Vector3.Angle(normal, Vector3.forward);
            bool back = off > 90f;
            if (back) off = 180f - off;
            side = (normal.x < 0f ? -1f : 1f) * force * off / 90f;
            return (back ? -0.33f : 1f) * force * Mathf.Lerp((90f - off) / 90f, 1f, upwind);
        }

        private static float Acute(Vector3 a, Vector3 b)
        {
            float angle = Vector3.Angle(a, b);
            return angle > 90f ? 180f - angle : angle;
        }
    }
}
