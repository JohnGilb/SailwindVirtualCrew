using System.Collections.Generic;
using HarmonyLib;
using System.Reflection;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Predicts the forward force a sail would make at other sheet lengths, using the game's own closed-form sail
    /// model (Sail.UpdateWindForceOnSail), and picks the sheet lengths to trim to. Validated against the game on
    /// 2026-12-02: the formula reproduces unamplifiedForwardForce to within ~0.02.
    ///
    /// A sail swings about its hinge until the wind presses it against a sheet limit, or, when the limits allow, it
    /// streams downwind and luffs (no force). Each sheet controller maps rope length linearly to a hinge limit, so a
    /// candidate set of lengths gives a limit interval and the sail's resting angle is the stream angle clamped into
    /// it. Each candidate is scored by its worst forward force over a spread of apparent-wind shifts, which keeps the
    /// pick off the 13-16 degree angle-of-attack cliff, where the sail drops to nothing.
    ///
    /// By design a trim is a nudge, not a one-button fix: each sheet moves at most <see cref="MaxSheetMove"/>.
    /// </summary>
    public static class SailTrimSolver
    {
        /// <summary>Largest change to any one sheet per trim (fraction of the rope's length).</summary>
        public const float MaxSheetMove = 0.20f;

        /// <summary>Apparent-wind shift (degrees, either way) the chosen trim must still draw through.</summary>
        public const float WindShiftMargin = 8f;

        /// <summary>A candidate within this fraction of the best is as good; the smallest such move wins.</summary>
        private const float NearBestFraction = 0.01f;

        /// <summary>Score per degree a luffing sail is short of drawing (tiny next to any real force).</summary>
        private const float LuffPenalty = 0.001f;

        private const float SingleSheetStep = 0.01f;
        private const float DualSheetStep = 0.02f;
        private static readonly float[] WindShifts = { -1f, -0.5f, 0f, 0.5f, 1f };

        private static readonly FieldInfo TotalWindForceField = AccessTools.Field(typeof(Sail), "totalWindForce");
        private static readonly FieldInfo SimpleInitialEulerField = AccessTools.Field(typeof(RopeControllerSailAngle), "initialEulerAngles");
        private static readonly FieldInfo JibInitialRotField = AccessTools.Field(typeof(JibAngleMaster), "initialLocalRot");
        private static readonly FieldInfo SquareInitialRotField = AccessTools.Field(typeof(SquareAngleMaster), "initialLocalRot");

        /// <summary>The outcome of a solve: a target length per sheet, plus the scores behind it.</summary>
        public sealed class TrimPlan
        {
            /// <summary>Sheet winches, in the order the task passed them.</summary>
            public GPButtonRopeWinch[] Winches;
            public float[] Current;
            public float[] Target;
            /// <summary>Robust (worst-case) forward force now and at the target.</summary>
            public float CurrentScore;
            public float TargetScore;
            /// <summary>Forward force at the target in the present wind (no shift).</summary>
            public float TargetNominal;
            public float CurrentNominal;
            public bool Valid;
            public string Reason;

            /// <summary>The largest change any one sheet needs (0 when the plan is invalid).</summary>
            public float MaxDeviation
            {
                get
                {
                    if (!Valid) return 0f;
                    float d = 0f;
                    for (int i = 0; i < Target.Length; i++)
                        d = Mathf.Max(d, Mathf.Abs(Target[i] - Current[i]));
                    return d;
                }
            }

            public bool HasMove
            {
                get
                {
                    if (!Valid) return false;
                    for (int i = 0; i < Target.Length; i++)
                        if (Mathf.Abs(Target[i] - Current[i]) > WinchTarget.TargetTolerance)
                            return true;
                    return false;
                }
            }

            public override string ToString()
            {
                if (!Valid) return "no trim plan (" + Reason + ")";
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < Target.Length; i++)
                    sb.Append(i == 0 ? "" : ", ").Append($"{Current[i]:F2}->{Target[i]:F2}");
                sb.Append($"  robust {CurrentScore:F2}->{TargetScore:F2}  nominal {CurrentNominal:F2}->{TargetNominal:F2}");
                return sb.ToString();
            }
        }

        /// <summary>The trim a crewman makes: each sheet moves at most <paramref name="maxMove"/>.</summary>
        public static TrimPlan PlanSimple(SimpleSail sail, float maxMove = MaxSheetMove, float? hoist = null) =>
            sail == null ? Invalid("no sail") : Plan(sail.getRealSail(), new[] { sail.getSheetWinch() }, maxMove, hoist);

        public static TrimPlan PlanDual(DualSheetSail sail, float maxMove = MaxSheetMove, float? hoist = null) =>
            sail == null ? Invalid("no sail") : Plan(sail.getRealSail(), new[] { sail.getPortSheetWinch(), sail.getStarboardSheetWinch() }, maxMove, hoist);

        /// <summary>
        /// Where the sheets ideally are, with no limit on the move: the nearest lengths that are as good as the best.
        /// The first officer compares this with the sheets to decide whether a sail needs trimming.
        /// </summary>
        /// <param name="hoist">Scored as if hoisted this far (1: full), to judge a furled or reefed sail; null: as it is.</param>
        public static TrimPlan PlanIdeal(ICommonSailActions sail, float? hoist = null)
        {
            if (sail is SimpleSail simple) return PlanSimple(simple, 1f, hoist);
            if (sail is DualSheetSail dual) return PlanDual(dual, 1f, hoist);
            return Invalid("unsupported sail");
        }

        private static TrimPlan Invalid(string reason) => new TrimPlan { Valid = false, Reason = reason };

        // ------------------------------------------------------------------ solve

        private static TrimPlan Plan(Sail sail, GPButtonRopeWinch[] winches, float maxMove, float? hoist)
        {
            if (sail == null || sail.shipRigidbody == null)
                return Invalid("no sail");
            foreach (var w in winches)
                if (w == null || w.rope == null)
                    return Invalid("missing sheet");

            var model = SailModel.Build(sail, winches, out string why, hoist);
            if (model == null)
                return Invalid(why);

            int n = winches.Length;
            var current = new float[n];
            for (int i = 0; i < n; i++)
                current[i] = Mathf.Clamp01(winches[i].rope.currentLength);

            var plan = new TrimPlan { Winches = winches, Current = current, Valid = true };
            plan.CurrentScore = model.RobustForward(current);
            plan.CurrentNominal = model.Forward(current, 0f);

            // Candidates: every combination of lengths within maxMove of now, on a grid anchored at the current
            // length so "stay put" is always a candidate.
            float step = n == 1 ? SingleSheetStep : DualSheetStep;
            var axes = new List<float>[n];
            for (int i = 0; i < n; i++)
            {
                axes[i] = new List<float>();
                int k = Mathf.FloorToInt(maxMove / step + 1e-4f);
                for (int s = -k; s <= k; s++)
                {
                    float l = current[i] + s * step;
                    if (l < -1e-4f || l > 1f + 1e-4f) continue;
                    axes[i].Add(Mathf.Clamp01(l));
                }
                // Reach the ends of the rope even when they fall between grid points.
                if (current[i] - maxMove <= 0f && !axes[i].Contains(0f)) axes[i].Add(0f);
                if (current[i] + maxMove >= 1f && !axes[i].Contains(1f)) axes[i].Add(1f);
            }

            var scored = new List<(float[] lengths, float score, float move)>();
            var idx = new int[n];
            while (true)
            {
                var lengths = new float[n];
                float move = 0f;
                for (int i = 0; i < n; i++)
                {
                    lengths[i] = axes[i][idx[i]];
                    move += Mathf.Abs(lengths[i] - current[i]);
                }
                if (model.Reachable(current, lengths))
                    scored.Add((lengths, model.RobustForward(lengths), move));

                int d = 0;
                while (d < n && ++idx[d] >= axes[d].Count) { idx[d] = 0; d++; }
                if (d == n) break;
            }

            float best = float.MinValue;
            foreach (var c in scored)
                best = Mathf.Max(best, c.score);

            // Among candidates as good as the best, take the smallest move (which keeps a well-trimmed sail still).
            float threshold = best - Mathf.Max(Mathf.Abs(best) * NearBestFraction, 1e-3f);
            float[] pick = current;
            float pickMove = float.MaxValue;
            float pickScore = plan.CurrentScore;
            foreach (var c in scored)
            {
                if (c.score < threshold) continue;
                if (c.move < pickMove - 1e-5f || (Mathf.Abs(c.move - pickMove) <= 1e-5f && c.score > pickScore))
                {
                    pick = c.lengths;
                    pickMove = c.move;
                    pickScore = c.score;
                }
            }

            plan.Target = pick;
            plan.TargetScore = pickScore;
            plan.TargetNominal = model.Forward(pick, 0f);
            return plan;
        }

        // ------------------------------------------------------------------ posed sails

        /// <summary>
        /// How far to swing a sail that is only posed, with no hinge, sheets or ship of its own to model (<see
        /// cref="TraderSailTrim"/>): the angle (degrees) with the most forward force by the game's formula, at worst over
        /// the same wind shifts as any other trim. Where nothing draws, the angle nearest to drawing: hauled right in.
        /// </summary>
        /// <param name="push">Per degree of swing, the unit direction the sail pushes in the hull's frame (x right, z ahead).</param>
        /// <param name="closest">The least swing the sheets allow.</param>
        /// <param name="inReach">Whether the rigging lets the sail swing that far. Ignored where the sail can't draw fully within it.</param>
        /// <param name="awa">Apparent wind angle off the bow, 0-180.</param>
        /// <param name="side">The leeward side: 1 starboard, -1 port.</param>
        internal static int IdealSwing(Vector3[] push, int closest, System.Func<int, bool> inReach, float awa, int side, float upwindEfficiency)
        {
            int best = -1, bestAnywhere = closest;
            float bestScore = float.MinValue, bestAnywhereScore = float.MinValue;
            for (int a = Mathf.Clamp(closest, 0, push.Length - 1); a < push.Length; a++)
            {
                float worst = float.MaxValue;
                foreach (float s in WindShifts)
                    worst = Mathf.Min(worst, PosedForward(push[a], awa + s * WindShiftMargin, side, upwindEfficiency, out _));
                if (worst > bestAnywhereScore)
                {
                    bestAnywhere = a;
                    bestAnywhereScore = worst;
                }
                if (worst <= bestScore || !inReach(a))
                    continue;
                PosedForward(push[a], awa, side, upwindEfficiency, out float attack);
                if (attack >= 16f)
                {
                    best = a;
                    bestScore = worst;
                }
            }
            return best >= 0 ? best : bestAnywhere;
        }

        // SailModel.ForceAtPose for a wind of 1 and a full sail, with the wind's angle to the sail taken from the way the
        // sail pushes: below zero, the wind is on its wrong side.
        private static float PosedForward(Vector3 push, float awa, int side, float upwindEfficiency, out float attack)
        {
            float rad = awa * Mathf.Deg2Rad;
            var wind = new Vector3(side * Mathf.Sin(rad), 0f, -Mathf.Cos(rad));
            attack = Mathf.Asin(Mathf.Clamp(Vector3.Dot(wind, push), -1f, 1f)) * Mathf.Rad2Deg;
            if (attack < 13f)
                return -LuffPenalty * (13f - attack);

            float applied = Mathf.Lerp(upwindEfficiency, 1f, attack / 90f) * Mathf.InverseLerp(13f, 16f, attack);
            float offBow = Mathf.Acos(Mathf.Clamp(push.z, -1f, 1f)) * Mathf.Rad2Deg;
            float ahead = offBow > 90f ? -0.33f : 1f;
            if (offBow > 90f) offBow = 180f - offBow;
            return ahead * applied * Mathf.Lerp((90f - offBow) / 90f, 1f, upwindEfficiency);
        }

        // ------------------------------------------------------------------ sail model

        /// <summary>
        /// A snapshot of one sail: its hinge (world axis, current angle in the frame the sheet limits use), the vectors
        /// the game's force formula reads, and a function from sheet lengths to the hinge's limit interval.
        /// </summary>
        internal sealed class SailModel
        {
            private Sail sail;
            private Transform ship;
            private bool square;
            private float u;
            private float totalWindForce;
            private float unrollMult;

            private Vector3 axisW;
            private float currentAngle;
            private Vector3 pivotToCenter;
            private Vector3 pivotToWindcenter;
            private Vector3 pivotToMass;
            private Vector3 gravityForce;
            private float windForceGain;
            private readonly Dictionary<float, float[]> torqueTables = new Dictionary<float, float[]>();
            private Vector3 wcRight, wcUp, wcForward, sailUp, sailRight;
            private Vector3 apparentWind;

            private System.Func<float[], Vector2> limitsFor;
            // Two-sheet sails: degrees of play between the sheets' limits, negative when they cross.
            private System.Func<float[], float> playFor;

            /// <summary>Whether the crew can work the sheets from one set of lengths to another (<see cref="OpposedSheets"/>).</summary>
            public bool Reachable(float[] current, float[] target) =>
                playFor == null || OpposedSheets.Reachable(current, target, playFor(target));

            /// <summary>
            /// A model of the sail now. <paramref name="unrollOverride"/> scores the sail as if hoisted that far (the sail
            /// planner scores every sail at full hoist, a furled one included); null uses the present hoist.
            /// </summary>
            public static SailModel Build(Sail sail, GPButtonRopeWinch[] winches, out string why, float? unrollOverride = null)
            {
                why = null;
                var hinge = sail.GetComponent<HingeJoint>();
                if (hinge == null) { why = "no hinge"; return null; }

                var m = new SailModel
                {
                    sail = sail,
                    ship = sail.shipRigidbody.transform,
                    square = sail.squareSail,
                    u = sail.upwindEfficiency,
                    totalWindForce = (float)TotalWindForceField.GetValue(sail),
                    apparentWind = sail.apparentWind,
                };
                float yardMult = Debugger.instance != null ? Debugger.instance.debugYardMult : 0f;
                m.unrollMult = unrollOverride ?? Mathf.Max(yardMult, sail.currentUnroll);
                // MoreSailwindSails' gaffs and spritsails forget the wind while furled, and are pushed elsewhere when reefed.
                var staged = MoreSails.Get(sail);
                var centre = sail.windcenter.position;
                if (staged != null)
                {
                    centre = staged.Centre(m.unrollMult);
                    m.apparentWind = MoreSails.ApparentWind(sail);
                    m.totalWindForce = m.apparentWind.magnitude * ShipReader.WindAtHeight(centre.y) * sail.GetCurrentShadowMult();
                }
                if (m.totalWindForce <= 0.01f || m.apparentWind.sqrMagnitude < 0.01f) { why = "no wind"; return null; }
                if (m.unrollMult <= 0.01f) { why = "sail furled"; return null; }

                var t = sail.transform;
                m.axisW = t.TransformDirection(hinge.axis).normalized;
                Vector3 pivot = t.TransformPoint(hinge.anchor);
                m.Pivot = pivot;
                m.pivotToCenter = centre - pivot;
                m.pivotToWindcenter = m.pivotToCenter;
                // Sail.ApplyRotationFromWind pushes the windcenter downwind; gravity pulls the sail's mass (it matters
                // on a jib, whose forestay hinge is tilted: the jib rests well short of streaming).
                var body = sail.GetComponent<Rigidbody>();
                m.windForceGain = 0.22f * sail.GetCurrentShadowMult();
                if (body != null)
                {
                    m.pivotToMass = body.worldCenterOfMass - pivot;
                    m.gravityForce = body.useGravity ? Physics.gravity * body.mass : Vector3.zero;
                }
                m.wcRight = sail.windcenter.right;
                m.wcUp = sail.windcenter.up;
                m.wcForward = sail.windcenter.forward;
                m.sailUp = MoreSails.PushesByWindcenter(sail) ? m.wcUp : t.up;
                m.sailRight = t.right;

                Quaternion? initial = null;
                var ropes = new RopeController[winches.Length];
                for (int i = 0; i < winches.Length; i++) ropes[i] = winches[i].rope;

                if (ropes.Length == 1 && ropes[0] is RopeControllerSailAngle simple)
                {
                    initial = Quaternion.Euler((Vector3)SimpleInitialEulerField.GetValue(simple));
                    float minA = sail.minAngle, maxA = sail.maxAngle;
                    float fixedMin = hinge.limits.min, fixedMax = hinge.limits.max;
                    if (simple.limitBoth)
                    {
                        float c = simple.limitBothClosestAngle, p = simple.closestAnglePadding;
                        m.limitsFor = L => new Vector2(Mathf.Lerp(c - p, minA, L[0]), Mathf.Lerp(c + p, maxA, L[0]));
                    }
                    else if (simple.limitMax)
                        m.limitsFor = L => new Vector2(fixedMin, Mathf.Lerp(minA, maxA, L[0]));
                    else
                        m.limitsFor = L => new Vector2(Mathf.Lerp(maxA, minA, L[0]), fixedMax);
                }
                else if (ropes.Length == 2 && ropes[0] is RopeControllerSailAngleJib j0 && ropes[1] is RopeControllerSailAngleJib j1)
                {
                    var master = j0.jibAngleMaster;
                    initial = (Quaternion)JibInitialRotField.GetValue(master);
                    float minA = sail.minAngle, maxA = sail.maxAngle;
                    // Each sheet gives an interval; the master keeps the overlap (min of maxes, max of mins), and
                    // when the left sheet's min passes the right sheet's max it parks the sail between them.
                    RopeControllerSailAngleJib left = j0.side == RopeControllerSailAngleJib.JibWinch.left ? j0 : j1;
                    int li = left == j0 ? 0 : 1, ri = 1 - li;
                    var right = li == 0 ? j1 : j0;
                    m.limitsFor = L =>
                    {
                        float lMin = Mathf.Lerp(left.closestAngle - left.closestAnglePadding, minA, L[li]);
                        float lMax = Mathf.Lerp(left.closestAngle + left.closestAnglePadding, maxA, L[li]);
                        float rMin = Mathf.Lerp(right.closestAngle - right.closestAnglePadding, minA, L[ri]);
                        float rMax = Mathf.Lerp(right.closestAngle + right.closestAnglePadding, maxA, L[ri]);
                        if (rMax <= lMin)
                        {
                            float mid = (rMax + lMin) / 2f;
                            return new Vector2(mid, mid);
                        }
                        return new Vector2(Mathf.Max(lMin, rMin), Mathf.Min(lMax, rMax));
                    };
                    m.playFor = L =>
                        Mathf.Lerp(right.closestAngle + right.closestAnglePadding, maxA, L[ri])
                        - Mathf.Lerp(left.closestAngle - left.closestAnglePadding, minA, L[li]);
                }
                else if (ropes.Length == 2 && ropes[0] is RopeControllerSailAngleSquare s0 && ropes[1] is RopeControllerSailAngleSquare s1)
                {
                    var master = s0.squareAngleMaster;
                    initial = (Quaternion)SquareInitialRotField.GetValue(master);
                    float minA = sail.minAngle, maxA = sail.maxAngle;
                    int li = s0.side == RopeControllerSailAngleSquare.WinchSide.left ? 0 : 1, ri = 1 - li;
                    m.limitsFor = L =>
                    {
                        float fromLeft = Mathf.Lerp(minA, maxA, L[li]);   // upper bound
                        float fromRight = Mathf.Lerp(maxA, minA, L[ri]);  // lower bound
                        if (fromLeft <= fromRight)
                            fromLeft = fromRight = (fromLeft + fromRight) / 2f;
                        return new Vector2(fromRight - 0.01f, fromLeft + 0.01f);
                    };
                    m.playFor = L => Mathf.Lerp(minA, maxA, L[li]) - Mathf.Lerp(maxA, minA, L[ri]);
                }
                else
                {
                    why = "unsupported sheet rig";
                    return null;
                }

                m.currentAngle = HingeAngle(t.localRotation, initial.Value, hinge.axis);
                return m;
            }

            /// <summary>Signed rotation about the hinge axis from the controller's rest rotation, -180..180.</summary>
            private static float HingeAngle(Quaternion local, Quaternion rest, Vector3 axis)
            {
                var q = Quaternion.Inverse(rest) * local;
                q.ToAngleAxis(out float angle, out Vector3 ax);
                if (float.IsNaN(ax.x) || float.IsInfinity(ax.x)) return 0f;
                if (Vector3.Dot(ax, axis) < 0f) angle = -angle;
                return Mathf.DeltaAngle(0f, angle);
            }

            /// <summary>Worst forward force over the wind-shift spread.</summary>
            public float RobustForward(float[] lengths)
            {
                float worst = float.MaxValue;
                foreach (float s in WindShifts)
                    worst = Mathf.Min(worst, Forward(lengths, s * WindShiftMargin));
                return worst;
            }

            /// <summary>Predicted unamplifiedForwardForce at these sheet lengths with the apparent wind turned by shift degrees.</summary>
            public float Forward(float[] lengths, float shiftDeg)
            {
                Vector3 aw = shiftDeg == 0f ? apparentWind : Quaternion.AngleAxis(shiftDeg, Vector3.up) * apparentWind;
                float rest = RestAngle(lengths, shiftDeg, aw);
                var turn = Quaternion.AngleAxis(rest - currentAngle, axisW);
                float forward = ForceAtPose(turn, aw, out bool luffing, out _);
                if (luffing)
                {
                    // Luffing (see ForwardAtPose). If the sheets hold nothing either, count the slack too, so a trim
                    // that cannot yet reach the sail still takes in the slack toward it.
                    Vector2 lim = limitsFor(lengths);
                    float lo = Mathf.Min(lim.x, lim.y), hi = Mathf.Max(lim.x, lim.y);
                    float slack = Mathf.Max(0f, Mathf.Min(rest - lo, hi - rest));
                    forward -= LuffPenalty * slack;
                }
                return forward;
            }

            /// <summary>
            /// Where the sail settles for these sheet lengths: from where it is now (clamped into the new limits) it
            /// swings the way the wind and gravity turn it until the torque changes sign or a limit stops it.
            /// </summary>
            internal Vector3 Pivot { get; private set; }
            internal Vector3 AxisWorld => axisW;

            /// <summary>
            /// Breathing Lateens pushes its lateens from a fixed point in sail space instead of the windcenter (whose
            /// position it moves with the yard pitch). Use that point for the wind torque.
            /// </summary>
            internal void OverrideWindPoint(Vector3 world)
            {
                pivotToCenter = world - Pivot;
                torqueTables.Clear();
            }

            /// <summary>The rotation about the hinge that takes the sail from its pose now to where it rests at these lengths.</summary>
            internal Quaternion RestTurn(float[] lengths, float shiftDeg, Vector3 aw) =>
                Quaternion.AngleAxis(RestAngle(lengths, shiftDeg, aw) - currentAngle, axisW);

            public float RestAngle(float[] lengths, float shiftDeg, Vector3 aw)
            {
                Vector2 lim = limitsFor(lengths);
                float lo = Mathf.Min(lim.x, lim.y), hi = Mathf.Max(lim.x, lim.y);
                var table = TorqueTable(shiftDeg, aw);

                float a = Mathf.Clamp(currentAngle, lo, hi);
                float t = TorqueAt(table, a);
                if (Mathf.Abs(t) < 1e-5f) return a;
                float dir = Mathf.Sign(t);
                for (int i = 0; i < 360; i++)
                {
                    float next = a + dir;
                    if (next >= hi) return hi;
                    if (next <= lo) return lo;
                    float tn = TorqueAt(table, next);
                    if (Mathf.Sign(tn) != dir)
                        return a + dir * Mathf.Abs(t) / Mathf.Max(Mathf.Abs(t) + Mathf.Abs(tn), 1e-6f);
                    a = next;
                    t = tn;
                }
                return a;
            }

            // Torque about the hinge axis at 1-degree steps from currentAngle-180 to currentAngle+180, per wind shift.
            private float[] TorqueTable(float shiftDeg, Vector3 aw)
            {
                if (torqueTables.TryGetValue(shiftDeg, out var table))
                    return table;
                table = new float[361];
                Vector3 windForce = aw * windForceGain;
                for (int k = 0; k <= 360; k++)
                {
                    var q = Quaternion.AngleAxis(k - 180, axisW);
                    Vector3 torque = Vector3.Cross(q * pivotToCenter, windForce) + Vector3.Cross(q * pivotToMass, gravityForce);
                    table[k] = Vector3.Dot(torque, axisW);
                }
                torqueTables[shiftDeg] = table;
                return table;
            }

            private float TorqueAt(float[] table, float angle)
            {
                float x = Mathf.Clamp(angle - currentAngle + 180f, 0f, 360f);
                int i = Mathf.Min((int)x, 359);
                return Mathf.Lerp(table[i], table[i + 1], x - i);
            }

            /// <summary>
            /// Forward force (unamplifiedForwardForce) and side force (unamplifiedSidewayForce, + toward the ship's right)
            /// in the present wind at these sheet lengths, and where the windcenter (the point ApplyForce pushes) rests.
            /// </summary>
            public float Forces(float[] lengths, out float side, out Vector3 windcenter)
            {
                var turn = RestTurn(lengths, 0f, apparentWind);
                windcenter = Pivot + turn * pivotToWindcenter;
                return ForceAtPose(turn, apparentWind, out _, out side);
            }

            /// <summary>Where a point of the sail (world, as it hangs now) comes to rest at these sheet lengths.</summary>
            public Vector3 Swung(float[] lengths, Vector3 point) => Pivot + RestTurn(lengths, 0f, apparentWind) * (point - Pivot);

            // Sail.UpdateWindForceOnSail with the sail turned about its hinge.
            private float ForceAtPose(Quaternion turn, Vector3 aw, out bool luffing, out float side)
            {
                luffing = false;
                side = 0f;
                Vector3 chord = turn * (square ? wcUp : wcRight);
                float num = Vector3.Angle(aw, chord);
                if (num > 90f) num = 180f - num;
                float num2 = Vector3.Angle(aw, turn * wcForward);
                if (num2 > 90f) num2 = 180f - num2;
                num2 -= (90f - num2) * 0.44f;
                float rel = num * (num2 / 90f);

                // A luffing sail makes nothing; score it by how far it is from drawing, so that when every reachable
                // length luffs the trim still hauls toward the one that will.
                if (rel < 13f)
                {
                    luffing = true;
                    return -LuffPenalty * (13f - rel);
                }

                float applied = Mathf.Lerp(totalWindForce * u, totalWindForce, rel / 90f) * unrollMult;
                applied *= Mathf.InverseLerp(13f, 16f, rel);
                if (applied <= 0f) return 0f;

                Vector3 n1 = turn * (square ? sailRight : sailUp);
                Vector3 dir = Vector3.Angle(aw, n1) < Vector3.Angle(aw, -n1) ? n1 : -n1;
                float theta = Vector3.Angle(dir, ship.forward);
                float sign = theta > 90f ? -0.33f : 1f;
                float sideSign = Vector3.Angle(dir, ship.right) > 90f ? -1f : 1f;
                if (theta > 90f) theta = 180f - theta;
                side = sideSign * applied * (theta / 90f);
                return sign * applied * Mathf.Lerp((90f - theta) / 90f, 1f, u);
            }

            /// <summary>Diagnostics for the harness: current hinge angle, limits now, and stream angle.</summary>
            public string Describe(float[] lengths)
            {
                Vector2 lim = limitsFor(lengths);
                float rest = RestAngle(lengths, 0f, apparentWind);
                return $"hinge {currentAngle:F1}  limits [{lim.x:F1},{lim.y:F1}]  predicted rest {rest:F1}  predicted {Forward(lengths, 0f):F2}";
            }

            public static string DescribeSail(Sail sail, GPButtonRopeWinch[] winches)
            {
                var m = Build(sail, winches, out string why);
                if (m == null) return why;
                var l = new float[winches.Length];
                for (int i = 0; i < l.Length; i++) l[i] = winches[i].rope.currentLength;
                return m.Describe(l);
            }
        }

        /// <summary>Harness/diagnostic view of the model for a sail's current state.</summary>
        public static string Describe(ICommonSailActions sail)
        {
            if (sail is SimpleSail s) return SailModel.DescribeSail(s.getRealSail(), new[] { s.getSheetWinch() });
            if (sail is DualSheetSail d) return SailModel.DescribeSail(d.getRealSail(), new[] { d.getPortSheetWinch(), d.getStarboardSheetWinch() });
            return "unsupported";
        }
    }
}
