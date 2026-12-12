using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Soft dependency on the Breathing Lateens mod (FluffyJesus, GUID com.breathinglateens.sailwind). It puts a
    /// BetterLateens.LateenTrimState on every lateen, which adds three controls the crew can work: yard pitch and
    /// sheet ease (0..1 fields), and the dip side (yard across the mast). It also replaces the lateen force formula,
    /// which is why lateens get their own trim solver (<see cref="LateenTrimSolver"/>) when it is installed.
    ///
    /// Everything is reached by reflection: no compile-time reference, and every member is looked up once and checked,
    /// so a changed or missing member turns the integration off instead of throwing.
    /// </summary>
    internal static class BreathingLateens
    {
        internal const string PluginGuid = "com.breathinglateens.sailwind";
        private const string TrimStateTypeName = "BetterLateens.LateenTrimState";
        private const string PluginTypeName = "BetterLateens.Plugin";

        private static bool _resolved;
        private static bool _available;
        private static Type _trimType;

        internal static FieldInfo YardPitch, SheetEase, DipSide;
        internal static PropertyInfo IsDippingProp, TackQualityProp, LuffProp, StallProp, AlphaProp, AeroMagProp,
            HorizontalScaleProp, HorizontalDirProp, LiftProp, DragProp, BaseWindCenterProp, ValidAeroProp;
        internal static MethodInfo CanDipNowMethod, TryStartDipMethod, CaptureFactorMethod, SidewayMultMethod,
            LateUpdateMethod, AlignAngleMethod, GetPitchDegreesMethod;
        internal static FieldInfo HasMastPitchLimits, AbsMaxPitchUp, AbsMaxPitchDown, CurrentDipT;
        private static FieldInfo _maxPitchUpConfig, _maxPitchDownConfig;

        /// <summary>
        /// Reads the solver state that shows when it has settled, so the trim sandbox can stop stepping early; null
        /// when one of those private members is missing (the sandbox then steps for its full settle time).
        /// </summary>
        internal static SettleProbe Settle { get; private set; }

        /// <summary>Why the integration is off, when it is (for logs and the harness).</summary>
        internal static string UnavailableReason { get; private set; } = "not checked yet";

        /// <summary>The mod is installed and every member the crew uses was found.</summary>
        internal static bool Available
        {
            get
            {
                if (!_resolved)
                    Resolve();
                return _available;
            }
        }

        internal static Type TrimStateType => Available ? _trimType : null;

        /// <summary>The Breathing Lateens state on this sail, or null (not a lateen, or the mod is absent).</summary>
        internal static LateenTrim Get(Sail sail)
        {
            if (sail == null || sail.category != SailCategory.lateen || !Available)
                return null;
            var c = sail.GetComponent(_trimType);
            return c != null ? new LateenTrim(sail, c) : null;
        }

        /// <summary>True when this sail is a lateen that Breathing Lateens drives (so it trims with pitch and ease).</summary>
        internal static bool Handles(ICommonSailActions sail) =>
            sail is SimpleSail simple && Get(simple.getRealSail()) != null;

        /// <summary>Called from <see cref="ModIntegrations.Initialize"/>: resolves the members and patches the clock.</summary>
        internal static void Initialize(Harmony harmony)
        {
            if (!Available)
            {
                if (Chainloader.PluginInfos.ContainsKey(PluginGuid))
                    CrewDebugLog.Warn("Integrations", "Breathing Lateens found but not supported: " + UnavailableReason);
                return;
            }
            LateenSandboxClock.Patch(harmony, _trimType);
            CrewDebugLog.Info("Integrations", "Breathing Lateens found: lateens trim yard pitch, sheet ease and dip side.");
            if (ForcePostfix == null)
                CrewDebugLog.Warn("Integrations", "Breathing Lateens: " + PhysicsPatchesTypeName + "." + ForcePostfixName
                    + " not found or changed; lateen trim plans use a built-in copy of its force formula, which may be out of date.");
        }

        private static void Resolve()
        {
            _resolved = true;
            _available = false;
            try
            {
                if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info) || info.Instance == null)
                {
                    UnavailableReason = "not installed";
                    return;
                }
                var asm = info.Instance.GetType().Assembly;
                _trimType = asm.GetType(TrimStateTypeName);
                var pluginType = asm.GetType(PluginTypeName);
                if (_trimType == null || pluginType == null)
                {
                    UnavailableReason = "types not found";
                    return;
                }

                const BindingFlags inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                const BindingFlags stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                var missing = new List<string>();
                FieldInfo F(string n) { var f = _trimType.GetField(n, inst); if (f == null) missing.Add(n); return f; }
                PropertyInfo P(string n) { var p = _trimType.GetProperty(n, inst); if (p == null) missing.Add(n); return p; }
                MethodInfo M(string n) { var m = _trimType.GetMethod(n, inst); if (m == null) missing.Add(n); return m; }

                YardPitch = F("yardPitch");
                SheetEase = F("sheetEase");
                DipSide = F("dipSide");
                CurrentDipT = F("_currentDipT");
                HasMastPitchLimits = F("_hasMastPitchLimits");
                AbsMaxPitchUp = F("_absMaxPitchUpDeg");
                AbsMaxPitchDown = F("_absMaxPitchDownDeg");
                IsDippingProp = P("IsDipping");
                TackQualityProp = P("TackQuality");
                LuffProp = P("LuffIntensity");
                StallProp = P("StallIntensity");
                AlphaProp = P("EffectiveAlphaDeg");
                AeroMagProp = P("AeroForceMag");
                HorizontalScaleProp = P("HorizontalForceScale");
                HorizontalDirProp = P("HorizontalForceDir");
                LiftProp = P("LiftCoeff");
                DragProp = P("DragCoeff");
                BaseWindCenterProp = P("BaseWindCenterInSailSpace");
                ValidAeroProp = P("HasValidAerodynamics");
                CanDipNowMethod = M("CanDipNow");
                TryStartDipMethod = M("TryStartDip");
                CaptureFactorMethod = M("GetSheetCaptureFactor");
                SidewayMultMethod = M("GetSidewayForceMultiplier");
                LateUpdateMethod = M("LateUpdate");
                AlignAngleMethod = M("ComputeAngleToAlignYardWithMast");
                GetPitchDegreesMethod = M("GetPitchDegrees");
                _maxPitchUpConfig = pluginType.GetField("MaxPitchUpDegrees", stat);
                _maxPitchDownConfig = pluginType.GetField("MaxPitchDownDegrees", stat);
                if (_maxPitchUpConfig == null) missing.Add("Plugin.MaxPitchUpDegrees");
                if (_maxPitchDownConfig == null) missing.Add("Plugin.MaxPitchDownDegrees");

                if (missing.Count > 0)
                {
                    UnavailableReason = "missing members: " + string.Join(", ", missing.ToArray());
                    return;
                }
                ResolveForcePostfix(asm, stat);
                Settle = SettleProbe.TryCreate(_trimType);
                _available = true;
                UnavailableReason = null;
            }
            catch (Exception e)
            {
                UnavailableReason = "resolve failed: " + e.Message;
            }
        }

        private const string PhysicsPatchesTypeName = "BetterLateens.SailPhysicsPatches";
        private const string ForcePostfixName = "Sail_UpdateWindForceOnSail_Postfix";

        /// <summary>
        /// Breathing Lateens' own UpdateWindForceOnSail postfix (sail, upwindEfficiency before the vanilla method), or
        /// null when it is missing or its signature changed. The trim sandbox calls it, so changes to the mod's force
        /// projection reach the planner without a change here. Optional: without it the sandbox uses its hand copy.
        /// </summary>
        internal static Action<Sail, float> ForcePostfix { get; private set; }

        private static void ResolveForcePostfix(Assembly asm, BindingFlags stat)
        {
            ForcePostfix = null;
            var m = asm.GetType(PhysicsPatchesTypeName)?.GetMethod(ForcePostfixName, stat);
            var ps = m?.GetParameters();
            if (m == null || m.ReturnType != typeof(void) || ps.Length != 2
                || ps[0].ParameterType != typeof(Sail) || ps[1].ParameterType != typeof(float))
                return;
            try { ForcePostfix = (Action<Sail, float>)Delegate.CreateDelegate(typeof(Action<Sail, float>), m); }
            catch (ArgumentException) { ForcePostfix = null; }
        }

        internal static float ConfigFloat(FieldInfo configField, float fallback)
        {
            var entry = configField?.GetValue(null);
            var value = entry?.GetType().GetProperty("BoxedValue")?.GetValue(entry, null);
            return value is float f ? f : fallback;
        }

        internal static float MaxPitchUpConfig => ConfigFloat(_maxPitchUpConfig, 22f);
        internal static float MaxPitchDownConfig => ConfigFloat(_maxPitchDownConfig, 50f);

        /// <summary>For hot reload and teardown: forget what was resolved.</summary>
        internal static void Reset()
        {
            _resolved = false;
            Settle = null;
        }
    }

    /// <summary>
    /// Breathing Lateens settles its clew with a spring (_clewVisVel) and slews two smoothed values (_smoothedAeroSupport,
    /// _smoothedRopeSlack). After a trim change the force can sit still for ten steps while those still move, then
    /// collapse (the slack-sheet cliff), so the force alone cannot say the solver has settled; these can.
    /// Measured 2026-12-05 over 276 candidates on a dhow's two lateens: stopping once the clew speed is under
    /// <see cref="ClewSpeed"/> and both values change by under <see cref="ValueDelta"/> per step, for two steps running,
    /// takes about 50 steps instead of 80, with forces within 0.5% of 160 steps (as close as 80 steps get).
    /// </summary>
    internal sealed class SettleProbe
    {
        internal const float ClewSpeed = 0.02f;
        internal const float ValueDelta = 0.001f;
        /// <summary>Never stop before this many steps.</summary>
        internal const int MinSteps = 5;

        private readonly AccessTools.FieldRef<object, Vector3> clewVelocity;
        private readonly AccessTools.FieldRef<object, float> aeroSupport, ropeSlack;

        private SettleProbe(AccessTools.FieldRef<object, Vector3> v, AccessTools.FieldRef<object, float> a, AccessTools.FieldRef<object, float> r)
        {
            clewVelocity = v;
            aeroSupport = a;
            ropeSlack = r;
        }

        internal static SettleProbe TryCreate(Type trimType)
        {
            try
            {
                var v = Ref<Vector3>(trimType, "_clewVisVel");
                var a = Ref<float>(trimType, "_smoothedAeroSupport");
                var r = Ref<float>(trimType, "_smoothedRopeSlack");
                if (v != null && a != null && r != null)
                    return new SettleProbe(v, a, r);
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("Integrations", "Breathing Lateens settle probe unavailable: " + e.Message);
                return null;
            }
            CrewDebugLog.Warn("Integrations", "Breathing Lateens: solver state fields not found; lateen trim plans step for the full settle time.");
            return null;
        }

        private static AccessTools.FieldRef<object, T> Ref<T>(Type type, string name)
        {
            var f = AccessTools.Field(type, name);
            return f != null && f.FieldType == typeof(T) && !f.IsStatic ? AccessTools.FieldRefAccess<T>(type, name) : null;
        }

        /// <summary>Tracks one settle run: call <see cref="Step"/> after each solver step; true once settled.</summary>
        internal struct Run
        {
            private float lastAero, lastSlack;
            private int steps, calm;

            public bool Step(SettleProbe probe, object state)
            {
                float speed = probe.clewVelocity(state).magnitude;
                float aero = probe.aeroSupport(state);
                float slack = probe.ropeSlack(state);
                bool still = steps > 0 && speed < ClewSpeed
                    && Mathf.Abs(aero - lastAero) < ValueDelta && Mathf.Abs(slack - lastSlack) < ValueDelta;
                calm = still ? calm + 1 : 0;
                lastAero = aero;
                lastSlack = slack;
                steps++;
                return calm >= 2 && steps >= MinSteps;
            }
        }
    }

    /// <summary>A typed view of one sail's BetterLateens.LateenTrimState.</summary>
    internal sealed class LateenTrim
    {
        public Sail Sail { get; }
        public Component State { get; }

        public LateenTrim(Sail sail, Component state)
        {
            Sail = sail;
            State = state;
        }

        public float YardPitch
        {
            get => (float)BreathingLateens.YardPitch.GetValue(State);
            set => BreathingLateens.YardPitch.SetValue(State, Mathf.Clamp01(value));
        }

        public float SheetEase
        {
            get => (float)BreathingLateens.SheetEase.GetValue(State);
            set => BreathingLateens.SheetEase.SetValue(State, Mathf.Clamp01(value));
        }

        /// <summary>+1: the yard's vanilla side of the mast; -1: dipped across.</summary>
        public int DipSide => (int)BreathingLateens.DipSide.GetValue(State);

        public bool IsDipping => (bool)BreathingLateens.IsDippingProp.GetValue(State, null);
        /// <summary>1 on the good tack (yard to leeward of the mast), 0 on the bad tack.</summary>
        public float TackQuality => (float)BreathingLateens.TackQualityProp.GetValue(State, null);

        /// <summary>
        /// Below this <see cref="TackQuality"/> Breathing Lateens shows "Bad Tack" (its own status text). Dipping
        /// mirrors the quality (q becomes 1 - q), so after a dip the yard reads at least 0.55 and won't dip back
        /// until the wind has really moved.
        /// </summary>
        public const float BadTackBelow = 0.45f;

        /// <summary>On the bad tack, as Breathing Lateens shows it (and not in the middle of a dip).</summary>
        public bool OnBadTack => !IsDipping && TackQuality < BadTackBelow;
        public float LuffIntensity => (float)BreathingLateens.LuffProp.GetValue(State, null);
        public float StallIntensity => (float)BreathingLateens.StallProp.GetValue(State, null);
        public float AlphaDeg => (float)BreathingLateens.AlphaProp.GetValue(State, null);
        public Vector3 BaseWindCenterInSailSpace => (Vector3)BreathingLateens.BaseWindCenterProp.GetValue(State, null);

        public bool CanDipNow(out string reason)
        {
            var args = new object[] { null };
            bool ok = (bool)BreathingLateens.CanDipNowMethod.Invoke(State, args);
            reason = args[0] as string;
            return ok;
        }

        public bool TryStartDip(out string reason)
        {
            var args = new object[] { null };
            bool ok = (bool)BreathingLateens.TryStartDipMethod.Invoke(State, args);
            reason = args[0] as string;
            return ok;
        }

        /// <summary>
        /// The yard pitch (0..1) that lines the yard up with the mast, which a dip needs (within ±10 degrees).
        /// Breathing Lateens reports the pitch change in degrees; the pitch field maps 0..0.5..1 linearly to
        /// -maxDown..0..+maxUp degrees.
        /// </summary>
        public float PitchToAlignWithMast()
        {
            float delta = (float)BreathingLateens.AlignAngleMethod.Invoke(State, null);
            float nowDeg = (float)BreathingLateens.GetPitchDegreesMethod.Invoke(State, null);
            bool mastLimits = (bool)BreathingLateens.HasMastPitchLimits.GetValue(State);
            float up = mastLimits ? (float)BreathingLateens.AbsMaxPitchUp.GetValue(State) : BreathingLateens.MaxPitchUpConfig;
            float down = mastLimits ? (float)BreathingLateens.AbsMaxPitchDown.GetValue(State) : BreathingLateens.MaxPitchDownConfig;
            float targetDeg = AlignTargetDegrees(nowDeg, delta, -down, up);
            float signed = targetDeg >= 0f ? targetDeg / Mathf.Max(up, 1f) : targetDeg / Mathf.Max(down, 1f);
            return Mathf.Clamp01(0.5f + 0.5f * signed);
        }

        /// <summary>
        /// The pitch (degrees) to line the yard up with the mast. Breathing Lateens gives the shorter swing to either end
        /// of the mast (a yard is a line, so ±180 degrees is the same alignment) without regard to the pitch limits:
        /// from a yard pitched right down it can ask for a target past the down limit while the other end of the mast
        /// is in reach above. Of the three equivalent targets, the one inside the limits (or nearest them), then the
        /// shortest swing.
        /// </summary>
        internal static float AlignTargetDegrees(float nowDeg, float deltaDeg, float minDeg, float maxDeg)
        {
            float best = nowDeg + deltaDeg;
            float bestOutside = float.MaxValue, bestSwing = float.MaxValue;
            for (int k = -1; k <= 1; k++)
            {
                float candidate = nowDeg + deltaDeg + 180f * k;
                float outside = candidate < minDeg ? minDeg - candidate : candidate > maxDeg ? candidate - maxDeg : 0f;
                float swing = Mathf.Abs(candidate - nowDeg);
                if (outside < bestOutside - 1e-3f || (Mathf.Abs(outside - bestOutside) <= 1e-3f && swing < bestSwing))
                {
                    best = candidate;
                    bestOutside = outside;
                    bestSwing = swing;
                }
            }
            return best;
        }
    }

    /// <summary>
    /// Breathing Lateens smooths its sail state over frames with Time.deltaTime. The trim sandbox steps that solver many
    /// times inside one frame, so its two per-frame methods are patched to read this clock instead: the real
    /// Time.deltaTime normally, and a fixed step while the sandbox runs (results then do not depend on the frame rate,
    /// and a few seconds of settling take few steps).
    /// </summary>
    internal static class LateenSandboxClock
    {
        /// <summary>The step the sandbox uses; Breathing Lateens itself caps its solver step at 0.05 s.</summary>
        internal const float SandboxStep = 0.05f;

        private static float _override = -1f;
        internal static bool Patched { get; private set; }

        public static float DeltaTime => _override > 0f ? _override : Time.deltaTime;

        internal static void BeginSandbox() => _override = SandboxStep;
        internal static void EndSandbox() => _override = -1f;

        private static readonly string[] PatchedMethods = { "ApplyVisualPitchAndCE", "SolveAndApplyPressureEquilibrium" };

        internal static void Patch(Harmony harmony, Type trimType)
        {
            if (Patched)
                return;
            try
            {
                var transpiler = new HarmonyMethod(typeof(LateenSandboxClock), nameof(Transpiler));
                foreach (var name in PatchedMethods)
                {
                    var m = AccessTools.Method(trimType, name);
                    if (m == null)
                    {
                        CrewDebugLog.Warn("Integrations", "Breathing Lateens: " + name + " not found; lateen trim plans run at frame rate.");
                        continue;
                    }
                    harmony.Patch(m, transpiler: transpiler);
                }
                Patched = true;
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("Integrations", "Breathing Lateens clock patch failed: " + e.Message);
            }
        }

        private static readonly MethodInfo TimeDeltaGetter = AccessTools.PropertyGetter(typeof(Time), nameof(Time.deltaTime));
        private static readonly MethodInfo ClockGetter = AccessTools.PropertyGetter(typeof(LateenSandboxClock), nameof(DeltaTime));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var ins in instructions)
            {
                if ((ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt) && ins.operand is MethodInfo mi && mi == TimeDeltaGetter)
                    ins.operand = ClockGetter;
                yield return ins;
            }
        }
    }
}
