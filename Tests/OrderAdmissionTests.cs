using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>One order per dimension, queued per claim (docs/SailOrderDimensions.md), against a fake roster.</summary>
    [TestFixture]
    public class OrderAdmissionTests
    {
        private sealed class Order : CrewTask
        {
            private readonly string _label;
            private readonly object[] _dims;
            public object Winch;
            public object[] AlsoClaims = Array.Empty<object>();
            public bool CanReplace = true;

            public Order(string label, object winch, params object[] dims)
            {
                _label = label;
                Winch = winch;
                _dims = dims;
            }

            public override string Label => _label;
            public override int Priority => 90;
            public override bool TakenInOrder => true;
            public override IEnumerable<object> Claims => (Winch == null ? Array.Empty<object>() : new[] { Winch }).Concat(AlsoClaims);
            public override IEnumerable<object> Dimensions => _dims;
            public override bool Replaceable => CanReplace;
            public override bool CanBeDoneBy(ICrewMember m) => true;
            protected override void OnBegin() => StartWorking();
            public void Done() => Complete();
        }

        private CrewCore _core;
        private TaskBoard _board;
        private FakeRoster _roster;

        // A lateen's two winches and its settings.
        private readonly object _reefWinch = "reef winch", _sheetWinch = "sheet winch";
        private readonly object _reef = "reef", _pitch = "pitch", _sheet = "sheet", _ease = "ease";

        [SetUp]
        public void SetUp()
        {
            _core = new CrewCore(new ManualClock());
            _board = _core.Tasks;
            _roster = new FakeRoster();
            _board.Roster = _roster;
        }

        private OrderAdmission Give(Order order, CommandSource source)
        {
            using (_core.Commands.Begin(source, "test.order"))
                return _board.SubmitOrder(order);
        }

        private static CommandSource Player => CommandSource.Player("test");

        // As the plugin claims them: a rope order its winch, a pitch or ease order only its setting, a dip both.
        [Test]
        public void ALateensSettingsAreWorkedTogetherButNotDuringADip()
        {
            var halyard = new Order("raise halyard", _reefWinch, _reef);
            var pitch = new Order("increase pitch", _pitch, _pitch);
            var ease = new Order("decrease ease", _ease, _ease);
            var sheet = new Order("sheet in", _sheetWinch, _sheet);
            var dip = new Order("dip", _reefWinch, "dip") { AlsoClaims = new[] { _pitch } };
            foreach (var o in new[] { halyard, pitch, ease, sheet, dip })
                Assert.That(Give(o, Player).Accepted, Is.True, o.Label);
            foreach (var name in new[] { "a", "b", "c", "d", "e" })
                _roster.Add(name);

            _board.Assign();
            foreach (var o in new[] { halyard, pitch, ease, sheet })
                Assert.That(o.Status, Is.EqualTo(CrewTaskStatus.Working), o.Label);
            Assert.That(dip.Status, Is.EqualTo(CrewTaskStatus.Open), "waits for the halyard and the pitch");

            halyard.Done();
            _board.Tick(1);
            _board.Assign();
            Assert.That(dip.Status, Is.EqualTo(CrewTaskStatus.Open), "still waits for the pitch");

            pitch.Done();
            _board.Tick(1);
            _board.Assign();
            Assert.That(dip.Status, Is.EqualTo(CrewTaskStatus.Working));

            var pitchAgain = new Order("pitch again", _pitch, _pitch);
            Give(pitchAgain, Player);
            _board.Assign();
            Assert.That(pitchAgain.Status, Is.EqualTo(CrewTaskStatus.Open), "the dip has the pitch");
        }

        [Test]
        public void DifferentDimensionsOnOneWinchQueueOldestFirst()
        {
            var halyard = new Order("raise halyard", _reefWinch, _reef);
            var pitch = new Order("increase pitch", _reefWinch, _pitch);
            var ease = new Order("decrease ease", _sheetWinch, _ease);
            var sheet = new Order("sheet in", _sheetWinch, _sheet);
            foreach (var o in new[] { halyard, pitch, ease, sheet })
                Assert.That(Give(o, Player).Accepted, Is.True, o.Label);
            Assert.That(_board.Tasks.Count, Is.EqualTo(4));

            _roster.Add("a"); _roster.Add("b"); _roster.Add("c");
            _board.Assign();
            Assert.That(halyard.Status, Is.EqualTo(CrewTaskStatus.Working), "first on the reef winch");
            Assert.That(ease.Status, Is.EqualTo(CrewTaskStatus.Working), "first on the sheet winch");
            Assert.That(pitch.Status, Is.EqualTo(CrewTaskStatus.Open), "waits for the halyard");
            Assert.That(sheet.Status, Is.EqualTo(CrewTaskStatus.Open), "waits for the ease");

            halyard.Done();
            _board.Tick(1);
            _board.Assign();
            Assert.That(pitch.Status, Is.EqualTo(CrewTaskStatus.Working), "then the pitch");
        }

        [Test]
        public void NewerOrderOnADimensionReplacesTheOlder()
        {
            var raise = new Order("raise halyard", _reefWinch, _reef);
            var lower = new Order("lower halyard", _reefWinch, _reef);
            Give(raise, Player);
            var admission = Give(lower, Player);
            Assert.That(admission.Accepted, Is.True);
            Assert.That(admission.Replaced, Is.EquivalentTo(new[] { raise }));
            Assert.That(raise.Result?.Outcome, Is.EqualTo(CrewTaskOutcome.Cancelled));
            Assert.That(lower.Status, Is.EqualTo(CrewTaskStatus.Open));
        }

        [Test]
        public void RunningOrderIsReplacedToo()
        {
            var raise = new Order("raise halyard", _reefWinch, _reef);
            Give(raise, Player);
            _roster.Add("a");
            _board.Assign();
            Assert.That(raise.Status, Is.EqualTo(CrewTaskStatus.Working));
            Give(new Order("lower halyard", _reefWinch, _reef), Player);
            Assert.That(raise.Status, Is.EqualTo(CrewTaskStatus.Finished));
        }

        [Test]
        public void AutomaticOrderNeverReplacesTheCaptains()
        {
            var captain = new Order("Halyard Full", _reefWinch, _reef);
            Give(captain, Player);
            var standing = new Order("Standing Order Halyard", _reefWinch, _reef);
            var admission = Give(standing, CommandSource.StandingOrders);
            Assert.That(admission.Accepted, Is.False);
            Assert.That(admission.RefusedBy, Is.SameAs(captain));
            Assert.That(captain.Status, Is.EqualTo(CrewTaskStatus.Open), "untouched");
            Assert.That(_board.Tasks, Has.No.Member(standing));
        }

        [Test]
        public void CaptainReplacesAutomaticAndNewerStandingOrderReplacesOlder()
        {
            var first = new Order("Stbd Close pitch", _reefWinch, _pitch);
            Give(first, CommandSource.StandingOrders);
            var second = new Order("Stbd Beam pitch", _reefWinch, _pitch);
            Assert.That(Give(second, CommandSource.StandingOrders).Accepted, Is.True);
            Assert.That(first.Status, Is.EqualTo(CrewTaskStatus.Finished));
            var trim = new Order("auto-trim pitch", _reefWinch, _pitch);
            Assert.That(Give(trim, CommandSource.AutoTrim).Accepted, Is.False, "auto-trim yields to standing orders");
            Assert.That(Give(new Order("Yard Pitch Vertical", _reefWinch, _pitch), Player).Accepted, Is.True);
            Assert.That(second.Status, Is.EqualTo(CrewTaskStatus.Finished));
        }

        [Test]
        public void TheReportedCase_HalyardQueuesBehindAStandingPitchOrder()
        {
            var standingPitch = new Order("Standing Order Yard Pitch", _reefWinch, _pitch);
            Give(standingPitch, CommandSource.StandingOrders);
            _roster.Add("a"); _roster.Add("b");
            _board.Assign();
            var full = new Order("Halyard Full", _reefWinch, _reef);
            var admission = Give(full, Player);
            Assert.That(admission.Accepted, Is.True, "a different dimension: accepted");
            Assert.That(admission.Replaced, Is.Empty);
            Assert.That(standingPitch.Status, Is.EqualTo(CrewTaskStatus.Working), "the standing order carries on");
            _board.Assign();
            Assert.That(full.Status, Is.EqualTo(CrewTaskStatus.Open), "and the halyard waits for the winch");
        }

        [Test]
        public void UnreplaceableWorkIsWaitedFor()
        {
            var dip = new Order("Dip Yard", _reefWinch, "dip", _reef, _pitch) { CanReplace = false };
            Give(dip, CommandSource.AutoTrim);
            var pitch = new Order("Yard Pitch Vertical", _reefWinch, _pitch);
            var admission = Give(pitch, Player);
            Assert.That(admission.Accepted, Is.True);
            Assert.That(admission.WaitsBehind, Is.EquivalentTo(new[] { dip }));
            Assert.That(dip.Status, Is.Not.EqualTo(CrewTaskStatus.Finished), "the dip is not cancelled");
        }

        [Test]
        public void RefusalOnOneDimensionCancelsNothing()
        {
            var autoSheet = new Order("auto sheet", _sheetWinch, _sheet);
            Give(autoSheet, CommandSource.StandingOrders);
            Give(new Order("captain ease", _sheetWinch, _ease), Player);
            var both = new Order("standing sheet+ease", _sheetWinch, _sheet, _ease);
            Assert.That(Give(both, CommandSource.StandingOrders).Accepted, Is.False);
            Assert.That(autoSheet.Status, Is.EqualTo(CrewTaskStatus.Open), "the refused order replaced nothing");
        }

        [Test]
        public void OrdersWithoutDimensionsNeverConflict()
        {
            Give(new Order("bail", null), Player);
            Assert.That(Give(new Order("bail again", null), Player).Accepted, Is.True);
            Assert.That(_board.Tasks.Count, Is.EqualTo(2));
        }
    }
}
