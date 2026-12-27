using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The trim plan for a Breathing Lateens lateen: target sheet length, yard pitch and sheet ease, plus whether the
    /// yard should be dipped to the other side of the mast.
    /// </summary>
    public sealed class LateenTrimPlan
    {
        public const int Sheet = 0, Pitch = 1, Ease = 2;
        public static readonly string[] DimensionNames = { "sheet", "pitch", "ease" };

        /// <summary>How close a pitch or ease must be to its target to count as there.</summary>
        public const float FieldTolerance = 0.02f;

        public bool Valid;
        public string Reason;
        /// <summary>Sheet length, yard pitch, sheet ease: now and the target.</summary>
        public float[] Current = new float[3];
        public float[] Target = new float[3];
        /// <summary>Worst forward force over the wind-shift spread and the pitch/ease margin, now and at the target.</summary>
        public float CurrentScore, TargetScore;
        /// <summary>Forward force in the present wind, now and at the target.</summary>
        public float CurrentNominal, TargetNominal;
        /// <summary>
        /// The yard is on the bad tack (as Breathing Lateens shows it) and should be dipped to the good one. Decided by
        /// tack alone, not by <see cref="DipScore"/>: the sandbox sometimes scores the bad tack higher, which looks like
        /// a Breathing Lateens artifact, and dipping by score confused players.
        /// </summary>
        public bool DipRecommended;
        /// <summary>Robust forward force at the target, dipped (only computed when a dip was considered; logged only).</summary>
        public float DipScore = float.NaN;
        public float MaxMove;
        /// <summary>
        /// The best trim found with no limit on the moves, and its robust score. <see cref="Target"/> is that trim for an
        /// ideal plan, and a step toward it for a crewman's (<see cref="StepToward"/>).
        /// </summary>
        public float[] Ideal = new float[3];
        public float IdealScore = float.NaN;
        /// <summary>What the plan was made for: the side the yard was on, and the apparent wind's angle off the bow.</summary>
        public int DipSide;
        public float WindAngle;
        public int Evaluations;
        public int Frames;
        public float CreatedAt;

        internal static LateenTrimPlan Invalid(string reason) => new LateenTrimPlan { Valid = false, Reason = reason, CreatedAt = Time.time };

        /// <summary>From one trim toward another, each control by at most maxMove.</summary>
        public static float[] StepToward(float[] from, float[] to, float maxMove)
        {
            var step = new float[from.Length];
            for (int i = 0; i < from.Length; i++)
                step[i] = Mathf.Clamp01(Mathf.MoveTowards(from[i], to[i], maxMove));
            return step;
        }

        /// <summary>A sail making at least this share of the ideal's force is drawing well enough not to be spoiled.</summary>
        public const float DrawingShare = 0.5f;

        /// <summary>
        /// Whether to take a step toward the ideal, by the robust scores of the present trim, the step and the ideal. A
        /// step may gain nothing by itself: a lateen eased right out still luffs after one, and must be hauled in all the
        /// same. Only a sail that already draws well is not made worse on the way.
        /// </summary>
        public static bool StepIsWorthTaking(float present, float step, float ideal, float margin) =>
            ideal > present + margin && (step >= present - margin || present < ideal * DrawingShare);

        public static float Tolerance(int dim) => dim == Sheet ? WinchTarget.TargetTolerance : FieldTolerance;

        public bool Moves(int dim) => Valid && Mathf.Abs(Target[dim] - Current[dim]) > Tolerance(dim);

        public bool HasMove => Valid && (Moves(Sheet) || Moves(Pitch) || Moves(Ease));

        /// <summary>The largest change any one control needs (0 when invalid).</summary>
        public float MaxDeviation
        {
            get
            {
                if (!Valid) return 0f;
                float d = 0f;
                for (int i = 0; i < 3; i++)
                    if (Moves(i))
                        d = Mathf.Max(d, Mathf.Abs(Target[i] - Current[i]));
                return d;
            }
        }

        public override string ToString()
        {
            if (!Valid) return "no lateen plan (" + Reason + ")";
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < 3; i++)
                sb.Append(i == 0 ? "" : ", ").Append(DimensionNames[i]).Append($" {Current[i]:F2}->{Target[i]:F2}");
            sb.Append($"  robust {CurrentScore:F2}->{TargetScore:F2}  nominal {CurrentNominal:F2}->{TargetNominal:F2}");
            if (!float.IsNaN(DipScore))
                sb.Append($"  dipped {DipScore:F2}{(DipRecommended ? " (bad tack: dip)" : "")}");
            if (MaxMove < 1f && !float.IsNaN(IdealScore))
                sb.Append($"  toward {Ideal[Sheet]:F2}/{Ideal[Pitch]:F2}/{Ideal[Ease]:F2} ({IdealScore:F2})");
            sb.Append($"  [{Evaluations} evals, {Frames} frames]");
            return sb.ToString();
        }
    }

    /// <summary>
    /// Plans lateen trims under Breathing Lateens. That mod's force depends on 3D yard geometry, a clew solver and
    /// smoothed state, so instead of re-deriving it this runs the mod's own solver in a sandbox: inside one frame it
    /// snapshots everything the solver touches, poses the sail at a candidate (the sheet turns the sail about its hinge;
    /// pitch, ease and dip side are fields), steps the solver until it settles, reads the force the mod's
    /// UpdateWindForceOnSail postfix would apply, and restores the snapshot. Physics and rendering never see the
    /// candidate. With no candidate change the sandbox reproduces the live forces exactly (checked 2026-12-03).
    ///
    /// The search for the ideal takes the best of the present trim and a coarse grid (<see cref="GridSheets"/> by
    /// <see cref="GridPitches"/>), then does coordinate descent (sheet, pitch, ease, twice) from there, then drops any
    /// move that does not earn its keep. The grid matters for a sail eased right out: it lies along the wind, no one
    /// control moved alone makes it draw, and descent from the present trim finds nothing (seen in play 2026-12-26).
    /// A crewman's trim is a step of at most <see cref="Job.MaxMove"/> per control toward the ideal, even if the step
    /// itself does not draw yet (<see cref="LateenTrimPlan.StepIsWorthTaking"/>). Candidates are scored like the vanilla solver: worst
    /// forward force over ±<see cref="SailTrimSolver.WindShiftMargin"/> degrees of apparent-wind shift, and over
    /// ±<see cref="ControlMargin"/> of yard pitch and of sheet ease. The control margin keeps plans off Breathing
    /// Lateens' slack-sheet cliff: past a yard pitch that falls as ease rises (about 0.72 at ease 0.5, broad reach,
    /// measured 2026-12-05) the sheet goes slack, the clew drops and the force collapses within a few hundredths of
    /// pitch; a trim on the edge scored well on wind shift alone and then sagged. The work is
    /// spread over frames with a time budget (<see cref="LateenTrimPlanner"/>); every frame re-scores its reference
    /// point, so comparisons are always made within one frame's snapshot.
    /// </summary>
    internal static class LateenTrimSolver
    {
        /// <summary>
        /// Most seconds of sail time each candidate is settled for (at the sandbox's fixed step); it stops sooner once
        /// Breathing Lateens' solver has settled (<see cref="SettleProbe"/>), unless <see cref="StopWhenSettled"/> is off.
        /// </summary>
        internal const float SettleSeconds = 4f;
        /// <summary>Harness: false to always step the full <see cref="SettleSeconds"/> (to compare plans).</summary>
        internal static bool StopWhenSettled = true;
        /// <summary>A move must gain this fraction of the force to be made (as the vanilla solver's near-best rule).</summary>
        internal const float NearBestFraction = 0.01f;
        /// <summary>Yard pitch and sheet ease are also scored this far either side (see the class summary).</summary>
        internal const float ControlMargin = 0.05f;

        private static readonly float[] WindShifts = { -1f, 0f, 1f };
        private static readonly float[] ControlMarginSigns = { -1f, 1f };
        private static readonly float[] CrewOffsets = { 0.025f, 0.05f, 0.1f, 0.2f };
        private static readonly float[] IdealOffsets = { 0.05f, 0.1f, 0.2f, 0.4f };

        private static readonly float[] GridSheets = { 0.1f, 0.3f, 0.5f, 0.7f, 0.9f };
        private static readonly float[] GridPitches = { 0.4f, 0.8f };
        private const float GridEase = 0.3f;

        private static readonly FieldInfo TotalWindForceField = AccessTools.Field(typeof(Sail), "totalWindForce");
        private static readonly FieldInfo SailRigidbodyField = AccessTools.Field(typeof(Sail), "sailRigidbody");

        // The Sail fields Breathing Lateens' force postfix writes. The sandbox restores them, since ApplyForce (in
        // FixedUpdate) could otherwise push the boat with a candidate's force before Sail.Update recomputes them.
        private static readonly AccessTools.FieldRef<Sail, float> RelativeWindAngleRef = AccessTools.FieldRefAccess<Sail, float>("relativeWindAngle");
        private static readonly AccessTools.FieldRef<Sail, float> UnampForwardRef = AccessTools.FieldRefAccess<Sail, float>("unamplifiedForwardForce");
        private static readonly AccessTools.FieldRef<Sail, float> UnampSidewayRef = AccessTools.FieldRefAccess<Sail, float>("unamplifiedSidewayForce");
        private static readonly AccessTools.FieldRef<Sail, bool> PushingBackwardsRef = AccessTools.FieldRefAccess<Sail, bool>("pushingBoatBackwards");

        /// <summary>How the sandbox turns the stepped state into forward and side force.</summary>
        internal enum ForceSource
        {
            /// <summary>Call Breathing Lateens' own postfix when it resolved, else the copy (the normal setting).</summary>
            ModPostfix,
            /// <summary>Always the hand copy of the postfix in <see cref="Sandbox.CopiedForce"/>.</summary>
            Copy,
            /// <summary>Both, scoring with the postfix and recording the difference and time of each (harness).</summary>
            Compare,
        }

        internal static ForceSource ForceMode = ForceSource.ModPostfix;

        /// <summary>What <see cref="ForceSource.Compare"/> recorded since the last <see cref="ForceStats.Reset"/>.</summary>
        internal static class ForceStats
        {
            public static int Count;
            public static double PostfixTicks, CopyTicks;
            public static float MaxForwardDiff, MaxSideDiff, MaxForward;

            public static void Reset()
            {
                Count = 0;
                PostfixTicks = CopyTicks = 0;
                MaxForwardDiff = MaxSideDiff = MaxForward = 0f;
            }

            public static string Report()
            {
                double us = 1e6 / Stopwatch.Frequency;
                return Count == 0 ? "no comparisons (set ForceMode = Compare)"
                    : $"{Count} compared | postfix {PostfixTicks * us / Count:F2} us/call, copy {CopyTicks * us / Count:F2} us/call"
                      + $" | max |fwd diff| {MaxForwardDiff:G4}, max |side diff| {MaxSideDiff:G4} (max |fwd| {MaxForward:G4})";
            }
        }

        /// <summary>A candidate trim: sheet length, yard pitch, sheet ease and dip side.</summary>
        internal struct Point
        {
            public float Sheet, Pitch, Ease;
            public int Dip;
            public Point(float sheet, float pitch, float ease, int dip) { Sheet = sheet; Pitch = pitch; Ease = ease; Dip = dip; }
            public float this[int dim]
            {
                get => dim == 0 ? Sheet : dim == 1 ? Pitch : Ease;
                set { if (dim == 0) Sheet = value; else if (dim == 1) Pitch = value; else Ease = value; }
            }
            public Point(float[] trim, int dip) : this(trim[0], trim[1], trim[2], dip) { }
            public float[] ToArray() => new[] { Sheet, Pitch, Ease };
            public override string ToString() => $"sheet {Sheet:F3} pitch {Pitch:F3} ease {Ease:F3} dip {Dip}";
        }

        internal struct Result
        {
            public float Robust, Nominal, Side, Alpha, Luff, Stall, Tack;
            /// <summary>Where the windcenter (the point ApplyForce pushes) sat in the nominal variant.</summary>
            public Vector3 Windcenter;
        }

        // ------------------------------------------------------------------ sandbox

        /// <summary>
        /// One frame's sandbox over a lateen. Open it, evaluate candidates, and dispose it before the frame ends: the
        /// constructor snapshots and the dispose restores.
        /// </summary>
        internal sealed class Sandbox : IDisposable
        {
            private const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            private static readonly Dictionary<Type, FieldInfo[]> ValueFieldCache = new Dictionary<Type, FieldInfo[]>();

            private readonly Sail sail;
            private readonly LateenTrim trim;
            private readonly SailTrimSolver.SailModel hinge;
            private readonly Action lateUpdate;
            private readonly Transform shipTf;
            private readonly Vector3 apparentWind;
            private readonly float totalWindForce;

            private readonly FieldInfo[] stateFields;
            private readonly object[] stateValues;
            private readonly List<(object entry, FieldInfo[] fields, object[] values)> nested = new List<(object, FieldInfo[], object[])>();
            private readonly Transform[] transforms;
            private readonly Vector3[] localPos;
            private readonly Quaternion[] localRot;
            private readonly Vector3[] localScale;
            private readonly Vector3 sailPos;
            private readonly Quaternion sailRot;
            private readonly RopeEffect rope;
            private readonly float ropeCurrent, ropeTotal;
            private readonly float sailRelAngle, sailApplied, sailFwd, sailSide, sailUpwind;
            private readonly bool sailBackwards;
            private bool dirty;

            public string Error { get; }
            public bool Ok => Error == null;
            /// <summary>The windcenter's world position after the last evaluation (Breathing Lateens moves it with the yard).</summary>
            public Vector3 LastWindcenter { get; private set; }
            public int Evaluations { get; private set; }
            /// <summary>Solver steps run in this sandbox (all evaluations).</summary>
            public int Steps { get; private set; }

            public Sandbox(Sail sail, LateenTrim trim, GPButtonRopeWinch sheetWinch)
            {
                this.sail = sail;
                this.trim = trim;
                if (sail == null || trim == null || sheetWinch == null) { Error = "no sail"; return; }
                if (sail.shipRigidbody == null) { Error = "no ship"; return; }
                if (GameState.currentShipyard != null) { Error = "in the shipyard"; return; }
                if (sail.currentUnroll < 0.05f) { Error = "sail furled"; return; }
                if (trim.IsDipping) { Error = "dipping"; return; }
                if (!(bool)BreathingLateens.ValidAeroProp.GetValue(trim.State, null)) { Error = "no aerodynamics yet"; return; }

                hinge = SailTrimSolver.SailModel.Build(sail, new[] { sheetWinch }, out string why);
                if (hinge == null) { Error = why; return; }
                hinge.OverrideWindPoint(sail.transform.TransformPoint(trim.BaseWindCenterInSailSpace));

                lateUpdate = (Action)Delegate.CreateDelegate(typeof(Action), trim.State, BreathingLateens.LateUpdateMethod);
                shipTf = sail.shipRigidbody.transform;
                apparentWind = sail.apparentWind;
                totalWindForce = (float)TotalWindForceField.GetValue(sail);

                var stateType = trim.State.GetType();
                stateFields = ValueFields(stateType);
                stateValues = stateFields.Select(f => f.GetValue(trim.State)).ToArray();
                // Value fields of the objects in the state's lists (the sheet attachment entries).
                foreach (var f in stateType.GetFields(Inst))
                {
                    if (!(f.GetValue(trim.State) is System.Collections.IList list) || f.FieldType.IsArray)
                        continue;
                    foreach (var entry in list)
                    {
                        if (entry == null || entry.GetType().IsValueType || entry is UnityEngine.Object) continue;
                        var ef = ValueFields(entry.GetType());
                        nested.Add((entry, ef, ef.Select(x => x.GetValue(entry)).ToArray()));
                    }
                }

                transforms = sail.GetComponentsInChildren<Transform>(true);
                localPos = transforms.Select(x => x.localPosition).ToArray();
                localRot = transforms.Select(x => x.localRotation).ToArray();
                localScale = transforms.Select(x => x.localScale).ToArray();
                sailPos = sail.transform.position;
                sailRot = sail.transform.rotation;

                var ropeProp = stateType.GetProperty("SheetRopeEffect", Inst);
                rope = ropeProp?.GetValue(trim.State, null) as RopeEffect;
                if (rope != null) { ropeCurrent = rope.currentRopeLength; ropeTotal = rope.totalRopeLength; }

                sailRelAngle = RelativeWindAngleRef(sail);
                sailApplied = sail.appliedWindForce;
                sailFwd = UnampForwardRef(sail);
                sailSide = UnampSidewayRef(sail);
                sailBackwards = PushingBackwardsRef(sail);
                sailUpwind = sail.upwindEfficiency;
            }

            private static FieldInfo[] ValueFields(Type t)
            {
                if (!ValueFieldCache.TryGetValue(t, out var fields))
                {
                    fields = t.GetFields(Inst).Where(f => f.FieldType.IsValueType && !f.IsInitOnly).ToArray();
                    ValueFieldCache[t] = fields;
                }
                return fields;
            }

            private void Restore()
            {
                sail.apparentWind = apparentWind;
                sail.transform.SetPositionAndRotation(sailPos, sailRot);
                for (int i = 0; i < transforms.Length; i++)
                {
                    var tr = transforms[i];
                    if (tr == sail.transform || tr == null) continue;
                    tr.localPosition = localPos[i];
                    tr.localRotation = localRot[i];
                    tr.localScale = localScale[i];
                }
                for (int i = 0; i < stateFields.Length; i++)
                    stateFields[i].SetValue(trim.State, stateValues[i]);
                foreach (var (entry, fields, values) in nested)
                    for (int i = 0; i < fields.Length; i++)
                        fields[i].SetValue(entry, values[i]);
                if (rope != null) { rope.currentRopeLength = ropeCurrent; rope.totalRopeLength = ropeTotal; }
                RelativeWindAngleRef(sail) = sailRelAngle;
                sail.appliedWindForce = sailApplied;
                UnampForwardRef(sail) = sailFwd;
                UnampSidewayRef(sail) = sailSide;
                PushingBackwardsRef(sail) = sailBackwards;
                sail.upwindEfficiency = sailUpwind;
                dirty = false;
            }

            /// <summary>
            /// Score a candidate: forward force at each wind shift and, in the present wind, with pitch and with ease
            /// moved <see cref="ControlMargin"/> either way (robust = the worst of all of them).
            /// </summary>
            public Result Evaluate(Point p)
            {
                var r = new Result { Robust = float.MaxValue };
                for (int v = 0; v < VariantCount; v++)
                {
                    if (v != NominalVariant && IsNoOpVariant(p, v)) continue;
                    float one = EvaluateVariant(p, v, out float side, out float alpha, out float luff, out float stall, out float tack);
                    r.Robust = Mathf.Min(r.Robust, one);
                    if (v == NominalVariant)
                    {
                        r.Nominal = one;
                        r.Side = side;
                        r.Alpha = alpha;
                        r.Luff = luff;
                        r.Stall = stall;
                        r.Tack = tack;
                        r.Windcenter = LastWindcenter;
                    }
                }
                return r;
            }

            /// <summary>
            /// The robust score is the worst of <see cref="VariantCount"/> variants of a point: the wind turned by each
            /// of <see cref="WindShifts"/> (the middle one, <see cref="NominalVariant"/>, is the present wind), then yard
            /// pitch and sheet ease each moved <see cref="ControlMargin"/> down and up.
            /// </summary>
            internal static readonly int VariantCount = WindShifts.Length + 2 * ControlMarginSigns.Length;
            internal static readonly int NominalVariant = Array.IndexOf(WindShifts, 0f);

            private static Point VariantPoint(Point p, int v, out float shiftDeg)
            {
                if (v < WindShifts.Length)
                {
                    shiftDeg = WindShifts[v] * SailTrimSolver.WindShiftMargin;
                    return p;
                }
                shiftDeg = 0f;
                int m = v - WindShifts.Length;
                int d = LateenTrimPlan.Pitch + m / ControlMarginSigns.Length;
                var q = p;
                q[d] = Mathf.Clamp01(p[d] + ControlMarginSigns[m % ControlMarginSigns.Length] * ControlMargin);
                return q;
            }

            /// <summary>A control-margin variant that the 0..1 clamp turns back into the point itself.</summary>
            internal static bool IsNoOpVariant(Point p, int v)
            {
                if (v < WindShifts.Length) return false;
                var q = VariantPoint(p, v, out _);
                int d = LateenTrimPlan.Pitch + (v - WindShifts.Length) / ControlMarginSigns.Length;
                return Mathf.Abs(q[d] - Mathf.Clamp01(p[d])) < 1e-4f;
            }

            public float EvaluateVariant(Point p, int v) => EvaluateVariant(p, v, out _, out _, out _, out _, out _);

            private float EvaluateVariant(Point p, int v, out float side, out float alpha, out float luff, out float stall, out float tack)
            {
                var q = VariantPoint(p, v, out float shiftDeg);
                return EvaluateAt(q, shiftDeg, out side, out alpha, out luff, out stall, out tack);
            }

            /// <summary>Forward force (unamplifiedForwardForce) at a candidate with the apparent wind turned by shiftDeg.</summary>
            public float EvaluateAt(Point p, float shiftDeg, out float side, out float alpha, out float luff, out float stall, out float tack)
            {
                if (dirty)
                    Restore();
                dirty = true;
                Evaluations++;

                Vector3 aw = shiftDeg == 0f ? apparentWind : Quaternion.AngleAxis(shiftDeg, Vector3.up) * apparentWind;
                sail.apparentWind = aw;
                var turn = hinge.RestTurn(new[] { Mathf.Clamp01(p.Sheet) }, shiftDeg, aw);
                Vector3 pivot = hinge.Pivot;
                sail.transform.SetPositionAndRotation(pivot + turn * (sailPos - pivot), turn * sailRot);

                BreathingLateens.YardPitch.SetValue(trim.State, Mathf.Clamp01(p.Pitch));
                BreathingLateens.SheetEase.SetValue(trim.State, Mathf.Clamp01(p.Ease));
                int dip = p.Dip >= 0 ? 1 : -1;
                BreathingLateens.DipSide.SetValue(trim.State, dip);
                BreathingLateens.CurrentDipT.SetValue(trim.State, dip >= 0 ? 0f : 1f);

                int steps = Mathf.CeilToInt(SettleSeconds / LateenSandboxClock.SandboxStep);
                var probe = StopWhenSettled ? BreathingLateens.Settle : null;
                var run = new SettleProbe.Run();
                LateenSandboxClock.BeginSandbox();
                try
                {
                    for (int i = 0; i < steps; i++)
                    {
                        lateUpdate();
                        Steps++;
                        if (probe != null && run.Step(probe, trim.State))
                            break;
                    }
                }
                finally
                {
                    LateenSandboxClock.EndSandbox();
                }

                LastWindcenter = sail.windcenter.position;
                var st = trim.State;
                alpha = (float)BreathingLateens.AlphaProp.GetValue(st, null);
                luff = (float)BreathingLateens.LuffProp.GetValue(st, null);
                stall = (float)BreathingLateens.StallProp.GetValue(st, null);
                tack = (float)BreathingLateens.TackQualityProp.GetValue(st, null);

                var postfix = BreathingLateens.ForcePostfix;
                if (postfix == null || ForceMode == ForceSource.Copy)
                    return CopiedForce(luff, stall, alpha, out side);

                long t0 = Stopwatch.GetTimestamp();
                bool ran = ModForce(postfix, out float fwd, out side);
                long t1 = Stopwatch.GetTimestamp();
                if (!ran)
                    return CopiedForce(luff, stall, alpha, out side);

                if (ForceMode == ForceSource.Compare)
                {
                    float copyFwd = CopiedForce(luff, stall, alpha, out float copySide);
                    long t2 = Stopwatch.GetTimestamp();
                    ForceStats.Count++;
                    ForceStats.PostfixTicks += t1 - t0;
                    ForceStats.CopyTicks += t2 - t1;
                    ForceStats.MaxForwardDiff = Mathf.Max(ForceStats.MaxForwardDiff, Mathf.Abs(copyFwd - fwd));
                    ForceStats.MaxSideDiff = Mathf.Max(ForceStats.MaxSideDiff, Mathf.Abs(copySide - side));
                    ForceStats.MaxForward = Mathf.Max(ForceStats.MaxForward, Mathf.Abs(fwd));
                }
                return fwd;
            }

            /// <summary>
            /// Breathing Lateens' own force postfix on the stepped state: the forward and side force it writes onto the
            /// sail (restored with the rest of the snapshot). False when it wrote nothing (it bails out early).
            /// </summary>
            private bool ModForce(Action<Sail, float> postfix, out float fwd, out float side)
            {
                UnampForwardRef(sail) = float.NaN;
                UnampSidewayRef(sail) = float.NaN;
                try { postfix(sail, sailUpwind); }
                catch (Exception) { fwd = side = 0f; return false; }
                fwd = UnampForwardRef(sail);
                side = UnampSidewayRef(sail);
                return !float.IsNaN(fwd) && !float.IsNaN(side);
            }

            /// <summary>
            /// A hand copy of Breathing Lateens' UpdateWindForceOnSail postfix (as of BL 1.0.2), used when the postfix
            /// itself cannot be called. Keep in step with SailPhysicsPatches in that mod.
            /// </summary>
            internal float CopiedForce(float luff, float stall, float alpha, out float side)
            {
                var st = trim.State;
                float mag = (float)BreathingLateens.AeroMagProp.GetValue(st, null);
                float hScale = (float)BreathingLateens.HorizontalScaleProp.GetValue(st, null);
                var dir = (Vector3)BreathingLateens.HorizontalDirProp.GetValue(st, null);
                float capture = (float)BreathingLateens.CaptureFactorMethod.Invoke(st, null);
                float sideMult = (float)BreathingLateens.SidewayMultMethod.Invoke(st, null);

                float yardMult = Debugger.instance != null ? Debugger.instance.debugYardMult : 0f;
                float raw = totalWindForce * mag * Mathf.Max(yardMult, sail.currentUnroll);
                if (sail.damage != null && sail.damage.sunk) raw = 0f;
                float applied = raw * hScale * Mathf.Lerp(1f, capture, Mathf.InverseLerp(25f, 80f, alpha));
                float fwdAngle = Vector3.Angle(dir, shipTf.forward);
                float fwdSign = 1f;
                if (fwdAngle > 90f) { fwdSign = -0.33f; fwdAngle = 180f - fwdAngle; }
                float rightSign = Vector3.Angle(dir, shipTf.right) > 90f ? -1f : 1f;
                // Since BL 1.0.2: luffing and stall cut the upwind boost, and an aft-pointing force gets none.
                float effUpwind = Mathf.Clamp(sail.upwindEfficiency, 0.05f, 0.88f) * (1f - luff * 0.85f) * (1f - stall * 0.55f);
                float fwdShare = fwdSign > 0f ? Mathf.Lerp((90f - fwdAngle) / 90f, 1f, effUpwind) : (90f - fwdAngle) / 90f;
                side = rightSign * applied * (fwdAngle / 90f) * sideMult;
                return fwdSign * applied * fwdShare;
            }

            public void Dispose()
            {
                if (Ok && dirty)
                    Restore();
            }
        }

        /// <summary>The apparent wind's angle off the bow (signed, level).</summary>
        internal static float WindAngle(Sail sail) =>
            Vector3.SignedAngle(Vector3.ProjectOnPlane(sail.shipRigidbody.transform.forward, Vector3.up),
                Vector3.ProjectOnPlane(-sail.apparentWind, Vector3.up), Vector3.up);

        /// <summary>The present trim of a lateen, as a point.</summary>
        internal static Point Present(LateenTrim trim, GPButtonRopeWinch sheet) =>
            new Point(Mathf.Clamp01(sheet.rope.currentLength), trim.YardPitch, trim.SheetEase, trim.DipSide);

        /// <summary>Harness/diagnostic: score explicit candidates now, in one frame (no budget).</summary>
        internal static string Probe(SimpleSail sail, params Point[] points)
        {
            var trim = BreathingLateens.Get(sail?.getRealSail());
            if (trim == null) return "not a Breathing Lateens lateen";
            var sw = Stopwatch.StartNew();
            using (var sb = new Sandbox(sail.getRealSail(), trim, sail.getSheetWinch()))
            {
                if (!sb.Ok) return sb.Error;
                var lines = new List<string>();
                var all = new List<Point> { Present(trim, sail.getSheetWinch()) };
                all.AddRange(points);
                foreach (var p in all)
                {
                    var r = sb.Evaluate(p);
                    lines.Add($"{p} | robust {r.Robust:F3} nominal {r.Nominal:F3} side {r.Side:F3} a {r.Alpha:F1} luff {r.Luff:F2} stall {r.Stall:F2} tack {r.Tack:F2}");
                }
                lines.Add($"{sb.Evaluations} evaluations, {sb.Steps} steps in {sw.Elapsed.TotalMilliseconds:F1} ms");
                return string.Join("\n", lines.ToArray());
            }
        }

        // ------------------------------------------------------------------ search

        /// <summary>
        /// A plan being worked out over several frames. <see cref="Step"/> runs it for up to a time budget; when
        /// <see cref="Done"/> the plan is in <see cref="Plan"/>.
        /// </summary>
        internal sealed class Job
        {
            public SimpleSail Sail { get; }
            public float MaxMove { get; }
            public bool ConsiderDip { get; }
            public bool Done { get; private set; }
            public LateenTrimPlan Plan { get; private set; }
            public float StartedAt { get; }

            private readonly IEnumerator<bool> routine;
            private int frames;
            private int evaluations;
            private float budgetMs;
            private Stopwatch frameClock;

            public Job(SimpleSail sail, float maxMove, bool considerDip)
            {
                Sail = sail;
                MaxMove = maxMove;
                ConsiderDip = considerDip;
                StartedAt = Time.time;
                routine = Run();
            }

            /// <summary>Work for up to budgetMs (at least one candidate); returns true when done.</summary>
            public bool Step(float budget)
            {
                if (Done) return true;
                budgetMs = budget;
                frameClock = Stopwatch.StartNew();
                frames++;
                try
                {
                    if (!routine.MoveNext())
                        Finish(Plan ?? LateenTrimPlan.Invalid("search ended without a plan"));
                }
                catch (Exception e)
                {
                    CrewDebugLog.Warn("Trim", "Lateen plan for " + Sail?.getSailName() + " failed: " + e.Message);
                    Finish(LateenTrimPlan.Invalid("error: " + e.Message));
                }
                return Done;
            }

            public void Cancel(string reason)
            {
                if (!Done) Finish(LateenTrimPlan.Invalid(reason));
            }

            private void Finish(LateenTrimPlan plan)
            {
                plan.Evaluations = evaluations;
                plan.Frames = frames;
                plan.MaxMove = MaxMove;
                plan.CreatedAt = Time.time;
                Plan = plan;
                Done = true;
            }

            /// <summary>Running mean of one sandbox evaluation (one variant of one point), in milliseconds.</summary>
            private static float evalMs = 1f;

            /// <summary>True while n more evaluations should still fit in this frame's budget.</summary>
            private bool RoomFor(int n) => frameClock.Elapsed.TotalMilliseconds + n * evalMs <= budgetMs;

            private float Score(Sandbox sb, Point p, int variant)
            {
                double t0 = frameClock.Elapsed.TotalMilliseconds;
                float value = sb.EvaluateVariant(p, variant);
                evalMs = Mathf.Lerp(evalMs, (float)(frameClock.Elapsed.TotalMilliseconds - t0), 0.2f);
                return value;
            }

            /// <summary>
            /// Compare candidates with a reference point, over as many frames as the budget needs. The work is done
            /// one variant (see <see cref="Sandbox.VariantCount"/>) at a time: a frame scores the reference at a
            /// variant, then candidates at that same variant, and keeps each candidate's difference from the reference.
            /// So every difference is still taken within one frame's snapshot, and a frame costs as little as two
            /// evaluations (about 1 ms) instead of two whole robust scores (about 13 ms).
            /// A score is rebuilt from the reference's latest value at each variant plus the candidate's difference.
            /// </summary>
            private sealed class Comparison
            {
                public Point Reference;
                public readonly List<Point> Candidates = new List<Point>();
                public readonly List<float> Gains = new List<float>();     // robust(candidate) - robust(reference)
                public readonly List<Result> Results = new List<Result>();
                public Result ReferenceResult;
                public bool Complete { get; private set; }

                private readonly float[] refValue = new float[Sandbox.VariantCount];
                private readonly bool[] refScored = new bool[Sandbox.VariantCount];
                private readonly int[] scored = new int[Sandbox.VariantCount];  // candidates done at each variant, in order
                private float[][] diff;                                          // [candidate][variant]

                /// <summary>A variant that still has work, or -1.</summary>
                public int NextVariant()
                {
                    for (int v = 0; v < Sandbox.VariantCount; v++)
                        if (!refScored[v] || scored[v] < Candidates.Count)
                            return v;
                    return -1;
                }

                public bool CandidatesLeft(int v) => scored[v] < Candidates.Count;

                public void SetReference(int v, float value)
                {
                    refValue[v] = value;
                    refScored[v] = true;
                }

                /// <summary>The next candidate at variant v, to score now (same frame as the reference's value).</summary>
                public Point NextCandidate(int v) => Candidates[scored[v]];

                public void AddCandidateScore(int v, float value)
                {
                    if (diff == null)
                    {
                        diff = new float[Candidates.Count][];
                        for (int i = 0; i < diff.Length; i++) diff[i] = new float[Sandbox.VariantCount];
                    }
                    diff[scored[v]][v] = value - refValue[v];
                    scored[v]++;
                }

                public void FinishIfDone()
                {
                    if (Complete || NextVariant() >= 0) return;
                    ReferenceResult = Combine(v => refValue[v]);
                    for (int i = 0; i < Candidates.Count; i++)
                    {
                        var d = diff[i];
                        var r = Combine(v => refValue[v] + d[v]);
                        Results.Add(r);
                        Gains.Add(r.Robust - ReferenceResult.Robust);
                    }
                    Complete = true;
                }

                private static Result Combine(Func<int, float> value)
                {
                    var r = new Result { Robust = float.MaxValue };
                    for (int v = 0; v < Sandbox.VariantCount; v++)
                        r.Robust = Mathf.Min(r.Robust, value(v));
                    r.Nominal = value(Sandbox.NominalVariant);
                    return r;
                }
            }

            private string error;

            // Runs one frame's share of a comparison; false on a sandbox error (in error). At least one reference
            // and one candidate evaluation run per call (or just the reference, when only it is left), then more while
            // the budget is expected to hold them.
            private bool Advance(Comparison c)
            {
                var trim = BreathingLateens.Get(Sail.getRealSail());
                using (var sb = new Sandbox(Sail.getRealSail(), trim, Sail.getSheetWinch()))
                {
                    if (!sb.Ok) { error = sb.Error; return false; }
                    bool first = true;
                    for (int v = c.NextVariant(); v >= 0; v = c.NextVariant())
                    {
                        // A new variant costs a reference evaluation plus at least one candidate.
                        if (!first && !RoomFor(c.CandidatesLeft(v) ? 2 : 1)) break;
                        first = false;
                        c.SetReference(v, Score(sb, c.Reference, v));
                        while (c.CandidatesLeft(v))
                        {
                            c.AddCandidateScore(v, Score(sb, c.NextCandidate(v), v));
                            if (!RoomFor(1)) break;
                        }
                        if (c.CandidatesLeft(v)) break; // out of budget mid-variant
                    }
                    evaluations += sb.Evaluations;
                }
                c.FinishIfDone();
                return true;
            }

            // A plan stays valid only while nobody else works the sail's controls.
            private bool Disturbed(Point start, out string why)
            {
                why = null;
                var trim = BreathingLateens.Get(Sail.getRealSail());
                var sheet = Sail.getSheetWinch();
                if (trim == null || sheet == null || sheet.rope == null) { why = "sail gone"; return true; }
                var now = Present(trim, sheet);
                if (Mathf.Abs(now.Sheet - start.Sheet) > WinchTarget.TargetTolerance
                    || Mathf.Abs(now.Pitch - start.Pitch) > 0.005f
                    || Mathf.Abs(now.Ease - start.Ease) > 0.005f
                    || now.Dip != start.Dip)
                {
                    why = "the sail was worked while planning";
                    return true;
                }
                return false;
            }

            private IEnumerator<bool> Run()
            {
                var trim = BreathingLateens.Get(Sail?.getRealSail());
                var sheet = Sail?.getSheetWinch();
                if (trim == null || sheet == null || sheet.rope == null)
                {
                    Plan = LateenTrimPlan.Invalid("not a Breathing Lateens lateen");
                    yield break;
                }

                // Wait out a dip in progress (the yard is moving across the mast).
                while (trim.IsDipping)
                {
                    if (Time.time - StartedAt > 30f) { Plan = LateenTrimPlan.Invalid("dipping"); yield break; }
                    yield return false;
                }

                start = Present(trim, sheet);
                // Read live, before any sandbox stepping (the sandbox restores it anyway).
                bool badTack = trim.OnBadTack;
                if (Sail.getRealSail().shipRigidbody == null) { Plan = LateenTrimPlan.Invalid("no ship"); yield break; }
                float windAngle = WindAngle(Sail.getRealSail());
                bool limited = MaxMove < 1f;

                // The ideal: the planner's own if it has one for this wind, else looked for now.
                var recent = limited ? LateenTrimPlanner.IdealFor(Sail, start.Dip, windAngle) : null;
                if (recent != null)
                    found = new Point(recent.Target, start.Dip);
                else
                {
                    foreach (var wait in SearchIdeal()) yield return wait;
                    if (Plan != null) yield break;
                }

                var ideal = found;
                Comparison c;
                if (limited)
                {
                    // A crewman's trim: a step toward the ideal.
                    var step = new Point(LateenTrimPlan.StepToward(start.ToArray(), ideal.ToArray(), MaxMove), start.Dip);
                    c = new Comparison { Reference = start };
                    c.Candidates.Add(step);
                    c.Candidates.Add(ideal);
                    foreach (var wait in Work(c)) yield return wait;
                    if (Plan != null) yield break;
                    float present = c.ReferenceResult.Robust, best = c.Results[1].Robust;
                    if (LateenTrimPlan.StepIsWorthTaking(present, c.Results[0].Robust, best, Margin(best)))
                        found = step;
                    else
                    {
                        // Drawing well, and the way to the ideal leads through something worse (or the ideal is no
                        // better): the best within reach.
                        found = start;
                        foreach (var wait in Descend(CrewOffsets, MaxMove)) yield return wait;
                        if (Plan != null) yield break;
                        foreach (var wait in DropIdleMoves()) yield return wait;
                        if (Plan != null) yield break;
                        ideal = found;
                    }
                }

                // Final scores (target and ideal against the present, same frames), and the other dip side.
                c = new Comparison { Reference = start };
                c.Candidates.Add(found);
                c.Candidates.Add(ideal);
                var dipped = found;
                dipped.Dip = -found.Dip;
                if (ConsiderDip) c.Candidates.Add(dipped);
                foreach (var wait in Work(c)) yield return wait;
                if (Plan != null) yield break;

                var plan = new LateenTrimPlan { Valid = true, DipSide = start.Dip, WindAngle = windAngle };
                plan.Current = start.ToArray();
                plan.Target = found.ToArray();
                plan.Ideal = ideal.ToArray();
                plan.CurrentScore = c.ReferenceResult.Robust;
                plan.CurrentNominal = c.ReferenceResult.Nominal;
                plan.TargetScore = c.Results[0].Robust;
                plan.TargetNominal = c.Results[0].Nominal;
                plan.IdealScore = c.Results[1].Robust;
                // Noise between frames can leave a "move" that leads to nothing better than the present: then stay put.
                if (plan.IdealScore < plan.CurrentScore + Margin(plan.CurrentScore))
                {
                    plan.Target = start.ToArray();
                    plan.Ideal = start.ToArray();
                    plan.TargetScore = plan.IdealScore = plan.CurrentScore;
                    plan.TargetNominal = plan.CurrentNominal;
                }
                if (ConsiderDip)
                {
                    plan.DipScore = c.Results[2].Robust;
                    // Off the bad tack always, whatever the scores say (see DipRecommended).
                    plan.DipRecommended = badTack;
                }
                Plan = plan;
            }

            /// <summary>The trim when the plan was begun, and the best point so far.</summary>
            private Point start, found;

            /// <summary>What a move must gain to be made, at this score.</summary>
            private static float Margin(float score) => Mathf.Max(Mathf.Abs(score) * NearBestFraction, 1e-3f);

            // The parts of the search below yield once per frame of waiting. On an error (or when somebody works the
            // sail meanwhile) they set Plan to an invalid plan and stop.

            /// <summary>Work a comparison to its end.</summary>
            private IEnumerable<bool> Work(Comparison c)
            {
                while (!c.Complete)
                {
                    if (!Advance(c)) { Plan = LateenTrimPlan.Invalid(error); yield break; }
                    if (Disturbed(start, out string why)) { Plan = LateenTrimPlan.Invalid(why); yield break; }
                    if (!c.Complete) yield return false;
                }
                if (!RoomFor(2)) yield return false;
            }

            /// <summary>Move <see cref="found"/> to the candidate that gains most on it, if any gains enough.</summary>
            private bool TakeBest(Comparison c)
            {
                int best = -1;
                float bestGain = Margin(c.ReferenceResult.Robust);
                for (int i = 0; i < c.Gains.Count; i++)
                    if (c.Gains[i] > bestGain) { bestGain = c.Gains[i]; best = i; }
                if (best < 0) return false;
                found = c.Candidates[best];
                return true;
            }

            /// <summary>The best trim with no limit on the moves, into <see cref="found"/>.</summary>
            private IEnumerable<bool> SearchIdeal()
            {
                found = start;
                var c = new Comparison { Reference = start };
                foreach (float s in GridSheets)
                    foreach (float p in GridPitches)
                        c.Candidates.Add(new Point(s, p, GridEase, start.Dip));
                foreach (var wait in Work(c)) yield return wait;
                if (Plan != null) yield break;
                TakeBest(c);

                foreach (var wait in Descend(IdealOffsets, 1f)) yield return wait;
                if (Plan != null) yield break;
                foreach (var wait in DropIdleMoves()) yield return wait;
            }

            /// <summary>
            /// Coordinate descent (sheet, pitch, ease; twice) from <see cref="found"/>, within reach of the start.
            /// </summary>
            private IEnumerable<bool> Descend(float[] offsets, float reach)
            {
                for (int cycle = 0; cycle < 2; cycle++)
                {
                    bool moved = false;
                    for (int d = 0; d < 3; d++)
                    {
                        float lo = Mathf.Max(0f, start[d] - reach), hi = Mathf.Min(1f, start[d] + reach);
                        var c = new Comparison { Reference = found };
                        foreach (float o in offsets)
                            foreach (float sgn in new[] { -1f, 1f })
                            {
                                float v = Mathf.Clamp(found[d] + sgn * o, lo, hi);
                                if (Mathf.Abs(v - found[d]) < 1e-4f || c.Candidates.Any(p => Mathf.Abs(p[d] - v) < 1e-4f)) continue;
                                var p2 = found;
                                p2[d] = v;
                                c.Candidates.Add(p2);
                            }
                        foreach (var wait in Work(c)) yield return wait;
                        if (Plan != null) yield break;
                        moved |= TakeBest(c);
                    }
                    if (!moved) break;
                }
            }

            /// <summary>
            /// Put back the controls whose move does not earn its keep (a trim should not fiddle with what is already good).
            /// </summary>
            private IEnumerable<bool> DropIdleMoves()
            {
                for (int d = 0; d < 3; d++)
                {
                    if (Mathf.Abs(found[d] - start[d]) <= LateenTrimPlan.Tolerance(d)) { found[d] = start[d]; continue; }
                    var back = found;
                    back[d] = start[d];
                    var c = new Comparison { Reference = found };
                    c.Candidates.Add(back);
                    foreach (var wait in Work(c)) yield return wait;
                    if (Plan != null) yield break;
                    if (c.Gains[0] >= -Margin(c.ReferenceResult.Robust))
                        found = back;
                }
            }
        }
    }

    /// <summary>
    /// Runs lateen trim jobs a little each frame (one job at a time: crewmen's jobs first, then ideal plans, oldest
    /// first), and keeps a recent ideal plan per Breathing Lateens lateen for the first officer while auto-trim is on.
    /// Ideals are refreshed stalest first, one at a time, so a ship with many lateens costs the same per frame as one
    /// with a single lateen; its ideals just come round less often, and the age a plan may reach before it counts as
    /// stale grows with the number of lateens.
    /// </summary>
    internal static class LateenTrimPlanner
    {
        /// <summary>
        /// Milliseconds of planning per frame. At least two evaluations run per frame (about 1.1 ms once they stop when
        /// settled; up to 1.8 ms when a candidate needs the full settle time).
        /// </summary>
        internal const float FrameBudgetMs = 2f;
        /// <summary>How old an ideal plan may be before it is refreshed.</summary>
        internal const float IdealRefreshSeconds = 20f;

        private static readonly List<LateenTrimSolver.Job> Queue = new List<LateenTrimSolver.Job>();
        private static readonly Dictionary<Sail, LateenTrimPlan> Ideals = new Dictionary<Sail, LateenTrimPlan>();
        private static readonly Dictionary<Sail, LateenTrimSolver.Job> IdealJobs = new Dictionary<Sail, LateenTrimSolver.Job>();

        /// <summary>Seconds an ideal plan takes from request to result (running mean).</summary>
        private static float idealJobSeconds = 3f;
        /// <summary>Lateens with ideals kept, as counted by the last refresh.</summary>
        private static int idealSails;

        /// <summary>
        /// How old an ideal plan may be and still be used: twice the refresh interval, or twice a full round of ideals
        /// when there are enough lateens that a round takes longer.
        /// </summary>
        internal static float IdealMaxAge => Mathf.Max(IdealRefreshSeconds * 2f, idealSails * idealJobSeconds * 2f);

        /// <summary>Start planning a crewman's trim (each control moves at most maxMove).</summary>
        internal static LateenTrimSolver.Job Request(SimpleSail sail, float maxMove, bool considerDip = true)
        {
            var job = new LateenTrimSolver.Job(sail, maxMove, considerDip);
            Queue.Add(job);
            return job;
        }

        /// <summary>
        /// The latest ideal (unlimited move) plan for a sail, if one was made in the last maxAge seconds (default
        /// <see cref="IdealMaxAge"/>).
        /// </summary>
        internal static LateenTrimPlan LatestIdeal(ICommonSailActions sail, float maxAge = -1f)
        {
            if (maxAge < 0f) maxAge = IdealMaxAge;
            var real = sail?.getRealSail();
            if (real == null || !Ideals.TryGetValue(real, out var plan)) return null;
            return Time.time - plan.CreatedAt <= maxAge ? plan : null;
        }

        /// <summary>
        /// The latest ideal for a sail, if it still holds: made with the yard on this side of the mast and the apparent
        /// wind within <see cref="SailTrimSolver.WindShiftMargin"/> of this angle off the bow. Null otherwise.
        /// </summary>
        internal static LateenTrimPlan IdealFor(ICommonSailActions sail, int dipSide, float windAngle)
        {
            var plan = LatestIdeal(sail);
            return plan != null && plan.Valid && plan.DipSide == dipSide
                && Mathf.Abs(Mathf.DeltaAngle(plan.WindAngle, windAngle)) <= SailTrimSolver.WindShiftMargin ? plan : null;
        }

        internal static void RequestIdeal(SimpleSail sail)
        {
            var real = sail?.getRealSail();
            if (real == null || (IdealJobs.TryGetValue(real, out var running) && !running.Done)) return;
            IdealJobs[real] = Request(sail, 1f);
        }

        internal static void Tick()
        {
            if (!BreathingLateens.Available)
                return;

            var mgr = VirtualCrewManager.Instance;
            if (mgr != null && mgr.FirstOfficerAutoTrimEnabled && Queue.Count == 0)
                RefreshIdeals(mgr);

            Queue.RemoveAll(j => j.Done);
            if (Queue.Count == 0)
                return;
            // A crewman waiting on a plan goes before background ideals (an ideal job keeps its place and resumes).
            var job = Queue.FirstOrDefault(j => !IsIdealJob(j)) ?? Queue[0];
            if (job.Sail == null || job.Sail.getRealSail() == null)
                job.Cancel("sail gone");
            else if (job.Step(FrameBudgetMs))
                OnJobDone(job);
        }

        private static bool IsIdealJob(LateenTrimSolver.Job job)
        {
            var real = job.Sail != null ? job.Sail.getRealSail() : null;
            return real != null && IdealJobs.TryGetValue(real, out var ij) && ij == job;
        }

        private static void OnJobDone(LateenTrimSolver.Job job)
        {
            var real = job.Sail?.getRealSail();
            if (real != null && IdealJobs.TryGetValue(real, out var ij) && ij == job)
            {
                IdealJobs.Remove(real);
                idealJobSeconds = Mathf.Lerp(idealJobSeconds, Time.time - job.StartedAt, 0.3f);
                Ideals[real] = job.Plan;
                CrewDebugLog.Debug("Trim", "Lateen ideal " + job.Sail.getSailName() + ": " + job.Plan);
            }
        }

        // Requests the stalest due ideal (one at a time), so every lateen comes round in turn however many there are.
        private static void RefreshIdeals(VirtualCrewManager mgr)
        {
            SimpleSail stalest = null;
            float stalestAge = -1f;
            int count = 0;
            foreach (var sail in mgr.AllSails.OfType<SimpleSail>())
            {
                var real = sail.getRealSail();
                if (real == null || real.currentUnroll < 0.05f || !BreathingLateens.Handles(sail))
                    continue;
                count++;
                float age = Ideals.TryGetValue(real, out var plan) ? Time.time - plan.CreatedAt : float.MaxValue;
                if (age >= IdealRefreshSeconds && age > stalestAge)
                {
                    stalest = sail;
                    stalestAge = age;
                }
            }
            idealSails = count;
            if (stalest != null)
                RequestIdeal(stalest);
        }

        internal static string Describe()
        {
            var lines = new List<string> { "queue " + Queue.Count + (BreathingLateens.Available ? "" : " (Breathing Lateens " + BreathingLateens.UnavailableReason + ")") };
            foreach (var kv in Ideals)
                if (kv.Key != null)
                    lines.Add(kv.Key.name + " (" + (Time.time - kv.Value.CreatedAt).ToString("F0") + " s ago): " + kv.Value);
            return string.Join("\n", lines.ToArray());
        }

        internal static void Clear()
        {
            foreach (var j in Queue) j.Cancel("cleared");
            Queue.Clear();
            Ideals.Clear();
            IdealJobs.Clear();
        }
    }
}
