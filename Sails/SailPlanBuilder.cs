using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>The controls behind a <see cref="SailPlanOption"/> (its Tag): sheet lengths, or a lateen trim point.</summary>
    internal sealed class SailPlanTrim
    {
        /// <summary>Sheet lengths in the winch order the sail's trim task uses (simple: sheet; dual: port, starboard).</summary>
        public float[] Sheets;
        /// <summary>Breathing Lateens: sheet, yard pitch, sheet ease, dip side.</summary>
        public LateenTrimSolver.Point? Lateen;
        /// <summary>The sail's trim now (kept as an option so the plan can leave it).</summary>
        public bool Present;

        public override string ToString() =>
            Lateen.HasValue ? Lateen.Value.ToString()
            : Sheets == null ? "?" : "sheets " + string.Join("/", Sheets.Select(x => x.ToString("F2", CultureInfo.InvariantCulture)).ToArray());
    }

    /// <summary>
    /// Builds the sail planner's problem from the live vessel (docs/HeelLimitedTrim.md, phase 2). Per sail, at full hoist
    /// and with the sail's own shadow divided out: candidate trims, each with forward drive, heeling side force and the
    /// lever arms of the point the game pushes (windcenter), relative to the ship's centre of mass. Candidates are
    /// narrowed to the frontier of drive against heel (<see cref="SailPlanOptions.Frontier"/>), always keeping the
    /// present trim. Plus the shadow each sail casts on the others (<see cref="SailShadowMap"/>).
    /// <list type="bullet">
    /// <item>Vanilla sheets (simple, jib, square): the closed form (<see cref="SailTrimSolver.SailModel"/>) over a sheet
    /// sweep, scored worst-case over the wind-shift spread. Cheap: done in the first step.</item>
    /// <item>Breathing Lateens lateens: the mod's own solver in <see cref="LateenTrimSolver.Sandbox"/>, a few ms per
    /// candidate, so spread over frames: a grid in the present wind, then the frontier's robust scores, then a check at
    /// 1/4 hoist that marks trims that collapse when deeply reefed (<see cref="SailPlanOption.MinStep"/>).</item>
    /// </list>
    /// A sail the Captain furled gets no options (it stays at 0). Sails are scored with their hoist set to 1 for the
    /// length of the call and put back, within one frame.
    /// </summary>
    internal sealed class SailPlanBuilder
    {
        /// <summary>Options kept per sail (plus the present trim).</summary>
        internal const int OptionsPerSail = 4;
        /// <summary>A trim must keep this share of its full-hoist drive per unit hoist at 1/4 hoist, or it is planned from 1/2.</summary>
        internal const float DeepReefKeep = 0.8f;
        /// <summary>
        /// A trim whose worst case over the wind-shift spread (and, on a lateen, the pitch/ease margins) keeps less than
        /// this share of its drive in the present wind sits on a cliff: it is not offered (the present trim always is).
        /// Plans are valued at the present wind; the worst case only screens.
        /// </summary>
        internal const float RobustKeep = 0.5f;
        /// <summary>The game's side-force amplification in Sail.ApplyForce.</summary>
        internal const float SideAmplification = 1.5f;

        private static readonly float[] SimpleSweep = Sweep(0.05f);
        private static readonly float[] DualSweep = Sweep(0.1f);
        private static readonly float[] LateenSheets = { 0f, 0.05f, 0.1f, 0.15f, 0.2f, 0.3f };
        private static readonly float[] LateenPitches = { 0.2f, 0.35f, 0.5f, 0.65f, 0.8f };
        private static readonly float[] LateenEases = { 0.1f, 0.3f, 0.5f };

        public SailPlanProblem Problem { get; } = new SailPlanProblem();
        /// <summary>The sails, in the order of <see cref="SailPlanProblem.Sails"/>.</summary>
        public List<ICommonSailActions> Sails { get; } = new List<ICommonSailActions>();
        public bool Done { get; private set; }
        public string Error { get; private set; }
        public int Evaluations { get; private set; }
        public int Frames { get; private set; }
        public float StartedAt { get; }
        /// <summary>Diagnostic lines, one per sail and for the shadow map.</summary>
        public List<string> Notes { get; } = new List<string>();

        private readonly IEnumerator<bool> routine;
        private Stopwatch frameClock;
        private float budgetMs;
        private static float evalMs = 1f;

        /// <param name="captainFurled">True for a sail the Captain furled (at 0 and not struck by the First Officer).</param>
        public SailPlanBuilder(IEnumerable<ICommonSailActions> sails, Func<ICommonSailActions, bool> captainFurled)
        {
            StartedAt = Time.time;
            foreach (var s in sails)
                if (s?.getRealSail() != null && s.getRealSail().shipRigidbody != null)
                    Sails.Add(s);
            routine = Run(captainFurled);
        }

        /// <summary>A sail (or a halyard order) below this hoist is furled.</summary>
        internal const float FurledUnroll = 0.05f;

        /// <summary>The default test of a Captain-furled sail (phase 4 adds the struck set).</summary>
        internal static bool FurledNow(ICommonSailActions s) => s.getRealSail() == null || s.getRealSail().currentUnroll < FurledUnroll;

        /// <summary>Work for up to budgetMs (at least one evaluation); true when done.</summary>
        public bool Step(float budget)
        {
            if (Done) return true;
            budgetMs = budget;
            frameClock = Stopwatch.StartNew();
            Frames++;
            try
            {
                if (!routine.MoveNext()) Done = true;
            }
            catch (Exception e)
            {
                Error = e.GetType().Name + ": " + e.Message;
                CrewDebugLog.Warn("SailPlan", "Building the sail plan failed: " + e);
                Done = true;
            }
            return Done;
        }

        /// <summary>Harness: build to the end now, in one frame.</summary>
        public SailPlanBuilder RunToEnd()
        {
            while (!Step(float.MaxValue)) { }
            return this;
        }

        private bool RoomFor(int n) => frameClock.Elapsed.TotalMilliseconds + n * evalMs <= budgetMs;

        private IEnumerator<bool> Run(Func<ICommonSailActions, bool> captainFurled)
        {
            if (Sails.Count == 0) { Error = "no sails"; yield break; }

            var lateens = new List<int>();
            for (int i = 0; i < Sails.Count; i++)
            {
                var sail = Sails[i];
                var real = sail.getRealSail();
                var ps = new SailPlanSail
                {
                    Name = sail.getSailName(),
                    CurrentStep = Mathf.Clamp(Mathf.RoundToInt(real.currentUnroll * SailPlanner.Steps), 0, SailPlanner.Steps),
                    CaptainFurled = captainFurled(sail),
                };
                Arms(real, MoreSails.Get(real)?.Centre(1f) ?? real.windcenter.position, out ps.HeelArm, out ps.YawArm);
                Problem.Sails.Add(ps);
                if (ps.CaptainFurled)
                {
                    Notes.Add(ps.Name + ": furled by the Captain");
                    continue;
                }
                if (BreathingLateens.Handles(sail))
                    lateens.Add(i);
                else
                {
                    BuildVanilla(sail, ps);
                    if (!RoomFor(1))
                        yield return false;
                }
            }

            var reals = Sails.Select(s => s.getRealSail()).ToList();
            int measured = 0;
            Problem.Occlusion = new double[reals.Count, reals.Count];
            foreach (int done in SailShadowMap.Fill(reals, Problem.Occlusion))
            {
                measured = done;
                if (!RoomFor(1))
                    yield return false;
            }
            Notes.Add("shadow: " + measured + " of " + reals.Count + " sails measured" + DescribeShadow(reals));

            foreach (int i in lateens)
            {
                var it = BuildLateen((SimpleSail)Sails[i], Problem.Sails[i]);
                while (it.MoveNext())
                    yield return false;
            }
        }

        // ------------------------------------------------------------------ common

        /// <summary>Leeward sign (+1 when the wind blows toward the ship's right) and the force scale of ApplyForce.</summary>
        private static void Scales(Sail real, out float leeward, out float power, out float unshadow)
        {
            var ship = real.shipRigidbody.transform;
            leeward = Vector3.Dot(MoreSails.ApparentWind(real), ship.right) >= 0f ? 1f : -1f;
            power = MoreSails.FullPower(real);
            if (real.category == SailCategory.junk) power *= 0.75f;
            if (real.category == SailCategory.gaff) power *= 0.85f;
            // totalWindForce carries the sail's shadow now (stale on a furled sail, but read through the same value).
            float shadow = real.GetCurrentShadowMult();
            unshadow = shadow > 0.05f ? 1f / shadow : 1f;
        }

        /// <summary>Heel arm: height above the centre of mass along the ship's up; yaw arm: along its forward.</summary>
        private static void Arms(Sail real, Vector3 windcenter, out double heelArm, out double yawArm)
        {
            var rb = real.shipRigidbody;
            var r = windcenter - rb.worldCenterOfMass;
            heelArm = Vector3.Dot(r, rb.transform.up);
            yawArm = Vector3.Dot(r, rb.transform.forward);
        }

        private static SailPlanOption Option(Sail real, string name, float forward, float side, Vector3 windcenter, SailPlanTrim trim,
                                             float leeward, float power, float unshadow)
        {
            Arms(real, windcenter, out double h, out double y);
            return new SailPlanOption(name, forward * power * unshadow, side * leeward * power * SideAmplification * unshadow)
            {
                HeelArm = h,
                YawArm = y,
                Tag = trim,
            };
        }

        private static void Keep(SailPlanSail ps, List<SailPlanOption> candidates, int present)
        {
            var keep = SailPlanOptions.Frontier(candidates, ps, OptionsPerSail, present);
            ps.Options = keep.Select(k => candidates[k]).ToList();
            ps.CurrentOption = keep.IndexOf(present);
        }

        // ------------------------------------------------------------------ vanilla sheets

        private void BuildVanilla(ICommonSailActions sail, SailPlanSail ps)
        {
            var real = sail.getRealSail();
            GPButtonRopeWinch[] winches =
                sail is SimpleSail simple ? new[] { simple.getSheetWinch() }
                : sail is DualSheetSail dual ? new[] { dual.getPortSheetWinch(), dual.getStarboardSheetWinch() }
                : null;
            if (winches == null || winches.Any(w => w == null || w.rope == null))
            {
                Notes.Add(ps.Name + ": no sheets (held as it is)");
                HoldAsIs(ps);
                return;
            }
            var model = SailTrimSolver.SailModel.Build(real, winches, out string why, unrollOverride: 1f);
            if (model == null)
            {
                Notes.Add(ps.Name + ": " + why + " (held as it is)");
                HoldAsIs(ps);
                return;
            }
            Scales(real, out float leeward, out float power, out float unshadow);

            var present = winches.Select(w => Mathf.Clamp01(w.rope.currentLength)).ToArray();
            var grids = new List<float[]> { present };
            if (winches.Length == 1)
                foreach (float l in SimpleSweep) grids.Add(new[] { l });
            else
                foreach (float a in DualSweep)
                    foreach (float b in DualSweep)
                        if (a < 0.95f || b < 0.95f)   // both sheets slack: the closed form overstates it by up to 40% (trim.model_fidelity)
                            grids.Add(new[] { a, b });

            var staged = MoreSails.Get(real);
            if (staged != null && !staged.Staged) staged = null;
            var candidates = new List<SailPlanOption>();
            for (int g = 0; g < grids.Count; g++)
            {
                var L = grids[g];
                if (g > 0 && !model.Reachable(present, L)) continue;   // the sheets would cross
                float robust = model.RobustForward(L);
                float nominal = model.Forces(L, out float side, out Vector3 wc);
                Evaluations++;
                if (g > 0 && robust < RobustKeep * nominal) continue;   // on a cliff
                var trim = new SailPlanTrim { Sheets = L, Present = g == 0 };
                var option = Option(real, g == 0 ? "present" : trim.ToString(), nominal, side, wc, trim, leeward, power, unshadow);
                if (staged != null) option.Stages = Stages(real, staged, model, L);
                candidates.Add(option);
            }
            Keep(ps, candidates, 0);
            Notes.Add(Describe(ps, "closed form", grids.Count));
        }

        /// <summary>
        /// A sail that sheds panels as it is reefed, at each step: its cloth then, in the wind at the height that cloth is
        /// pushed, and that point's arms at this trim. Shares are of its force fully set.
        /// </summary>
        private static SailPlanStage[] Stages(Sail real, StagedSail staged, SailTrimSolver.SailModel model, float[] sheets)
        {
            var stages = new SailPlanStage[SailPlanner.Steps + 1];
            float full = ShipReader.WindAtHeight(staged.Centre(1f).y);
            for (int k = 1; k < stages.Length; k++)
            {
                float hoist = k / (float)SailPlanner.Steps;
                var centre = staged.Centre(hoist);
                stages[k].Share = staged.Share(hoist) * ShipReader.WindAtHeight(centre.y) / full;
                Arms(real, model.Swung(sheets, centre), out stages[k].HeelArm, out stages[k].YawArm);
            }
            return stages;
        }

        /// <summary>A sail the planner cannot model: kept at its present hoist with no options to change.</summary>
        private static void HoldAsIs(SailPlanSail ps)
        {
            ps.MinStep = ps.MaxStep = ps.CurrentStep;
            ps.Options.Clear();
            ps.CurrentOption = -1;
        }

        // ------------------------------------------------------------------ Breathing Lateens

        private IEnumerator<bool> BuildLateen(SimpleSail sail, SailPlanSail ps)
        {
            var real = sail.getRealSail();
            var trim = BreathingLateens.Get(real);
            var sheet = sail.getSheetWinch();
            if (trim == null || sheet == null || sheet.rope == null)
            {
                Notes.Add(ps.Name + ": lateen controls missing (held as it is)");
                HoldAsIs(ps);
                yield break;
            }
            var present = LateenTrimSolver.Present(trim, sheet);
            var points = new List<LateenTrimSolver.Point> { present };
            foreach (float sh in LateenSheets)
                foreach (float pi in LateenPitches)
                    foreach (float e in LateenEases)
                        points.Add(new LateenTrimSolver.Point(sh, pi, e, present.Dip));

            // 1. Every point in the present wind (nominal), at full hoist.
            var nominal = new LateenTrimSolver.Result[points.Count];
            int next = 0;
            while (next < points.Count)
            {
                if (!Sandboxed(real, trim, sheet, 1f, sb =>
                    {
                        do
                        {
                            double t0 = frameClock.Elapsed.TotalMilliseconds;
                            float fwd = sb.EvaluateAt(points[next], 0f, out float side, out _, out _, out _, out _);
                            evalMs = Mathf.Lerp(evalMs, (float)(frameClock.Elapsed.TotalMilliseconds - t0), 0.2f);
                            nominal[next] = new LateenTrimSolver.Result { Nominal = fwd, Robust = fwd, Side = side, Windcenter = sb.LastWindcenter };
                            next++;
                            Evaluations++;
                        } while (next < points.Count && RoomFor(1));
                    }, ps))
                    yield break;
                if (next < points.Count) yield return false;
            }

            Scales(real, out float leeward, out float power, out float unshadow);
            var candidates = new List<SailPlanOption>();
            for (int k = 0; k < points.Count; k++)
            {
                var tr = new SailPlanTrim { Lateen = points[k], Present = k == 0 };
                candidates.Add(Option(real, k == 0 ? "present" : points[k].ToString(), nominal[k].Nominal, nominal[k].Side,
                    nominal[k].Windcenter, tr, leeward, power, unshadow));
            }
            var keep = SailPlanOptions.Frontier(candidates, ps, OptionsPerSail, 0);

            // 2. The kept points, robustly (wind shifts and the pitch/ease margins), and at 1/4 hoist.
            foreach (int k in keep)
            {
                LateenTrimSolver.Result robust = default;
                float reefed = 0f;
                bool ok = false;
                while (!ok)
                {
                    if (!RoomFor(LateenTrimSolver.Sandbox.VariantCount + 1) && frameClock.Elapsed.TotalMilliseconds > 0.1)
                        yield return false;
                    if (!Sandboxed(real, trim, sheet, 1f, sb => robust = sb.Evaluate(points[k]), ps)) yield break;
                    if (!Sandboxed(real, trim, sheet, 0.25f, sb => reefed = sb.EvaluateAt(points[k], 0f, out _, out _, out _, out _, out _), ps)) yield break;
                    Evaluations += LateenTrimSolver.Sandbox.VariantCount + 1;
                    ok = true;
                }
                var o = candidates[k];
                o.Name += string.Format(CultureInfo.InvariantCulture, " (worst {0:P0})", nominal[k].Nominal > 0.01f ? robust.Robust / nominal[k].Nominal : 0f);
                if (k > 0 && robust.Robust < RobustKeep * nominal[k].Nominal)
                    o.Forward = float.NaN;   // on a cliff: dropped below
                float perHoist = reefed / 0.25f;
                if (nominal[k].Nominal > 0.05f && perHoist < DeepReefKeep * nominal[k].Nominal)
                    o.MinStep = 2;
            }
            var robustCandidates = keep.Select(k => candidates[k]).ToList();
            ps.Options = robustCandidates.Where(o => (!double.IsNaN(o.Forward) && o.Forward > 0f) || ((SailPlanTrim)o.Tag).Present).ToList();
            ps.CurrentOption = ps.Options.FindIndex(o => ((SailPlanTrim)o.Tag).Present);
            Notes.Add(Describe(ps, "lateen sandbox", points.Count));
        }

        /// <summary>
        /// Runs <paramref name="work"/> in a lateen sandbox with the sail hoisted to <paramref name="unroll"/>, putting the
        /// hoist back after. False (and the sail held as it is) when the sandbox cannot open.
        /// </summary>
        private bool Sandboxed(Sail real, LateenTrim trim, GPButtonRopeWinch sheet, float unroll, Action<LateenTrimSolver.Sandbox> work, SailPlanSail ps)
        {
            float keep = real.currentUnroll;
            try
            {
                real.currentUnroll = unroll;
                using (var sb = new LateenTrimSolver.Sandbox(real, trim, sheet))
                {
                    if (!sb.Ok)
                    {
                        Notes.Add(ps.Name + ": lateen sandbox: " + sb.Error + " (held as it is)");
                        HoldAsIs(ps);
                        return false;
                    }
                    work(sb);
                }
                return true;
            }
            finally
            {
                real.currentUnroll = keep;
            }
        }

        // ------------------------------------------------------------------ diagnostics

        private static string Describe(SailPlanSail ps, string source, int candidates)
        {
            var parts = ps.Options.Select((o, k) => string.Format(CultureInfo.InvariantCulture,
                "{0}{1}: fwd {2:F0} side {3:F0} arm {4:F1}/{5:F1}{6}",
                k == ps.CurrentOption ? "*" : "", o.Name, o.Forward, o.Side, o.HeelArm ?? ps.HeelArm, o.YawArm ?? ps.YawArm,
                o.MinStep > 0 ? " (from " + o.MinStep + "/" + SailPlanner.Steps + ")" : ""));
            return ps.Name + " [" + source + ", " + candidates + " candidates, hoist " + ps.CurrentStep + "/" + SailPlanner.Steps + "]: "
                   + string.Join("; ", parts.ToArray());
        }

        private string DescribeShadow(List<Sail> reals)
        {
            var occ = Problem.Occlusion;
            var parts = new List<string>();
            for (int j = 0; j < reals.Count; j++)
                for (int i = 0; i < reals.Count; i++)
                    if (occ[j, i] > 0.005)
                        parts.Add(Problem.Sails[j].Name + " -> " + Problem.Sails[i].Name + " " + occ[j, i].ToString("F2", CultureInfo.InvariantCulture));
            return parts.Count == 0 ? "; none" : "; " + string.Join(", ", parts.ToArray());
        }

        private static float[] Sweep(float step)
        {
            var list = new List<float>();
            for (float l = 0f; l <= 1f + 1e-4f; l += step) list.Add(Mathf.Clamp01(l));
            return list.ToArray();
        }
    }
}
