using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Gaffs that shed a ringtail and a topsail on one reef line: their pictures' panels, and how they are planned.</summary>
    [TestFixture]
    public class StagedGaffTests
    {
        private static readonly float[] Steps = { 0f, 0.25f, 0.5f, 0.75f, 1f };

        [Test]
        public void TheTopsailComesDownFirst()
        {
            Assert.That(Steps.Select(s => StagedGaffs.TopsailSet(StagedGaff.Topsail, s)), Is.EqualTo(new[] { false, false, false, false, true }));
            Assert.That(Steps.Any(s => StagedGaffs.RingtailSet(StagedGaff.Topsail, s)), Is.False);
            Assert.That(StagedGaffs.Main(StagedGaff.Topsail, 0.75f), Is.EqualTo(1f));
            Assert.That(StagedGaffs.Main(StagedGaff.Topsail, 0.5f), Is.LessThan(1f));
        }

        [Test]
        public void TheRingtailComesDownBeforeTheTopsail()
        {
            Assert.That(Steps.Select(s => StagedGaffs.RingtailSet(StagedGaff.Ringtail, s)), Is.EqualTo(new[] { false, false, false, false, true }));
            Assert.That(Steps.Select(s => StagedGaffs.TopsailSet(StagedGaff.Ringtail, s)), Is.EqualTo(new[] { false, false, false, true, true }));
            Assert.That(StagedGaffs.Main(StagedGaff.Ringtail, 0.5f), Is.EqualTo(1f));
            Assert.That(StagedGaffs.Main(StagedGaff.Ringtail, 0.25f), Is.LessThan(1f));
        }

        [Test]
        public void EveryStepHasItsOwnTipAndOrdinarySailsHaveNone()
        {
            foreach (var gaff in new[] { StagedGaff.Topsail, StagedGaff.Ringtail })
                Assert.That(Steps.Select(s => StagedGaffs.Tip(gaff, s)).Distinct().Count(), Is.EqualTo(5));
            Assert.That(StagedGaffs.Tip(StagedGaff.None, 0.5f), Is.Null);
        }

        // Shares and heights as measured for a Topsail Gaff Mk.A.
        private static SailPlanSail MarkA(int step, bool staged = true)
        {
            var o = new SailPlanOption { Forward = 100, Side = 100 };
            if (staged)
                o.Stages = new[] { new SailPlanStage(), Stage(0.37, 7), Stage(0.42, 7), Stage(0.73, 7), Stage(1, 10) };
            var s = new SailPlanSail { HeelArm = 10, CurrentStep = step, CurrentOption = 0 };
            s.Options.Add(o);
            return s;
        }

        private static SailPlanStage Stage(double share, double arm) => new SailPlanStage { Share = share, HeelArm = arm };

        private static SailPlan At(SailPlanSail s, int step)
        {
            var p = new SailPlanProblem();
            p.Sails.Add(s);
            s.CurrentStep = step;
            return SailPlanner.Present(p);
        }

        [Test]
        public void AStagedSailMakesWhatItsPanelsMake()
        {
            Assert.That(At(MarkA(4), 4).Heel, Is.EqualTo(1000).Within(1e-6));
            Assert.That(At(MarkA(4), 3).Forward, Is.EqualTo(73).Within(1e-6));
            Assert.That(At(MarkA(4), 3).Heel, Is.EqualTo(511).Within(1e-6));
            Assert.That(At(MarkA(4), 0).Heel, Is.EqualTo(0));
            Assert.That(At(MarkA(4, staged: false), 3).Heel, Is.EqualTo(750).Within(1e-6), "an ordinary sail is unchanged");
        }

        [Test]
        public void StrikingTheTopsailMeetsABudgetAnOrdinarySailWouldReefDeeperFor()
        {
            int Solved(bool staged)
            {
                var p = new SailPlanProblem { HeelBudget = 600 };
                p.Sails.Add(MarkA(4, staged));
                return SailPlanner.Solve(p).Steps[0];
            }
            Assert.That(Solved(true), Is.EqualTo(3));
            Assert.That(Solved(false), Is.EqualTo(2));
        }

        [Test]
        public void GoingUpSkipsAStepThatAddsNothing()
        {
            Assert.That(MarkA(1).StepUp(), Is.EqualTo(3));
            Assert.That(MarkA(2).StepUp(), Is.EqualTo(3));
            Assert.That(MarkA(0).StepUp(), Is.EqualTo(1));
            Assert.That(MarkA(4).StepUp(), Is.EqualTo(4));
            Assert.That(MarkA(1, staged: false).StepUp(), Is.EqualTo(2));
        }
    }
}
