using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The heel-limited sail plan (docs/HeelLimitedTrim.md): optimality, limits, eligibility, hysteresis.</summary>
    [TestFixture]
    public class SailPlannerTests
    {
        // ------------------------------------------------------------------ the dhow measured 2026-12-07

        // Medium dhow, true wind 17.6 m/s, apparent 43 deg. Per sail, at full hoist: forward = unamplified forward ×
        // area; side = unamplified side × area × 1.5. Heel arm = windcenter height + 0.4 (the hull's centre of mass).
        private static SailPlanSail Sail(string name, double area, double heelArm, double yawArm, int step, params (string n, double f, double s)[] opts) =>
            new SailPlanSail
            {
                Name = name, HeelArm = heelArm, YawArm = yawArm, CurrentStep = step, CurrentOption = 0,
                Options = opts.Select(o => new SailPlanOption(o.n, o.f * area, o.s * area * 1.5)).ToList(),
            };

        private static SailPlanProblem Dhow(bool staysailsSet)
        {
            var p = new SailPlanProblem();
            p.Sails.Add(Sail("jib", 64.5, 9.8, 12.1, 2, ("max", 8.39, 11.72)));
            p.Sails.Add(Sail("main", 159.3, 13.2, -0.3, 2, ("max", 17.08, 25.92), ("flat", 14.16, 15.07)));
            p.Sails.Add(Sail("mizzen", 85.9, 9.8, -10.6, 1, ("max", 14.10, 16.64), ("flat", 13.10, 14.09)));
            var inner = Sail("inner jib", 35.3, 7.6, 9.7, staysailsSet ? 1 : 0, ("max", 7.60, 11.92));
            var mid = Sail("mid staysail", 64.5, 7.5, -4.0, staysailsSet ? 1 : 0, ("max", 7.45, 11.59));
            inner.CaptainFurled = mid.CaptainFurled = !staysailsSet;
            p.Sails.Add(inner);
            p.Sails.Add(mid);
            return p;
        }

        [Test]
        public void TheDhowGetsMoreDriveForTheSameHeel()
        {
            foreach (bool set in new[] { true, false })
            {
                var p = Dhow(set);
                var present = SailPlanner.Present(p);
                p.HeelBudget = present.Heel;
                var plan = SailPlanner.Solve(p);
                TestContext.WriteLine((set ? "staysails set: " : "staysails furled: ") + present.Describe(p) + "  ->  " + plan.Describe(p));

                Assert.That(plan.Feasible, Is.True);
                Assert.That(plan.Heel, Is.LessThanOrEqualTo(p.HeelBudget + 1e-6));
                Assert.That(plan.Forward, Is.GreaterThan(present.Forward * (set ? 1.25 : 1.10)), "re-allocating beats reefing");
                Assert.That(plan.Options[1], Is.EqualTo(1), "the main is flattened, not just reefed");
                Assert.That(plan.Steps[2], Is.EqualTo(SailPlanner.Steps), "the low, efficient mizzen goes to full");
                Assert.That(plan.Unconstrained, Is.False, "the limit binds");
                if (!set)
                {
                    Assert.That(plan.Steps[3], Is.EqualTo(0), "the Captain furled the inner jib");
                    Assert.That(plan.Steps[4], Is.EqualTo(0), "the Captain furled the mid staysail");
                }
            }
        }

        [Test]
        public void WithNoLimitEverySailGoesUpAtMaxForward()
        {
            var p = Dhow(true);
            var plan = SailPlanner.Solve(p);
            Assert.That(plan.Unconstrained, Is.True);
            Assert.That(plan.Steps, Is.All.EqualTo(SailPlanner.Steps));
            Assert.That(plan.Options[1], Is.EqualTo(0), "the main at its max-forward trim");
        }

        // ------------------------------------------------------------------ eligibility and locks

        [Test]
        public void ACaptainFurledSailIsNeverSetEvenWhenItIsTheBestSail()
        {
            var p = new SailPlanProblem { HeelBudget = 1000 };
            p.Sails.Add(new SailPlanSail { Name = "great", HeelArm = 1, CaptainFurled = true, Options = { new SailPlanOption("x", 100, 1) } });
            p.Sails.Add(new SailPlanSail { Name = "poor", HeelArm = 10, CurrentStep = 2, Options = { new SailPlanOption("x", 10, 10) } });
            var plan = SailPlanner.Solve(p);
            Assert.That(plan.Steps[0], Is.EqualTo(0));
            Assert.That(plan.Steps[1], Is.GreaterThan(0));
        }

        [Test]
        public void AStruckSailMayBeSetAgain()
        {
            // At 0 but struck by the First Officer: CaptainFurled is false, so the plan may set it.
            var p = new SailPlanProblem { HeelBudget = 1000 };
            p.Sails.Add(new SailPlanSail { Name = "struck", HeelArm = 1, CurrentStep = 0, Options = { new SailPlanOption("x", 100, 1) } });
            Assert.That(SailPlanner.Solve(p).Steps[0], Is.EqualTo(SailPlanner.Steps));
        }

        [Test]
        public void ATrimOutOfReachIsNeverPlannedButThePresentOneStays()
        {
            var p = new SailPlanProblem { HeelBudget = 1000 };
            p.Sails.Add(new SailPlanSail
            {
                Name = "main", HeelArm = 1, CurrentStep = 4, CurrentOption = 1,
                Options = { new SailPlanOption("far", 100, 1) { OutOfReach = true }, new SailPlanOption("present", 50, 1) { OutOfReach = true }, new SailPlanOption("near", 70, 1) },
            });
            var plan = SailPlanner.Solve(p);
            Assert.That(plan.Options[0], Is.EqualTo(2), "the best trim within reach");
            Assert.That(plan.Steps[0], Is.EqualTo(4));

            p.Sails[0].Options.RemoveAt(2);
            plan = SailPlanner.Solve(p);
            Assert.That(plan.Steps[0], Is.EqualTo(4), "not struck for want of a trim");
            Assert.That(plan.Options[0], Is.Not.EqualTo(0));
        }

        [Test]
        public void HeldSailsAndLockedTrimsStayPut()
        {
            var p = Dhow(true);
            p.HeelBudget = SailPlanner.Present(p).Heel;
            p.Sails[1].MinStep = p.Sails[1].MaxStep = 2;   // the Captain is on the main halyard
            p.Sails[1].TrimLocked = true;                    // and its sheet
            var plan = SailPlanner.Solve(p);
            Assert.That(plan.Steps[1], Is.EqualTo(2));
            Assert.That(plan.Options[1], Is.EqualTo(0));
            Assert.That(plan.Heel, Is.LessThanOrEqualTo(p.HeelBudget + 1e-6), "the rest of the plan works around it");
        }

        [Test]
        public void ImpossibleLimitGivesTheLeastHeelPlanMarkedInfeasible()
        {
            var p = Dhow(true);
            p.Sails[1].MinStep = 3;   // held high: even everything else struck cannot meet a tiny budget
            p.HeelBudget = 1;
            var plan = SailPlanner.Solve(p);
            Assert.That(plan.Feasible, Is.False);
            Assert.That(plan.Steps[1], Is.EqualTo(3));
            Assert.That(plan.Steps.Where((s, i) => i != 1), Is.All.EqualTo(0), "everything else struck");
            Assert.That(plan.Options[1], Is.EqualTo(1), "and the held sail at its least-heel trim");
        }

        // ------------------------------------------------------------------ balance and hysteresis

        [Test]
        public void YawBandKeepsTheCentreOfEffortNearTheReference()
        {
            var p = Dhow(true);
            var present = SailPlanner.Present(p);
            p.HeelBudget = present.Heel;
            var loose = SailPlanner.Solve(p);
            p.YawReference = present.Yaw;
            p.YawBand = Math.Abs(loose.Yaw - present.Yaw) * 0.3;
            var plan = SailPlanner.Solve(p);
            Assert.That(plan.Feasible, Is.True);
            Assert.That(Math.Abs(plan.Yaw - present.Yaw), Is.LessThanOrEqualTo(p.YawBand + 1e-6));
            Assert.That(plan.Forward, Is.LessThanOrEqualTo(loose.Forward + 1e-6), "a tighter band can only cost drive");
        }

        [Test]
        public void SmallGainsDoNotReplaceAFeasiblePlan()
        {
            var p = Dhow(true);
            var present = SailPlanner.Present(p);
            p.HeelBudget = present.Heel * 1.5;
            var a = SailPlanner.Evaluate(p, present.Steps, present.Options);
            var steps = (int[])present.Steps.Clone();
            steps[4] = 2;  // a little more staysail: a small gain
            var b = SailPlanner.Evaluate(p, steps, present.Options);
            Assume.That(b.Forward > a.Forward && b.Forward < a.Forward * (1 + SailPlanner.ReplaceFraction));
            Assert.That(SailPlanner.ShouldReplace(p, a, b), Is.False);

            p.HeelBudget = present.Heel * 0.5;   // now the present plan heels too much
            var c = SailPlanner.Solve(p);
            Assert.That(SailPlanner.ShouldReplace(p, SailPlanner.Evaluate(p, present.Steps, present.Options), c), Is.True);
        }

        [Test]
        public void SailsThatNeedNotChangeAreLeftAlone()
        {
            // A generous budget the present plan already meets: the plan only changes sails for real gains.
            var p = Dhow(true);
            var present = SailPlanner.Present(p);
            p.HeelBudget = double.PositiveInfinity;
            var plan = SailPlanner.Solve(p);
            for (int i = 0; i < plan.Steps.Length; i++)
                if (plan.Steps[i] != present.Steps[i] || plan.Options[i] != present.Options[i])
                {
                    var back = (int[])plan.Steps.Clone();
                    var backOpts = (int[])plan.Options.Clone();
                    back[i] = present.Steps[i];
                    backOpts[i] = present.Options[i];
                    var reverted = SailPlanner.Evaluate(p, back, backOpts);
                    Assert.That(reverted.Forward, Is.LessThan(plan.Forward * (1 - SailPlanner.KeepFraction) + 1e-6),
                        p.Sails[i].Name + " changed for less than the keep fraction");
                }
        }

        // ------------------------------------------------------------------ option frontier

        [Test]
        public void FrontierKeepsTheEndsAndDropsDominatedTrims()
        {
            var s = new SailPlanSail { Name = "main", HeelArm = 10 };
            var opts = new List<SailPlanOption>
            {
                new SailPlanOption("max", 100, 50),      // most drive
                new SailPlanOption("dominated", 90, 55), // less drive, more heel than max
                new SailPlanOption("mid", 80, 30),
                new SailPlanOption("flat", 60, 15),      // best ratio
                new SailPlanOption("luffing", -1, 2),    // no drive
                new SailPlanOption("between", 70, 22),
            };
            var keep = SailPlanOptions.Frontier(opts, s, maxCount: 3);
            Assert.That(keep.Select(i => opts[i].Name), Is.EqualTo(new[] { "max", "mid", "flat" }));

            var withPresent = SailPlanOptions.Frontier(opts, s, maxCount: 3, keep: 1);
            Assert.That(withPresent, Does.Contain(1), "the present trim is kept even when dominated");
            Assert.That(withPresent, Does.Contain(0).And.Contain(3));
        }

        [Test]
        public void FrontierUsesEachTrimsOwnArm()
        {
            // Same forces, but the high-pitch trim's force acts higher (a Breathing Lateens yard): more heel.
            var s = new SailPlanSail { Name = "lateen", HeelArm = 10 };
            var opts = new List<SailPlanOption>
            {
                new SailPlanOption("low yard", 100, 40) { HeelArm = 9 },
                new SailPlanOption("high yard", 100, 40) { HeelArm = 12 },
            };
            var keep = SailPlanOptions.Frontier(opts, s, maxCount: 4);
            Assert.That(keep, Is.EqualTo(new[] { 0 }));
        }

        [Test]
        public void ATrimThatCollapsesWhenDeeplyReefedIsNotPlannedThere()
        {
            // A high-pitched lateen: the best drive per heel, but only from half hoist up (the slack-sheet cliff).
            var p = new SailPlanProblem();
            var s = new SailPlanSail { Name = "lateen", HeelArm = 10, CurrentStep = 0 };
            s.Options.Add(new SailPlanOption("high", 100, 10) { MinStep = 2 });
            s.Options.Add(new SailPlanOption("low", 60, 12));
            p.Sails.Add(s);
            p.HeelBudget = 30;   // room for 1/4 of either: 1/4 high would be 25 drive, but it does not hold there
            var plan = SailPlanner.Solve(p);
            Assert.That(plan.Steps[0], Is.EqualTo(1));
            Assert.That(s.Options[plan.Options[0]].Name, Is.EqualTo("low"));
        }

        [Test]
        public void ASailWithNoTrimsHeldUpDoesNotStopThePlan([Values] bool allowExact)
        {
            // What SailPlanBuilder.HoldAsIs makes of a sail whose sheets have no rope: as it is, nothing to choose.
            var p = Dhow(true);
            p.Sails[1].Options.Clear();
            p.Sails[1].CurrentOption = -1;
            p.Sails[1].MinStep = p.Sails[1].MaxStep = p.Sails[1].CurrentStep;

            p.HeelBudget = SailPlanner.Present(p).Heel;
            var plan = SailPlanner.Solve(p, allowExact);

            Assert.That(plan.Steps[1], Is.EqualTo(p.Sails[1].CurrentStep), "held where it is");
            Assert.That(plan.Feasible, Is.True);
            Assert.That(plan.Forward, Is.GreaterThan(0), "the others are still planned");
        }

        [Test]
        public void ASailHeldBelowWhereItsTrimsWorkDoesNotStopThePlan()
        {
            var p = Dhow(true);
            var mizzen = p.Sails[2];
            foreach (var o in mizzen.Options) o.MinStep = 2;
            mizzen.MinStep = mizzen.MaxStep = mizzen.CurrentStep;   // 1

            var plan = SailPlanner.Solve(p);
            Assert.That(plan.Steps[2], Is.EqualTo(1));
            Assert.That(plan.Options[2], Is.EqualTo(mizzen.CurrentOption));
        }

        // ------------------------------------------------------------------ optimality on random rigs

        [Test]
        public void SmallRigsAreSolvedExactly()
        {
            // Up to ExactLimit plans the solver enumerates: it matches brute force, less at most the reverts' allowance,
            // even with balance bands so tight that only a sliver of plans is feasible.
            var rng = new Random(20261207);
            for (int c = 0; c < 300; c++)
            {
                var p = RandomRig(rng, rng.Next(2, 6), maxOptions: 3);
                long plans = p.Sails.Aggregate(1L, (a, s) => a * (s.CaptainFurled ? 1 : 1 + Math.Max(0, s.MaxStep - s.MinStep + 1) * s.Options.Count));
                if (plans > SailPlanner.ExactLimit) continue;   // the search's case (LocalSearchComesWithin...)
                var top = SailPlanner.Solve(new SailPlanProblem { Sails = p.Sails, Occlusion = p.Occlusion });
                p.HeelBudget = top.Heel * (0.15 + 0.8 * rng.NextDouble());
                if (rng.NextDouble() < 0.4)
                {
                    p.YawReference = top.Yaw * rng.NextDouble();
                    p.YawBand = Math.Abs(top.Yaw) * (0.05 + 0.3 * rng.NextDouble());
                }
                var best = BruteForce(p);
                var plan = SailPlanner.Solve(p);
                if (best == null)
                {
                    Assert.That(plan.Feasible, Is.False, "case " + c);
                    continue;
                }
                Assert.That(plan.Feasible, Is.True, "case " + c);
                Assert.That(plan.Forward, Is.GreaterThanOrEqualTo(best.Forward * (1 - SailPlanner.KeepFraction) - 1e-6),
                    "case " + c + ": " + plan.Describe(p) + "  vs  " + best.Describe(p));
            }
        }

        [Test]
        public void LocalSearchComesWithinTwoPercentOfBruteForce()
        {
            // The search big rigs use, on rigs small enough to check. Balance bands as the planner sets them: about a
            // metre of centre-of-effort movement (here 5-30% of the rig's total yaw lever).
            var rng = new Random(20261207);
            int cases = 400, worse = 0, checkedCases = 0;
            double worst = 1, sum = 0;
            for (int c = 0; c < cases; c++)
            {
                var p = RandomRig(rng, rng.Next(2, 6), maxOptions: 3);
                var top = SailPlanner.Solve(new SailPlanProblem { Sails = p.Sails, Occlusion = p.Occlusion });
                p.HeelBudget = top.Heel * (0.15 + 0.8 * rng.NextDouble());
                if (rng.NextDouble() < 0.3)
                {
                    double lever = p.Sails.Sum(s => s.Options.Max(o => o.Side) * Math.Abs(s.YawArm));
                    p.YawReference = top.Yaw * rng.NextDouble();
                    p.YawBand = lever * (0.05 + 0.25 * rng.NextDouble());
                }

                var best = BruteForce(p);
                var plan = SailPlanner.Solve(p, allowExact: false);
                if (best == null)
                {
                    Assert.That(plan.Feasible, Is.False, "case " + c + ": no feasible plan exists");
                    continue;
                }
                Assert.That(plan.Feasible, Is.True, "case " + c + ": a feasible plan exists: " + best.Describe(p));
                double ratio = best.Forward <= 1e-9 ? 1 : plan.Forward / best.Forward;
                sum += ratio;
                checkedCases++;
                worst = Math.Min(worst, ratio);
                if (ratio < 0.98) worse++;
                if (ratio <= 0.95)
                    TestContext.WriteLine("case " + c + " " + ratio.ToString("P1") + " budget " + p.HeelBudget.ToString("F0")
                        + (p.YawReference.HasValue ? " yaw " + p.YawReference.Value.ToString("F0") + "±" + p.YawBand.ToString("F0") : "")
                        + "\n  plan " + plan.Describe(p) + "\n  best " + best.Describe(p));
                Assert.That(ratio, Is.GreaterThan(0.95), "case " + c);
            }
            TestContext.WriteLine($"mean {sum / Math.Max(1, checkedCases):P2} of optimal, worst {worst:P2}, {worse} of {cases} below 98%");
            Assert.That(worse, Is.LessThanOrEqualTo(cases / 50), "at most 2% of rigs below 98% of optimal");
        }

        [Test]
        public void MoreBudgetNeverGivesLessDrive()
        {
            var rng = new Random(7);
            for (int c = 0; c < 100; c++)
            {
                var p = RandomRig(rng, rng.Next(2, 7), maxOptions: 3);
                foreach (var s in p.Sails) s.CurrentStep = 0;   // no present plan to stay near
                var top = SailPlanner.Solve(new SailPlanProblem { Sails = p.Sails, Occlusion = p.Occlusion });
                double last = 0;
                for (int k = 1; k <= 10; k++)
                {
                    p.HeelBudget = top.Heel * k / 10.0;
                    var plan = SailPlanner.Solve(p);
                    if (!plan.Feasible) continue;   // held sails can make small budgets impossible
                    Assert.That(plan.Heel, Is.LessThanOrEqualTo(p.HeelBudget + 1e-6));
                    Assert.That(plan.Forward, Is.GreaterThanOrEqualTo(last * 0.98), "case " + c + " budget " + k + "/10");
                    last = Math.Max(last, plan.Forward);
                }
            }
        }

        [Test]
        public void RigsSolveQuickly()
        {
            // The dhow (exhaustive) and a brig-sized rig: a dozen sails, three trims each (local search).
            var dhow = Dhow(true);
            dhow.HeelBudget = SailPlanner.Present(dhow).Heel;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            SailPlanner.Solve(dhow);
            double dhowMs = sw.Elapsed.TotalMilliseconds;

            var rng = new Random(12);
            var p = RandomRig(rng, 12, maxOptions: 3);
            foreach (var s in p.Sails) { s.MinStep = 0; s.MaxStep = SailPlanner.Steps; s.CaptainFurled = false; }
            var top = SailPlanner.Solve(new SailPlanProblem { Sails = p.Sails, Occlusion = p.Occlusion });
            p.HeelBudget = top.Heel * 0.5;
            sw.Restart();
            var plan = SailPlanner.Solve(p);
            double bigMs = sw.Elapsed.TotalMilliseconds;
            TestContext.WriteLine($"dhow {dhowMs:F1} ms; 12 sails {bigMs:F1} ms: {plan.Describe(p)}");
            Assert.That(plan.Feasible, Is.True);
            Assert.That(dhowMs, Is.LessThan(100), "a planning tick");
            Assert.That(bigMs, Is.LessThan(250), "a planning tick");
        }

        [Test]
        public void ExhaustiveLimitPicksTheSearchForBigRigs()
        {
            // Plans per rig: (1 + steps × trims) per sail, multiplied over the sails.
            long Plans(int sails, int trims) => (long)Math.Pow(1 + SailPlanner.Steps * trims, sails);
            Assert.That(Plans(5, 2), Is.LessThan(SailPlanner.ExactLimit), "the dhow's 5 sails with 2 trims each");
            Assert.That(Plans(12, 3), Is.GreaterThan(SailPlanner.ExactLimit));
        }

        private static SailPlanProblem RandomRig(Random rng, int n, int maxOptions)
        {
            var p = new SailPlanProblem();
            for (int i = 0; i < n; i++)
            {
                var s = new SailPlanSail
                {
                    Name = "s" + i,
                    HeelArm = 4 + 12 * rng.NextDouble(),
                    YawArm = -12 + 24 * rng.NextDouble(),
                    CurrentStep = rng.Next(0, SailPlanner.Steps + 1),
                    CaptainFurled = rng.NextDouble() < 0.1,
                };
                double area = 30 + 150 * rng.NextDouble();
                int k = rng.Next(1, maxOptions + 1);
                for (int o = 0; o < k; o++)
                {
                    double f = (0.3 + rng.NextDouble()) * area;
                    double side = (0.3 + 1.2 * rng.NextDouble()) * area;
                    s.Options.Add(new SailPlanOption("o" + o, f, side)
                    {
                        MinStep = rng.NextDouble() < 0.15 ? 2 : 0,
                        HeelArm = rng.NextDouble() < 0.2 ? s.HeelArm * (0.8 + 0.4 * rng.NextDouble()) : (double?)null,
                    });
                }
                s.CurrentOption = rng.Next(-1, k);
                if (rng.NextDouble() < 0.1) { s.MinStep = s.MaxStep = s.CaptainFurled ? 0 : s.CurrentStep; }
                p.Sails.Add(s);
            }
            if (rng.NextDouble() < 0.5)
            {
                p.Occlusion = new double[n, n];
                for (int j = 0; j < n; j++)
                    for (int i = 0; i < n; i++)
                        if (i != j && rng.NextDouble() < 0.3)
                            p.Occlusion[j, i] = 0.4 * rng.NextDouble();
            }
            return p;
        }

        // Every combination of allowed hoist and option; the feasible one with the most drive, or null.
        private static SailPlan BruteForce(SailPlanProblem p)
        {
            int n = p.Sails.Count;
            var choices = new List<(int step, int opt)>[n];
            for (int i = 0; i < n; i++)
            {
                var s = p.Sails[i];
                choices[i] = new List<(int, int)>();
                int lo = s.CaptainFurled ? 0 : s.MinStep, hi = s.CaptainFurled ? 0 : Math.Max(lo, s.MaxStep);
                for (int st = lo; st <= hi; st++)
                    for (int k = 0; k < s.Options.Count; k++)
                    {
                        if (s.TrimLocked && s.CurrentOption >= 0 && k != s.CurrentOption) continue;
                        if (st == 0 && k > 0) continue;   // options don't matter for a struck sail
                        if (st > 0 && st < s.Options[k].MinStep && !(s.TrimLocked && k == s.CurrentOption)) continue;
                        choices[i].Add((st, k));
                    }
            }
            SailPlan best = null;
            var idx = new int[n];
            var steps = new int[n];
            var opts = new int[n];
            while (true)
            {
                for (int i = 0; i < n; i++) { steps[i] = choices[i][idx[i]].step; opts[i] = choices[i][idx[i]].opt; }
                var plan = SailPlanner.Evaluate(p, steps, opts);
                if (plan.Feasible && (best == null || plan.Forward > best.Forward)) best = plan;
                int d = 0;
                while (d < n && ++idx[d] >= choices[d].Count) { idx[d] = 0; d++; }
                if (d == n) break;
            }
            return best;
        }
    }

    /// <summary>The first guess at her stiffness, and its correction.</summary>
    [TestFixture]
    public class StiffnessSeedTests
    {
        // 480 per degree; her heel follows the moment over about 8 s (trim.heel_limit_crew, 2026-12-23).
        private static double? FirstGuess(Func<int, double> wind, int seconds, out StiffnessSeed seed, Func<int, bool> steady = null)
        {
            seed = new StiffnessSeed();
            double heel = wind(0) * 100 / 480;
            for (int t = 0; t < seconds; t++)
            {
                double moment = wind(t) * 100;
                heel += (moment / 480 - heel) / 8;
                seed.Sample(t, wind(t), moment, heel, steady == null || steady(t));
                if (seed.First.HasValue) return seed.First;
            }
            return null;
        }

        [Test]
        public void AWindThatJustRoseTeachesNothingUntilHerHeelHasCaughtUp()
        {
            // At 9 m/s she heels under 2 degrees: nothing to read before the wind rises.
            double? k = FirstGuess(t => t < 100 ? 9 : 36, 200, out _);
            Assert.That(k, Is.Not.Null);
            Assert.That(k.Value, Is.EqualTo(480).Within(8).Percent);
        }

        [Test]
        public void PastTheLimitABadGuessIsLoweredThoughThePilotWeaves()
        {
            Assert.That(FirstGuess(t => 36, 60, out var seed, t => t % 9 != 0), Is.Null, "never ten steady seconds");
            Assert.That(seed.Softer(697).Value, Is.EqualTo(480).Within(3).Percent);
            Assert.That(seed.Softer(500), Is.Null, "near enough");
            Assert.That(seed.Softer(300), Is.Null, "only ever lowered");
        }
    }

    /// <summary>When reefs are looked at again between trim rounds.</summary>
    [TestFixture]
    public class ReefRecoveryTests
    {
        private static void Blow(ReefRecovery r, ref double t, double seconds, double wind, double room = 15)
        {
            for (int i = 0; i < seconds; i++, t++) r.Sample(t, wind, 15, room);
        }

        [Test]
        public void LooksAgainWhenTheWindHasEased()
        {
            var r = new ReefRecovery();
            double t = 0;
            Blow(r, ref t, 60, 27);
            r.Reefed();
            Blow(r, ref t, 300, 27);
            Assert.That(r.Eased, Is.False, "it blows as hard");
            Blow(r, ref t, 5, 15);
            Assert.That(r.Eased, Is.False, "a lull");
            Blow(r, ref t, 120, 18);
            Assert.That(r.Eased, Is.True);
        }

        [Test]
        public void ATackThatPutsTheListToWindwardIsAnEasing()
        {
            var r = new ReefRecovery();
            double t = 0;
            Blow(r, ref t, 60, 25, room: 9);
            r.Reefed();
            Blow(r, ref t, 120, 25, room: 21);
            Assert.That(r.Eased, Is.True);
        }

        [Test]
        public void ReefsThatHadToStayWaitForAFurtherEasing()
        {
            var r = new ReefRecovery();
            double t = 0;
            Blow(r, ref t, 60, 27);
            r.Reefed();
            Blow(r, ref t, 300, 20);
            r.HeldBack();
            Assert.That(r.Eased, Is.False);
            Blow(r, ref t, 300, 19);
            Assert.That(r.Eased, Is.False);
            Blow(r, ref t, 300, 14);
            Assert.That(r.Eased, Is.True);
        }

        [Test]
        public void AfterALoadItStartsFromHowItBlows()
        {
            var r = new ReefRecovery();
            double t = 0;
            Assert.That(r.Eased, Is.False);
            Blow(r, ref t, 60, 20);
            Assert.That(r.Eased, Is.False);
            Blow(r, ref t, 300, 12);
            Assert.That(r.Eased, Is.True);
        }
    }

    /// <summary>Turning a Max heel into a moment budget: learned stiffness, heel feedback, gusts.</summary>
    [TestFixture]
    public class HeelBudgetEstimatorTests
    {
        // Sails a boat whose heel is moment / trueK (times an optional nonlinearity) with wave noise, for some minutes.
        private static void Sail(HeelBudgetEstimator e, ref double t, double minutes, double moment, double trueK,
                                 Random rng, double wind = 15, double gust = 0, bool steady = true, bool binding = false,
                                 double heelScale = 1)
        {
            for (int i = 0; i < minutes * 60; i++, t++)
            {
                double w = wind + gust * (rng.NextDouble() < 0.25 ? 1 : 0);
                double heel = moment / trueK * heelScale + 2 * (rng.NextDouble() - 0.5);
                e.Sample(t, w, moment, heel, steady, binding);
            }
        }

        [Test]
        public void LearnsStiffnessFromSteadySailing()
        {
            var e = new HeelBudgetEstimator();
            var rng = new Random(1);
            double t = 0;
            Assert.That(e.Budget(15), Is.Null, "nothing learned yet");
            Sail(e, ref t, 10, 50000, 4000, rng);
            Assert.That(e.Stiffness, Is.EqualTo(4000).Within(4).Percent);
            Assert.That(e.Budget(15).Value, Is.EqualTo(60000).Within(5).Percent);
        }

        [Test]
        public void UnsteadyOrUprightWindowsTeachNothing()
        {
            var e = new HeelBudgetEstimator();
            var rng = new Random(2);
            double t = 0;
            Sail(e, ref t, 5, 50000, 4000, rng, steady: false);
            Sail(e, ref t, 5, 3000, 4000, rng);   // under a degree of heel: waves dominate
            Assert.That(e.Windows, Is.EqualTo(0));
        }

        [Test]
        public void AnUnsteadyMomentRestartsTheWindowAtOnce()
        {
            var e = new HeelBudgetEstimator();
            var rng = new Random(5);
            double t = 0;
            Sail(e, ref t, 0.5, 50000, 4000, rng);
            e.Sample(t++, 15, 50000, 12.5, steady: false, limitBinding: false);   // a wave slews her, or a trim
            Sail(e, ref t, 1.05, 50000, 4000, rng);
            Assert.That(e.Windows, Is.EqualTo(1), "learned a minute after the upset, not at the end of the spoiled window plus a minute");
        }

        [Test]
        public void FeedbackBringsAHeelierHullOntoTheLimit()
        {
            // The learned stiffness came from gentle heel; this hull heels 40% more than linear near the limit.
            var e = new HeelBudgetEstimator();
            e.Restore(4000, 10);
            e.TargetHeel = 15;
            var rng = new Random(3);
            double t = 0;
            double heel = 0;
            for (int round = 0; round < 30; round++)
            {
                double budget = e.Budget(15).Value;
                Sail(e, ref t, 1, budget, 4000, rng, steady: true, binding: true, heelScale: 1.4);
                heel = budget / 4000 * 1.4;
            }
            Assert.That(heel, Is.EqualTo(15).Within(1.5), "settles within the feedback deadband");
            Assert.That(e.Correction, Is.LessThan(1.0));
        }

        [Test]
        public void GustsShrinkTheBudget()
        {
            var e = new HeelBudgetEstimator();
            e.Restore(4000, 10);
            var rng = new Random(4);
            double t = 0;
            Sail(e, ref t, 2, 40000, 4000, rng, wind: 15, gust: 0);
            double calm = e.Budget(15).Value;
            Sail(e, ref t, 2, 40000, 4000, rng, wind: 15, gust: 6);
            Assert.That(e.GustFactor, Is.GreaterThan(1.2));
            Assert.That(e.Budget(15).Value, Is.LessThan(calm / 1.2));
        }

        [Test]
        public void ALastingChangeOfWindIsNotAGust()
        {
            var e = new HeelBudgetEstimator();
            e.Restore(4000, 10);
            var rng = new Random(5);
            double t = 0;
            Sail(e, ref t, 2, 40000, 4000, rng, wind: 30, gust: 0);
            Sail(e, ref t, 1, 16000, 1600, rng, wind: 12, gust: 0);
            Assert.That(e.GustFactor, Is.LessThan(1.05), "a drop from 30 to 12 m/s");
            Sail(e, ref t, 3, 40000, 4000, rng, wind: 30, gust: 0);
            Assert.That(e.GustFactor, Is.LessThan(1.05), "back up, once the mean has caught up");
        }

        [Test]
        public void ASuddenRiseOfWindIsNotAGust()
        {
            // Live: a step from 12 to 36 m/s read as gusts x1.5 for two minutes, and the First Officer over-reefed, then
            // shook the reefs out as the "gusts" passed.
            var e = new HeelBudgetEstimator();
            e.Restore(4000, 10);
            var rng = new Random(6);
            double t = 0;
            Sail(e, ref t, 2, 16000, 1600, rng, wind: 12, gust: 0);
            for (int s = 0; s < 120; s += 5)
            {
                Sail(e, ref t, 5 / 60.0, 40000, 4000, rng, wind: 36, gust: 0);
                Assert.That(e.GustFactor, Is.LessThan(1.05), (s + 5) + " s after the rise");
            }
        }

        [Test]
        public void AListIsNotTheSailsDoing()
        {
            // The medium dhow, 2026-12-23: 6 degrees of list to starboard. On either tack the sails heel her the same.
            foreach (double list in new[] { 6.0, -6.0 })
            {
                var e = new HeelBudgetEstimator();
                var rng = new Random(7);
                for (int t = 0; t < 600; t++)
                    e.Sample(t, 15, 1000, 1000 / 125.0 + list + 2 * (rng.NextDouble() - 0.5), true, false, list);
                Assert.That(e.Stiffness, Is.EqualTo(125).Within(4).Percent, "list " + list);
                Assert.That(e.Budget(15, list).Value, Is.EqualTo(125 * (15 - list)).Within(5).Percent, "list " + list);
            }
        }

        [Test]
        public void SheMayLeanToWindwardAndStillTeach()
        {
            var e = new HeelBudgetEstimator();
            for (int t = 0; t < 130; t++)
                e.Sample(t, 12, 625, -2, true, false, -7);
            Assert.That(e.Windows, Is.EqualTo(2));
            Assert.That(e.Stiffness, Is.EqualTo(125).Within(1).Percent);
        }

        [Test]
        public void AListPastTheLimitLeavesTheSailsSomething()
        {
            var e = new HeelBudgetEstimator();
            e.Restore(100, 5);
            Assert.That(e.Budget(5, 9).Value, Is.EqualTo(100).Within(1e-6));
        }

        [Test]
        public void RestoreKeepsOrForgets()
        {
            var e = new HeelBudgetEstimator();
            e.Restore(3500, 4);
            Assert.That(e.Stiffness, Is.EqualTo(3500).Within(1e-6));
            e.Restore(3500, 0);
            Assert.That(e.Budget(10), Is.Null);
            e.Restore(double.NaN, 5);
            Assert.That(e.Windows, Is.EqualTo(0));
        }
    }
}
