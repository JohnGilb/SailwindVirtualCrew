// Records what loose items and boats do around an Esc pause. Built by run.mjs, loaded into a harness game by eval.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Crest;
using HarmonyLib;
using UnityEngine;

public static class PauseProbe
{
    internal sealed class Body
    {
        public int Id;
        public string Name;
        public Rigidbody Rb;
        public Transform T;
        public ItemRigidbody Item;       // null for a boat
        public Vector3 V, PausePos;      // velocity after the last step; place when the pause began
        public Quaternion PauseRot;
        public float PeakV, PeakW, PeakWater, MaxPauseMove, MaxPauseTurn, MaxDv;
        public int PeakStep, DvStep;
        public Vector3 Water, Disp;      // what the floater last read
        public bool Read;
        public bool Fused;
    }

    internal const float FuseSpeed = 300f;
    internal static readonly List<Body> Bodies = new List<Body>();
    internal static readonly Dictionary<int, Body> ByFloater = new Dictionary<int, Body>();
    internal static readonly Dictionary<string, int> PausedForces = new Dictionary<string, int>();
    internal static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    internal static StreamWriter Csv;
    internal static string State = "idle", Error, Phase = "before";
    internal static int Step;            // physics steps since the pause ended; far below zero before it
    internal static Body Reading;
    private static GameObject _host;
    private static bool _patched;
    internal static float PauseSeconds, AfterSeconds, RealStart;
    internal static string Summary = "";
    internal static object Queries;
    internal static FieldInfo QTime, QLast;

    /// <summary>Starts a trial; poll Status() until it says done. Runs on real time, as the game clock stops.</summary>
    public static string Begin(string csvPath, float pauseSeconds, float afterSeconds)
    {
        if (State != "idle" && State != "done" && State != "failed") return "busy: " + State;
        if (!_patched) Patch();
        Bodies.Clear(); ByFloater.Clear(); PausedForces.Clear();
        Error = null; Summary = ""; Phase = "before"; Step = -100000; Reading = null;
        PauseSeconds = pauseSeconds; AfterSeconds = afterSeconds;
        foreach (ItemRigidbody item in UnityEngine.Object.FindObjectsOfType<ItemRigidbody>())
            if (item.GetBody() && item.GetShipItem()) Add(item.GetBody(), item.GetShipItem().name, item);
        foreach (BoatPhysicsSwitcher boat in UnityEngine.Object.FindObjectsOfType<BoatPhysicsSwitcher>())
            if (boat.GetComponent<Rigidbody>()) Add(boat.GetComponent<Rigidbody>(), "BOAT " + boat.name, null);
        Queries = OceanRenderer.Instance ? OceanRenderer.Instance.CollisionProvider as QueryBase : null;
        QTime = AccessTools.Field(typeof(QueryBase), "_queryResultsTime");
        QLast = AccessTools.Field(typeof(QueryBase), "_queryResultsTimeLast");
        if (_trace != null) _trace.Dispose();
        _trace = new StreamWriter(Path.ChangeExtension(csvPath, ".ships.txt"), false);
        if (Csv != null) Csv.Dispose();
        Csv = new StreamWriter(csvPath, false);
        Csv.WriteLine("phase,step,frame,real,time,fixed,qTime,qDt,id,name,kinematic,asleep,attached,x,y,z,vx,vy,vz,w,dv,waterX,waterY,waterZ,dispY,read");
        if (_host) UnityEngine.Object.Destroy(_host);
        _host = new GameObject("VC_PauseProbe");
        UnityEngine.Object.DontDestroyOnLoad(_host);
        _host.AddComponent<PauseProbeRunner>();
        State = "before"; RealStart = Time.realtimeSinceStartup;
        return "started, bodies " + Bodies.Count + ", dynamic " + Bodies.Count(b => !b.Rb.isKinematic);
    }

    public static string Status() => State + (Error != null ? " " + Error : "") + (State == "done" ? "\n" + Summary : "");

    private static void Add(Rigidbody rb, string name, ItemRigidbody item)
    {
        var b = new Body { Id = Bodies.Count, Name = name.Replace(',', ' ').Replace('\n', ' '), Rb = rb, T = rb.transform, Item = item, V = rb.velocity };
        Bodies.Add(b);
        var floater = rb.GetComponent<SimpleFloatingObject>();
        if (floater) ByFloater[floater.GetInstanceID()] = b;
    }

    // ------------------------------------------------------------------ who moves a ship in the first steps after a pause

    private static StreamWriter _trace;
    private static readonly FieldInfo SafeState = AccessTools.Field(typeof(RigidbodySafetyMonitor), "lastSafeState");
    private static readonly FieldInfo HasSafe = AccessTools.Field(typeof(RigidbodySafetyMonitor), "hasSafeState");

