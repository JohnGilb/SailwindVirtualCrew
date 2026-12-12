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
    /// Heel-limited trim, phase 3 (docs/HeelLimitedTrim.md): does the sail planner's model of a vessel match what the game
    /// does? With the hull held still (kinematic, so the apparent wind is the true wind) and the wind frozen at three
    /// angles, every sail is hoisted and, sail by sail, set to each of its planned trims at once; the game's own force is
    /// averaged and compared with the option's prediction. Also checked: the shadow each sail gets with all sails up
    /// (against the game's own SailShadowCol), and that half hoist gives half the force from the same point (the two
    /// assumptions the planner rests on). A vessel that fails here needs a named exception in the builder, not a
    /// silently bad plan. Writes fidelity.csv beside the result.
    /// </summary>
    public abstract class SailPlanFidelityScenario : Scenario
    {
        /// <summary>Apparent wind angles tried, degrees off the bow (wind from starboard).</summary>
        private static readonly float[] WindAngles = { 50f, 90f, 135f };
        private const float WindSpeed = 12f;
        private const float SettleGameSeconds = 5f;
        private const float SampleGameSeconds = 5f;
        private const float TimeScale = 2f;

        /// <summary>A force within this share of the sail's largest option force counts as matching.</summary>
        internal const double ForceTolerance = 0.15;
        /// <summary>Lever arms within this (m).</summary>
        internal const double ArmTolerance = 0.35;
        /// <summary>Shadow multiplier within this.</summary>
        internal const double ShadowTolerance = 0.08;
        /// <summary>Half hoist: force per unit hoist within this share of full hoist's.</summary>
        internal const double HoistTolerance = 0.2;

        public override float TimeoutSec => 2400f;

        private readonly StringBuilder csv = new StringBuilder("wind,sail,category,option,predFwd,liveFwd,predSide,liveSide,predHeelArm,liveHeelArm,predYawArm,liveYawArm,errFwd,errSide\n");
        private readonly Dictionary<string, double> worstByCategory = new Dictionary<string, double>();

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            bool autoTrim = mgr.FirstOfficerAutoTrimEnabled, standing = mgr.FirstOfficerStandingOrdersEnabled;
            var rb = GameState.currentBoat.GetComponentInParent<Rigidbody>();
            s.Require(rb != null, "the boat has a rigidbody");
            bool kinematic = rb.isKinematic, forceKinematic = Debugger.debugForceKinematicBoat;
            float prevScale = Time.timeScale;
            try
            {
                s.Step("hold the hull, no crew sail work");
                mgr.SetFirstOfficerAutoTrimEnabled(false);
                mgr.SetFirstOfficerStandingOrdersEnabled(false);
                yield return s.Cmd("weather", new { preset = "clear" });
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
                rb.isKinematic = true;
                Debugger.debugForceKinematicBoat = true;   // BoatHorizon re-applies its own flag every frame otherwise

                s.Step("hoist every sail");
                var sails = mgr.AllSails.Where(x => x.getRealSail() != null && x.getHalyardWinch()?.rope != null).ToList();
                s.Note("sails", sails.Select(x => x.getSailName() + " (" + x.getRealSail().category + ")").ToList());
                s.Require(sails.Count > 0, "the vessel has sails with halyards");
                foreach (var sail in sails) SailPlanDiagnostics.SetHoist(sail, 1f);

                foreach (float angle in WindAngles)
                {
                    float from = rb.transform.eulerAngles.y + angle;
                    yield return s.Cmd("wind", new { from, speed = WindSpeed });
                    s.Step("wind " + angle + " deg: settle");
                    yield return GameSeconds(s, SettleGameSeconds * 2);

                    var built = SailPlanDiagnostics.BuildNow();
                    s.Require(built.Error == null, "plan built at " + angle + " (" + built.Error + ")");
                    s.Note("build" + angle, built.Milliseconds.ToString("F0") + " ms, " + built.Evaluations + " evaluations");
                    s.Note("options" + angle, built.Notes);
                    var p = built.Problem;

                    s.Step("wind " + angle + " deg: shadow");
                    // The game's shadow coroutines check one vertex a frame and publish only at the end of a pass:
                    // wait two passes of the largest shadow mesh so every sail's value belongs to this wind.
                    int verts = built.Sails.Select(x => x.getRealSail()?.GetComponentInChildren<SailShadowCol>(true)?.GetComponent<MeshFilter>()?.sharedMesh)
                                           .Where(m => m != null).Select(m => m.vertexCount).DefaultIfEmpty(0).Max();
                    int until = Time.frameCount + 2 * verts + 10;
                    s.Note("shadowFrames" + angle, 2 * verts + 10);
                    yield return s.WaitUntil(() => Time.frameCount >= until, 120f, "two shadow passes");
                    CheckShadow(s, angle, built);

                    for (int i = 0; i < built.Sails.Count; i++)
                    {
                        var sail = built.Sails[i];
                        var ps = p.Sails[i];
                        if (ps.Options.Count == 0) continue;
                        s.Step("wind " + angle + " deg: " + ps.Name);
                        double scaleF = ps.Options.Max(o => Math.Abs(o.Forward)), scaleS = ps.Options.Max(o => Math.Abs(o.Side));
                        foreach (var o in ps.Options)
                        {
                            s.Check(SailPlanDiagnostics.ApplyTrim(sail, o), ps.Name + ": trim applied (" + SailPlanDiagnostics.Describe(o) + ")");
                            var live = new Sample();
                            yield return Measure(s, sail, live);
                            Compare(s, angle, sail, ps, o, live, scaleF, scaleS);
                        }
                        if (ps.CurrentOption >= 0) SailPlanDiagnostics.ApplyTrim(sail, ps.Options[ps.CurrentOption]);
                    }

                    if (angle == 90f)
                        yield return CheckHalfHoist(s, built);
                }

                s.Note("worstForceErrorByCategory", worstByCategory.ToDictionary(kv => kv.Key, kv => kv.Value.ToString("P1")));
                File.WriteAllText(Path.Combine(s.Dir, "fidelity.csv"), csv.ToString());
                yield return s.Screenshot("sails", new { target = TaskKit.BoatTarget(), distance = 45, elevation = 20, azimuth = 210 });
            }
            finally
            {
                Time.timeScale = prevScale;
                Debugger.debugForceKinematicBoat = forceKinematic;
                if (rb != null) rb.isKinematic = kinematic;
                mgr.SetFirstOfficerAutoTrimEnabled(autoTrim);
                mgr.SetFirstOfficerStandingOrdersEnabled(standing);
            }
        }

        private sealed class Sample
        {
            public double Fwd, Side, HeelArm, YawArm, Shadow;
            public int N;
        }

        private static IEnumerator GameSeconds(ScenarioContext s, float seconds)
        {
            Time.timeScale = TimeScale;
            float until = Time.time + seconds;
            yield return s.WaitUntil(() => Time.time >= until, seconds * 4f + 20f, seconds + " s of game time", TimeScale);
        }

        // Settle, then average the sail's live force every frame (jibs and BL lateens swing about their rest).
        private static IEnumerator Measure(ScenarioContext s, ICommonSailActions sail, Sample into)
        {
            yield return GameSeconds(s, SettleGameSeconds);
            Time.timeScale = TimeScale;
            float until = Time.time + SampleGameSeconds;
            float realEnd = Time.realtimeSinceStartup + SampleGameSeconds * 4f + 20f;
            while (Time.time < until && Time.realtimeSinceStartup < realEnd)
            {
                if (SailPlanDiagnostics.LiveForce(sail, out double f, out double side, out double h, out double y, out float sh))
                {
                    into.Fwd += f; into.Side += side; into.HeelArm += h; into.YawArm += y; into.Shadow += sh;
                    into.N++;
                }
                yield return null;
            }
            if (into.N > 0)
            {
                into.Fwd /= into.N; into.Side /= into.N; into.HeelArm /= into.N; into.YawArm /= into.N; into.Shadow /= into.N;
            }
        }

        private void Compare(ScenarioContext s, float angle, ICommonSailActions sail, SailPlanSail ps, SailPlanOption o, Sample live,
                             double scaleF, double scaleS)
        {
            string what = angle + " deg " + ps.Name + " " + SailPlanDiagnostics.Describe(o);
            if (!s.Check(live.N > 0, what + ": live force read")) return;
            double errF = Math.Abs(live.Fwd - o.Forward) / Math.Max(scaleF, 1e-6);
            double errS = Math.Abs(live.Side - o.Side) / Math.Max(scaleS, 1e-6);
            double predH = o.HeelArm ?? ps.HeelArm, predY = o.YawArm ?? ps.YawArm;
            string category = sail.getRealSail().category + (sail is DualSheetSail d ? "/" + d.getSubtype() : "")
                              + (SailPlanDiagnostics.IsBreathingLateen(sail) ? "/BL" : "");
            csv.AppendLine(string.Join(",", new[]
            {
                angle.ToString(CultureInfo.InvariantCulture), Csv(ps.Name), category, Csv(SailPlanDiagnostics.Describe(o)),
                F(o.Forward), F(live.Fwd), F(o.Side), F(live.Side), F(predH), F(live.HeelArm), F(predY), F(live.YawArm),
                errF.ToString("F3", CultureInfo.InvariantCulture), errS.ToString("F3", CultureInfo.InvariantCulture),
            }));
            double worst = Math.Max(errF, errS);
            worstByCategory[category] = worstByCategory.TryGetValue(category, out double w) ? Math.Max(w, worst) : worst;

            s.Check(errF <= ForceTolerance, what + string.Format(CultureInfo.InvariantCulture, ": forward {0:F1} predicted, {1:F1} live ({2:P0} of the sail's range)", o.Forward, live.Fwd, errF));
            s.Check(errS <= ForceTolerance, what + string.Format(CultureInfo.InvariantCulture, ": side {0:F1} predicted, {1:F1} live ({2:P0})", o.Side, live.Side, errS));
            s.Check(Math.Abs(live.HeelArm - predH) <= ArmTolerance, what + string.Format(CultureInfo.InvariantCulture, ": heel arm {0:F2} predicted, {1:F2} live", predH, live.HeelArm));
            s.Check(Math.Abs(live.YawArm - predY) <= ArmTolerance * 2, what + string.Format(CultureInfo.InvariantCulture, ": yaw arm {0:F2} predicted, {1:F2} live", predY, live.YawArm));
        }

        // With every sail at full hoist, the planner's shadow (1 - sum of occlusions) against the game's own.
        private static void CheckShadow(ScenarioContext s, float angle, SailPlanDiagnostics.Built built)
        {
            var p = built.Problem;
            int n = p.Sails.Count;
            var rows = new List<string>();
            for (int i = 0; i < n; i++)
            {
                double occ = 0;
                if (p.Occlusion != null)
                    for (int j = 0; j < n; j++)
                        if (j != i) occ += p.Occlusion[j, i];
                double predicted = Math.Max(0, 1 - occ);
                double live = built.Sails[i].getRealSail().GetCurrentShadowMult();
                rows.Add(p.Sails[i].Name + string.Format(CultureInfo.InvariantCulture, " {0:F2}/{1:F2}", predicted, live));
                s.Check(Math.Abs(predicted - live) <= ShadowTolerance,
                    angle + " deg " + p.Sails[i].Name + string.Format(CultureInfo.InvariantCulture, ": shadow {0:F2} predicted, {1:F2} in game", predicted, live));
            }
            s.Note("shadow" + angle, rows);
        }

        // Half hoist: the force per unit hoist and the point it acts at stay as at full hoist (the planner's linear model).
        private static IEnumerator CheckHalfHoist(ScenarioContext s, SailPlanDiagnostics.Built built)
        {
            var p = built.Problem;
            var rows = new List<string>();
            for (int i = 0; i < built.Sails.Count; i++)
            {
                var sail = built.Sails[i];
                var ps = p.Sails[i];
                if (ps.Options.Count == 0 || ps.CurrentOption < 0) continue;
                s.Step("half hoist: " + ps.Name);
                var full = new Sample();
                yield return Measure(s, sail, full);
                SailPlanDiagnostics.SetHoist(sail, 0.5f);
                var half = new Sample();
                yield return Measure(s, sail, half);
                SailPlanDiagnostics.SetHoist(sail, 1f);
                if (full.N == 0 || half.N == 0 || Math.Abs(full.Fwd) < 1e-6) continue;

                double ratioF = half.Fwd / full.Fwd, ratioS = Math.Abs(full.Side) > 1e-6 ? half.Side / full.Side : 1;
                double dH = half.HeelArm - full.HeelArm, dY = half.YawArm - full.YawArm;
                rows.Add(ps.Name + string.Format(CultureInfo.InvariantCulture, ": per-hoist fwd x{0:F2} side x{1:F2}, arm moved {2:F2}/{3:F2} m", ratioF, ratioS, dH, dY));
                var present = ps.Options[ps.CurrentOption];
                if (present.MinStep <= 2)
                {
                    s.Check(Math.Abs(ratioF - 1) <= HoistTolerance, "half hoist " + ps.Name + string.Format(CultureInfo.InvariantCulture, ": forward per unit hoist x{0:F2} of full", ratioF));
                    s.Check(Math.Abs(ratioS - 1) <= HoistTolerance, "half hoist " + ps.Name + string.Format(CultureInfo.InvariantCulture, ": side per unit hoist x{0:F2} of full", ratioS));
                }
                s.Check(Math.Abs(dH) <= ArmTolerance, "half hoist " + ps.Name + string.Format(CultureInfo.InvariantCulture, ": heel arm moved {0:F2} m", dH));
            }
            s.Note("halfHoist", rows);
        }

        private static string F(double v) => v.ToString("F2", CultureInfo.InvariantCulture);
        private static string Csv(string v) => "\"" + (v ?? "").Replace("\"", "'") + "\"";
    }

    [Scenario("trim.model_fidelity", "at_sea_crewed", Tags = "trim,sails,trimlab", Dirties = true)]
    public sealed class SailPlanFidelityDhow : SailPlanFidelityScenario
    {
        public override string Description => "Large dhow (Breathing Lateens lateens and jibs): the sail planner's predicted force, lever arms, shadow and half-hoist behaviour against the game's, at three wind angles.";
    }

    [Scenario("trim.model_fidelity_brig", "goldrock_brig_crewed", Tags = "trim,sails,trimlab", Dirties = true)]
    public sealed class SailPlanFidelityBrig : SailPlanFidelityScenario
    {
        public override string Description => "Brig (square sails, jibs, spanker): the sail planner's predicted force, lever arms, shadow and half-hoist behaviour against the game's.";
    }

    [Scenario("trim.model_fidelity_junk", "goldrock_junk_moored", Tags = "trim,sails,trimlab", Dirties = true)]
    public sealed class SailPlanFidelityJunk : SailPlanFidelityScenario
    {
        public override string Description => "Junk (junk sails): the sail planner's predicted force, lever arms, shadow and half-hoist behaviour against the game's.";
    }
}
