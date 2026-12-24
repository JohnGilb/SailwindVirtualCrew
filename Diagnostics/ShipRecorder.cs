using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The ship's own motion, for working out how she handles: twice a second (of game time when it is sped up, see
    /// <see cref="RecorderPace"/>) her place, heading, turn, speed ahead and sideways,
    /// heel and pitch, the wind, each rudder's angle and what it pushes, what the helm asks of it, and her sails. Kept in
    /// <see cref="ReportBuffers.Ship"/> (ship.jsonl in a report or session archive), apart from the vessel record's orders
    /// and crew work. A sample the same as the last is skipped, for up to <see cref="MostSkipped"/> seconds.
    ///
    /// Records, one JSON object a line:
    ///  - "hdr": boat, vessel key, wall clock (UTC), and the sails ("i", "id", "n") and rudders ("i", "n", "power", "max") and the
    ///    places on her rail where the game lets water in ("rails": "i", "n", "x" + to starboard, "z" + forward) the samples
    ///    list in that order. Written again whenever they change.
    ///  - "m": g (game hours), rt (real seconds), pos [x, z] (m, real position), hdg (degrees), rot (turning, deg/s, + to
    ///    starboard), fwd / side (m/s ahead / to starboard), heel (degrees, + down to starboard), pitch (degrees, + bow up),
    ///    twd / tws (true wind from, degrees; m/s), awa / aws (apparent wind off the bow, + from starboard; m/s),
    ///    rud (each rudder's angle, degrees, as the game's Rudder.currentAngle), rq (each rudder's turning push, kN·m, the
    ///    game's outAppliedForce), helm (the rudder the wheel asks for, degrees; null without a wheel), pilot (the heading or
    ///    wind angle the crew's pilot holds; null when nobody does), sl (each sail's hoist and sheets, %, as the vessel
    ///    record's), ha (each sail's hinge angle), ts (time scale), y / up (m above the sea's resting level; m/s rising),
    ///    sea (the waves' height at her middle above that level, m), wl (bilge, %), rail (how deep each rail place is under
    ///    now, m, - when clear of the water), railp (the deepest each has been in any frame since the last sample).
    ///    Wave heights are as the game's splash zones read them, so a frame or more late; null while there is none.
    /// </summary>
    internal static class ShipRecorder
    {
        internal const float Every = 0.5f;
        private const float MostSkipped = 10f, HeaderEvery = 5f;

        private static readonly RecorderPace _pace = new RecorderPace();
        private static float _headerTimer = HeaderEvery, _lastWritten;
        private static string _header, _lastSignature;
        private static Transform _boat;
        private static Rigidbody _body;
        private static readonly List<ICommonSailActions> _sails = new List<ICommonSailActions>();
        private static readonly List<HingeJoint> _hinges = new List<HingeJoint>();
        private static readonly List<Rudder> _rudders = new List<Rudder>();
        private static readonly List<GPButtonSteeringWheel> _wheels = new List<GPButtonSteeringWheel>();

        private static readonly List<RailPlace> _rails = new List<RailPlace>();
        private static WaveSampler _middle = new WaveSampler();
        private static float? _seaAtMiddle;
        private static BoatDamage _damage;

        /// <summary>Called every frame (CrewRuntime).</summary>
        internal static void Tick()
        {
            if (ReportBuffers.Ship.Capacity <= 0)
                return;
            _headerTimer += Time.unscaledDeltaTime;
            if (_headerTimer >= HeaderEvery || !_boat)
            {
                _headerTimer = 0f;
                RefreshHeader();
            }
            if (!_boat || !_body)
                return;
            try
            {
                // Every frame: a wave over the rail can come and go between two samples.
                if (Time.timeScale > 0f)
                    WatchRails();
                if (_pace.Due(Time.unscaledDeltaTime, Time.timeScale, Every))
                    Sample();
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("ShipRecorder", "Sample failed: " + e.Message);
                _boat = null;
            }
        }

        private static void WatchRails()
        {
            _seaAtMiddle = RailPlace.WaterAt(_middle, _boat.position);
            foreach (var rail in _rails)
                rail.Watch();
        }

        private static void RefreshHeader()
        {
            Transform boat = WindAngleUtils.GetSailInfoBoatTransform();
            Rigidbody body = boat ? WindAngleUtils.GetSailInfoBoatRigidbody(boat) : null;
            var manager = VirtualCrewManager.Instance;
            if (!boat || !body || manager == null)
            {
                _boat = null;
                return;
            }

            var sails = (manager.AllSails ?? new List<ICommonSailActions>()).Where(s => s != null && s.getRealSail() != null).ToList();
            var rudders = body.GetComponentsInChildren<Rudder>().Where(r => r.shipRigidbody == body && r.isActiveAndEnabled).ToList();
            var wheels = body.GetComponentsInChildren<GPButtonSteeringWheel>().Where(w => w.attachedRudder).ToList();
            var zones = body.GetComponentsInChildren<WaveSplashZone>().Where(z => z.isActiveAndEnabled).ToList();

            var sb = new StringBuilder(1024).Append('[');
            for (int i = 0; i < sails.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(DiagJson.Object().Int("i", i).Str("id", sails[i].getDefaultIdentifier()).Str("n", sails[i].getSailName()).ToString());
            }
            string sailsJson = sb.Append(']').ToString();
            sb.Clear().Append('[');
            for (int i = 0; i < rudders.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var hinge = rudders[i].GetComponent<HingeJoint>();
                sb.Append(DiagJson.Object().Int("i", i).Str("n", rudders[i].name).Num("power", rudders[i].rudderPower, 0)
                    .Num("max", hinge ? hinge.limits.max : 0f, 0).ToString());
            }
            string ruddersJson = sb.Append(']').ToString();
            sb.Clear().Append('[');
            for (int i = 0; i < zones.Count; i++)
            {
                if (i > 0) sb.Append(',');
                Vector3 place = body.transform.InverseTransformPoint(zones[i].transform.position);
                sb.Append(DiagJson.Object().Int("i", i).Str("n", zones[i].name).Num("x", place.x, 1).Num("z", place.z, 1).ToString());
            }
            string railsJson = sb.Append(']').ToString();

            string boatName = manager.Vessels.DisplayName(manager.CurrentVesselKey) ?? boat.name;
            string body2 = boatName + "|" + manager.CurrentVesselKey + sailsJson + ruddersJson + railsJson;
            if (boat == _boat && body2 == _header)
                return;

            _boat = boat;
            _body = body;
            _sails.Clear();
            _sails.AddRange(sails);
            _hinges.Clear();
            _hinges.AddRange(sails.Select(s => s.getRealSail().GetComponent<HingeJoint>()));
            _rudders.Clear();
            _rudders.AddRange(rudders);
            _wheels.Clear();
            _wheels.AddRange(wheels);
            _rails.Clear();
            _rails.AddRange(zones.Select(z => new RailPlace(z)));
            _middle = new WaveSampler();
            _seaAtMiddle = null;
            _damage = body.GetComponent<BoatDamage>();
            _header = body2;
            _lastSignature = null;

            string header = DiagJson.Record("hdr", DiagnosticRecorder.GameHours())
                .Int("v", 1).Str("mod", Plugin.PLUGIN_VERSION)
                .Str("wall", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"))
                .Str("boat", boatName).Str("vessel", manager.CurrentVesselKey)
                .Num("every", Every, 2)
                .Raw("sails", sailsJson).Raw("rudders", ruddersJson).Raw("rails", railsJson).ToString();
            ReportBuffers.Ship.Add(header, true);
        }

        private static void Sample()
        {
            Transform boat = _boat;
            Vector3 forward = boat.forward, right = boat.right;
            float heading = Normalize360(Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg);
            Vector3 velocity = _body.velocity;
            float ahead = Vector3.Dot(velocity, new Vector3(forward.x, 0f, forward.z).normalized);
            float aside = Vector3.Dot(velocity, new Vector3(right.x, 0f, right.z).normalized);
            float turning = _body.angularVelocity.y * Mathf.Rad2Deg;
            float heel = Mathf.Asin(Mathf.Clamp(-right.y, -1f, 1f)) * Mathf.Rad2Deg;
            float pitch = Mathf.Asin(Mathf.Clamp(forward.y, -1f, 1f)) * Mathf.Rad2Deg;
            Vector3 realPos = FloatingOriginManager.instance != null
                ? FloatingOriginManager.instance.ShiftingPosToRealPos(boat.position)
                : boat.position;

            Vector3 wind = Wind.currentWind;
            float twd = Normalize360(Mathf.Atan2(-wind.x, -wind.z) * Mathf.Rad2Deg);
            float tws = new Vector3(wind.x, 0f, wind.z).magnitude;
            Vector3 apparent = wind - velocity;
            apparent.y = 0f;
            float aws = apparent.magnitude;
            float awa = Mathf.DeltaAngle(heading, Normalize360(Mathf.Atan2(-apparent.x, -apparent.z) * Mathf.Rad2Deg));

            var rud = new StringBuilder(32).Append('[');
            var rq = new StringBuilder(32).Append('[');
            for (int i = 0; i < _rudders.Count; i++)
            {
                if (i > 0) { rud.Append(','); rq.Append(','); }
                Rudder r = _rudders[i];
                if (r) { DiagJson.AppendNumber(rud, r.currentAngle, 1); DiagJson.AppendNumber(rq, r.outAppliedForce / 1000f, 1); }
                else { rud.Append("null"); rq.Append("null"); }
            }
            string rudders = rud.Append(']').ToString(), pushes = rq.Append(']').ToString();

            var autopilot = Autopilot.Instance;
            GPButtonSteeringWheel wheel = autopilot?.steeringWheel;
            if (!wheel) wheel = _wheels.FirstOrDefault(w => w && w.isActiveAndEnabled);
            float? helm = wheel && wheel.gearRatio != 0f ? wheel.currentInput / wheel.gearRatio : (float?)null;
            float? pilot = autopilot != null && autopilot.autopilotEngaged ? autopilot.DiagnosticOrderedHeading : null;

            var sl = new StringBuilder(128).Append('[');
            var ha = new StringBuilder(64).Append('[');
            for (int i = 0; i < _sails.Count; i++)
            {
                if (i > 0) { sl.Append(','); ha.Append(','); }
                DiagnosticRecorder.AppendSailValues(sl, _sails[i]);
                if (_hinges[i]) DiagJson.AppendNumber(ha, _hinges[i].angle, 1); else ha.Append("null");
            }
            string sails = sl.Append(']').ToString(), hinges = ha.Append(']').ToString();

            var rail = new StringBuilder(32).Append('[');
            var railPeak = new StringBuilder(32).Append('[');
            for (int i = 0; i < _rails.Count; i++)
            {
                if (i > 0) { rail.Append(','); railPeak.Append(','); }
                AppendOrNull(rail, _rails[i].Depth);
                AppendOrNull(railPeak, _rails[i].Deepest);
            }
            float level = WaveSampler.TryGetSeaLevel(out float resting) ? resting : 0f;

            float now = Time.realtimeSinceStartup;
            string signature = Fmt(realPos.x, 1) + Fmt(realPos.z, 1) + Fmt(heading, 1) + Fmt(heel, 0) + Fmt(turning, 1) + rudders
                + (helm.HasValue ? Fmt(helm.Value, 0) : "-") + sails + hinges + Fmt(twd, 0) + Fmt(tws, 0);
            if (signature == _lastSignature && now - _lastWritten < MostSkipped)
                return;
            _lastSignature = signature;
            _lastWritten = now;
            foreach (var r in _rails)
                r.Deepest = null;

            var json = DiagJson.Record("m", DiagnosticRecorder.GameHours())
                .Num("rt", now, 2)
                .Raw("pos", "[" + Fmt(realPos.x, 1) + "," + Fmt(realPos.z, 1) + "]")
                .Num("hdg", heading, 1).Num("rot", turning, 2)
                .Num("fwd", ahead, 2).Num("side", aside, 2)
                .Num("heel", heel, 1).Num("pitch", pitch, 1)
                .Num("twd", twd, 0).Num("tws", tws, 1).Num("awa", awa, 0).Num("aws", aws, 1)
                .Raw("rud", rudders).Raw("rq", pushes);
            if (helm.HasValue) json.Num("helm", helm.Value, 1); else json.Null("helm");
            if (pilot.HasValue) json.Num("pilot", pilot.Value, 0); else json.Null("pilot");
            json.Raw("sl", sails).Raw("ha", hinges)
                .Num("ts", Time.timeScale, 1).Num("y", _body.position.y - level, 2).Num("up", velocity.y, 2);
            if (_seaAtMiddle.HasValue) json.Num("sea", _seaAtMiddle.Value - level, 2); else json.Null("sea");
            if (_damage) json.Num("wl", _damage.waterLevel * 100f, 2); else json.Null("wl");
            json.Raw("rail", rail.Append(']').ToString()).Raw("railp", railPeak.Append(']').ToString());
            ReportBuffers.Ship.Add(json.ToString());
        }

        private static void AppendOrNull(StringBuilder sb, float? value)
        {
            if (value.HasValue) DiagJson.AppendNumber(sb, value.Value, 2); else sb.Append("null");
        }

        private static float Normalize360(float angle)
        {
            angle %= 360f;
            return angle < 0f ? angle + 360f : angle;
        }

        private static string Fmt(float value, int decimals)
        {
            var sb = new StringBuilder();
            DiagJson.AppendNumber(sb, value, decimals);
            return sb.ToString();
        }
    }
}