    /// <summary>One line on where a ship is: by physics, by its transform, and by its safety monitor.</summary>
    internal static void Trace(string where, Rigidbody rb)
    {
        if (_trace == null || !rb || Phase == "before" || Step > 5) return;
        var m = rb.GetComponent<RigidbodySafetyMonitor>();
        string safe = "no monitor";
        if (m)
        {
            object st = SafeState.GetValue(m);
            safe = (bool)HasSafe.GetValue(m) ? "safe " + ((Vector3)AccessTools.Field(st.GetType(), "position").GetValue(st)).ToString("F4") : "safe none";
            safe += " recoveries " + m.recoveryCount;
        }
        _trace.WriteLine(Phase + " step " + Step + " f" + Time.frameCount + " " + where + " | " + rb.name + " | rb " + rb.position.ToString("F4") + " transform " + rb.transform.position.ToString("F4")
            + " rbTurn " + rb.rotation.eulerAngles.ToString("F2") + " turn " + rb.transform.eulerAngles.ToString("F2") + " v " + rb.velocity.ToString("F3") + " w " + rb.angularVelocity.ToString("F3")
            + " kinematic " + rb.isKinematic + " " + rb.interpolation + " | " + safe);
        _trace.Flush();
    }

    internal static void TraceBoats(string where) { foreach (Body b in Bodies) if (!b.Item) Trace(where, b.Rb); }

    /// <summary>What each ship's colliders are inside of, and how far physics would push it to get out.</summary>
    internal static void TraceOverlaps(string where)
    {
        if (_trace == null) return;
        foreach (Body b in Bodies)
        {
            if (b.Item || !b.Rb) continue;
            var mine = b.Rb.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger && c.attachedRigidbody == b.Rb).ToArray();
            foreach (Collider c in mine)
                foreach (Collider o in Physics.OverlapBox(c.bounds.center, c.bounds.extents, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (o.attachedRigidbody == b.Rb || Physics.GetIgnoreLayerCollision(c.gameObject.layer, o.gameObject.layer) || Physics.GetIgnoreCollision(c, o)) continue;
                    if (Physics.ComputePenetration(c, c.transform.position, c.transform.rotation, o, o.transform.position, o.transform.rotation, out Vector3 dir, out float depth))
                        _trace.WriteLine(Phase + " step " + Step + " " + where + " | " + b.Name + " " + c.name + " is inside " + o.transform.root.name + "/" + o.name + " (" + o.GetType().Name + ") by " + F(depth) + " m, out along " + dir.ToString("F3"));
                }
        }
        _trace.Flush();
    }

    private static void SwitcherStart(BoatPhysicsSwitcher __instance) => Trace("switcher begins", __instance.GetComponent<Rigidbody>());
    private static void SwitcherEnd(BoatPhysicsSwitcher __instance) => Trace("switcher ends", __instance.GetComponent<Rigidbody>());
    private static void MonitorStart(RigidbodySafetyMonitor __instance) => Trace("monitor step begins", __instance.GetComponent<Rigidbody>());
    private static void SafeSet(RigidbodySafetyMonitor __instance) => Trace("monitor took this as safe", __instance.GetComponent<Rigidbody>());
    private static void RecoverStart(RigidbodySafetyMonitor __instance) => Trace("MONITOR PUTS BACK, from", __instance.GetComponent<Rigidbody>());
    private static void RecoverEnd(RigidbodySafetyMonitor __instance) => Trace("MONITOR PUT BACK, to", __instance.GetComponent<Rigidbody>());
    private static void HorizonStart(Rigidbody ___rigidbody, ref bool __state) => __state = ___rigidbody && ___rigidbody.isKinematic;
    private static void HorizonEnd(Rigidbody ___rigidbody, bool __state) { if (___rigidbody && ___rigidbody.isKinematic != __state) Trace("horizon changed kinematic", ___rigidbody); }

    private static string F(float v) => v.ToString("G7", Inv);

    internal static void Row(Body b, float dv)
    {
        Vector3 p = b.Rb.position, v = b.Rb.velocity;
        float q = Queries == null ? -1f : (float)QTime.GetValue(Queries), l = Queries == null ? -1f : (float)QLast.GetValue(Queries);
        Csv.WriteLine(string.Join(",", new[] { Phase, Step.ToString(), Time.frameCount.ToString(), F(Time.realtimeSinceStartup), Time.time.ToString("G9", Inv), Time.fixedTime.ToString("G9", Inv),
            q.ToString("G9", Inv), F(q - l), b.Id.ToString(), b.Name, b.Rb.isKinematic ? "1" : "0", b.Rb.IsSleeping() ? "1" : "0", b.Item && b.Item.attached ? "1" : "0",
            F(p.x), F(p.y), F(p.z), F(v.x), F(v.y), F(v.z), F(b.Rb.angularVelocity.magnitude), F(dv), F(b.Water.x), F(b.Water.y), F(b.Water.z), F(b.Disp.y), b.Read ? "1" : "0" }));
    }

