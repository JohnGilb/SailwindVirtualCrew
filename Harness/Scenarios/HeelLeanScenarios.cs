using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// Crew on a heeling, pitching deck. The hull is held still at a series of roll angles, then pitch angles, and a
    /// standing crewman should brace back toward upright about the feet (the CrewHeelLean share of the tilt), both
    /// feet still planted on the deck. Then the crewman walks the deck level, rolled and pitched, and the stride must
    /// keep the same foot heights over the deck while the body braces. Roll is shot along the keel and pitch across
    /// it, so the tilt is in the picture plane.
    /// </summary>
    [Scenario("body.heel_lean", "at_sea_crewed", Tags = "body", Dirties = true)]
    public sealed class HeelLeanScenario : Scenario
    {
        public override string Description => "Hull held rolled and pitched 0-45 degrees: a standing crewman braces toward upright with both feet planted; walking under roll and pitch keeps the level-deck stride. Screenshots at each.";
        public override float TimeoutSec => 300f;

        private static readonly float[] Angles = { 10f, 20f, 30f, 45f };
        // Leaning back by the default 0.7 of the tilt leaves the torso 0.3 of it off vertical; allow the body's
        // own posture and breathing on top (measured level) and a few degrees of slack.
        private const float Slack = 4f;
        private const float AnkleSlack = 0.03f;
        // Walking, an ankle lifts in its stride; braced, the stride over the deck should match the level one.
        private const float StrideSlack = 0.04f;
        private const float WalkRoll = 25f;
        private const float WalkPitch = 20f;

        private ScenarioContext _s;
        private Crewman _crew;
        private Transform _boat;
        private Rigidbody _rb;
        private Vector3 _startPos;
        private Vector3 _keel, _beam;
        private Quaternion _level;
        private float _torsoLevel, _ankleLevel;
        private float _strideMin, _strideMax;

        public override IEnumerator Run(ScenarioContext s)
        {
            _s = s;
            var mgr = s.Mgr;
            s.Step("bring a crewman aboard to stand");
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            yield return s.Seconds(2f);
            _crew = mgr.Crew.FirstOrDefault(c => c.CurrentTask == null && s.Body(c) == null)
                    ?? mgr.Crew.FirstOrDefault(c => c.CurrentTask == null);
            s.Require(_crew != null, "an idle crewman");
            s.Require(RestAhead(2.5f), "rest spot set in front of the player");
            s.Note("crewman", _crew.Name);
            yield return s.WaitUntil(() => Pose() != null, 30f, _crew.Name + " has a Player Model body aboard");
            yield return s.Seconds(4f); // walked there and settled

            Transform top = TaskKit.ActiveTopBoat();
            s.Require(top, "the active boat");
            _rb = top.GetComponentInParent<Rigidbody>();
            _boat = _rb ? _rb.transform : top;
            bool wasKinematic = _rb && _rb.isKinematic, forceKinematic = Debugger.debugForceKinematicBoat;
            _startPos = _boat.position;
            Quaternion startRot = _boat.rotation;
            _keel = Vector3.ProjectOnPlane(_boat.forward, Vector3.up).normalized;
            _beam = Vector3.Cross(Vector3.up, _keel);
            _level = Quaternion.LookRotation(_keel, Vector3.up);

            try
            {
                if (_rb) { _rb.velocity = Vector3.zero; _rb.angularVelocity = Vector3.zero; _rb.isKinematic = true; }
                Debugger.debugForceKinematicBoat = true;   // BoatHorizon re-applies its own flag every frame otherwise

                s.Step("level");
                yield return Settle(_level);
                float[] level = Pose();
                s.Require(level != null, "body aboard, level");
                _torsoLevel = level[1];
                _ankleLevel = (level[3] + level[4]) / 2f;
                NotePose("level", level);
                yield return Shots("level", _level, roll: true);

                foreach (float angle in Angles)
                {
                    s.Step("roll " + angle);
                    Quaternion rolled = Quaternion.AngleAxis(-angle, _keel) * _level;
                    yield return Settle(rolled);
                    CheckStanding("roll " + angle, angle);
                    yield return Shots("heel-" + angle.ToString("00"), rolled, roll: true);
                }

                foreach (float angle in Angles)
                {
                    s.Step("pitch bow up " + angle);
                    Quaternion pitched = Quaternion.AngleAxis(-angle, _beam) * _level;
                    yield return Settle(pitched);
                    CheckStanding("pitch " + angle, angle);
                    yield return Shots("pitch-" + angle.ToString("00"), pitched, roll: false);
                }

                // Walking: the crewman goes to and fro between two rest spots ahead of the player.
                s.Step("walk level");
                yield return Walk("walk-level", _level, 6f, 0f, true);
                s.Step("walk rolled " + WalkRoll);
                yield return Walk("walk-heel-" + WalkRoll, Quaternion.AngleAxis(-WalkRoll, _keel) * _level, 1.5f, WalkRoll, true);
                s.Step("walk pitched " + WalkPitch);
                yield return Walk("walk-pitch-" + WalkPitch, Quaternion.AngleAxis(-WalkPitch, _beam) * _level, 6f, WalkPitch, false);
            }
            finally
            {
                _boat.SetPositionAndRotation(_startPos, startRot);
                if (_rb) { _rb.position = _startPos; _rb.rotation = startRot; _rb.isKinematic = wasKinematic; }
                Debugger.debugForceKinematicBoat = forceKinematic;
                Physics.SyncTransforms();
            }
        }

        // Holds the hull at a tilt for a moment: the brace eases in, and nothing else may move the hull meanwhile.
        private IEnumerator Settle(Quaternion rotation)
        {
            float until = Time.realtimeSinceStartup + 1.5f;
            while (Time.realtimeSinceStartup < until)
            {
                Hold(rotation);
                yield return null;
            }
        }

        private void CheckStanding(string what, float angle)
        {
            float[] pose = Pose();
            _s.Require(pose != null, "body still aboard, " + what);
            NotePose(what, pose);
            // Bracing re-plants the feet: both ankles stay at their standing height over the deck.
            _s.Near(_ankleLevel, pose[3], AnkleSlack, what + ": left foot still on the deck");
            _s.Near(_ankleLevel, pose[4], AnkleSlack, what + ": right foot still on the deck");
            _s.Near(angle, pose[0], 1.5f, what + ": the deck is tilted " + angle);
            _s.Check(pose[2] > 0.5f * angle, what + ": the body braces (" + pose[2].ToString("0.0") + ")");
            float allowed = pose[0] - pose[2] + _torsoLevel + Slack;
            _s.Check(pose[1] <= allowed, what + ": torso " + pose[1].ToString("0.0") + " off vertical, at most " + allowed.ToString("0.0"));
            _s.Check(pose[1] < pose[0], what + ": torso nearer upright than the deck");
        }

        // Sends the crewman to a rest spot <paramref name="metres"/> ahead of the player with the hull held at a tilt,
        // sampling the brace and the stride every frame of the walk; a level walk sets the stride to compare with.
        private IEnumerator Walk(string name, Quaternion rotation, float metres, float angle, bool roll)
        {
            // The rest spot is placed from the player's view, so set it with the hull level, then tilt straight away.
            for (int i = 0; i < 3; i++) { Hold(_level); yield return null; }
            _s.Require(RestAhead(metres), name + ": new rest spot set");
            Hold(rotation);
            float start = Time.realtimeSinceStartup;
            // Travel is measured on the drawn body's root (the feet), which is what the eye follows.
            Vector3? from = Feet();
            Vector3? last = from;
            float headTravel = 0f;
            Vector3? lastHead = Head();
            float travelled = 0f, minAnkle = float.MaxValue, maxAnkle = float.MinValue, minBrace = float.MaxValue;
            int frames = 0, still = 0;
            bool shot = false;
            while (Time.realtimeSinceStartup - start < 10f)
            {
                Hold(rotation);
                yield return null;
                Vector3? feet = Feet();
                Vector3? head = Head();
                float[] pose = Pose();
                if (feet == null || head == null || pose == null || last == null) break;
                float step = Vector3.Distance(feet.Value, last.Value);
                last = feet;
                if (lastHead != null) headTravel += Vector3.Distance(head.Value, lastHead.Value);
                lastHead = head;
                if (step < 0.002f)
                {
                    // Not moving: either not off yet, or arrived.
                    if (travelled > 0.5f && ++still > 20) break;
                    continue;
                }
                still = 0;
                travelled += step;
                frames++;
                minAnkle = Mathf.Min(minAnkle, Mathf.Min(pose[3], pose[4]));
                maxAnkle = Mathf.Max(maxAnkle, Mathf.Max(pose[3], pose[4]));
                // The brace eases in over the first moments after the hull tilts.
                if (Time.realtimeSinceStartup - start > 0.8f)
                    minBrace = Mathf.Min(minBrace, pose[2]);
                if (!shot && travelled > 1f)
                {
                    shot = true;
                    yield return Shots(name, rotation, roll, bothEnds: roll);
                }
            }

            float straight = from != null && last != null ? Vector3.Distance(from.Value, last.Value) : 0f;
            _s.Note(name, "walked " + travelled.ToString("0.0") + " m (" + straight.ToString("0.0") + " m start to end) in "
                          + (Time.realtimeSinceStartup - start).ToString("0.0") + " s (pose-reported head path " + headTravel.ToString("0.0") + " m) at time scale " + Time.timeScale.ToString("0.##") + ", " + frames + " moving frames; ankles " + minAnkle.ToString("0.000") + "-" + maxAnkle.ToString("0.000")
                          + " m; least brace " + (minBrace < float.MaxValue ? minBrace.ToString("0.0") : "-"));
            _s.Check(travelled > 1.5f, name + ": the crewman walked (" + travelled.ToString("0.0") + " m)");
            if (frames == 0) yield break;
            if (angle == 0f)
            {
                _strideMin = minAnkle;
                _strideMax = maxAnkle;
                yield break;
            }
            // The brace may ease off a little in the first frames of a step, never away.
            _s.Check(minBrace > 0.4f * angle, name + ": braced all the way (least " + minBrace.ToString("0.0") + ")");
            _s.Check(minAnkle >= _strideMin - StrideSlack, name + ": no foot sinks into the deck (" + minAnkle.ToString("0.000") + " vs level " + _strideMin.ToString("0.000") + ")");
            _s.Check(maxAnkle <= _strideMax + StrideSlack, name + ": no foot lifts higher than a level stride (" + maxAnkle.ToString("0.000") + " vs level " + _strideMax.ToString("0.000") + ")");
        }

        // Level camera at chest height: along the keel (both ends) for roll, from the inboard side for pitch.
        private IEnumerator Shots(string name, Quaternion rotation, bool roll, bool bothEnds = true)
        {
            Vector3? head = Head();
            if (head == null) yield break;
            Vector3 chest = head.Value - Vector3.up * 0.5f;
            var views = new List<KeyValuePair<string, Vector3>>();
            if (roll)
            {
                // Furled sails and the like are drawn but have no collider, so there is no telling from here which
                // end has the clear view.
                views.Add(new KeyValuePair<string, Vector3>("aft", -_keel));
                if (bothEnds) views.Add(new KeyValuePair<string, Vector3>("fore", _keel));
            }
            else
            {
                float inboard = Vector3.Dot(_boat.position - chest, _beam) >= 0f ? 1f : -1f;
                views.Add(new KeyValuePair<string, Vector3>("side", _beam * inboard));
            }
            foreach (var view in views)
            {
                Hold(rotation);
                yield return _s.Screenshot(name + "-" + view.Key, new
                {
                    position = chest + view.Value * 3.5f + Vector3.up * 0.6f,
                    lookAt = chest - Vector3.up * 0.3f,
                });
            }
        }

        private void NotePose(string what, float[] pose) =>
            _s.Note("pose " + what, "deck " + pose[0].ToString("0.0") + ", torso " + pose[1].ToString("0.0") + ", brace " + pose[2].ToString("0.0")
                                    + ", ankles " + pose[3].ToString("0.000") + "/" + pose[4].ToString("0.000") + " m");

        private void Hold(Quaternion rotation)
        {
            _boat.SetPositionAndRotation(_startPos, rotation);
            if (_rb) { _rb.position = _startPos; _rb.rotation = rotation; }
        }

        private bool RestAhead(float metres) => (bool)TaskKit.Internal("CrewChats", "RestByPlayer", _crew.Id, metres);
        private Vector3? Feet()
        {
            GameObject body = _s.Body(_crew);
            return body ? body.transform.position : (Vector3?)null;
        }

        private Vector3? Head() => TaskKit.Internal("CrewChats", "Head", _crew.Id) as Vector3?;
        private float[] Pose() => TaskKit.Internal("PlayerModelCrewBodies", "HeelPose", _crew.Id) as float[];
    }
}
