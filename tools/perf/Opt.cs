using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using cakeslice;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Experimental.LowLevel;

namespace Perf
{
    /// <summary>
    /// Prototype optimizations, each behind a switch so it can be A/B measured live (ab-opt.mjs). All are meant to
    /// leave the picture and the game's behaviour as they are.
    /// </summary>
    public static class Opt
    {
        public static bool Outline, Painter, Rope, Region, Sync, Weather;
        private static Harmony _h;

        public static void Install()
        {
            if (_h != null) return;
            _h = new Harmony("com.zorkinian.perfprobe.opt");
            Patch(typeof(OutlineEffect), "OnPreRender", nameof(OutlinePre));
            Patch(typeof(RopeEffect), "UpdateTension", nameof(RopeTension));
            Patch(typeof(RopeEffect), "DisplayRope", nameof(RopeDisplay));
            Patch(typeof(RegionBlender), "Update", nameof(RegionPre));
            Patch(typeof(Weather), "Update", nameof(WeatherPre));
            Patch(typeof(FootstepsAudio), "Update", nameof(NoSync), nameof(Resync));
            Type co = typeof(SailShadowCol).GetNestedTypes(BindingFlags.NonPublic).First(t => t.Name.Contains("CheckShadow"));
            Patch(co, "MoveNext", nameof(NoSync), nameof(Resync));
            Type cam = typeof(OVRCameraRig);
            Patch(cam, "Update", nameof(NoSync), nameof(Resync));
            AroundParticles();
        }

        private static void Patch(Type t, string method, string prefix, string postfix = null) =>
            _h.Patch(AccessTools.Method(t, method), new HarmonyMethod(typeof(Opt), prefix), postfix == null ? null : new HarmonyMethod(typeof(Opt), postfix));

        public static void SetPainter(bool on)
        {
            Painter = on;
            MasterPainter.instance.GetComponent<Camera>().enabled = !on; // it draws nothing: painting is done with Graphics.Blit
        }

        // ---- outline: render the outline camera only while something is outlined, plus one clearing frame after
        private static readonly AccessTools.FieldRef<OutlineEffect, LinkedSet<Outline>> Outlines = AccessTools.FieldRefAccess<OutlineEffect, LinkedSet<Outline>>("outlines");
        private static readonly AccessTools.FieldRef<LinkedSet<Outline>, LinkedList<Outline>> OutlineList = AccessTools.FieldRefAccess<LinkedSet<Outline>, LinkedList<Outline>>("list");
        private static readonly Dictionary<OutlineEffect, RenderTexture> Cleared = new Dictionary<OutlineEffect, RenderTexture>();

        private static bool OutlinePre(OutlineEffect __instance)
        {
            if (!Outline) return true;
            if (OutlineList(Outlines(__instance)).Count > 0 || __instance.renderTexture == null
                || __instance.renderTexture.width != __instance.sourceCamera.pixelWidth || __instance.renderTexture.height != __instance.sourceCamera.pixelHeight)
            {
                Cleared.Remove(__instance);
                return true;
            }
            RenderTexture seen;
            if (Cleared.TryGetValue(__instance, out seen) && seen == __instance.renderTexture) return false;
            Cleared[__instance] = __instance.renderTexture;
            return true;
        }

        // ---- ropes: same curve, one transform write per end instead of two, no per-frame arrays
        private sealed class RopeState { public Transform One, Two; public Vector3[] Points = new Vector3[12]; public float Width = -1f; public Vector3 F1, F2; }
        private static readonly Dictionary<RopeEffect, RopeState> Ropes = new Dictionary<RopeEffect, RopeState>();
        private static readonly AccessTools.FieldRef<RopeEffect, Transform> One = AccessTools.FieldRefAccess<RopeEffect, Transform>("attachmentOne");
        private static readonly AccessTools.FieldRef<RopeEffect, Transform> Two = AccessTools.FieldRefAccess<RopeEffect, Transform>("attachmentTwo");
        private static readonly AccessTools.FieldRef<RopeEffect, LineRenderer> Line = AccessTools.FieldRefAccess<RopeEffect, LineRenderer>("lineRenderer");