    internal static void Finish()
    {
        var sb = new StringBuilder();
        foreach (Body b in Bodies.OrderByDescending(x => x.PeakV).Take(8))
            sb.AppendLine(string.Format(Inv, "{0}#{1}: peak {2:F2} m/s at step {3}, spin {4:F1} rad/s, biggest kick {5:F2} m/s at step {6}, water speed read {7:F2} m/s, moved while paused {8:F4} m {9:F3} deg{10}",
                b.Name, b.Id, b.PeakV, b.PeakStep, b.PeakW, b.MaxDv, b.DvStep, b.PeakWater, b.MaxPauseMove, b.MaxPauseTurn, b.Fused ? " FUSED" : ""));
        foreach (var f in PausedForces.OrderByDescending(x => x.Value).Take(10)) sb.AppendLine("force while paused x" + f.Value + ": " + f.Key);
        Summary = sb.ToString();
        Csv.Dispose(); Csv = null;
        State = "done";
        UnityEngine.Object.Destroy(_host);
    }

    // ------------------------------------------------------------------ what the floaters read, and who pushes while paused

    private static void Patch()
    {
        var h = new Harmony("vc.pauseprobe");
        HarmonyMethod Own(string n) => new HarmonyMethod(typeof(PauseProbe), n);
        h.Patch(AccessTools.Method(typeof(SimpleFloatingObject), "FixedUpdate"), Own(nameof(FloaterStart)), Own(nameof(FloaterEnd)));
        MethodInfo sample = typeof(SampleHeightHelper).GetMethods().First(m => m.Name == "Sample" && m.GetParameters().Length == 3
            && m.GetParameters()[0].ParameterType == typeof(Vector3).MakeByRefType());
        h.Patch(sample, postfix: Own(nameof(Sampled)));
        h.Patch(AccessTools.Method(typeof(BoatPhysicsSwitcher), "FixedUpdate"), Own(nameof(SwitcherStart)), Own(nameof(SwitcherEnd)));
        h.Patch(AccessTools.Method(typeof(RigidbodySafetyMonitor), "FixedUpdate"), Own(nameof(MonitorStart)));
        h.Patch(AccessTools.Method(typeof(RigidbodySafetyMonitor), "ResetSafeState"), postfix: Own(nameof(SafeSet)));
        h.Patch(AccessTools.Method(typeof(RigidbodySafetyMonitor), "Recover"), Own(nameof(RecoverStart)), Own(nameof(RecoverEnd)));
        h.Patch(AccessTools.Method(typeof(BoatHorizon), "UpdateKinematic"), Own(nameof(HorizonStart)), Own(nameof(HorizonEnd)));
        // Best effort: a caller the runtime has already inlined is missed, so an empty list is not proof.
        foreach (MethodInfo m in typeof(Rigidbody).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
        {
            var p = m.GetParameters();
            if (m.GetMethodBody() == null || p.Length == 0 || p[p.Length - 1].ParameterType != typeof(ForceMode)) continue;
            if (m.Name.StartsWith("Add")) h.Patch(m, Own(nameof(Pushed)));
        }
        _patched = true;
    }

    private static void FloaterStart(SimpleFloatingObject __instance)
    {
        Reading = null;
        if (State == "before" || State == "after") ByFloater.TryGetValue(__instance.GetInstanceID(), out Reading);
    }

    private static void FloaterEnd() => Reading = null;

    private static void Sampled(bool __result, Vector3 o_displacementToPoint, Vector3 o_surfaceVel)
    {
        Body b = Reading;
        if (b == null) return;
        b.Read = __result; b.Water = o_surfaceVel; b.Disp = o_displacementToPoint;
        if (Phase == "after") b.PeakWater = Mathf.Max(b.PeakWater, o_surfaceVel.magnitude);
    }

    private static void Pushed(Rigidbody __instance)
    {
        if (Phase != "paused" || PausedForces.Count > 200) return;
        string who = string.Join(" < ", new StackTrace(1, false).GetFrames().Select(f => f.GetMethod())
            .Where(m => m != null && m.DeclaringType != typeof(PauseProbe) && m.DeclaringType != typeof(Rigidbody))
            .Take(3).Select(m => (m.DeclaringType != null ? m.DeclaringType.Name + "." : "") + m.Name).ToArray());
        string key = (__instance ? __instance.name : "?") + " by " + who;
        PausedForces.TryGetValue(key, out int n);
        PausedForces[key] = n + 1;
    }
}

// First of all scripts in a step: what the last simulated step left, before anything else pushes.
[DefaultExecutionOrder(-32000)]
public sealed class PauseProbeRunner : MonoBehaviour
{
    private StartMenu _menu;
    private float _mark, _nextLook;
    private int _minute = -1;

