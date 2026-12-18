using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// Phase 1 of kedging (docs/Kedging.md, section 11): does hauling a ship to her own anchor work in this game? The
    /// anchor is put out by hand and the winch driven as a deckhand drives it. No kedging code in the mod is involved.
    /// Each haul writes a CSV beside result.json; the notes hold the figures the doc asks for.
    /// </summary>
    internal sealed class KedgeLab
    {
        public const string Island = "island 1 A (gold rock)";

        /// <summary>The doc's first guesses, being tested here.</summary>
        public const float SetWithin = 15f, StallSeconds = 8f, StallMeters = 0.3f;

        private readonly ScenarioContext s;
        public readonly BoatMooringRopes Ropes;
        public readonly RopeControllerAnchor Rope;
        public readonly Anchor Anchor;
        public readonly Rigidbody Boat, AnchorBody;
        public readonly GPButtonRopeWinch Winch;
        public readonly BoatDamage Damage;
        public readonly GPButtonSteeringWheel Helm;
        public readonly Rudder Blade;
        private readonly Transform ocean;

        public KedgeLab(ScenarioContext s)
        {
            this.s = s;
            var top = TaskKit.ActiveTopBoat();
            s.Require(top, "a ship");
            Ropes = HeaveKit.Ropes();
            s.Require(Ropes, "her mooring ropes");
            Anchor = Ropes.anchor;
            Rope = Ropes.GetAnchorController();
            s.Require(Anchor && Rope && Rope.isActiveAndEnabled, "an anchor fitted");
            Boat = top.GetComponent<Rigidbody>();
            AnchorBody = Anchor.GetComponent<Rigidbody>();
            Winch = top.GetComponentsInChildren<GPButtonRopeWinch>(true).FirstOrDefault(w => w.rope == Rope);
            s.Require(Boat && AnchorBody && Winch, "her anchor winch");
            Damage = top.GetComponentInChildren<BoatDamage>();
            Helm = top.GetComponentInChildren<GPButtonSteeringWheel>(true);
            Blade = top.GetComponentInChildren<Rudder>(true);
            ocean = ((Component)H.Get(RefsDirectory.instance, "oceanRenderer")).transform;
            s.Note("ship", Boat.name + ", " + F(Boat.mass) + " kg");
            s.Note("anchor", "rope " + F(Rope.maxLength) + " m, " + F(AnchorBody.mass) + " kg, pull limit " + F(Anchor.resistancePullLimit)
                + ", holds to " + F(Anchor.unsetResistance) + ", joint on the ship " + F(Vector3.Distance(JointPoint, BowPoint)) + " m from where the rope is measured");
        }

        public static string F(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);

        public float Sea => ocean.position.y;

        /// <summary>Where the game measures the rope and its angle from.</summary>
        public Vector3 BowPoint => Rope.transform.position;

        private Vector3 JointPoint => Boat.transform.TransformPoint(Rope.joint.connectedAnchor);

        public float RopeOut => Rope.currentLength * Rope.maxLength;

        public static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        public float Distance => Flat(BowPoint, Anchor.transform.position);

        // ------------------------------------------------------------------ the ground

        /// <summary>Depth of the ground the anchor would set in, below the sea as it stands; NaN with no ground, or something fixed in the way.</summary>
        public float DepthAt(float x, float z, Transform sinking = null, float sunk = 0f)
        {
            float best = float.NegativeInfinity, inTheWay = float.NegativeInfinity;
            float top = Sea + 100f;
            foreach (var hit in Physics.RaycastAll(new Vector3(x, top, z), Vector3.down, 250f, ~0, QueryTriggerInteraction.Ignore))
            {
                var c = hit.collider;
                if (hit.rigidbody || c.transform.IsChildOf(Boat.transform)) continue;
                float y = hit.point.y + (sinking && c.transform.IsChildOf(sinking) ? sunk : 0f);
                if (c.gameObject.layer == 14 || c.CompareTag("Terrain") || c.CompareTag("OceanBottom")) best = Mathf.Max(best, y);
                else if (InTheWay(c)) inTheWay = Mathf.Max(inTheWay, y);
            }
            if (float.IsNegativeInfinity(best) || inTheWay > best + 0.5f) return float.NaN;
            return Sea - best;
        }

        // Docks, rocks and the like: what stops a ship. Not the invisible sheets that span a whole town (Gold Rock's "COL").
        private static bool InTheWay(Collider c)
        {
            int ship = LayerMask.NameToLayer("BoatCapsule");
            if (ship >= 0 && Physics.GetIgnoreLayerCollision(ship, c.gameObject.layer)) return false;
            return Mathf.Max(c.bounds.size.x, c.bounds.size.z) < 1000f;
        }

        /// <summary>A place to work: the anchor's spot (offset from the island, x and z) and the way from there to the ship.</summary>
        public sealed class Track
        {
            public Vector2 Anchor, ToShip;
            public float Cost = float.MaxValue;
        }

        /// <summary>
        /// Looks round Gold Rock for water where <paramref name="cost"/>, given the depths at metres along the track from
        /// the anchor (and either side of it), is least. Depths are NaN where there is no ground; a cost of infinity is refused.
        /// </summary>
        public Track FindTrack(float reach, Func<Func<float, float, float>, float> cost)
        {
            const float cell = 10f;
            const int half = 100; // 1 km each way
            // The island's root lies off its north-west corner; this is the middle of its survey.
            var middle = new Vector2(580f, -70f);
            var island = IslandRoot();
            // Landmasses sink with distance; read the ground as high as it stands close to.
            float sunk = (float)H.Get(island.GetComponent<IslandHorizon>(), "initialHeight") - island.localPosition.y;
            int n = half * 2 + 1;
            var depth = new float[n, n];
            Vector3 o = island.position;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    depth[i, j] = DepthAt(o.x + middle.x + (i - half) * cell, o.z + middle.y + (j - half) * cell, island, sunk);

            var best = new Track();
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    if (!(depth[i, j] > 3f)) continue;
                    var at = middle + new Vector2((i - half) * cell, (j - half) * cell);
                    for (int h = 0; h < 16; h++)
                    {
                        float a = h * Mathf.PI / 8f;
                        var dir = new Vector2(Mathf.Sin(a), Mathf.Cos(a));
                        var side = new Vector2(dir.y, -dir.x);
                        float c = cost((along, across) =>
                        {
                            var p = at + dir * along + side * across;
                            int u = Mathf.RoundToInt((p.x - middle.x) / cell) + half, v = Mathf.RoundToInt((p.y - middle.y) / cell) + half;
                            return u < 0 || v < 0 || u >= n || v >= n ? float.NaN : depth[u, v];
                        });
                        if (c < best.Cost) best = new Track { Anchor = at, ToShip = dir, Cost = c };
                    }
                }
            s.Require(best.Cost < float.MaxValue, "water near Gold Rock to try it in (" + F(reach) + " m of it)");
            s.Note("place", "anchor at " + best.Anchor + " from Gold Rock, ship " + F(reach) + " m off bearing "
                + F(Mathf.Atan2(best.ToShip.x, best.ToShip.y) * Mathf.Rad2Deg) + ", spread " + F(best.Cost));
            return best;
        }

        public static Transform IslandRoot()
        {
            if (_island) return _island;
            var island = UnityEngine.Object.FindObjectsOfType<IslandHorizon>().FirstOrDefault(i => i.name == Island);
            if (!island) throw new ScenarioFailed("Gold Rock isn't loaded");
            return _island = island.transform;
        }

        private static Transform _island;

        // ------------------------------------------------------------------ ship and anchor

        /// <summary>The anchor back at the bow, without the rope snatching it there.</summary>
        public void Stow()
        {
            if (Anchor.IsSet()) H.Call(Anchor, "ReleaseAnchor");
            PutAnchor(JointPoint);
            Rope.ResetAnchor();
        }

        private void PutAnchor(Vector3 at)
        {
            Anchor.transform.position = at;
            AnchorBody.position = at;
            if (AnchorBody.isKinematic) return;
            AnchorBody.velocity = Vector3.zero;
            AnchorBody.angularVelocity = Vector3.zero;
        }

        /// <summary>
        /// Puts the ship's bow <paramref name="distance"/> from the track's anchor spot, heading for it, and lets her
        /// settle with the world's origin brought to her (the scene jitters otherwise).
        /// </summary>
        public IEnumerator MoveTo(Track t, float distance, float settle = 12f)
        {
            Ropes.UnmoorAllRopes();
            Stow();
            var island = IslandRoot();
            Quaternion rot = Quaternion.LookRotation(new Vector3(-t.ToShip.x, 0f, -t.ToShip.y));
            Vector2 bow = t.Anchor + t.ToShip * distance;
            Vector3 bowLocal = Quaternion.Inverse(Boat.rotation) * (BowPoint - Boat.position);
            Vector3 p = island.position + new Vector3(bow.x, 0f, bow.y) - rot * bowLocal;
            p.y = Boat.position.y;
            Stop();
            Boat.transform.SetPositionAndRotation(p, rot);
            Boat.position = p;
            Boat.rotation = rot;
            PutAnchor(JointPoint);
            if (Helm) Helm.currentInput = 0f;
            Physics.SyncTransforms();
            SafetyMonitor.Moved(Boat);
            SafetyMonitor.Moved(AnchorBody);
            GameState.recovering = true;
            try
            {
                var fom = FloatingOriginManager.instance;
                float deadline = Time.realtimeSinceStartup + 30f;
                while (fom && fom.shifterObject && (Mathf.Abs(fom.shifterObject.position.x) > fom.shiftDistance || Mathf.Abs(fom.shifterObject.position.z) > fom.shiftDistance)
                       && Time.realtimeSinceStartup < deadline)
                    yield return new WaitForFixedUpdate();
                for (int i = 0; i < 4; i++) yield return new WaitForFixedUpdate();
            }
            finally
            {
                GameState.recovering = false;
            }
            if (GameState.currentBoat == null)
                yield return s.Cmd("teleport", new { target = H.Path(Boat.transform), offset = new Vector3(0f, 2.5f, 0f) });
            Stop();
            Vector2 placed = t.Anchor + t.ToShip * distance;
            float off = Flat(BowPoint, island.position + new Vector3(placed.x, 0f, placed.y));
            s.Require(off < 10f, "the ship stays where she was put (" + F(off) + " m off)");
            yield return TaskKit.GameSeconds(s, settle, 60f);
            s.Require(!Boat.isKinematic, "the ship floats free");
        }

        private void Stop()
        {
            if (Boat.isKinematic) return;
            Boat.velocity = Vector3.zero;
            Boat.angularVelocity = Vector3.zero;
        }

        /// <summary>How she floats: her draft and how far her origin stands above the sea's level, once neither changes.</summary>
        public sealed class Floating
        {
            public float Draft, Afloat;
            public bool Steady;
        }

        /// <summary>
        /// Measures how she floats here and now. After a move she can take a good while to find her level, and a figure
        /// taken too early made every shoal run read as aground when she never was (docs/Kedging.md, section 13).
        /// </summary>
        public IEnumerator MeasureFloating(Floating f)
        {
            var hull = Boat.GetComponent<CapsuleCollider>();
            float last = float.NaN;
            for (int window = 0; window < 20 && !f.Steady; window++)
            {
                float draft = 0f, afloat = 0f;
                const int samples = 200;
                for (int i = 0; i < samples; i++)
                {
                    yield return new WaitForFixedUpdate();
                    draft += (Sea - hull.bounds.min.y) / samples;
                    afloat += (Boat.position.y - Sea) / samples;
                }
                f.Steady = Mathf.Abs(afloat - last) < 0.04f;
                last = afloat;
                f.Draft = draft;
                f.Afloat = afloat;
            }
            if (!f.Steady) s.Note("unsteady", "still " + F(last) + " m above the sea's level and changing");
        }

        public static Vector3 SpotOf(Track t) => IslandRoot().position + new Vector3(t.Anchor.x, 0f, t.Anchor.y);

        /// <summary>How far out to take the anchor from here, less a metre for the swell; 0 when it wouldn't be taken.</summary>
        public float PlanDistance(float depth)
        {
            float height = BowPoint.y - Sea + depth;
            float far = KedgeRules.FurthestDistance(Rope.maxLength, height) - 1f;
            return KedgeRules.Check(far, height, Rope.maxLength) == KedgeRefusal.None ? far : 0f;
        }

        public sealed class Drop
        {
            public bool Set;
            public float Depth, Seconds, Drift, Height, Distance;
            public override string ToString() => (Set ? "set in " + F(Seconds) + " s" : "NOT SET after " + F(Seconds) + " s") + ", " + F(Depth) + " m of water, "
                + F(Drift) + " m from where it was let go, " + F(Distance) + " m off and " + F(Height) + " m below the bow";
        }

        /// <summary>Lets the anchor go at the surface over a spot, with the rope the doc gives it, and waits for it to set.</summary>
        public IEnumerator LetGo(Vector3 spot, Drop d)
        {
            d.Depth = DepthAt(spot.x, spot.z);
            s.Require(d.Depth > 0f, "ground under the spot (" + d.Depth + ")");
            float distance = Flat(BowPoint, spot), height = BowPoint.y - Sea + d.Depth;
            Rope.currentLength = KedgeRules.RopeToLetGo(distance, height, Rope.maxLength) / Rope.maxLength;
            // The rope's reach is set from its length once a frame: let it grow before the anchor is out there.
            yield return null;
            yield return null;
            Vector3 from = new Vector3(spot.x, Sea, spot.z);
            PutAnchor(from);
            Vector3 fromIsland = from - IslandRoot().position;
            float start = Time.time;
            while (!Anchor.IsSet() && Time.time - start < 30f) yield return new WaitForFixedUpdate();
            d.Set = Anchor.IsSet();
            d.Seconds = Time.time - start;
            d.Drift = Flat(Anchor.transform.position - IslandRoot().position, fromIsland);
            d.Height = BowPoint.y - Anchor.transform.position.y;
            d.Distance = Distance;
        }

        // ------------------------------------------------------------------ the haul

        /// <summary>How hard the sea alone moves her, lying to a slack rope: what a haul's peaks are to be read against.</summary>
        public IEnumerator Idle(string name, float seconds = 30f)
        {
            var speeds = new Queue<KeyValuePair<float, Vector3>>();
            float start = Time.time, peak = 0f, load = 0f, heel = 0f;
            while (Time.time - start < seconds)
            {
                yield return new WaitForFixedUpdate();
                peak = Mathf.Max(peak, Jolt(speeds, Time.time - start));
                load = Mathf.Max(load, Rope.joint.currentForce.magnitude);
                heel = Mathf.Max(heel, Vector3.Angle(Boat.transform.up, Vector3.up));
            }
            s.Note(name + "Idle", "before the haul, over " + F(seconds) + " s: peak acceleration " + F(peak) + " m/s2, heel " + F(heel) + " deg, load " + F(load)
                + "; now " + F(Distance) + " m off, rudder " + F(Blade ? Blade.currentAngle : 0f) + " deg");
        }

        // Change of her level velocity over the last quarter second, per second.
        private float Jolt(Queue<KeyValuePair<float, Vector3>> speeds, float t)
        {
            const float window = 0.25f;
            Vector3 v = Boat.velocity;
            v.y = 0f;
            speeds.Enqueue(new KeyValuePair<float, Vector3>(t, v));
            while (speeds.Count > 2 && t - speeds.Peek().Key > window) speeds.Dequeue();
            var old = speeds.Peek();
            return t - old.Key >= window * 0.5f ? (v - old.Value).magnitude / (t - old.Key) : 0f;
        }

        public sealed class Haul
        {
            public string End;
            public float Seconds, Gained, StartDistance, EndDistance, EndAngle, EndRope, Height;
            public float PeakForce, PeakSpeed, PeakAcceleration, PeakHeel, YawTurned, DamageAdded;
            /// <summary>While the rope was not coming in, over the last of a stall.</summary>
            public float StallForceMin = float.MaxValue, StallForceMax, StallForceMean, StallPulling, ZeroReadings;
            public float FirstStallAt = -1f;
            /// <summary>When the hardest jolt came, the rope's pull per kg within the half second before, the hardest with the rope slack, and steps over 1 m/s2.</summary>
            public float PeakAt, PullAtPeak, PeakSlack;
            public int Jolts;

            public float Assured => KedgeRules.AssuredHaul(StartDistance, Height);

            public override string ToString() =>
                End + " after " + F(Seconds) + " s: gained " + F(Gained) + " m of " + F(Assured) + " assured (" + F(StartDistance) + " -> " + F(EndDistance)
                + " m, sure to hold to " + F(KedgeRules.HoldDistance(Height)) + "), rope " + F(EndAngle) + " deg from vertical, " + F(EndRope) + " m out; peaks: load "
                + F(PeakForce) + ", speed " + F(PeakSpeed) + " m/s, acceleration " + F(PeakAcceleration) + " m/s2 (at " + F(PeakAt) + " s, when the rope pulled " + F(PullAtPeak) + " at most; " + F(PeakSlack)
                + " with it slack; " + Jolts + " steps over 1), heel " + F(PeakHeel) + " deg; turned "
                + F(YawTurned) + " deg, damage +" + DamageAdded.ToString("0.0000", CultureInfo.InvariantCulture)
                + "; load read as zero " + F(ZeroReadings * 100f) + "% of steps"
                + (FirstStallAt < 0f ? "; never stalled" : "; first stalled at " + F(FirstStallAt) + " s")
                + (StallForceMax > 0f ? ", stalled load " + F(StallForceMin) + " / " + F(StallForceMean) + " / " + F(StallForceMax) + ", winch free to pull "
                    + F(StallPulling * 100f) + "% of steps" : "");
        }

        /// <summary>
        /// Winds the rope in, as a deckhand of ordinary strength would, until the anchor lets go, the rope is home,
        /// she has stopped coming for <paramref name="stallSeconds"/>, or <paramref name="limit"/> seconds of game time.
        /// </summary>
        public IEnumerator HaulIn(string name, Haul h, float stallSeconds = 45f, float limit = 300f, Func<string> extra = null, bool helmAmidships = false)
        {
            const float lastOfStall = 20f;
            var instructions = s.Mgr.crewWinchInstructions;
            var target = new WinchTarget(Winch, 0f);
            var csv = new StringBuilder("t,rope_m,distance_m,height_m,angle_deg,load,resistance,can_pull,set,speed,accel,heel_deg,yaw_deg,ship_x,ship_z,rudder_deg,under_m" + (extra != null ? ",extra" : "") + "\n");
            float start = Time.time, next = 0f, damage = Damage ? Damage.hullDamage : 0f, yaw = Boat.rotation.eulerAngles.y;
            h.StartDistance = h.EndDistance = Distance;
            h.Height = BowPoint.y - Anchor.transform.position.y;
            int steps = 0, zeros = 0;
            bool hadSet = Anchor.IsSet();
            float stalledRope = RopeOut, stalledSince = 0f;
            var loads = new Queue<KeyValuePair<float, Vector2>>(); // time, (load, winch free to pull)
            var speeds = new Queue<KeyValuePair<float, Vector3>>();
            var recent = new Queue<KeyValuePair<float, float>>(); // time, load
            float accel = 0f;
            try
            {
                while (h.End == null)
                {
                    instructions[Winch] = target;
                    yield return new WaitForFixedUpdate();
                    float t = Time.time - start;
                    float load = Rope.joint.currentForce.magnitude;
                    bool set = Anchor.IsSet();
                    Vector3 v = Boat.velocity;
                    v.y = 0f;
                    accel = Jolt(speeds, t);
                    if (helmAmidships) HoldHelm(true);
                    recent.Enqueue(new KeyValuePair<float, float>(t, load));
                    while (t - recent.Peek().Key > 0.5f) recent.Dequeue();
                    float pull = recent.Max(x => x.Value) / Boat.mass;
                    if (accel > 1f) h.Jolts++;
                    if (accel > h.PeakAcceleration) { h.PeakAt = t; h.PullAtPeak = pull; }
                    if (pull < 0.05f) h.PeakSlack = Mathf.Max(h.PeakSlack, accel);
                    float heel = Vector3.Angle(Boat.transform.up, Vector3.up);

                    h.Seconds = t;
                    h.PeakSpeed = Mathf.Max(h.PeakSpeed, v.magnitude);
                    h.PeakAcceleration = Mathf.Max(h.PeakAcceleration, accel);
                    h.PeakHeel = Mathf.Max(h.PeakHeel, heel);
                    if (set)
                    {
                        steps++;
                        if (Rope.currentResistance == 0f) zeros++;
                        h.PeakForce = Mathf.Max(h.PeakForce, load);
                        // Where she is while the anchor still holds; what it was as it let go is the last of these.
                        h.EndDistance = Distance;
                        h.EndAngle = KedgeRules.RopeAngle(h.EndDistance, BowPoint.y - Anchor.transform.position.y);
                        h.EndRope = RopeOut;
                        loads.Enqueue(new KeyValuePair<float, Vector2>(t, new Vector2(load, Rope.canPull ? 1f : 0f)));
                        while (loads.Count > 0 && t - loads.Peek().Key > lastOfStall) loads.Dequeue();
                    }
                    if (t >= next)
                    {
                        next += 0.5f;
                        csv.AppendLine(string.Join(",", new[]
                        {
                            F(t), F(RopeOut), F(Distance), F(BowPoint.y - Anchor.transform.position.y),
                            F(KedgeRules.RopeAngle(Distance, BowPoint.y - Anchor.transform.position.y)), F(load), F(Rope.currentResistance),
                            Rope.canPull ? "1" : "0", set ? "1" : "0", F(v.magnitude), F(accel), F(heel), F(Boat.rotation.eulerAngles.y),
                            F(Boat.position.x - IslandRoot().position.x), F(Boat.position.z - IslandRoot().position.z),
                            F(Blade ? Blade.currentAngle : 0f), F(DepthAt(Boat.position.x, Boat.position.z)),
                        }) + (extra != null ? "," + extra() : ""));
                    }

                    if (stalledRope - RopeOut >= StallMeters) { stalledRope = RopeOut; stalledSince = t; }
                    if (h.FirstStallAt < 0f && set && t - stalledSince >= StallSeconds) h.FirstStallAt = t;

                    if (hadSet && !set) h.End = "the anchor let go";
                    else if (!hadSet && RopeOut < 1f) h.End = "the rope is home, the anchor never having held";
                    else if (t - stalledSince >= stallSeconds) h.End = "stalled";
                    else if (t >= limit) h.End = "out of time";
                    hadSet |= set;
                }
            }
            finally
            {
                if (helmAmidships) HoldHelm(false);
                if (instructions.TryGetValue(Winch, out var held) && held == target) instructions.Remove(Winch);
                File.WriteAllText(System.IO.Path.Combine(s.Dir, "haul-" + name + ".csv"), csv.ToString());
            }
            h.Gained = h.StartDistance - h.EndDistance;
            h.YawTurned = Mathf.DeltaAngle(yaw, Boat.rotation.eulerAngles.y);
            h.DamageAdded = Damage ? Damage.hullDamage - damage : 0f;
            h.ZeroReadings = steps > 0 ? zeros / (float)steps : 0f;
            if (h.End == "stalled" && loads.Count > 0)
            {
                h.StallForceMin = loads.Min(x => x.Value.x);
                h.StallForceMax = loads.Max(x => x.Value.x);
                h.StallForceMean = loads.Average(x => x.Value.x);
                h.StallPulling = loads.Average(x => x.Value.y);
            }
            s.Note(name, h.ToString());
            s.Check(!PilotSteers, name + ": the autopilot stayed off");
        }

        /// <summary>The doc's reasons to stop and think again: she gains too little, or is thrown about.</summary>
        public void Judge(string name, Haul h)
        {
            s.Check(h.Gained >= h.Assured * 0.5f, name + ": gained at least half the assured haul (" + F(h.Gained) + " of " + F(h.Assured) + " m)");
            s.Check(h.PeakAcceleration < 1f && h.PeakHeel < 15f, name + ": not thrown about (" + F(h.PeakAcceleration) + " m/s2, " + F(h.PeakHeel) + " deg)");
            s.Check(h.DamageAdded < 0.001f, name + ": unhurt");
        }

        // Left alone the rudder swings hard over, and the wheel follows it: only a locked wheel holds it.
        private void HoldHelm(bool hold)
        {
            if (!Helm) return;
            if (hold) Helm.currentInput = 0f;
            H.Set(Helm, "locked", hold);
        }

        private static bool PilotSteers => (bool)Services.Read(Services.Get("Autopilot"), "autopilotEngaged");

        /// <summary>No wind, no orders to the crew that would touch the ship, and nobody steering: the fixtures load with the pilot holding a course.</summary>
        public IEnumerator Quiet()
        {
            yield return null;
            s.Note("autopilot", PilotSteers ? "was steering; disengaged" : "already off");
            Services.Call(Services.Get("Autopilot"), "Disengage");
            yield return s.WaitUntil(() => !PilotSteers, 5f, "the autopilot off");
            if (Helm) Helm.currentInput = 0f;
            s.Mgr.SetFirstOfficerAutoTrimEnabled(false);
            s.Mgr.SetFirstOfficerStandingOrdersEnabled(false);
            yield return s.Cmd("weather", new { preset = "clear" });
            yield return s.Cmd("wind", new { from = 0f, speed = 0f });
        }

        /// <summary>
        /// No waves at all, till the game is loaded anew: in the swell left over from the wind she heaves by a metre, more
        /// the further from land, and whether she is aground can't be told.
        /// </summary>
        public IEnumerator FlattenSea()
        {
            object updater = H.Get("OceanUpdaterCrest.instance");
            s.Require(updater != null, "the sea's wave updater");
            H.Set(updater, "inertiaWindScale", 0f);
            H.Set(updater, "windWindScale", 0f);
            H.Set(H.Get(updater, "windWaves"), "_weight", 0f);
            yield return TaskKit.GameSeconds(s, 5f, 20f);
        }

        /// <summary>Clear, level water for a haul: as near <paramref name="depth"/> as it comes, from past the anchor to past the ship's stern.</summary>
        public Track OpenWater(float depth, float distance) => FindTrack(distance, at =>
        {
            float worst = 0f;
            for (float along = -20f; along <= distance + 35f; along += 10f)
                for (float across = -10f; across <= 10f; across += 10f)
                {
                    float d = at(along, across);
                    if (!(d > 4.5f)) return float.PositiveInfinity;
                    worst = Mathf.Max(worst, Mathf.Abs(d - depth));
                }
            return worst;
        });
    }

    /// <summary>Measurement 1: the haul in open water, and what a wind ahead does to it.</summary>
    public abstract class KedgeHaulProbe : Scenario
    {
        public override string Description => "Kedging phase 1: the anchor let go as far out as its rope reaches in about 7 m of water, and the ship hauled to it by its winch, in a calm and into 8 m/s. Records how far she comes, the angle the anchor lets go at, the load, and how hard she is pulled.";
        public override float TimeoutSec => 1200f;

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Step("ship and water");
            var lab = new KedgeLab(s);
            yield return lab.Quiet();
            float distance = lab.PlanDistance(7f);
            s.Require(distance > 0f, "a haul worth having in 7 m of water");
            var track = lab.OpenWater(7f, distance);

            foreach (string name in new[] { "calm", "amidships", "headwind" })
            {
                float wind = name == "headwind" ? 8f : 0f;
                s.Step(name + ": into place");
                yield return lab.MoveTo(track, distance);
                var drop = new KedgeLab.Drop();
                yield return lab.LetGo(KedgeLab.SpotOf(track), drop);
                s.Note(name + "Drop", drop.ToString());
                s.Require(drop.Set, name + ": the anchor set");
                s.Check(drop.Seconds <= KedgeLab.SetWithin, name + ": it set within " + KedgeLab.SetWithin + " s (" + drop.Seconds + ")");
                yield return s.Screenshot(name + "-start", new { target = TaskKit.BoatTarget(), distance = 60, elevation = 35, azimuth = 120 });

                yield return lab.Idle(name);

                s.Step(name + ": haul");
                yield return s.Cmd("wind", new { from = lab.Boat.rotation.eulerAngles.y, speed = wind });
                var haul = new KedgeLab.Haul();
                yield return lab.HaulIn(name, haul, helmAmidships: name == "amidships");
                lab.Judge(name, haul);
                yield return s.Screenshot(name + "-end", new { target = TaskKit.BoatTarget(), distance = 60, elevation = 35, azimuth = 120 });
                yield return s.Cmd("wind", new { from = 0f, speed = 0f });
            }
            lab.Stow();
        }
    }

    [Scenario("kedge.probe_haul", "at_sea_crewed", Tags = "kedge,kedgelab,long", Dirties = true)]
    public sealed class KedgeHaulDhowProbe : KedgeHaulProbe { }

    [Scenario("kedge.probe_haul_junk", "at_sea_junk", Tags = "kedge,kedgelab,long", Dirties = true)]
    public sealed class KedgeHaulJunkProbe : KedgeHaulProbe { }

    [Scenario("kedge.probe_aground", "at_sea_crewed", Tags = "kedge,kedgelab,long", Dirties = true)]
    public sealed class KedgeAgroundProbe : Scenario
    {
        public override string Description => "Kedging phase 1: the large dhow left on a shoal by a falling sea, a little, more and a lot, with her anchor out in deeper water ahead. Records whether the winch brings her off and, when it can't, what the stall looks like in the load and the rope.";
        public override float TimeoutSec => 1500f;

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Step("ship and shoal");
            var lab = new KedgeLab(s);
            yield return lab.Quiet();
            yield return lab.FlattenSea();
            var hull = lab.Boat.GetComponent<CapsuleCollider>();
            s.Require(hull, "the capsule she grounds on");
            // Measured off Gold Rock, in deep enough water: out where the fixture loads, she read 1.5 m lower than here.
            float offing = lab.PlanDistance(8f);
            s.Require(offing > 0f, "a haul worth having");
            yield return lab.MoveTo(lab.OpenWater(8f, offing), offing);
            float clear = lab.DepthAt(lab.Boat.position.x, lab.Boat.position.z);
            var floating = new KedgeLab.Floating();
            yield return lab.MeasureFloating(floating);
            s.Require(floating.Steady, "she found her level");
            float draft = floating.Draft, afloat = floating.Afloat;
            s.Note("draft", KedgeLab.F(draft) + " m, in " + KedgeLab.F(clear) + " m of water; she floats " + KedgeLab.F(afloat) + " m above the sea's level");
            s.Require(clear > draft + 1f, "she was afloat when measured");

            float length = hull.bounds.size.x > hull.bounds.size.z ? hull.bounds.size.x : hull.bounds.size.z;
            float distance = offing;
            // Shoal under the hull, never shoaler on the way out, and water to float in by the anchor.
            var track = lab.FindTrack(distance, at =>
            {
                float anchor = at(0f, 0f), least = float.MaxValue, most = 0f;
                if (!(anchor > draft + 2f && anchor < 12f)) return float.PositiveInfinity;
                for (float along = distance; along <= distance + length + 5f; along += 10f)
                    for (float across = -10f; across <= 10f; across += 10f)
                    {
                        float d = at(along, across);
                        if (float.IsNaN(d)) return float.PositiveInfinity;
                        least = Mathf.Min(least, d);
                        most = Mathf.Max(most, d);
                    }
                if (!(least > draft + 1f && least < draft + 3.5f)) return float.PositiveInfinity;
                for (float along = 0f; along < distance; along += 10f)
                    if (!(at(along, 0f) >= least - 0.3f)) return float.PositiveInfinity;
                return most - least + (least - draft);
            });

            foreach (float bite in new[] { 0.2f, 0.5f, 1f })
            {
                string name = "aground-" + bite.ToString("0.0", CultureInfo.InvariantCulture);
                s.Step(name + ": afloat over the shoal");
                yield return lab.MoveTo(track, distance);
                float under = float.MaxValue;
                for (float z = -length / 2f; z <= length / 2f; z += 1f)
                    for (float x = -1f; x <= 1f; x += 1f)
                    {
                        Vector3 p = hull.bounds.center + lab.Boat.transform.forward * z + lab.Boat.transform.right * x;
                        float d = lab.DepthAt(p.x, p.z);
                        if (!float.IsNaN(d)) under = Mathf.Min(under, d);
                    }
                s.Require(under < float.MaxValue, "ground under the hull");
                // Here, not where she was first measured: what counts is how far she is lifted out of this water.
                floating = new KedgeLab.Floating();
                yield return lab.MeasureFloating(floating);
                s.Require(floating.Steady, name + ": she found her level");
                draft = floating.Draft;
                afloat = floating.Afloat;
                s.Note(name + "Floating", "draws " + KedgeLab.F(draft) + " m, floats " + KedgeLab.F(afloat) + " m above the sea's level, " + KedgeLab.F(under) + " m under her");
                s.Require(under > draft, name + ": afloat before the sea falls");
                var drop = new KedgeLab.Drop();
                yield return lab.LetGo(KedgeLab.SpotOf(track), drop);
                s.Note(name + "Drop", drop.ToString());

                s.Step(name + ": the sea falls");
                float fall = under - draft + bite;
                yield return HeaveKit.ShiftSea(-fall, 15f);
                yield return TaskKit.GameSeconds(s, 10f, 30f);
                float lift = lab.Boat.position.y - lab.Sea - afloat;
                s.Note(name + "Ground", KedgeLab.F(under) + " m under her, sea down " + KedgeLab.F(fall) + " m; she stands " + KedgeLab.F(lift)
                    + " m higher in the water than afloat, heel " + KedgeLab.F(Vector3.Angle(lab.Boat.transform.up, Vector3.up)) + " deg, anchor " + (lab.Anchor.IsSet() ? "holding" : "NOT holding"));
                s.Check(lift > bite * 0.3f, name + ": she is aground");
                if (s.Check(lab.Anchor.IsSet(), name + ": the anchor holds"))
                {
                    s.Step(name + ": haul");
                    var haul = new KedgeLab.Haul();
                    yield return lab.HaulIn(name, haul, extra: () => KedgeLab.F(lab.Boat.position.y - lab.Sea - afloat));
                    float after = lab.Boat.position.y - lab.Sea - afloat;
                    s.Note(name + "Result", (haul.Gained >= 5f && after < 0.15f ? "came off" : haul.Gained >= 1f ? "moved, but still aground" : "didn't move") + ", standing "
                        + KedgeLab.F(after) + " m higher than afloat");
                    s.Check(haul.PeakAcceleration < 1f && haul.PeakHeel < 20f, name + ": not thrown about");
                }
                yield return s.Screenshot(name, new { target = TaskKit.BoatTarget(), distance = 50, elevation = 20, azimuth = 100 });
                yield return HeaveKit.ShiftSea(fall, 10f);
            }
            lab.Stow();
        }
    }

    /// <summary>Leaves her lying to a set anchor, for docs/kedging/saveload.mjs to save and load.</summary>
    [Scenario("kedge.lay_out", "at_sea_crewed", Tags = "kedge,kedgelab,long", Dirties = true)]
    public sealed class KedgeLayOutProbe : Scenario
    {
        public override string Description => "Puts the anchor out to the rope's reach in 7 m of water and leaves it set, so that a real save and load can be tried on it.";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var lab = new KedgeLab(s);
            yield return lab.Quiet();
            float distance = lab.PlanDistance(7f);
            var track = lab.OpenWater(7f, distance);
            yield return lab.MoveTo(track, distance);
            var drop = new KedgeLab.Drop();
            yield return lab.LetGo(KedgeLab.SpotOf(track), drop);
            s.Note("drop", drop.ToString());
            s.Require(drop.Set, "the anchor set");
        }
    }

    /// <summary>Measurement 3: the stern line kept, the bow hauled out from the dock.</summary>
    public abstract class KedgeTurnProbe : Scenario
    {
        protected abstract bool Tended { get; }

        public override string Description => "Kedging phase 1: the large dhow alongside at Gold Rock with every line but the sternmost cast off, and her bow hauled off the dock by the anchor, the last line " + (Tended ? "tended as after Heave In" : "left as it is") + ". Records how far she turns, what the line does, and how the haul ends.";
        public override float TimeoutSec => 600f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var lab = new KedgeLab(s);
            yield return lab.Quiet();
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 2);
            foreach (var stale in s.Mgr.MooringTasks.ToList()) s.Mgr.Tasks.Cancel(stale, "scenario setup");
            var moored = lab.Ropes.ropes.Where(r => r && r.IsMoored()).ToList();
            s.Require(moored.Count >= 2, "two lines made fast");
            yield return TaskKit.WaitQuiet(() => !lab.Boat.isKinematic, 20f, 3f);
            s.Require(!lab.Boat.isKinematic, "the dhow floats free");
            var survey = TaskKit.Internal("HeaveInSurvey", "Survey");
            s.Require(survey != null, "the dock surveyed");
            Vector3 away = -(Vector3)H.Get(survey, "TowardDockWorld");

            s.Step("all but the stern line cast off");
            var line = moored.OrderBy(r => lab.Boat.transform.InverseTransformPoint(HeaveKit.Fairlead(r)).z).First();
            foreach (var r in moored.Where(r => r != line))
            {
                r.Unmoor();
                r.ResetRopePos(); // left at its bollard, the game makes it fast again at once
            }
            TaskKit.Internal("MooringLineTender", "Clear");
            if (Tended) TaskKit.Internal("MooringLineTender", "Tend", line);
            s.Check(HeaveKit.TendedCount() == (Tended ? 1 : 0), "the last line is " + (Tended ? "" : "not ") + "tended");
            float lineStart = HeaveKit.Length(line);
            s.Note("lineBefore", HeaveKit.Describe(lab.Ropes));

            s.Step("a spot for the anchor");
            Vector3? spot = null;
            foreach (float off in new[] { 0f, 15f, -15f, 30f, -30f, 45f, -45f, 60f, -60f })
            {
                Vector3 dir = Quaternion.Euler(0f, off, 0f) * away;
                for (float d = KedgeRules.LongestRun(lab.Rope.maxLength); d >= KedgeRules.LeastDistance && !spot.HasValue; d -= 2f)
                {
                    Vector3 p = lab.BowPoint + dir * d;
                    float depth = lab.DepthAt(p.x, p.z);
                    if (!(depth > 2f) || KedgeRules.Check(d, lab.BowPoint.y - lab.Sea + depth, lab.Rope.maxLength) != KedgeRefusal.None) continue;
                    bool clear = true;
                    for (float along = 5f; along < d && clear; along += 2f)
                        clear = lab.DepthAt(lab.BowPoint.x + dir.x * along, lab.BowPoint.z + dir.z * along) > 2f;
                    if (!clear) continue;
                    spot = p;
                    s.Note("spot", KedgeLab.F(d) + " m off the bow, " + off + " deg from square to the dock, " + KedgeLab.F(depth) + " m deep");
                }
                if (spot.HasValue) break;
            }
            s.Require(spot.HasValue, "a clear spot off the dock");
            var drop = new KedgeLab.Drop();
            yield return lab.LetGo(spot.Value, drop);
            s.Note("drop", drop.ToString());
            s.Require(drop.Set, "the anchor set");
            s.Require(lab.Ropes.ropes.Count(r => r && r.IsMoored()) == 1 && line.IsMoored(), "only the stern line made fast");
            yield return s.Screenshot("before", new { target = TaskKit.BoatTarget(), distance = 60, elevation = 60, azimuth = 150 });

            s.Step("haul");
            var haul = new KedgeLab.Haul();
            yield return lab.HaulIn("turn", haul, extra: () => KedgeLab.F(HeaveKit.Length(line)) + "," + KedgeLab.F(HeaveKit.Run(line)));
            s.Note("lineAfter", HeaveKit.Describe(lab.Ropes));
            yield return s.Screenshot("after", new { target = TaskKit.BoatTarget(), distance = 60, elevation = 60, azimuth = 150 });
            s.Check(line.IsMoored(), "the line still made fast");
            s.Check(Mathf.Abs(haul.YawTurned) > 20f, "she turned (" + KedgeLab.F(haul.YawTurned) + " deg)");
            s.Check(Mathf.Abs(HeaveKit.Length(line) - lineStart) < 0.5f, "the line kept its length (" + KedgeLab.F(lineStart) + " -> " + KedgeLab.F(HeaveKit.Length(line)) + " m)");
            if (Tended) s.Check(HeaveKit.TendedCount() == 1, "the line is still tended");
            s.Check(haul.PeakAcceleration < 1f && haul.PeakHeel < 15f, "not thrown about");
            s.Check(haul.DamageAdded < 0.001f, "unhurt");
            lab.Stow();
        }
    }

    [Scenario("kedge.probe_turn", "goldrock_dhow_moored", Tags = "kedge,kedgelab,mooring,long", Dirties = true)]
    public sealed class KedgeTurnUntendedProbe : KedgeTurnProbe { protected override bool Tended => false; }

    [Scenario("kedge.probe_turn_tended", "goldrock_dhow_moored", Tags = "kedge,kedgelab,mooring,long", Dirties = true)]
    public sealed class KedgeTurnTendedProbe : KedgeTurnProbe { protected override bool Tended => true; }

    [Scenario("kedge.probe_drop", "at_sea_crewed", Tags = "kedge,kedgelab,long", Dirties = true)]
    public sealed class KedgeDropProbe : Scenario
    {
        public override string Description => "Kedging phase 1: the anchor let go at the surface in 5, 10 and 15 m of water, three times each, for whether it sets, how long it takes and how far it strays; then put back through the game's own loading from where it lay set, and from half way out with nothing under it.";
        public override float TimeoutSec => 900f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var lab = new KedgeLab(s);
            yield return lab.Quiet();
            foreach (float depth in new[] { 5f, 10f, 15f })
            {
                s.Step(depth + " m of water");
                float distance = lab.PlanDistance(depth);
                if (!s.Check(distance > 0f, "a haul worth having in " + depth + " m")) continue;
                var track = lab.OpenWater(depth, distance);
                yield return lab.MoveTo(track, distance);
                for (int i = 1; i <= 3; i++)
                {
                    lab.Stow();
                    yield return TaskKit.GameSeconds(s, 3f, 20f);
                    Vector3 spot = KedgeLab.SpotOf(track);
                    // She drifts a little between tries; stay within the rope.
                    Vector3 back = lab.BowPoint - spot;
                    back.y = 0f;
                    if (back.magnitude > distance) spot += back.normalized * (back.magnitude - distance);
                    var drop = new KedgeLab.Drop();
                    yield return lab.LetGo(spot, drop);
                    string name = "drop " + depth + " m, " + i;
                    s.Note(name, drop.ToString());
                    s.Check(drop.Set && drop.Seconds <= KedgeLab.SetWithin, name + " set within " + KedgeLab.SetWithin + " s");
                    s.Check(drop.Drift <= 3f, name + " lies where it was let go (" + KedgeLab.F(drop.Drift) + " m)");
                }
            }

            s.Step("loaded with the anchor set");
            s.Require(lab.Anchor.IsSet(), "the last drop holds");
            var saveable = lab.Anchor.GetComponent<SaveableObject>();
            s.Require(saveable, "the anchor saved as an object of its own");
            yield return Reload(s, lab, saveable, "set");
            s.Check(lab.Anchor.IsSet(), "a set anchor is set again after loading");

            s.Step("loaded with the anchor half way out");
            // As if carried by a swimmer: over deep enough water, at the surface, the rope paid out, not set.
            H.Call(lab.Anchor, "ReleaseAnchor");
            Vector3 half = (lab.BowPoint + lab.Anchor.transform.position) / 2f;
            half.y = lab.Sea;
            lab.AnchorBody.position = half;
            lab.Anchor.transform.position = half;
            yield return Reload(s, lab, saveable, "halfway");
            float until = Time.time + 20f;
            while (!lab.Anchor.IsSet() && Time.time < until) yield return new WaitForFixedUpdate();
            s.Note("halfwayAfter", (lab.Anchor.IsSet() ? "set" : "not set") + ", " + KedgeLab.F(lab.Distance) + " m off, rope " + KedgeLab.F(lab.RopeOut) + " m");
            lab.Stow();
        }

        // The anchor's part of a save and load: its state taken as SaveLoadManager takes it, the anchor put home, then given
        // back to SaveableObject.Load. A whole load through the start menu is still to be tried by hand.
        private static IEnumerator Reload(ScenarioContext s, KedgeLab lab, SaveableObject saveable, string name)
        {
            Vector3 at = lab.Anchor.transform.position - KedgeLab.IslandRoot().position;
            float rope = lab.RopeOut;
            var data = new SaveObjectData(saveable.transform.position - FloatingOriginManager.instance.outCurrentOffset, saveable.transform.rotation, default(Quaternion),
                saveable.sceneIndex, lab.Anchor.IsSet(), lab.Anchor.GetRopeLength(), 0f, 0f, null, null, null);
            lab.Stow();
            yield return new WaitForFixedUpdate();
            yield return null;
            H.Set(saveable, "loaded", false);
            saveable.Load(data);
            yield return null;
            yield return null;
            float off = Vector3.Distance(lab.Anchor.transform.position - KedgeLab.IslandRoot().position, at);
            s.Note(name + "Load", "back within " + KedgeLab.F(off) + " m, rope " + KedgeLab.F(rope) + " -> " + KedgeLab.F(lab.RopeOut) + " m, " + (lab.Anchor.IsSet() ? "set" : "not set"));
            s.Check(off < 2f && Mathf.Abs(lab.RopeOut - rope) < 0.5f, name + ": loaded where it lay, with the same rope out");
        }
    }
}
