using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// Heel-limited trim, phase 5 (docs/HeelLimitedTrim.md, "Outcome sweep"): does the heel-limited plan sail better
    /// than simply reefing? Per true wind speed and angle, sailing free with the pilot holding the course and the wind
    /// frozen:
    /// <list type="bullet">
    /// <item>full sail at max-forward trims, which also gives the hull's stiffness (predicted moment per degree);</item>
    /// <item>the heel-limited plan for a limit of <see cref="MaxHeel"/>, or <see cref="LimitShare"/> of the full-sail
    /// heel when that is less (the large dhow heels only a few degrees, and the limit must bind to test anything),
    /// applied at once, settled, then measured;</item>
    /// <item>the baseline: the same max-forward plan reefed evenly, brought to the plan's heel (two tries, speed
    /// interpolated to the plan's heel).</item>
    /// </list>
    /// Pass: mean heel within the limit + 15% (at least 1°), speed at least the baseline's − 2%, mean rudder within 15°. The boat goes
    /// back to its starting spot for every case. Writes heel_lab.csv beside the result.
    /// </summary>
    public abstract class HeelLabScenario : Scenario
    {
        protected virtual float[] WindSpeeds => new[] { 10f, 16f, 22f, 28f };
        protected virtual float[] WindAngles => new[] { 45f, 70f, 100f, 140f };
        public const float MaxHeel = 15f;
        /// <summary>A stiff hull's limit: this share of its full-sail heel.</summary>
        public const float LimitShare = 0.6f;
        /// <summary>Full sail heeling less than this is left out (too little heel to learn or limit).</summary>
        public const float MinFullHeel = 3f;

        private const float TimeScale = 2f;
        private const float BuildSettle = 25f, Settle = 30f, FullMeasure = 20f, PlanMeasure = 40f, BaseMeasure = 30f;
        private const float SpeedSlack = 0.02f, RudderLimit = 15f;
        private const string Island = "island 1 A (gold rock)";

        public override float TimeoutSec => 3f * 3600f;

        private readonly StringBuilder csv = new StringBuilder(
            "windSpeed,windAngle,fullHeel,fullSpeed,fullRudder,limit,stiffness,budget,binding,plan,planPredHeel,planHeel,planHeelP95,planSpeed,planRudder,"
            + "planHeadingErr,base0,base0Heel,base0Speed,base1,base1Heel,base1Speed,baseSpeedAtPlanHeel,gain\n");
        private readonly List<string> summary = new List<string>();

        private sealed class Sample
        {
            public double Heel, HeelP95, Speed, Rudder, HeadingErr;
            public int N;
            public override string ToString() => string.Format(CultureInfo.InvariantCulture,
                "heel {0:F1} (p95 {1:F1}), {2:F2} m/s, rudder {3:+0.0;-0.0}", Heel, HeelP95, Speed, Rudder);
        }

        private ScenarioContext s;
        private Rigidbody rb;
        private object autopilot;
        private Vector3 startOffset;
        private float startYaw;

        public override IEnumerator Run(ScenarioContext ctx)
        {
            s = ctx;
            var mgr = s.Mgr;
            bool autoTrim = mgr.FirstOfficerAutoTrimEnabled, standing = mgr.FirstOfficerStandingOrdersEnabled;
            float maxHeel = mgr.FirstOfficerMaxHeelDegrees;
            float prevScale = Time.timeScale;
            try
            {
                s.Step("no crew sail work, clear weather");
                mgr.SetFirstOfficerAutoTrimEnabled(false);
                mgr.SetFirstOfficerStandingOrdersEnabled(false);
                mgr.SetFirstOfficerMaxHeelDegrees(0f);
                yield return s.Cmd("weather", new { preset = "clear" });
                s.Require(GameState.currentBoat != null, "the player is aboard");
                rb = GameState.currentBoat.GetComponentInParent<Rigidbody>();
                s.Require(rb != null, "the boat has a rigidbody");
                GameObject island = GameObject.Find(Island) ?? H.FindAll(Island).FirstOrDefault();
                s.Require(island != null, "Gold Rock found (the cases start from a spot fixed to it)");
                startOffset = rb.position - island.transform.position;
                startYaw = rb.rotation.eulerAngles.y;
                s.Note("vessel", rb.name);
                var sails = mgr.AllSails.Where(x => x.getRealSail() != null && x.getHalyardWinch()?.rope != null).ToList();
                s.Require(sails.Count > 0, "the vessel has sails with halyards");
                s.Note("sails", sails.Select(x => x.getSailName() + " (" + x.getRealSail().category + ")").ToList());

                s.Step("pilot at the helm");
                if (mgr.ActivePilotTask != null) mgr.StopPilot();
                Crewman pilot = null;
                yield return s.ReadyCrew(ShipRole.Pilot, c => pilot = c);
                s.Require(Command("PostPilot", CommandSource.Harness, pilot), "pilot posted");
                autopilot = Services.Get("Autopilot");
                yield return s.WaitUntil(() => Services.Read(autopilot, "steeringWheel") as UnityEngine.Object != null, 60f, "the pilot has the wheel");

                foreach (float speed in WindSpeeds)
                    foreach (float angle in WindAngles)
                        yield return Case(island.transform, speed, angle);

                s.Note("summary", summary);
                File.WriteAllText(System.IO.Path.Combine(s.Dir, "heel_lab.csv"), csv.ToString());
            }
            finally
            {
                Time.timeScale = prevScale;
                GameState.recovering = false;
                mgr.SetFirstOfficerMaxHeelDegrees(maxHeel);
                mgr.SetFirstOfficerAutoTrimEnabled(autoTrim);
                mgr.SetFirstOfficerStandingOrdersEnabled(standing);
            }
        }

        private IEnumerator Case(Transform island, float speed, float angle)
        {
            string name = speed.ToString("0", CultureInfo.InvariantCulture) + " m/s at " + angle.ToString("0", CultureInfo.InvariantCulture) + "°";
            s.Step(name + ": back to the start, full sail");
            yield return Reset(island);
            var all = s.Mgr.AllSails.Where(x => x.getRealSail() != null && x.getHalyardWinch()?.rope != null).ToList();
            foreach (var sail in all) SailwindVirtualCrew.SailPlanDiagnostics.SetHoist(sail, 1f);
            yield return s.Cmd("wind", new { from = rb.rotation.eulerAngles.y + angle, speed });
            yield return Hold();
            yield return GameSeconds(BuildSettle);

            var built = SailwindVirtualCrew.SailPlanDiagnostics.BuildNow();
            if (!s.Check(built.Error == null, name + ": plan built (" + built.Error + ")")) yield break;
            var free = SailwindVirtualCrew.SailPlanDiagnostics.FreePlan(built);
            SailwindVirtualCrew.SailPlanDiagnostics.ApplyPlan(built, free);
            yield return GameSeconds(Settle / 3f);
            var full = new Sample();
            yield return Measure(full, FullMeasure);

            double stiffness = full.Heel >= 1.0 ? Math.Abs(free.Heel) / full.Heel : 0;
            bool binding = full.Heel >= MinFullHeel && stiffness > 0;
            float limit = Mathf.Min(MaxHeel, LimitShare * (float)full.Heel);
            float slack = Mathf.Max(1f, 0.15f * limit);
            double budget = stiffness * limit;
            var plan = binding ? SailwindVirtualCrew.SailPlanDiagnostics.PlanForBudget(built, budget, out _) : free;
            string planText = plan.Describe(built.Problem);
            if (!binding)
            {
                summary.Add(name + ": full sail heels " + full.Heel.ToString("F1", CultureInfo.InvariantCulture) + "°, too little to limit (" + full + ")");
                Row(speed, angle, full, limit, stiffness, budget, false, planText, free.Heel / Math.Max(stiffness, 1e-9), full, null, 1, null, 1, full.Speed);
                yield break;
            }

            s.Step(name + ": heel-limited plan");
            SailwindVirtualCrew.SailPlanDiagnostics.ApplyPlan(built, plan);
            yield return GameSeconds(Settle);
            var limited = new Sample();
            yield return Measure(limited, PlanMeasure);

            s.Step(name + ": baseline, reefed evenly");
            float f0 = Mathf.Clamp((float)(limited.Heel / full.Heel), 0.05f, 1f);
            SailwindVirtualCrew.SailPlanDiagnostics.ApplyPlan(built, free, f0);
            yield return GameSeconds(Settle);
            var b0 = new Sample();
            yield return Measure(b0, BaseMeasure);
            Sample b1 = null;
            float f1 = f0;
            if (Math.Abs(b0.Heel - limited.Heel) > 1.0 && b0.Heel > 0.5)
            {
                f1 = Mathf.Clamp(f0 * (float)(limited.Heel / b0.Heel), 0.05f, 1f);
                SailwindVirtualCrew.SailPlanDiagnostics.ApplyPlan(built, free, f1);
                yield return GameSeconds(Settle);
                b1 = new Sample();
                yield return Measure(b1, BaseMeasure);
            }
            double baseSpeed = SpeedAt(limited.Heel, b0, b1);
            double gain = baseSpeed > 0.05 ? limited.Speed / baseSpeed - 1 : 0;
            Row(speed, angle, full, limit, stiffness, budget, true, planText, Math.Abs(plan.Heel) / stiffness, limited, b0, f0, b1, f1, baseSpeed);
            summary.Add(name + string.Format(CultureInfo.InvariantCulture, ": full {0:F1}°, limit {4:F1}°; plan {1}; baseline {2:F2} m/s at that heel; gain {3:+0.0%;-0.0%}",
                full.Heel, limited, baseSpeed, gain, limit) + "  [" + planText + "]");

            s.Check(limited.Heel <= limit + slack, name + string.Format(CultureInfo.InvariantCulture, ": mean heel {0:F1}° within {1:F1}° + {2:F1}°", limited.Heel, limit, slack));
            s.Check(limited.Speed >= baseSpeed * (1 - SpeedSlack), name + string.Format(CultureInfo.InvariantCulture, ": {0:F2} m/s against the even reef's {1:F2}", limited.Speed, baseSpeed));
            s.Check(Math.Abs(limited.Rudder) <= RudderLimit, name + string.Format(CultureInfo.InvariantCulture, ": mean rudder {0:+0.0;-0.0}° within {1:0}°", limited.Rudder, RudderLimit));
        }

        // The baseline's speed at the plan's heel: between the two tries, or the one try if there was only one.
        private static double SpeedAt(double heel, Sample a, Sample b)
        {
            if (b == null || Math.Abs(b.Heel - a.Heel) < 0.3) return a.Speed;
            double t = (heel - a.Heel) / (b.Heel - a.Heel);
            t = Math.Max(-0.5, Math.Min(1.5, t));
            return a.Speed + t * (b.Speed - a.Speed);
        }

        private void Row(float speed, float angle, Sample full, float limit, double stiffness, double budget, bool binding, string plan, double predHeel,
                         Sample limited, Sample b0, float f0, Sample b1, float f1, double baseSpeed)
        {
            string F(double v) => v.ToString("F2", CultureInfo.InvariantCulture);
            csv.AppendLine(string.Join(",", new[]
            {
                F(speed), F(angle), F(full.Heel), F(full.Speed), F(full.Rudder), F(limit), F(stiffness), F(budget), binding ? "1" : "0",
                "\"" + plan.Replace("\"", "'") + "\"", F(predHeel), F(limited.Heel), F(limited.HeelP95), F(limited.Speed), F(limited.Rudder),
                F(limited.HeadingErr), F(f0), b0 != null ? F(b0.Heel) : "", b0 != null ? F(b0.Speed) : "",
                b1 != null ? F(f1) : "", b1 != null ? F(b1.Heel) : "", b1 != null ? F(b1.Speed) : "", F(baseSpeed),
                F(baseSpeed > 0.05 ? limited.Speed / baseSpeed - 1 : 0),
            }));
        }

        // ------------------------------------------------------------------ the boat

        // Back to the starting spot and heading, stopped; the floating origin re-centred (a long move otherwise leaves
        // the scene jittering), the pilot holding the new heading.
        private IEnumerator Reset(Transform island)
        {
            Time.timeScale = 1f;
            yield return s.Cmd("boat", new { near = Island, offset = startOffset, yaw = startYaw, useY = false });
            GameState.recovering = true;
            var fom = FloatingOriginManager.instance;
            float deadline = Time.realtimeSinceStartup + 30f;
            while (fom && fom.shifterObject && (Mathf.Abs(fom.shifterObject.position.x) > fom.shiftDistance || Mathf.Abs(fom.shifterObject.position.z) > fom.shiftDistance)
                   && Time.realtimeSinceStartup < deadline)
                yield return new WaitForFixedUpdate();
            for (int i = 0; i < 4; i++) yield return new WaitForFixedUpdate();
            GameState.recovering = false;
            if (GameState.currentBoat == null)
                yield return s.Cmd("teleport", new { target = PathOf(rb.transform), offset = new Vector3(0, 2.5f, 0) });
            s.Require(GameState.currentBoat != null, "the player is still aboard after the move");
        }

        // The pilot holds the heading the boat has now.
        private IEnumerator Hold()
        {
            float heading = (float)Services.Call(autopilot, "GetCurrentHeading");
            s.Check(Command("SetHeading", CommandSource.Harness, heading), "heading set");
            s.Check(Command("EngageAutopilot", CommandSource.Harness), "autopilot engaged");
            yield return null;
        }

        private IEnumerator GameSeconds(float seconds)
        {
            Time.timeScale = TimeScale;
            float until = Time.time + seconds;
            yield return s.WaitUntil(() => Time.time >= until, seconds * 4f + 30f, seconds + " s of game time", TimeScale);
        }

        // Every frame: heel (unsigned), speed along the keel, rudder (+ = bearing away, weather helm), heading error.
        private IEnumerator Measure(Sample into, float seconds)
        {
            Time.timeScale = TimeScale;
            float until = Time.time + seconds;
            float realEnd = Time.realtimeSinceStartup + seconds * 4f + 30f;
            var heels = new List<double>();
            float target = (float)Services.Call(autopilot, "GetCurrentHeading");
            object controller = Services.Read(autopilot, "controller");
            if (controller != null && Services.Read(controller, "TargetHeading") is float t) target = t;
            while (Time.time < until && Time.realtimeSinceStartup < realEnd)
            {
                yield return null;
                double heel = Mathf.Asin(Mathf.Clamp01(Mathf.Abs(rb.transform.right.y))) * Mathf.Rad2Deg;
                heels.Add(heel);
                into.Heel += heel;
                into.Speed += Vector3.Dot(rb.velocity, rb.transform.forward);
                into.Rudder += Rudder();
                into.HeadingErr += Mathf.Abs(Mathf.DeltaAngle(target, (float)Services.Call(autopilot, "GetCurrentHeading")));
                into.N++;
            }
            if (into.N == 0) yield break;
            into.Heel /= into.N; into.Speed /= into.N; into.Rudder /= into.N; into.HeadingErr /= into.N;
            heels.Sort();
            into.HeelP95 = heels[Math.Min(heels.Count - 1, (int)Math.Ceiling(0.95 * heels.Count) - 1)];
        }

        private float Rudder()
        {
            var wheel = Services.Read(autopilot, "steeringWheel") as GPButtonSteeringWheel;
            if (wheel == null || Mathf.Abs(wheel.gearRatio) < 1e-4f) return 0f;
            float wind = (float)Services.Call(autopilot, "GetApparentWindAngle");
            return wheel.currentInput / wheel.gearRatio * Mathf.Sign(wind);
        }

        private static bool Command(string method, params object[] args)
        {
            Type commands = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.CrewCommands", true);
            MethodInfo m = commands.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).First(x => x.Name == method && x.GetParameters().Length == args.Length);
            return (bool)m.Invoke(null, args);
        }

        private static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (; t; t = t.parent) parts.Insert(0, t.name);
            return string.Join("/", parts.ToArray());
        }
    }

    [Scenario("trim.heel_lab", "at_sea_crewed", Tags = "trim,sails,trimlab,long", Dirties = true)]
    public sealed class HeelLabDhow : HeelLabScenario
    {
        public override string Description => "Large dhow (Breathing Lateens lateens, jibs): heel-limited plan (15°, or 60% of full-sail heel) against the max-forward plan reefed evenly, sailing at 10-28 m/s and 45-140° true wind.";
    }

    [Scenario("trim.heel_lab_brig", "at_sea_brig", Tags = "trim,sails,trimlab,long", Dirties = true)]
    public sealed class HeelLabBrig : HeelLabScenario
    {
        public override string Description => "Brig (square sails, jibs, spanker): heel-limited plan (15°, or 60% of full-sail heel) against an even reef, 10-28 m/s, 45-140° true wind.";
    }

    [Scenario("trim.heel_lab_junk", "at_sea_junk", Tags = "trim,sails,trimlab,long", Dirties = true)]
    public sealed class HeelLabJunk : HeelLabScenario
    {
        public override string Description => "Junk (junk sails): heel-limited plan (15°, or 60% of full-sail heel) against an even reef, 10-28 m/s, 45-140° true wind.";
    }

    [Scenario("trim.heel_lab_cog", "at_sea_cog", Tags = "trim,sails,trimlab,long", Dirties = true)]
    public sealed class HeelLabCog : HeelLabScenario
    {
        public override string Description => "Cog (square sail, jib): heel-limited plan (15°, or 60% of full-sail heel) against an even reef, 10-28 m/s, 45-140° true wind.";
    }

    [Scenario("trim.heel_lab_dhow_medium", "at_sea_dhow_medium", Tags = "trim,sails,trimlab,long", Dirties = true)]
    public sealed class HeelLabDhowMedium : HeelLabScenario
    {
        public override string Description => "Medium dhow (lateens, jib): heel-limited plan (15°, or 60% of full-sail heel) against an even reef, 10-28 m/s, 45-140° true wind.";
    }
}