    private System.Collections.IEnumerator Start()
    {
        var wait = new WaitForFixedUpdate();
        while (true) { yield return wait; if (PauseProbe.State == "after") PauseProbe.TraceBoats("physics has run"); }
    }

    private void FixedUpdate()
    {
        if (PauseProbe.State != "before" && PauseProbe.State != "after") return;
        try
        {
            PauseProbe.Step++;
            PauseProbe.TraceBoats("step begins");
            if (PauseProbe.Phase == "after" && PauseProbe.Step <= 2) PauseProbe.TraceOverlaps("step begins");
            foreach (PauseProbe.Body b in PauseProbe.Bodies)
            {
                if (!b.Rb) continue;
                Vector3 v = b.Rb.velocity;
                float dv = (v - b.V).magnitude, speed = v.magnitude;
                if (!b.Rb.isKinematic)
                {
                    PauseProbe.Row(b, dv);
                    if (PauseProbe.Phase == "after")
                    {
                        if (speed > b.PeakV) { b.PeakV = speed; b.PeakStep = PauseProbe.Step; }
                        if (dv > b.MaxDv) { b.MaxDv = dv; b.DvStep = PauseProbe.Step; }
                        b.PeakW = Mathf.Max(b.PeakW, b.Rb.angularVelocity.magnitude);
                    }
                    // Faster than this, a terrain check can hang the game: recorded, then stopped. Also catches NaN.
                    if (!(speed < PauseProbe.FuseSpeed)) { b.Rb.velocity = Vector3.zero; b.Rb.angularVelocity = Vector3.zero; b.Fused = true; v = Vector3.zero; }
                }
                b.V = v;
            }
            PauseProbe.Csv.Flush();
        }
        catch (Exception e) { Fail(e); }
    }

    private void Update()
    {
        try
        {
            float now = Time.realtimeSinceStartup;
            if (PauseProbe.State == "before" && now - PauseProbe.RealStart > 2f)
            {
                _menu = FindObjectOfType<StartMenu>();
                if (!_menu) throw new Exception("no StartMenu");
                AccessTools.Method(typeof(StartMenu), "GameToSettings").Invoke(_menu, null);
                if (Time.timeScale != 0f) throw new Exception("the menu did not pause the game");
                foreach (PauseProbe.Body b in PauseProbe.Bodies) if (b.Rb) { b.PausePos = b.T.position; b.PauseRot = b.T.rotation; }
                PauseProbe.Phase = PauseProbe.State = "paused";
                _mark = now; _nextLook = now;
            }
            else if (PauseProbe.State == "paused")
            {
                if (now >= _nextLook)
                {
                    _nextLook = now + 5f;
                    if ((int)(now / 60f) != _minute) { _minute = (int)(now / 60f); PauseProbe.TraceBoats("while paused"); }
                    foreach (PauseProbe.Body b in PauseProbe.Bodies)
                    {
                        if (!b.Rb) continue;
                        b.MaxPauseMove = Mathf.Max(b.MaxPauseMove, (b.T.position - b.PausePos).magnitude);
                        b.MaxPauseTurn = Mathf.Max(b.MaxPauseTurn, Quaternion.Angle(b.T.rotation, b.PauseRot));
                    }
                }
                if (now - _mark < PauseProbe.PauseSeconds) return;
                PauseProbe.TraceBoats("before unpausing");
                PauseProbe.TraceOverlaps("before unpausing");
                PauseProbe.Step = 0;
                AccessTools.Method(typeof(StartMenu), "SettingsToGame").Invoke(_menu, null);
                PauseProbe.Phase = PauseProbe.State = "after";
                _mark = now;
            }
            else if (PauseProbe.State == "after" && now - _mark > PauseProbe.AfterSeconds) PauseProbe.Finish();
        }
        catch (Exception e) { Fail(e); }
    }

    private void Fail(Exception e)
    {
        PauseProbe.Error = e.ToString();
        // Never leave the game paused behind a failed trial.
        if (PauseProbe.State == "paused" && _menu) AccessTools.Method(typeof(StartMenu), "SettingsToGame").Invoke(_menu, null);
        PauseProbe.State = "failed";
        Destroy(gameObject);
    }
}
