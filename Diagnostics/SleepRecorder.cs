using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Every frame and every physics step of the ship while the player sleeps aboard, to show what the game's sleep (16x
    /// speed, physics steps ten times as long) does to her. Runs only then (<see cref="SleepWindow"/>), not in the
    /// steward's wait. Kept in <see cref="ReportBuffers.Sleep"/> (sleep.jsonl in a report or session archive). It only reads.
    ///
    /// Records, one JSON object a line. Several share a frame number (f): Unity runs that frame's physics steps first, then
    /// its Update, where the water comes over the rail; Crest's water answers change once a frame, not once a step.
    ///  - "hdr": at the start of each sleep. The boat, versions, mass, drag, float points ("points": [x, y, z, weight]) and
    ///    the rail places ("rails").
    ///  - "st": a physics step, as it begins. f, t (Time.fixedTime), pos [x, y, z] (m, real position, y above the resting
    ///    sea), hdg / heel / pitch (degrees; + down to starboard, + bow up), v (m/s: to starboard, up, ahead, on her own
    ///    axes), w (deg/s, about the same axes), wv (the water's velocity Crest reports, same axes), wh (the water's height
    ///    under her middle above the resting sea, m), wd (how deep each float point is under that water, m, - when above it),
    ///    lift (the buoyancy those add up to, kN), dfwd (her drag figure ahead).
    ///  - "ov": the game takes water over the rail (BoatDamage.Overflow). f, d (depth it was given, m), add (% of the bilge).
    ///  - "fr": a frame. f, t (Time.time), rt (real seconds), dt (game seconds), udt (real seconds), ts (time scale), fdt
    ///    (physics step length, s), n (physics steps in this frame), qa (age of Crest's water answers, s of game time), qn
    ///    (answers it is waiting for), pos, heel, pitch, v (as "st", after the steps), wl (bilge, %), rail (depth under of
    ///    each rail place, m, - when clear), sea (the waves' height at her middle, m), tws / twd (true wind, m/s and from).
    ///  - "ev": what happened: "asleep", "fast" (16x begins), "woke", "end"; wl, and rec (times the game's own physics
    ///    safety monitor has put her back).
    /// </summary>
    internal static class SleepRecorder
    {
        private static readonly Type Probes = AccessTools.TypeByName("Crest.BoatProbes");
        private static readonly Type Ocean = AccessTools.TypeByName("Crest.OceanRenderer");
        private static readonly Type Query = AccessTools.TypeByName("Crest.QueryBase");
        private static readonly Type Monitor = AccessTools.TypeByName("RigidbodySafetyMonitor");
        private static readonly PropertyInfo OceanInstance = Ocean == null ? null : AccessTools.Property(Ocean, "Instance");
        private static readonly PropertyInfo CollisionProvider = Ocean == null ? null : AccessTools.Property(Ocean, "CollisionProvider");
        private static readonly FieldInfo ResultsTime = Query == null ? null : AccessTools.Field(Query, "_queryResultsTime");
        private static readonly FieldInfo Requests = Query == null ? null : AccessTools.Field(Query, "_requests");
        private static readonly FieldInfo RecoveryCount = Monitor == null ? null : AccessTools.Field(Monitor, "recoveryCount");

        private static readonly SleepWindow _window = new SleepWindow();
        private static Transform _boat;
        private static Rigidbody _body;
        private static BoatDamage _damage;
        private static Component _probes, _monitor;
        private static readonly List<RailPlace> _rails = new List<RailPlace>();
        private static WaveSampler _middle;
        private static float _level;
        private static int _steps, _records;
        private static bool _fast;

        /// <summary>Called every frame (CrewRuntime).</summary>
        internal static void Tick()
        {
            if (ReportBuffers.Sleep.Capacity <= 0)
            {
                if (_window.Open)
                    _window.Close();
                return;
            }
            try
            {
                bool asleep = GameState.sleeping && !GameState.recovering && !GameState.sleepingInTavern
                              && !GameState.currentHouse && GameState.currentBoat && GameState.lastBoat;
                switch (_window.Step(asleep, Time.time))
                {
                    case SleepWindow.Change.Opened:
                        if (!Begin())
                        {
                            Stop();
                            return;
                        }
                        Event("asleep");
                        break;
                    case SleepWindow.Change.Woke:
                        Frame();
                        Event("woke");
                        return;
                    case SleepWindow.Change.Closed:
                        Event("end");
                        CrewDebugLog.Info("SleepRecorder", "Sleep recorded: " + _records + " records, buffer "
                            + ReportBuffers.Sleep.Size / 1024 + " KB of " + ReportBuffers.Sleep.Capacity / (1024 * 1024) + " MB.");
                        Stop();
                        return;
                }
                if (!_window.Open)
                    return;
                if (!_boat || !_body)
                {
                    Stop();
                    return;
                }
                if (!_fast && GameState.eyesFullyClosed)
                {
                    _fast = true;
                    Event("fast");
                }
                if (Time.timeScale > 0f)
                    Frame();
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("SleepRecorder", "Recording stopped: " + e);
                Stop();
            }
        }

        private static void Stop()
        {
            _window.Close();
            _boat = null;
            _body = null;
            _probes = null;
            _damage = null;
            _rails.Clear();
        }

        private static bool Begin()
        {
            _boat = GameState.lastBoat;
            _body = _boat.GetComponent<Rigidbody>();
            _damage = _boat.GetComponent<BoatDamage>();
            _probes = Probes == null ? null : _boat.GetComponent(Probes);
            _monitor = Monitor == null ? null : _boat.GetComponent(Monitor);
            if (!_body)
                return false;
            _middle = new WaveSampler();
            _level = WaveSampler.TryGetSeaLevel(out float level) ? level : 0f;
            _steps = _records = 0;
            _fast = false;
            _rails.Clear();
            _rails.AddRange(_boat.GetComponentsInChildren<WaveSplashZone>().Where(z => z.isActiveAndEnabled).Select(z => new RailPlace(z)));

            var rails = new StringBuilder("[");
            for (int i = 0; i < _rails.Count; i++)
            {
                if (i > 0) rails.Append(',');
                Vector3 at = _boat.InverseTransformPoint(_rails[i].Zone.transform.position);
                rails.Append(DiagJson.Object().Int("i", i).Str("n", _rails[i].Zone.name).Num("x", at.x, 2).Num("y", at.y, 2)
                    .Num("z", at.z, 2).Num("above", _rails[i].Zone.verticalOffset, 2).ToString());
            }

            var json = DiagJson.Record("hdr", DiagnosticRecorder.GameHours())
                .Int("v", 1).Str("mod", Plugin.PLUGIN_VERSION).Str("game", Application.version).Str("unity", Application.unityVersion)
                .Str("wall", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"))
                .Str("boat", _boat.name).Bool("moored", Sleep.timeskipSleep)
                .Num("mass", _body.mass, 0).Raw("com", Vector(_body.centerOfMass, 2)).Num("maxdt", Time.maximumDeltaTime, 4)
                .Num("vsync", QualitySettings.vSyncCount, 0).Num("fps", Application.targetFrameRate, 0);
            if (_damage)
                json.Num("intake", _damage.waterIntakeRate, 4).Num("hull", _damage.hullDamage * 100f, 2);
            if (_probes)
            {
                foreach (string name in new[] { "_forceMultiplier", "_minSpatialLength", "_dragInWaterUp", "_dragInWaterRight", "_dragInWaterForward", "_forceHeightOffset" })
                    if (AccessTools.Field(Probes, name)?.GetValue(_probes) is float value)
                        json.Num(name.TrimStart('_'), value, 3);
                json.Raw("points", Points());
            }
            Add(json.Raw("rails", rails.Append(']').ToString()).ToString(), true);
            return true;
        }

        private static string Points()
        {
            var sb = new StringBuilder("[");
            if (AccessTools.Field(Probes, "_forcePoints")?.GetValue(_probes) is IEnumerable points)
                foreach (object p in points)
                {
                    if (sb.Length > 1) sb.Append(',');
                    var at = (Vector3)AccessTools.Field(p.GetType(), "_offsetPosition").GetValue(p);
                    sb.Append('[');
                    DiagJson.AppendNumber(sb, at.x, 2); sb.Append(',');
                    DiagJson.AppendNumber(sb, at.y, 2); sb.Append(',');
                    DiagJson.AppendNumber(sb, at.z, 2); sb.Append(',');
                    DiagJson.AppendNumber(sb, (float)AccessTools.Field(p.GetType(), "_weight").GetValue(p), 3);
                    sb.Append(']');
                }
            return sb.Append(']').ToString();
        }

        private static void Event(string what)
        {
            var json = DiagJson.Record("ev", DiagnosticRecorder.GameHours()).Str("e", what)
                .Int("f", Time.frameCount).Num("t", Time.time, 4).Num("rt", Time.realtimeSinceStartup, 3);
            if (_damage) json.Num("wl", _damage.waterLevel * 100f, 2);
            if (_monitor && RecoveryCount != null) json.Int("rec", Convert.ToInt64(RecoveryCount.GetValue(_monitor)));
            Add(json.ToString());
        }

        private static void Frame()
        {
            if (!_boat || !_body)
                return;
            var rail = new StringBuilder("[");
            foreach (var place in _rails)
            {
                place.Watch();
                if (rail.Length > 1) rail.Append(',');
                if (place.Depth.HasValue) DiagJson.AppendNumber(rail, place.Depth.Value, 2); else rail.Append("null");
            }
            float? sea = RailPlace.WaterAt(_middle, _boat.position);
            Vector3 wind = Wind.currentWind;

            var json = DiagJson.Object().Str("k", "fr").Int("f", Time.frameCount)
                .Num("t", Time.time, 4).Num("rt", Time.realtimeSinceStartup, 3)
                .Num("dt", Time.deltaTime, 4).Num("udt", Time.unscaledDeltaTime, 4)
                .Num("ts", Time.timeScale, 1).Num("fdt", Time.fixedDeltaTime, 4).Int("n", _steps);
            _steps = 0;
            object ocean = OceanInstance?.GetValue(null, null);
            object provider = ocean == null ? null : CollisionProvider?.GetValue(ocean, null);
            if (provider != null && Query.IsInstanceOfType(provider))
            {
                if (ResultsTime != null) json.Num("qa", Time.time - (float)ResultsTime.GetValue(provider), 4);
                if (Requests?.GetValue(provider) is ICollection waiting) json.Int("qn", waiting.Count);
            }
            Pose(json);
            json.Raw("v", Vector(_boat.InverseTransformDirection(_body.velocity), 2));
            if (_damage) json.Num("wl", _damage.waterLevel * 100f, 2);
            json.Raw("rail", rail.Append(']').ToString());
            if (sea.HasValue) json.Num("sea", sea.Value - _level, 2); else json.Null("sea");
            json.Num("tws", new Vector3(wind.x, 0f, wind.z).magnitude, 1)
                .Num("twd", (Mathf.Atan2(-wind.x, -wind.z) * Mathf.Rad2Deg + 360f) % 360f, 0);
            Add(json.ToString());
        }

        private static void Pose(DiagJson json)
        {
            Vector3 place = _body.position;
            Vector3 real = FloatingOriginManager.instance != null ? FloatingOriginManager.instance.ShiftingPosToRealPos(place) : place;
            real.y = place.y - _level;
            Vector3 forward = _boat.forward;
            json.Raw("pos", Vector(real, 2))
                .Num("hdg", (Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg + 360f) % 360f, 1)
                .Num("heel", Mathf.Asin(Mathf.Clamp(-_boat.right.y, -1f, 1f)) * Mathf.Rad2Deg, 1)
                .Num("pitch", Mathf.Asin(Mathf.Clamp(forward.y, -1f, 1f)) * Mathf.Rad2Deg, 1);
        }

        /// <summary>A physics step has worked out the water's push on a boat, which Unity applies when the step ends.</summary>
        internal static void OnStep(Component probes, Vector3[] points, Vector3[] water, Vector3[] waterVelocity, float[] lift, float dragAhead)
        {
            if (!_window.Open || !ReferenceEquals(probes, _probes) || !_body || points == null || water == null || waterVelocity == null)
                return;
            _steps++;
            int middle = points.Length - 1;
            var depths = new StringBuilder("[");
            for (int i = 0; i < middle; i++)
            {
                if (i > 0) depths.Append(',');
                DiagJson.AppendNumber(depths, _level + water[i].y - points[i].y, 2);
            }
            var json = DiagJson.Object().Str("k", "st").Int("f", Time.frameCount).Num("t", Time.fixedTime, 4);
            Pose(json);
            json.Raw("v", Vector(_boat.InverseTransformDirection(_body.velocity), 2))
                .Raw("w", Vector(_boat.InverseTransformDirection(_body.angularVelocity) * Mathf.Rad2Deg, 1))
                .Raw("wv", Vector(_boat.InverseTransformDirection(waterVelocity[middle]), 2))
                .Num("wh", water[middle].y, 2)
                .Raw("wd", depths.Append(']').ToString())
                .Num("lift", lift == null ? 0f : lift.Sum() / 1000f, 0)
                .Num("dfwd", dragAhead, 3);
            Add(json.ToString());
        }

        /// <summary>The game has taken water over a rail.</summary>
        internal static void OnOverflow(BoatDamage damage, float depth, float before)
        {
            if (!_window.Open || !ReferenceEquals(damage, _damage))
                return;
            Add(DiagJson.Object().Str("k", "ov").Int("f", Time.frameCount).Num("d", depth, 3)
                .Num("add", (damage.waterLevel - before) * 100f, 3).ToString());
        }

        private static void Add(string line, bool header = false)
        {
            _records++;
            ReportBuffers.Sleep.Add(line, header);
        }

        private static string Vector(Vector3 v, int decimals)
        {
            var sb = new StringBuilder("[");
            DiagJson.AppendNumber(sb, v.x, decimals); sb.Append(',');
            DiagJson.AppendNumber(sb, v.y, decimals); sb.Append(',');
            DiagJson.AppendNumber(sb, v.z, decimals);
            return sb.Append(']').ToString();
        }
    }
}