        private static bool RopeTension(RopeEffect __instance)
        {
            if (!Rope) return true;
            Transform one = One(__instance), two = Two(__instance);
            Vector3 d = two.position - one.position;
            if (d.sqrMagnitude < 1e-8f) return true;
            float slack = 1f - __instance.totalRopeLength;
            __instance.curveRate = slack * __instance.currentRopeLength * 0.75f;
            float tilt = (90f - Vector3.Angle(-d, Vector3.up)) / 90f;
            float degrees = slack * 180f;
            one.rotation = Quaternion.LookRotation(d) * Quaternion.AngleAxis((0.5f - 0.5f * tilt) * degrees, Vector3.right);
            two.rotation = Quaternion.LookRotation(-d) * Quaternion.AngleAxis((0.5f + 0.5f * tilt) * degrees, Vector3.right);
            return false;
        }

        private static bool RopeDisplay(RopeEffect __instance)
        {
            if (!Rope) return true;
            RopeState s;
            if (!Ropes.TryGetValue(__instance, out s)) Ropes[__instance] = s = new RopeState();
            LineRenderer line = Line(__instance);
            if (s.Width != __instance.ropeWidth) { line.startWidth = line.endWidth = s.Width = __instance.ropeWidth; line.positionCount = 12; }
            Vector3 a = One(__instance).position, e = Two(__instance).position;
            float reach = (a - e).magnitude * __instance.curveRate;
            Vector3 b = a + One(__instance).forward * reach, c = e + Two(__instance).forward * reach;
            List<Vector3> sections = __instance.allRopeSections;
            BezierCurve.GetBezierCurve(a, b, c, e, sections);
            if (sections.Count != s.Points.Length) { s.Points = new Vector3[sections.Count]; line.positionCount = sections.Count; }
            sections.CopyTo(s.Points);
            line.SetPositions(s.Points);
            return false;
        }

        // ---- region blend: nothing to do once fully inside (or far outside) a region
        private static readonly AccessTools.FieldRef<RegionBlender, Region> Target = AccessTools.FieldRefAccess<RegionBlender, Region>("currentTargetRegion");
        private static readonly AccessTools.FieldRef<RegionBlender, Transform> Player = AccessTools.FieldRefAccess<RegionBlender, Transform>("player");
        private static Region _settled;

        private static bool RegionPre(RegionBlender __instance)
        {
            if (!Region) return true;
            Region target = Target(__instance);
            float d = Vector3.Distance(Player(__instance).position, target.transform.position);
            if (d >= 45000f) { _settled = null; return false; }
            if (d > 43000f) { _settled = null; return true; }
            if (_settled == target) return false;
            _settled = target;
            return true;
        }

        // ---- sky palette: 20 updates a second (its own inputs move over minutes)
        private static float _weatherDt;
        private static bool WeatherPre()
        {
            if (!Weather) return true;
            _weatherDt += Time.unscaledDeltaTime;
            if (_weatherDt < 0.05f) return false;
            _weatherDt = 0f;
            return true;
        }

        // ---- queries that do not need this frame's transforms: skip the forced physics sync
        private static void NoSync(out bool __state) { __state = Sync && Physics.autoSyncTransforms; if (__state) Physics.autoSyncTransforms = false; }
        private static void Resync(bool __state) { if (__state) Physics.autoSyncTransforms = true; }

        private static void AroundParticles()
        {
            PlayerLoopSystem root = Loop.Root;
            bool held = false;
            for (int i = 0; i < root.subSystemList.Length; i++)
            {
                PlayerLoopSystem phase = root.subSystemList[i];
                var subs = new List<PlayerLoopSystem>();
                foreach (PlayerLoopSystem s in phase.subSystemList)
                {
                    bool particles = s.type != null && s.type.Name == "ParticleSystemBeginUpdateAll";
                    if (particles) subs.Add(new PlayerLoopSystem { type = typeof(Opt), updateDelegate = () => NoSync(out held) });
                    subs.Add(s);
                    if (particles) subs.Add(new PlayerLoopSystem { type = typeof(Opt), updateDelegate = () => Resync(held) });
                }
                phase.subSystemList = subs.ToArray();
                root.subSystemList[i] = phase;
            }
            PlayerLoop.SetPlayerLoop(root);
        }

        public static void All(bool on) { Install(); Outline = Rope = Region = Sync = Weather = on; SetPainter(on); }
    }
}
