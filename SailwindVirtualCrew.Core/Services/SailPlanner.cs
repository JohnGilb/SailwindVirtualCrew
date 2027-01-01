using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SailwindVirtualCrew.Core
{
    /// <summary>One way to trim a sail, scored at full hoist in the present wind (docs/HeelLimitedTrim.md).</summary>
    public sealed class SailPlanOption
    {
        /// <summary>For logs and for the caller to find the trim again (e.g. "max", "sheet 0.08 pitch 0.40").</summary>
        public string Name;
        /// <summary>Forward drive at full hoist, unshadowed (unamplified forward force × sail area).</summary>
        public double Forward;
        /// <summary>Side force at full hoist, unshadowed, positive to leeward (heeling); include the game's ×1.5.</summary>
        public double Side;
        /// <summary>
        /// This trim's own lever arms, when they differ from the sail's (Breathing Lateens moves the windcenter with the
        /// yard pitch). Null: the sail's <see cref="SailPlanSail.HeelArm"/> / <see cref="SailPlanSail.YawArm"/>.
        /// </summary>
        public double? HeelArm, YawArm;
        /// <summary>The caller's handle on this trim (sheet lengths, lateen controls); the planner ignores it.</summary>
        public object Tag;
        /// <summary>
        /// Lowest hoist step this trim works at. Force is linear in hoist for most trims, but a Breathing Lateens yard
        /// pitched high collapses when deeply reefed (its slack-sheet cliff), so such a trim is only planned from here up.
        /// </summary>
        public int MinStep;
        /// <summary>
        /// The crew may not set this trim (it is further from where the lines stood than one auto-trim may move them);
        /// the planner never picks it. Ignored on a sail's present trim (leaving the lines where they are is no move).
        /// </summary>
        public bool OutOfReach;

        /// <summary>
        /// What the sail makes at each hoist step (0 to <see cref="SailPlanner.Steps"/>), for one that sheds whole panels as
        /// it is reefed. Null: force in step with the hoist, from the same point.
        /// </summary>
        public SailPlanStage[] Stages;

        public SailPlanOption() { }
        public SailPlanOption(string name, double forward, double side) { Name = name; Forward = forward; Side = side; }

        public double HeelMomentOn(SailPlanSail s) => Side * (HeelArm ?? s.HeelArm);
        public double YawMomentOn(SailPlanSail s) => Side * (YawArm ?? s.YawArm);

        /// <summary>The share of its full force the sail makes at a hoist step.</summary>
        public double ShareAt(int step) => step <= 0 ? 0 : Stages != null ? Stages[step].Share : (double)step / SailPlanner.Steps;
        /// <summary>Heeling moment at a hoist step.</summary>
        public double HeelAt(SailPlanSail s, int step) => ShareAt(step) * (Stages != null && step > 0 ? Side * Stages[step].HeelArm : HeelMomentOn(s));
        /// <summary>Yaw moment at a hoist step.</summary>
        public double YawAt(SailPlanSail s, int step) => ShareAt(step) * (Stages != null && step > 0 ? Side * Stages[step].YawArm : YawMomentOn(s));
    }

    /// <summary>A sail at one hoist step: the share of its full force it makes, and that force's lever arms (m).</summary>
    public struct SailPlanStage
    {
        public double Share, HeelArm, YawArm;
    }

    /// <summary>
    /// Narrows a sail's candidate trims to the few worth planning with (docs/HeelLimitedTrim.md): the trims on the
    /// frontier of forward drive against heeling moment (no other trim gives as much drive for as little heel), thinned to
    /// a handful spread along it, always keeping the most forward drive, the best drive per unit of heel, and any trim
    /// the caller must keep (the sail's present trim).
    /// </summary>
    public static class SailPlanOptions
    {
        /// <summary>Two trims this close in drive and in heel are the same trim (a sail resting at the same angle).</summary>
        public const double SameFraction = 0.01;

        /// <summary>Indices of the options to keep, most drive first.</summary>
        public static List<int> Frontier(IList<SailPlanOption> options, SailPlanSail sail, int maxCount, int keep = -1)
        {
            int n = options.Count;
            var idx = new List<int>();
            for (int i = 0; i < n; i++)
                if (options[i] != null && !double.IsNaN(options[i].Forward) && !double.IsNaN(options[i].Side))
                    idx.Add(i);

            // Pareto: drop a trim if another has at least its drive for no more heel (and is better in one).
            var front = new List<int>();
            foreach (int i in idx)
            {
                double fi = options[i].Forward, hi = Math.Max(0, options[i].HeelMomentOn(sail));
                if (fi <= 0) continue;
                bool dominated = false;
                foreach (int j in idx)
                {
                    if (j == i) continue;
                    double fj = options[j].Forward, hj = Math.Max(0, options[j].HeelMomentOn(sail));
                    // Within SameFraction of each other in both counts as the same trim: the earlier one stands for it.
                    bool same = Math.Abs(fj - fi) <= SameFraction * Math.Abs(fi) && Math.Abs(hj - hi) <= SameFraction * Math.Max(hi, 1e-9);
                    if (same ? j < i : fj >= fi && hj <= hi) { dominated = true; break; }
                }
                if (!dominated) front.Add(i);
            }
            front.Sort((a, b) => options[b].Forward.CompareTo(options[a].Forward));

            var picked = new List<int>();
            if (front.Count > 0)
            {
                picked.Add(front[0]);   // most drive
                int bestRatio = front[0];
                double br = double.NegativeInfinity;
                foreach (int i in front)
                {
                    double h = Math.Max(1e-9, options[i].HeelMomentOn(sail));
                    double r = options[i].Forward / h;
                    if (r > br) { br = r; bestRatio = i; }
                }
                if (!picked.Contains(bestRatio)) picked.Add(bestRatio);

                // Fill in between, spread evenly in heel between the two ends.
                int room = Math.Max(0, maxCount - picked.Count - (keep >= 0 && !picked.Contains(keep) ? 1 : 0));
                if (room > 0 && front.Count > picked.Count)
                {
                    double hTop = options[front[0]].HeelMomentOn(sail), hLow = options[bestRatio].HeelMomentOn(sail);
                    for (int k = 1; k <= room; k++)
                    {
                        double target = hTop + (hLow - hTop) * k / (room + 1);
                        int near = -1;
                        double nd = double.PositiveInfinity;
                        foreach (int i in front)
                        {
                            if (picked.Contains(i)) continue;
                            double d = Math.Abs(options[i].HeelMomentOn(sail) - target);
                            if (d < nd) { nd = d; near = i; }
                        }
                        if (near >= 0) picked.Add(near);
                    }
                }
            }
            if (keep >= 0 && keep < n && !picked.Contains(keep)) picked.Add(keep);
            picked.Sort((a, b) => options[b].Forward.CompareTo(options[a].Forward));
            return picked;
        }
    }

    /// <summary>A sail as the planner sees it: its options, lever arms and what it may be set to.</summary>
    public sealed class SailPlanSail
    {
        public string Name;
        /// <summary>Height of the sail's force above the roll centre (m): side force × this = heeling moment.</summary>
        public double HeelArm;
        /// <summary>Fore-and-aft position of the sail's force (m, + forward): side force × this = yaw moment.</summary>
        public double YawArm;
        public List<SailPlanOption> Options = new List<SailPlanOption>();

        /// <summary>Hoist now, in steps of 1/<see cref="SailPlanner.Steps"/>.</summary>
        public int CurrentStep;
        /// <summary>Option the sail is trimmed to now (index into <see cref="Options"/>), or -1 if none matches.</summary>
        public int CurrentOption = -1;
        /// <summary>Lowest and highest hoist the plan may choose. Equal values hold the sail where it is.</summary>
        public int MinStep;
        public int MaxStep = SailPlanner.Steps;
        /// <summary>The trim may not change (the Captain is working the sheet); the plan keeps CurrentOption.</summary>
        public bool TrimLocked;

        /// <summary>
        /// The Captain furled this sail: it stays at 0 and is never part of a plan. A sail the First Officer struck is
        /// passed with this false (see docs/HeelLimitedTrim.md, Goal).
        /// </summary>
        public bool CaptainFurled;

        /// <summary>
        /// The next hoist step up that is worth the work: a staged sail can make as much at 1/4 as at 1/2, and a plan that
        /// may only go up one step would never see past that.
        /// </summary>
        public int StepUp()
        {
            int step = Math.Min(SailPlanner.Steps, CurrentStep + 1);
            if (Options.Count == 0 || Options[0].Stages == null || CurrentStep <= 0) return step;
            while (step < SailPlanner.Steps && Options[0].ShareAt(step) < Options[0].ShareAt(CurrentStep) + 0.5 / SailPlanner.Steps) step++;
            return step;
        }

        internal int Lo => CaptainFurled ? 0 : Clamp(MinStep);
        internal int Hi => CaptainFurled ? 0 : Math.Max(Lo, Clamp(MaxStep));
        private static int Clamp(int s) => s < 0 ? 0 : s > SailPlanner.Steps ? SailPlanner.Steps : s;
        internal bool OptionFixed => TrimLocked && CurrentOption >= 0;
    }

    public sealed class SailPlanProblem
    {
        public List<SailPlanSail> Sails = new List<SailPlanSail>();
        /// <summary>
        /// Occlusion[j, i]: fraction of sail i's wind that sail j takes at full hoist. Shadow is linear in the
        /// shadowing sail's hoist, as in the game's SailShadowCol. Null for no shadowing.
        /// </summary>
        public double[,] Occlusion;
        /// <summary>The largest heeling moment the plan may make.</summary>
        public double HeelBudget = double.PositiveInfinity;
        /// <summary>Yaw moment to stay near (helm balance), or null for no balance limit.</summary>
        public double? YawReference;
        /// <summary>How far the plan's yaw moment may be from <see cref="YawReference"/>.</summary>
        public double YawBand;
    }

    /// <summary>A sail plan: a hoist step and an option per sail, with what it makes.</summary>
    public sealed class SailPlan
    {
        public int[] Steps;
        public int[] Options;
        public double Forward, Heel, Yaw;
        /// <summary>Heel within the budget and yaw within the band.</summary>
        public bool Feasible;
        /// <summary>The plan has the most forward drive the sails can make (the heel limit does not bind).</summary>
        public bool Unconstrained;

        public string Describe(SailPlanProblem p)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < Steps.Length; i++)
            {
                var s = p.Sails[i];
                if (i > 0) sb.Append("; ");
                sb.Append(s.Name).Append(' ').Append(Steps[i]).Append('/').Append(SailPlanner.Steps);
                if (Steps[i] > 0 && Options[i] >= 0) sb.Append(' ').Append(s.Options[Options[i]].Name);
            }
            sb.Append(string.Format(CultureInfo.InvariantCulture, " | fwd {0:F0} heel {1:F0} yaw {2:F0}{3}",
                Forward, Heel, Yaw, Feasible ? "" : " (infeasible)"));
            return sb.ToString();
        }
    }

    /// <summary>
    /// Chooses each sail's hoist (quarter steps) and trim option to make the most forward drive with the heeling
    /// moment under a budget and the yaw moment near a reference (docs/HeelLimitedTrim.md). Force is linear in hoist and
    /// the centre of effort does not move when a sail is reefed, so a sail's contribution is hoist × shadow × its
    /// option's force (a sail that sheds panels says what it makes at each step: <see cref="SailPlanOption.Stages"/>). Shadow couples the sails, so plans are always scored whole by <see cref="Evaluate"/>.
    ///
    /// The search: a greedy fill from the lowest allowed hoists, taking the step with the best drive per unit of heel
    /// each time (the classic knapsack greedy), then local search (single steps, option swaps and paired up/down steps)
    /// until nothing improves. It is run from a few starts (the greedy fill, the present plan, the plan with everything
    /// up) and the best feasible plan wins. Then moves that do not earn their keep are reverted to the present setting,
    /// so the crew is not sent to touch a sail for nothing.
    /// </summary>
    public static class SailPlanner
    {
        /// <summary>Hoist steps: 4 = quarters, as the halyard buttons.</summary>
        public const int Steps = 4;
        /// <summary>A change to one sail must gain this fraction of the plan's drive, or it is reverted.</summary>
        public const double KeepFraction = 0.01;
        /// <summary>A new plan replaces a feasible present plan only if it gains this fraction.</summary>
        public const double ReplaceFraction = 0.05;

        private const double Eps = 1e-9;

        // ------------------------------------------------------------------ scoring

        public static SailPlan Evaluate(SailPlanProblem p, int[] steps, int[] options)
        {
            Score(p, steps, options, out double fwd, out double heel, out double yaw);
            var plan = new SailPlan { Steps = (int[])steps.Clone(), Options = (int[])options.Clone(), Forward = fwd, Heel = heel, Yaw = yaw };
            plan.Feasible = Violation(p, heel, yaw) <= Eps;
            return plan;
        }

        private static void Score(SailPlanProblem p, int[] steps, int[] options, out double fwd, out double heel, out double yaw)
        {
            int n = p.Sails.Count;
            fwd = heel = yaw = 0;
            for (int i = 0; i < n; i++)
            {
                if (steps[i] <= 0 || options[i] < 0) continue;
                var s = p.Sails[i];
                var o = s.Options[options[i]];
                double shadow = Shadow(p, steps, i);
                fwd += shadow * o.ShareAt(steps[i]) * o.Forward;
                heel += shadow * o.HeelAt(s, steps[i]);
                yaw += shadow * o.YawAt(s, steps[i]);
            }
        }

        // What each setting of each sail makes with nothing shadowing it, worked out once: the searches score thousands of plans.
        private static double[][][] Made(SailPlanProblem p, List<KeyValuePair<int, int>>[] choices)
        {
            var made = new double[choices.Length][][];
            for (int i = 0; i < choices.Length; i++)
            {
                var s = p.Sails[i];
                made[i] = new double[choices[i].Count][];
                for (int c = 0; c < made[i].Length; c++)
                {
                    int step = choices[i][c].Key, option = choices[i][c].Value;
                    if (step <= 0 || option < 0)
                    {
                        made[i][c] = new double[3];
                        continue;
                    }
                    var o = s.Options[option];
                    made[i][c] = new[] { o.ShareAt(step) * o.Forward, o.HeelAt(s, step), o.YawAt(s, step) };
                }
            }
            return made;
        }

        // For sails i and j at these hoists: what all the others make, and the shadow on i and on j.
        private static double[] Beside(SailPlanProblem p, int[] steps, int[] options, int i, int j)
        {
            var rest = new double[5];
            for (int o = 0; o < steps.Length; o++)
            {
                if (o == i || o == j || steps[o] <= 0 || options[o] < 0) continue;
                var s = p.Sails[o];
                var option = s.Options[options[o]];
                double shadow = Shadow(p, steps, o);
                rest[0] += shadow * option.ShareAt(steps[o]) * option.Forward;
                rest[1] += shadow * option.HeelAt(s, steps[o]);
                rest[2] += shadow * option.YawAt(s, steps[o]);
            }
            rest[3] = Shadow(p, steps, i);
            rest[4] = Shadow(p, steps, j);
            return rest;
        }

        private static double Shadow(SailPlanProblem p, int[] steps, int i)
        {
            if (p.Occlusion == null) return 1.0;
            double occ = 0;
            for (int j = 0; j < steps.Length; j++)
                if (j != i && steps[j] > 0)
                    occ += (double)steps[j] / Steps * p.Occlusion[j, i];
            return occ >= 1.0 ? 0.0 : 1.0 - occ;
        }

        /// <summary>How far a plan is outside its limits: excess heel plus excess yaw (both moments), 0 when feasible.</summary>
        public static double Violation(SailPlanProblem p, SailPlan plan) => Violation(p, plan.Heel, plan.Yaw);

        private static double Violation(SailPlanProblem p, double heel, double yaw)
        {
            double v = Math.Max(0, heel - p.HeelBudget);
            if (p.YawReference.HasValue)
                v += Math.Max(0, Math.Abs(yaw - p.YawReference.Value) - p.YawBand);
            return v;
        }

        /// <summary>True if a is better than b: less violation first, then more forward drive.</summary>
        private static bool Better(SailPlanProblem p, SailPlan a, SailPlan b)
        {
            double va = Violation(p, a), vb = Violation(p, b);
            if (va > Eps || vb > Eps)
            {
                if (Math.Abs(va - vb) > Eps) return va < vb;
            }
            return a.Forward > b.Forward + Eps;
        }

        // ------------------------------------------------------------------ solve

        /// <summary>The plan now, as the sails stand (an unknown trim counts as each sail's best-forward option).</summary>
        public static SailPlan Present(SailPlanProblem p)
        {
            int n = p.Sails.Count;
            var steps = new int[n];
            var opts = new int[n];
            for (int i = 0; i < n; i++)
            {
                var s = p.Sails[i];
                steps[i] = s.CaptainFurled ? 0 : Math.Max(0, Math.Min(Steps, s.CurrentStep));
                opts[i] = s.CurrentOption >= 0 ? s.CurrentOption : BestForwardOption(s);
            }
            return Evaluate(p, steps, opts);
        }

        /// <summary>Rigs with at most this many plans are searched exhaustively (a dhow has about 10⁴).</summary>
        public const long ExactLimit = 200000;

        /// <summary>
        /// The best plan: exact for rigs with up to <see cref="ExactLimit"/> plans, otherwise the local search. Feasible
        /// whenever a plan within the sails' allowed hoists is (exact), or nearly always (search).
        /// </summary>
        public static SailPlan Solve(SailPlanProblem p) => Solve(p, allowExact: true);

        /// <summary><see cref="Solve(SailPlanProblem)"/>; allowExact false forces the local search (tests).</summary>
        public static SailPlan Solve(SailPlanProblem p, bool allowExact)
        {
            var present = Present(p);

            // The plan with no heel limit: every allowed sail up, best-forward trims (scored with shadow).
            var free = new SailPlanProblem { Sails = p.Sails, Occlusion = p.Occlusion };
            var unconstrained = Polish(free, Legal(free, Top(p)));

            SailPlan best = allowExact ? Exhaustive(p) : null;
            if (best == null)
            {
                var starts = new List<SailPlan> { Greedy(p), Clamp(p, present), Top(p), unconstrained };
                foreach (var start in starts)
                {
                    var plan = Polish(p, Legal(p, start));
                    if (best == null || Better(p, plan, best)) best = plan;
                }
            }

            best = RevertIdle(p, best, present);
            best.Unconstrained = best.Feasible && best.Forward >= unconstrained.Forward * (1 - KeepFraction);
            return best;
        }

        /// <summary>Every allowed plan, or null when there are more than <see cref="ExactLimit"/>.</summary>
        private static SailPlan Exhaustive(SailPlanProblem p)
        {
            int n = p.Sails.Count;
            var choices = new List<KeyValuePair<int, int>>[n];
            long count = 1;
            for (int i = 0; i < n; i++)
            {
                choices[i] = Choices(p.Sails[i]);
                count *= choices[i].Count;
                if (count > ExactLimit) return null;
            }

            var made = Made(p, choices);
            var shadow = new double[n];
            bool hoisted = true;
            var idx = new int[n];
            var steps = new int[n];
            var opts = new int[n];
            var bestSteps = new int[n];
            var bestOpts = new int[n];
            double bestV = double.PositiveInfinity, bestF = double.NegativeInfinity;
            while (true)
            {
                for (int i = 0; i < n; i++)
                {
                    int step = choices[i][idx[i]].Key;
                    hoisted |= step != steps[i];
                    steps[i] = step;
                    opts[i] = choices[i][idx[i]].Value;
                }
                // The shadows only change with the hoists.
                if (hoisted)
                    for (int i = 0; i < n; i++) shadow[i] = Shadow(p, steps, i);
                hoisted = false;
                double f = 0, h = 0, y = 0;
                for (int i = 0; i < n; i++)
                {
                    var m = made[i][idx[i]];
                    f += shadow[i] * m[0];
                    h += shadow[i] * m[1];
                    y += shadow[i] * m[2];
                }
                double v = Violation(p, h, y);
                // As Better: less violation first, then more drive.
                bool better = (v > Eps || bestV > Eps) && Math.Abs(v - bestV) > Eps ? v < bestV : f > bestF + Eps;
                if (better)
                {
                    bestV = v;
                    bestF = f;
                    Array.Copy(steps, bestSteps, n);
                    Array.Copy(opts, bestOpts, n);
                }
                int d = 0;
                while (d < n && ++idx[d] >= choices[d].Count) { idx[d] = 0; d++; }
                if (d == n) break;
            }
            return Evaluate(p, bestSteps, bestOpts);
        }

        /// <summary>
        /// Whether to change the sails to <paramref name="next"/> from <paramref name="present"/>: always when the
        /// present plan is outside the limits; otherwise only for a clear gain (<see cref="ReplaceFraction"/>).
        /// </summary>
        public static bool ShouldReplace(SailPlanProblem p, SailPlan present, SailPlan next)
        {
            if (!present.Feasible)
                return Violation(p, next) < Violation(p, present) - Eps;
            return next.Feasible && next.Forward > present.Forward * (1 + ReplaceFraction) + Eps;
        }

        /// <summary>
        /// Takes sail off a plan, a step at a time, until it drives about <paramref name="drive"/>: each time the step that
        /// upsets the helm's balance least. Below the sails' allowed hoists if need be.
        /// </summary>
        /// <param name="keepOne">The last step of the last sail stays up, to have way on.</param>
        public static SailPlan Ease(SailPlanProblem p, SailPlan plan, double drive, bool keepOne)
        {
            while (plan.Forward > drive)
            {
                SailPlan best = null;
                double least = double.MaxValue;
                int up = 0;
                foreach (int s in plan.Steps) up += s;
                for (int i = 0; i < plan.Steps.Length; i++)
                {
                    if (plan.Steps[i] == 0 || keepOne && up == 1) continue;
                    int step = Works(p.Sails[i], plan.Steps[i] - 1, plan.Options[i]) ? plan.Steps[i] - 1 : 0;
                    if (keepOne && up - plan.Steps[i] + step == 0) continue;
                    var next = With(p, plan, i, step, plan.Options[i]);
                    if (next.Forward >= plan.Forward) return next.Forward > 0 ? Ease(p, next, drive, keepOne) : plan;
                    double shift = next.Forward > 0 ? Math.Abs(next.Yaw / next.Forward - plan.Yaw / plan.Forward) : 0;
                    double cost = shift + 4 * Math.Max(0, drive - next.Forward) / Math.Max(drive, plan.Forward * 0.1);
                    if (cost < least) { least = cost; best = next; }
                }
                if (best == null || drive - best.Forward > plan.Forward - drive) break;
                plan = best;
            }
            return plan;
        }

        private static int BestForwardOption(SailPlanSail s)
        {
            if (s.OptionFixed) return s.CurrentOption;
            int best = -1;
            for (int k = 0; k < s.Options.Count; k++)
                if (best < 0 || s.Options[k].Forward > s.Options[best].Forward) best = k;
            return best;
        }

        /// <summary>A sail's allowed (hoist, option) settings, never none; a struck sail counts once.</summary>
        private static List<KeyValuePair<int, int>> Choices(SailPlanSail s)
        {
            var list = new List<KeyValuePair<int, int>>();
            for (int st = s.Lo; st <= s.Hi; st++)
            {
                if (st == 0) { list.Add(new KeyValuePair<int, int>(0, BestForwardOption(s))); continue; }
                foreach (int k in AllowedOptions(s))
                    if (Works(s, st, k))
                        list.Add(new KeyValuePair<int, int>(st, k));
            }
            // Held up with no trim that works there (its sheets have no rope, say): it stays as it is.
            if (list.Count == 0)
                list.Add(new KeyValuePair<int, int>(s.Lo, s.CurrentOption >= 0 ? s.CurrentOption : BestForwardOption(s)));
            return list;
        }

        /// <summary>Option k at hoist step st is a setting the sail can hold (see <see cref="SailPlanOption.MinStep"/>).</summary>
        private static bool Works(SailPlanSail s, int st, int k) =>
            st == 0 || k < 0 || (s.OptionFixed && k == s.CurrentOption)
            || ((!s.Options[k].OutOfReach || k == s.CurrentOption) && st >= s.Options[k].MinStep);

        private static IEnumerable<int> AllowedOptions(SailPlanSail s)
        {
            if (s.OptionFixed) { yield return s.CurrentOption; yield break; }
            for (int k = 0; k < s.Options.Count; k++) yield return k;
        }

        private static SailPlan Top(SailPlanProblem p)
        {
            int n = p.Sails.Count;
            var steps = new int[n];
            var opts = new int[n];
            for (int i = 0; i < n; i++)
            {
                steps[i] = p.Sails[i].Hi;
                opts[i] = BestForwardOption(p.Sails[i]);
            }
            return Evaluate(p, steps, opts);
        }

        /// <summary>
        /// The plan with every sail at a setting it can hold: a trim set below its <see cref="SailPlanOption.MinStep"/>
        /// is swapped for the most-drive trim that works there, or the sail is struck if none does.
        /// </summary>
        private static SailPlan Legal(SailPlanProblem p, SailPlan plan)
        {
            int[] steps = null, opts = null;
            for (int i = 0; i < plan.Steps.Length; i++)
            {
                var s = p.Sails[i];
                if (Works(s, plan.Steps[i], plan.Options[i])) continue;
                if (steps == null) { steps = (int[])plan.Steps.Clone(); opts = (int[])plan.Options.Clone(); }
                int best = -1;
                foreach (int k in AllowedOptions(s))
                    if (Works(s, steps[i], k) && (best < 0 || s.Options[k].Forward > s.Options[best].Forward)) best = k;
                if (best >= 0) opts[i] = best;
                else steps[i] = Math.Max(0, s.Lo);
            }
            return steps == null ? plan : Evaluate(p, steps, opts);
        }

        private static SailPlan Clamp(SailPlanProblem p, SailPlan plan)
        {
            var steps = (int[])plan.Steps.Clone();
            var opts = (int[])plan.Options.Clone();
            for (int i = 0; i < steps.Length; i++)
            {
                var s = p.Sails[i];
                steps[i] = Math.Max(s.Lo, Math.Min(s.Hi, steps[i]));
                if (s.OptionFixed) opts[i] = s.CurrentOption;
            }
            return Evaluate(p, steps, opts);
        }

        // Greedy fill from the lowest allowed hoists: repeatedly take the single step (one sail up a quarter, possibly
        // with a different trim) that adds the most drive per unit of extra heel and keeps the plan within its limits.
        private static SailPlan Greedy(SailPlanProblem p)
        {
            int n = p.Sails.Count;
            var steps = new int[n];
            var opts = new int[n];
            for (int i = 0; i < n; i++)
            {
                var s = p.Sails[i];
                steps[i] = s.Lo;
                opts[i] = BestRatioOption(s);
            }
            var plan = Evaluate(p, steps, opts);
            for (int guard = 0; guard < n * Steps * 4 + 8; guard++)
            {
                SailPlan pick = null;
                double pickScore = double.NegativeInfinity;
                double v0 = Violation(p, plan);
                for (int i = 0; i < n; i++)
                {
                    var s = p.Sails[i];
                    if (plan.Steps[i] >= s.Hi) continue;
                    foreach (int k in AllowedOptions(s))
                    {
                        if (!Works(s, plan.Steps[i] + 1, k)) continue;
                        var t = With(p, plan, i, plan.Steps[i] + 1, k);
                        double v = Violation(p, t);
                        if (v > Math.Max(v0, 0) + Eps) continue;
                        double dF = t.Forward - plan.Forward;
                        if (dF <= Eps && v >= v0 - Eps) continue;
                        double dH = t.Heel - plan.Heel;
                        // Less violation first; then free drive; then drive per unit of heel.
                        double score = v0 > Eps ? (v0 - v) * 1e6 + dF
                            : dH <= Eps ? 1e12 + dF
                            : dF / dH;
                        if (score > pickScore) { pickScore = score; pick = t; }
                    }
                }
                if (pick == null) break;
                plan = pick;
            }
            return plan;
        }

        private static int BestRatioOption(SailPlanSail s)
        {
            if (s.OptionFixed) return s.CurrentOption;
            int best = -1;
            double bestRatio = double.NegativeInfinity;
            for (int k = 0; k < s.Options.Count; k++)
            {
                var o = s.Options[k];
                double heel = o.HeelMomentOn(s);
                double r = heel <= Eps ? (o.Forward > 0 ? double.PositiveInfinity : o.Forward) : o.Forward / heel;
                if (r > bestRatio) { bestRatio = r; best = k; }
            }
            return best;
        }

        private static SailPlan With(SailPlanProblem p, SailPlan plan, int i, int step, int option)
        {
            var steps = (int[])plan.Steps.Clone();
            var opts = (int[])plan.Options.Clone();
            steps[i] = step;
            opts[i] = option;
            return Evaluate(p, steps, opts);
        }

        // Local search: best improving move among single steps (any option), option swaps, and one sail up with
        // another down, until none improves.
        private static SailPlan Polish(SailPlanProblem p, SailPlan plan)
        {
            int n = p.Sails.Count;
            var choices = new List<KeyValuePair<int, int>>[n];
            for (int i = 0; i < n; i++) choices[i] = Choices(p.Sails[i]);
            var made = Made(p, choices);
            for (int guard = 0; guard < 200; guard++)
            {
                SailPlan best = plan;
                for (int i = 0; i < n; i++)
                {
                    var s = p.Sails[i];
                    for (int st = s.Lo; st <= s.Hi; st++)
                        foreach (int k in AllowedOptions(s))
                        {
                            if (st == plan.Steps[i] && k == plan.Options[i]) continue;
                            if (!Works(s, st, k)) continue;
                            var t = With(p, plan, i, st, k);
                            if (Better(p, t, best)) best = t;
                        }
                }
                // Pairs: every hoist and trim of two sails at once. One up and one down trades heel between them; a
                // trim swap on one frees heel for the other; both up keeps the yaw moment in its band when sails fore
                // and aft must move together.
                var steps = (int[])plan.Steps.Clone();
                var opts = (int[])plan.Options.Clone();
                double bestV = Violation(p, best), bestF = best.Forward;
                int bi = -1, bj = -1, bsi = 0, bki = 0, bsj = 0, bkj = 0;
                for (int i = 0; i < n; i++)
                    for (int j = i + 1; j < n; j++)
                    {
                        var beside = new double[(Steps + 1) * (Steps + 1)][];
                        for (int a = 0; a < choices[i].Count; a++)
                            for (int b = 0; b < choices[j].Count; b++)
                            {
                                var ci = choices[i][a];
                                var cj = choices[j][b];
                                int hoists = ci.Key * (Steps + 1) + cj.Key;
                                var rest = beside[hoists];
                                if (rest == null)
                                {
                                    steps[i] = ci.Key;
                                    steps[j] = cj.Key;
                                    beside[hoists] = rest = Beside(p, steps, opts, i, j);
                                }
                                double[] mi = made[i][a], mj = made[j][b];
                                double f = rest[0] + rest[3] * mi[0] + rest[4] * mj[0];
                                double h = rest[1] + rest[3] * mi[1] + rest[4] * mj[1];
                                double y = rest[2] + rest[3] * mi[2] + rest[4] * mj[2];
                                double v = Violation(p, h, y);
                                bool better = (v > Eps || bestV > Eps) && Math.Abs(v - bestV) > Eps ? v < bestV : f > bestF + Eps;
                                if (better)
                                {
                                    bestV = v; bestF = f;
                                    bi = i; bj = j; bsi = ci.Key; bki = ci.Value; bsj = cj.Key; bkj = cj.Value;
                                }
                            }
                        steps[i] = plan.Steps[i];
                        steps[j] = plan.Steps[j];
                    }
                if (bi >= 0)
                {
                    steps[bi] = bsi; opts[bi] = bki;
                    steps[bj] = bsj; opts[bj] = bkj;
                    best = Evaluate(p, steps, opts);
                }
                if (ReferenceEquals(best, plan)) break;
                plan = best;
            }
            return plan;
        }

        // Put back, one at a time, any sail whose change gains less than KeepFraction of the plan's drive, as long as
        // the plan stays within its limits (or, if the best plan is not feasible, gets no further out).
        private static SailPlan RevertIdle(SailPlanProblem p, SailPlan plan, SailPlan present)
        {
            int n = p.Sails.Count;
            // All reverts together may give up at most KeepFraction of the best plan's drive.
            double floor = plan.Forward - Math.Abs(plan.Forward) * KeepFraction;
            bool changed = true;
            while (changed)
            {
                changed = false;
                SailPlan bestRevert = null;
                for (int i = 0; i < n; i++)
                {
                    var s = p.Sails[i];
                    int st = Math.Max(s.Lo, Math.Min(s.Hi, present.Steps[i]));
                    int k = s.OptionFixed ? s.CurrentOption : present.Options[i];
                    if (plan.Steps[i] == st && (plan.Options[i] == k || st == 0)) continue;
                    if (!Works(s, st, k)) continue;
                    var t = With(p, plan, i, st, k);
                    if (Violation(p, t) > Violation(p, plan) + Eps) continue;
                    if (t.Forward < floor) continue;
                    if (bestRevert == null || t.Forward > bestRevert.Forward) bestRevert = t;
                }
                if (bestRevert != null)
                {
                    plan = bestRevert;
                    changed = true;
                }
            }
            return plan;
        }
    }
}
