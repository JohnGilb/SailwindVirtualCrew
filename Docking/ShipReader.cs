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

        /// <summary>Every sail on her masts. A search of the whole ship for them takes a millisecond or more with a hold full of cargo.</summary>
        internal static List<Sail> SailsOf(Rigidbody body)
        {
            var sails = new List<Sail>();
            var refs = body.GetComponent<BoatRefs>();
            if (!refs || refs.masts == null)
            {
                body.GetComponentsInChildren(sails);
                return sails;
            }
            foreach (var mast in refs.masts)
                if (mast && mast.sails != null)
                    foreach (var bent in mast.sails)
                    {
                        var sail = bent && bent.activeInHierarchy ? bent.GetComponent<Sail>() : null;
                        if (sail)
                            sails.Add(sail);
                    }
            return sails;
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
            if (!m.Sound) { why = "her weight or her resistance to turning can't be read" + (body.freezeRotation ? " (the game holds her from turning)" : ""); return null; }
            m.HeelStiffness = Stiffness(body, probes);

            float bare = Debugger.instance ? Debugger.instance.debugYardMult : 0f;
            var apparent = ship.InverseTransformDirection(Wind.currentWind - body.velocity);
            apparent.y = 0f;
            m.AsSheeted = new SailPush();
            foreach (var sail in SailsOf(body))
            {
                if (sail.shipRigidbody != body || !sail.windcenter || MoreSails.FullPower(sail) <= 0f) continue;
                float hoist = planned != null && planned.Contains(sail) ? 1f : sail.currentUnroll;
                if (hoist >= Set)
                {
                    m.Sails.Add(FullSail(sail, ship, centre), hoist);
                    if (apparent.sqrMagnitude > 0.01f) LearnHingeSign(sail, ship, apparent.normalized);
                    Add(sail, ship, centre, hoist, Pose.AsSheeted, m.AsSheeted);
                }
                Add(sail, ship, centre, bare, Pose.AsIs, m.Furled);
            }
            return m;
        }

        // ---- heel

        private static readonly Dictionary<Rigidbody, KeyValuePair<float, float>> Stiff = new Dictionary<Rigidbody, KeyValuePair<float, float>>();

        /// <summary>Her righting moment over the sine of the heel, from her float points (<see cref="RestingTrim.RightingStiffness"/>); 0 when they can't be read.</summary>
        internal static float Stiffness(Rigidbody body, Component probes)
        {
            if (Stiff.TryGetValue(body, out var known) && known.Key == body.mass) return known.Value;
            float stiffness = 0f;
            try
            {
                if (AccessTools.Field(Probes, "_forcePoints").GetValue(probes) is Array floats)
                {
                    float multiplier = Hull(probes, "_forceMultiplier");
                    // The points hang from the probes' own centre of mass height (BoatProbes.UpdateWaterQueries).
                    float lift = ((Vector3)AccessTools.Field(Probes, "_centerOfMass").GetValue(probes)).y;
                    var points = new List<float[]>();
                    foreach (object f in floats)
                    {
                        var offset = (Vector3)AccessTools.Field(f.GetType(), "_offsetPosition").GetValue(f);
                        var at = body.transform.InverseTransformPoint(probes.transform.TransformPoint(offset + Vector3.up * lift));
                        points.Add(new[] { at.x, at.y, at.z, (float)AccessTools.Field(f.GetType(), "_weight").GetValue(f) });
                    }
                    var com = body.transform.InverseTransformPoint(body.worldCenterOfMass);
                    stiffness = RestingTrim.RightingStiffness(body.mass, new[] { com.x, com.y, com.z }, points, multiplier);
                }
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("Docking", "Couldn't work out how stiff " + body.name + " is: " + e.Message);
            }
            if (Stiff.Count > 20) Stiff.Clear();
            Stiff[body] = new KeyValuePair<float, float>(body.mass, stiffness);
            return stiffness;
        }

        // ---- the sails as sheeted

        // Whether a hinge's angle grows as the sail turns the way Quaternion.AngleAxis(+, axis) turns it. Learned from sails
        // pinned against a sheet by the wind (the wind must push them into that limit); until then taken as it would be.
        private static int _hingeVotes;
        private static float HingeSign => _hingeVotes < 0 ? -1f : 1f;

        private static void LearnHingeSign(Sail sail, Transform ship, Vector3 wind)
        {
            var hinge = sail.GetComponent<HingeJoint>();
            if (!hinge || !hinge.useLimits) return;
            float angle = hinge.angle, lo = hinge.limits.min, hi = hinge.limits.max;
            if (hi - lo < 4f) return;
            bool atHi = angle > hi - 1.5f, atLo = angle < lo + 1.5f;
            if (atHi == atLo) return;
            var g = Geometry.Of(sail, ship, sail.windcenter.position);
            float torque = g.Torque(Quaternion.identity, wind, sail.upwindEfficiency);
            if (Math.Abs(torque) < 1e-3f) return;
            int was = Math.Sign(_hingeVotes);
            _hingeVotes = Mathf.Clamp(_hingeVotes + ((torque > 0f) == atHi ? 1 : -1), -20, 20);
            if (Math.Sign(_hingeVotes) != was)
                CrewDebugLog.Debug("Docking", "Sail hinges turn " + (_hingeVotes < 0 ? "against" : "with") + " the hinge axis (from the " + sail.name + ").");
        }

        /// <summary>
        /// Where the wind puts a sail its sheets hold, from where it hangs now: turned as the wind pushes it until that pushes no
        /// more (it lifts) or the sheet stops it. In hinge degrees from where it is now, by <see cref="Quaternion.AngleAxis(float, Vector3)"/>.
        /// </summary>
        private static float RestingTurn(in Geometry g, Vector3 wind, float upwind, float lo, float hi)
        {
            const float Stride = 2f;
            float turn = Mathf.Clamp(0f, lo, hi);
            for (int i = 0; i < 180; i++)
            {
                float torque = g.Torque(Quaternion.AngleAxis(turn, g.Axis), wind, upwind);
                if (torque == 0f) break;
                float next = turn + Math.Sign(torque) * Stride;
                if (next < lo || next > hi) return Mathf.Clamp(next, lo, hi);
                if (Math.Sign(g.Torque(Quaternion.AngleAxis(next, g.Axis), wind, upwind)) != Math.Sign(torque)) return next - Math.Sign(torque) * Stride / 2f;
                turn = next;
            }
            return turn;
        }

        // A sail's push at full hoist is the same whatever its trim now, and takes milliseconds to work out: once is enough, until
        // its size changes.
        private static readonly Dictionary<Sail, KeyValuePair<float, SailPush>> Known = new Dictionary<Sail, KeyValuePair<float, SailPush>>();

        /// <summary>What this one sail pushes at full hoist, trimmed its best, as <see cref="Read"/> counts it.</summary>
        internal static SailPush Alone(Sail sail, Rigidbody body) => FullSail(sail, body.transform, body.centerOfMass);

        private static SailPush FullSail(Sail sail, Transform ship, Vector3 centre)
        {
            float power = MoreSails.FullPower(sail);
            if (Known.TryGetValue(sail, out var known) && known.Key == power) return known.Value;
            if (Known.Count > 50) Known.Clear();
            var push = new SailPush();
            Add(sail, ship, centre, 1f, Pose.Best, push);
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

        private enum Pose { Best, AsSheeted, AsIs }

        /// <summary>A sail's lines in the ship's frame, as it hangs now.</summary>
        private readonly struct Geometry
        {
            public readonly Vector3 Chord, Normal, Upright, Pivot, Push, Axis;

            private Geometry(Vector3 chord, Vector3 normal, Vector3 upright, Vector3 pivot, Vector3 push, Vector3 axis)
            {
                Chord = chord; Normal = normal; Upright = upright; Pivot = pivot; Push = push; Axis = axis;
            }

            public static Geometry Of(Sail sail, Transform ship, Vector3 centre)
            {
                var t = sail.transform;
                var hinge = sail.GetComponent<HingeJoint>();
                Func<Vector3, Vector3> local = ship.InverseTransformDirection;
                bool square = sail.squareSail;
                var pivot = ship.InverseTransformPoint(hinge ? t.TransformPoint(hinge.anchor) : t.position);
                return new Geometry(local(square ? sail.windcenter.up : sail.windcenter.right), local(square ? t.right : MoreSails.PushesByWindcenter(sail) ? sail.windcenter.up : t.up),
                    local(sail.windcenter.forward), pivot, ship.InverseTransformPoint(centre) - pivot,
                    hinge ? local(t.TransformDirection(hinge.axis)).normalized : Vector3.up);
            }

            /// <summary>
            /// Which way the wind turns the sail about its hinge in this pose (+: as AngleAxis(+, Axis) turns it), scaled by how
            /// hard it presses; 0 when the sail lifts.
            /// </summary>
            public float Torque(Quaternion pose, Vector3 wind, float upwind)
            {
                float press = Pressure(pose * Chord, pose * Upright, wind, upwind);
                if (press <= 0f) return 0f;
                var normal = pose * Normal;
                if (Vector3.Dot(wind, normal) < 0f) normal = -normal;
                return Vector3.Dot(Vector3.Cross(pose * Push, normal * press), Axis);
            }
        }

        /// <summary>
        /// Adds what one sail pushes with the apparent wind from all round, by the game's own formula (Sail.UpdateWindForceOnSail
        /// and ApplyForce): <see cref="Pose.Best"/>, swung about its hinge to wherever it drives her best; <see cref="Pose.AsSheeted"/>,
        /// wherever the wind blows it within the limits its sheets set now; <see cref="Pose.AsIs"/>, where it is (furled).
        /// Where no pose its sheets allow spills the wind (a square yard braced as far as it goes, close-hauled), the best of
        /// them still has the wind on its back and drags her astern: that is counted, not taken as nothing. The push's height
        /// over her centre of mass gives what heels her and what the heel then costs her helm (<see cref="SailPush.Heel"/>).
        /// </summary>
        private static void Add(Sail sail, Transform ship, Vector3 centre, float hoist, Pose mode, SailPush into)
        {
            if (hoist <= 0f) return;
            var staged = MoreSails.Get(sail);
            if (staged != null && mode == Pose.AsIs) return; // furled, these catch no wind at all
            var hinge = sail.GetComponent<HingeJoint>();
            var push = staged?.Centre(hoist) ?? sail.windcenter.position;
            var g = Geometry.Of(sail, ship, push);
            bool square = sail.squareSail;
            float swing = Mathf.Max(Mathf.Abs(sail.minAngle), Mathf.Abs(sail.maxAngle));
            if (swing < 1f || swing > 89f) swing = 89f;

            // The poses its sheets allow: a fore-and-aft sail up to so far off the centreline, a yard so far off square.
            var poses = new List<Quaternion>();
            for (float a = -180f; mode == Pose.Best && hinge && a < 180f; a += HingeStep)
            {
                var q = Quaternion.AngleAxis(a, g.Axis);
                var flat = q * g.Chord;
                flat.y = 0f;
                float offCentreline = Vector3.Angle(flat, flat.z < 0f ? Vector3.back : Vector3.forward);
                if ((square ? 90f - offCentreline : offCentreline) <= swing) poses.Add(q);
            }
            if (poses.Count == 0) poses.Add(Quaternion.identity);

            // As sheeted: the hinge's limits now, as turns from where it hangs.
            float lo = 0f, hi = 0f;
            if (mode == Pose.AsSheeted && hinge)
            {
                float now = hinge.angle, min = hinge.useLimits ? hinge.limits.min : now - 180f, max = hinge.useLimits ? hinge.limits.max : now + 180f;
                lo = Math.Min(HingeSign * (min - now), HingeSign * (max - now));
                hi = Math.Max(HingeSign * (min - now), HingeSign * (max - now));
            }

            float gain = (staged?.Share(hoist) ?? hoist) * WindAtHeight(push.y) * MoreSails.FullPower(sail) * Gain(sail);
            for (int i = 0; i < SailPush.Count; i++)
            {
                var wind = Quaternion.Euler(0f, i * SailPush.Step, 0f) * Vector3.back;
                float best = float.MinValue, aside = 0f;
                var pose = Quaternion.identity;
                if (mode == Pose.AsSheeted && hinge)
                {
                    pose = Quaternion.AngleAxis(RestingTurn(g, wind, sail.upwindEfficiency, lo, hi), g.Axis);
                    best = Force(pose * g.Chord, pose * g.Normal, pose * g.Upright, wind, sail.upwindEfficiency, out aside);
                }
                else
                {
                    foreach (var q in poses)
                    {
                        float ahead = Force(q * g.Chord, q * g.Normal, q * g.Upright, wind, sail.upwindEfficiency, out float side);
                        if (ahead <= best) continue;
                        best = ahead;
                        aside = side;
                        pose = q;
                    }
                }
                if (best == float.MinValue) continue;
                var at = g.Pivot + pose * g.Push - centre;
                float forward = best * gain, sideways = aside * gain * SailPlanBuilder.SideAmplification;
                into.Forward[i] += forward;
                into.Side[i] += sideways;
                into.Turn[i] += sideways * at.z - forward * at.x;
                into.Heel[i] += sideways * at.y;
                into.Lean[i] += forward * at.y;
            }
        }

        /// <summary>How much harder the wind blows at this height (Sail.GetWindHeightMult).</summary>
        internal static float WindAtHeight(float y) => Mathf.Lerp(0.8f, 1.4f, Mathf.InverseLerp(0f, 22f, y));

        /// <summary>Newtons for each unit of the game's sail power and force (Sail.ApplyForce).</summary>
        internal static float Gain(Sail sail) =>
            50f * (sail.category == SailCategory.junk ? 0.75f : sail.category == SailCategory.gaff ? 0.85f : 1f);

        // How hard a wind of 1 m/s presses the sail, before it is split into drive and side force (Sail.UpdateWindForceOnSail).
        private static float Pressure(Vector3 chord, Vector3 upright, Vector3 wind, float upwind)
        {
            float angle = Acute(wind, chord), lean = Acute(wind, upright);
            angle *= (lean - (90f - lean) * 0.44f) / 90f;
            return Mathf.Lerp(upwind, 1f, angle / 90f) * Mathf.InverseLerp(13f, 16f, angle);
        }

        // Forward and side force for a wind of 1 m/s, in the ship's frame.
        private static float Force(Vector3 chord, Vector3 normal, Vector3 upright, Vector3 wind, float upwind, out float side)
        {
            side = 0f;
            float force = Pressure(chord, upright, wind, upwind);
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
