using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    // The task contract and scheduler (architecture step 4), against a fake roster: no game.

    internal sealed class FakeMember : ICrewMember
    {
        public FakeMember(string id, string role = "Deckhand") { Id = id; Name = id; Role = role; }
        public string Id { get; }
        public string Name { get; }
        public string Role { get; }
        public CrewTask Busy;   // board task
        public bool Elsewhere;  // busy with work the board does not own
    }

    internal sealed class FakeRoster : ICrewRoster
    {
        public readonly List<FakeMember> Crew = new List<FakeMember>();
        public IEnumerable<ICrewMember> Members => Crew;
        public bool IsFree(ICrewMember m) => ((FakeMember)m).Busy == null && !((FakeMember)m).Elsewhere;
        public void Occupy(ICrewMember m, CrewTask t) { Assert.That(IsFree(m), "occupied a busy crewman"); ((FakeMember)m).Busy = t; }
        public void Release(ICrewMember m, CrewTask t) { if (((FakeMember)m).Busy == t) ((FakeMember)m).Busy = null; }
        public FakeMember Add(string id, string role = "Deckhand") { var m = new FakeMember(id, role); Crew.Add(m); return m; }
    }

    internal sealed class FakeTask : CrewTask
    {
        private readonly string _label;
        public FakeTask(string label, int priority = 0, int crew = 1, string role = "Deckhand", Func<ICrewMember, double> cost = null, object claim = null)
        {
            _label = label; P = priority; N = crew; RoleNeeded = role; CostOf = cost; Claim = claim;
        }
        public int P, N;
        public string RoleNeeded;
        public Func<ICrewMember, double> CostOf;
        public Func<ICrewMember, int, double> SlotCostOf;
        public override double EstimateCost(ICrewMember m, int slot) => SlotCostOf?.Invoke(m, slot) ?? EstimateCost(m);
        public object Claim;
        public bool CanPreempt = true;
        public override bool Preemptible => CanPreempt;
        public bool Urgent;
        public override bool PreemptsAtAnyPriority => Urgent;
        public bool Waits;
        public override bool NeverPreempts => Waits;
        public bool InOrder;
        public override bool TakenInOrder => InOrder;
        public bool WorkImmediately = true;
        public int Ticks;
        public bool SlowCancel;
        public CrewTaskResult? CancelRequested;
        public bool FinishedHookRan;

        public override string Label => _label;
        public override int Priority => P;
        public override int CrewNeeded => N;
        public int? Wanted;
        public override int CrewWanted => Wanted ?? N;
        public override IEnumerable<object> Claims => Claim == null ? Array.Empty<object>() : new[] { Claim };
        public override bool CanBeDoneBy(ICrewMember m) => m.Role == RoleNeeded;
        public override double EstimateCost(ICrewMember m) => CostOf?.Invoke(m) ?? 0;
        public bool Instant;
        protected override void OnBegin() { if (WorkImmediately) StartWorking(); if (Instant) Complete(); }
        protected override void OnTick(double dt) => Ticks++;
        public string ExpireWith;
        public int WaitingTicks;
        protected override void OnWaiting(double dt) { WaitingTicks++; if (ExpireWith != null) Fail(ExpireWith); }
        protected override void OnCancel(CrewTaskResult why) { CancelRequested = why; if (!SlowCancel) Finish(why); }
        protected override void OnFinished() => FinishedHookRan = true;
        public void Done() => Complete();
        public bool Release(ICrewMember m) => LetGo(m);
        public void Safe() => Finish(PendingCancel.Value);
        public void Arrive() => StartWorking();
        public void MoveAgain() => StartPositioning();
    }

    [TestFixture]
    public class TaskBoardTests
    {
        private CrewCore _core;
        private TaskBoard _board;
        private FakeRoster _roster;
        private List<ICrewEvent> _events;

        [SetUp]
        public void SetUp()
        {
            _core = new CrewCore(new ManualClock());
            _board = _core.Tasks;
            _roster = new FakeRoster();
            _board.Roster = _roster;
            _events = new List<ICrewEvent>();
            _core.Events.Published += _events.Add;
        }

        private List<string> Seen<T>() where T : ICrewEvent => _events.OfType<T>().Select(e => e.ToString()).ToList();

        [Test]
        public void SubmitRecordsIssuerFromTheCurrentCommand()
        {
            FakeTask t;
            using (_core.Commands.Begin(CommandSource.Player("Maintenance"), "maintenance.bail"))
                t = _board.Submit(new FakeTask("Bail"));
            Assert.That(t.Id, Is.EqualTo(1));
            Assert.That(t.Issuer.ToString(), Is.EqualTo("Player:Maintenance"));
            Assert.That(t.Status, Is.EqualTo(CrewTaskStatus.Open));
            Assert.That(_events.OfType<TaskCreated>().Single().Issuer, Is.EqualTo("Player:Maintenance"));
            var traced = _core.Trace.Since(0).Where(r => r.Payload is TaskCreated).Single();
            Assert.That(traced.CommandId, Is.EqualTo(1), "the task's creation is attributed to the command");
        }

        [Test]
        public void HighestPriorityFirstThenCheapest()
        {
            var near = _roster.Add("near");
            var far = _roster.Add("far");
            double Dist(ICrewMember m) => m == near ? 1 : 10;
            var swab = _board.Submit(new FakeTask("Swab", priority: 10, cost: Dist));
            var bail = _board.Submit(new FakeTask("Bail", priority: 70, cost: Dist));
            _board.Assign();
            Assert.That(bail.Assigned.Single(), Is.SameAs(near), "the urgent task gets the closest crewman");
            Assert.That(swab.Assigned.Single(), Is.SameAs(far));
            Assert.That(Seen<TaskAssigned>(), Is.EqualTo(new[] { "#2 Bail -> near", "#1 Swab -> far" }));
        }

        [Test]
        public void OnlyFreeCapableCrewAreAssigned()
        {
            _roster.Add("pilot", "Pilot");
            var busy = _roster.Add("busy");
            busy.Elsewhere = true;
            var t = _board.Submit(new FakeTask("Bail"));
            _board.Assign();
            Assert.That(t.Status, Is.EqualTo(CrewTaskStatus.Open));
            busy.Elsewhere = false;
            _board.Assign();
            Assert.That(t.Assigned.Single(), Is.SameAs(busy));
            Assert.That(t.Status, Is.EqualTo(CrewTaskStatus.Working));
        }

        [Test]
        public void TeamTasksWaitForEnoughCrew()
        {
            var a = _roster.Add("a");
            var t = _board.Submit(new FakeTask("Square trim", crew: 2));
            _board.Assign();
            Assert.That(t.Status, Is.EqualTo(CrewTaskStatus.Open));
            var b = _roster.Add("b");
            _board.Assign();
            Assert.That(t.Assigned, Is.EquivalentTo(new[] { a, b }));
            Assert.That(a.Busy, Is.SameAs(t));
            Assert.That(b.Busy, Is.SameAs(t));
        }

        [Test]
        public void TeamTasksTakeTheWantedCrewWhenFreeAndStartWithTheFewest()
        {
            var a = _roster.Add("a");
            var b = _roster.Add("b");
            var c = _roster.Add("c");
            var gun = _board.Submit(new FakeTask("Serve the gun", crew: 2) { Wanted = 4 });
            _board.Assign();
            Assert.That(gun.Assigned, Is.EqualTo(new[] { a, b, c }), "three of four: everyone free");
            var d = _roster.Add("d");
            _board.Assign();
            Assert.That(gun.Assigned.Count, Is.EqualTo(3), "a team isn't topped up once it has started");
            Assert.That(d.Busy, Is.Null);
        }

        [Test]
        public void TeamTasksBelowTheFewestStillWait()
        {
            _roster.Add("a");
            var gun = _board.Submit(new FakeTask("Serve the gun", crew: 2) { Wanted = 4 });
            _board.Assign();
            Assert.That(gun.Status, Is.EqualTo(CrewTaskStatus.Open));
        }

        [Test]
        public void ClaimsKeepTwoTasksOffOneThing()
        {
            _roster.Add("a");
            _roster.Add("b");
            var winch = new object();
            var first = _board.Submit(new FakeTask("Trim", claim: winch));
            var second = _board.Submit(new FakeTask("Halyard", claim: winch));
            _board.Assign();
            Assert.That(first.Status, Is.EqualTo(CrewTaskStatus.Working));
            Assert.That(second.Status, Is.EqualTo(CrewTaskStatus.Open), "the winch is claimed");
            first.Done();
            _board.Tick(1);
            _board.Assign();
            Assert.That(second.Status, Is.EqualTo(CrewTaskStatus.Working));
        }

        [Test]
        public void FinishingReleasesCrewAndPrunes()
        {
            var a = _roster.Add("a");
            var t = _board.Submit(new FakeTask("Bail"));
            _board.Assign();
            _board.Tick(1);
            Assert.That(t.Ticks, Is.EqualTo(1));
            t.Done();
            Assert.That(a.Busy, Is.Null);
            Assert.That(t.Result.Value.Outcome, Is.EqualTo(CrewTaskOutcome.Completed));
            Assert.That(t.FinishedHookRan);
            _board.Tick(1);
            Assert.That(_board.Tasks, Is.Empty);
            Assert.That(Seen<TaskStatusChanged>(), Is.EqualTo(new[] { "#1 Bail: Open -> Positioning", "#1 Bail: Positioning -> Working" }));
            Assert.That(Seen<TaskFinished>(), Is.EqualTo(new[] { "#1 Bail Completed" }));
        }

        [Test]
        public void CancellingAnOpenTaskFinishesItAtOnce()
        {
            var t = _board.Submit(new FakeTask("Swab"));
            _board.Cancel(t, "player");
            Assert.That(t.Status, Is.EqualTo(CrewTaskStatus.Finished));
            Assert.That(t.Result.Value.ToString(), Is.EqualTo("Cancelled (player)"));
            Assert.That(t.CancelRequested, Is.Null, "nothing to wind down");
        }

        [Test]
        public void ASlowCancelKeepsTheCrewUntilSafe()
        {
            var a = _roster.Add("a");
            var t = _board.Submit(new FakeTask("Haul") { SlowCancel = true });
            _board.Assign();
            _board.Cancel(t);
            Assert.That(t.Cancelling);
            Assert.That(t.Status, Is.EqualTo(CrewTaskStatus.Working));
            Assert.That(a.Busy, Is.SameAs(t), "still carrying the cargo back");
            t.Safe();
            Assert.That(t.Status, Is.EqualTo(CrewTaskStatus.Finished));
            Assert.That(a.Busy, Is.Null);
        }

        [Test]
        public void ReleasingAMemberAbandonsTheirTasks()
        {
            var a = _roster.Add("a");
            var t = _board.Submit(new FakeTask("Bail"));
            _board.Assign();
            _board.ReleaseMember(a, "crewman fired");
            Assert.That(t.Result.Value.ToString(), Is.EqualTo("Abandoned (crewman fired)"));
            Assert.That(a.Busy, Is.Null);
        }

        [Test]
        public void HigherPriorityWorkPreemptsLowerAndGetsTheCrew()
        {
            var a = _roster.Add("a");
            var swab = _board.Submit(new FakeTask("Swab", priority: 10));
            _board.Assign();
            Assert.That(swab.Status, Is.EqualTo(CrewTaskStatus.Working));

            var bail = _board.Submit(new FakeTask("Bail", priority: 70));
            _board.Assign();
            Assert.That(swab.Result.Value.ToString(), Is.EqualTo("Abandoned (preempted by Bail)"));
            Assert.That(a.Busy, Is.Null);
            _board.Tick(1);
            _board.Assign();
            Assert.That(bail.Assigned.Single(), Is.SameAs(a));
        }

        [Test]
        public void NoPreemptionWithoutAPriorityGapOrWhenDisabled()
        {
            _roster.Add("a");
            var first = _board.Submit(new FakeTask("Bail", priority: 70));
            _board.Assign();
            var second = _board.Submit(new FakeTask("Bail again", priority: 70));
            _board.Assign();
            Assert.That(first.Status, Is.EqualTo(CrewTaskStatus.Working), "equal priority never preempts");

            var urgent = _board.Submit(new FakeTask("Pay out", priority: 100));
            _board.PreemptionEnabled = false;
            _board.Assign();
            Assert.That(first.Status, Is.EqualTo(CrewTaskStatus.Working));
            Assert.That(urgent.Status, Is.EqualTo(CrewTaskStatus.Open));
            Assert.That(second.Status, Is.EqualTo(CrewTaskStatus.Open));
        }

        [Test]
        public void BelowThePreemptionThresholdWorkWaitsUnlessUrgent()
        {
            var a = _roster.Add("a");
            _board.PreemptFromPriority = 90;
            var cargo = _board.Submit(new FakeTask("Load cargo", priority: 20));
            _board.Assign();

            var lantern = _board.Submit(new FakeTask("Light lantern", priority: 30));
            _board.Assign();
            Assert.That(cargo.Status, Is.EqualTo(CrewTaskStatus.Working), "below the threshold: no preemption");
            Assert.That(lantern.Status, Is.EqualTo(CrewTaskStatus.Open), "it waits for the crewman");

            var bail = _board.Submit(new FakeTask("Bail", priority: 70) { Urgent = true });
            _board.Assign();
            Assert.That(cargo.Result.Value.ToString(), Is.EqualTo("Abandoned (preempted by Bail)"), "urgent work still preempts");
            _board.Tick(1);
            _board.Assign();
            Assert.That(bail.Assigned.Single(), Is.SameAs(a));
            Assert.That(lantern.Status, Is.EqualTo(CrewTaskStatus.Open));
        }

        [Test]
        public void WorkThatNeverPreemptsRanksFirstButWaits()
        {
            var a = _roster.Add("a");
            _board.PreemptFromPriority = 90;
            var sail = _board.Submit(new FakeTask("Haul in", priority: 90) { InOrder = true });
            _board.Assign();

            var throwLine = _board.Submit(new FakeTask("Moor", priority: 95) { Waits = true });
            var nextSail = _board.Submit(new FakeTask("Sheet in", priority: 90) { InOrder = true });
            _board.Assign();
            Assert.That(sail.Status, Is.EqualTo(CrewTaskStatus.Working), "running sail work is not interrupted");
            Assert.That(throwLine.Status, Is.EqualTo(CrewTaskStatus.Open));

            sail.Done();
            _board.Tick(1);
            _board.Assign();
            Assert.That(throwLine.Assigned.Single(), Is.SameAs(a), "the line is thrown before the next sail order");
            Assert.That(nextSail.Status, Is.EqualTo(CrewTaskStatus.Open));
        }

        [Test]
        public void PreemptionDoesNotTakeCrewTheTaskCannotUse()
        {
            _roster.Add("pilot", "Pilot");
            var helm = _board.Submit(new FakeTask("Helm", priority: 5, role: "Pilot"));
            _board.Assign();
            var bail = _board.Submit(new FakeTask("Bail", priority: 70));
            _board.Assign();
            Assert.That(helm.Status, Is.EqualTo(CrewTaskStatus.Working), "a pilot cannot bail");
            Assert.That(bail.Status, Is.EqualTo(CrewTaskStatus.Open));
        }

        [Test]
        public void PreemptionWaitsForASlowVictimInsteadOfTakingAnother()
        {
            var a = _roster.Add("a");
            var b = _roster.Add("b");
            var haul = _board.Submit(new FakeTask("Haul", priority: 20) { SlowCancel = true });
            var swab = _board.Submit(new FakeTask("Swab", priority: 10));
            _board.Assign();
            var bail = _board.Submit(new FakeTask("Bail", priority: 70));
            _board.Assign();
            Assert.That(swab.Result.Value.Outcome, Is.EqualTo(CrewTaskOutcome.Abandoned), "the lowest-priority task goes first");
            Assert.That(haul.Cancelling, Is.False);

            // Same again, but the only victim is slow to stop: the next passes must not take another task.
            var c = _roster.Add("c");
            var bail2 = _board.Submit(new FakeTask("Bail 2", priority: 70));
            _board.Assign(); // bail takes the freed crewman; bail2 takes c
            var bail3 = _board.Submit(new FakeTask("Bail 3", priority: 70));
            _board.Assign();
            Assert.That(haul.Cancelling, Is.True, "haul is the only lower-priority work left");
            _board.Assign();
            _board.Assign();
            Assert.That(new[] { bail, bail2 }.All(t => t.Status == CrewTaskStatus.Working));
            Assert.That(bail3.Status, Is.EqualTo(CrewTaskStatus.Open), "still waiting for the haul to set its cargo down");
            haul.Safe();
            _board.Tick(1);
            _board.Assign();
            Assert.That(bail3.Status, Is.EqualTo(CrewTaskStatus.Working));
            Assert.That(new[] { a, b, c }.All(m => m.Busy != null));
        }

        [Test]
        public void ALowerPriorityClaimHolderGivesWayToHigherPriorityWork()
        {
            _roster.Add("a");
            _roster.Add("b");
            var winch = new object();
            var trim = _board.Submit(new FakeTask("Trim", priority: 60, claim: winch));
            var swab = _board.Submit(new FakeTask("Swab", priority: 10));
            _board.Assign();
            var halyard = _board.Submit(new FakeTask("Halyard", priority: 80, claim: winch));
            _board.Assign();
            Assert.That(trim.Result.Value.ToString(), Is.EqualTo("Abandoned (preempted by Halyard)"), "the trim holds the winch the halyard needs");
            Assert.That(swab.Status, Is.EqualTo(CrewTaskStatus.Working), "the swab holds nothing the halyard needs");
            _board.Tick(1);
            _board.Assign();
            Assert.That(halyard.Status, Is.EqualTo(CrewTaskStatus.Working));
        }

        [Test]
        public void QueuedOrdersRunInTheOrderGivenWithoutPreemptingEachOther()
        {
            // The command wheel, one deckhand: pitch front, pitch rear, sheet front, sheet rear. The rear tasks sit nearer.
            var a = _roster.Add("a");
            double Near(ICrewMember m) => 1;
            double Far(ICrewMember m) => 10;
            var pitchFront = _board.Submit(new FakeTask("Pitch front", priority: 90, cost: Far, claim: "front halyard") { InOrder = true });
            _board.Assign();
            var pitchRear = _board.Submit(new FakeTask("Pitch rear", priority: 90, cost: Near, claim: "rear halyard") { InOrder = true });
            var sheetFront = _board.Submit(new FakeTask("Sheet front", priority: 90, cost: Far, claim: "front sheet") { InOrder = true });
            var sheetRear = _board.Submit(new FakeTask("Sheet rear", priority: 90, cost: Near, claim: "rear sheet") { InOrder = true });
            _board.Assign();
            Assert.That(pitchFront.Status, Is.EqualTo(CrewTaskStatus.Working), "no sail order preempts another");

            var order = new List<FakeTask> { pitchFront };
            foreach (var _ in new[] { 1, 2, 3 })
            {
                ((FakeTask)a.Busy).Done();
                _board.Tick(1);
                _board.Assign();
                order.Add((FakeTask)a.Busy);
            }
            Assert.That(order, Is.EqualTo(new[] { pitchFront, pitchRear, sheetFront, sheetRear }), "first come, first served, not nearest first");
        }

        [Test]
        public void QueuedOrdersStillPreemptLowerPriorityWork()
        {
            _roster.Add("a");
            var winch = new object();
            var trim = _board.Submit(new FakeTask("Trim", priority: 60, claim: winch));
            _board.Assign();
            var sheet = _board.Submit(new FakeTask("Sheet", priority: 90, claim: winch) { InOrder = true });
            _board.Assign();
            Assert.That(trim.Result.Value.ToString(), Is.EqualTo("Abandoned (preempted by Sheet)"));
            _board.Tick(1);
            _board.Assign();
            Assert.That(sheet.Status, Is.EqualTo(CrewTaskStatus.Working));
        }

        [Test]
        public void AHigherPriorityClaimHolderKeepsItsClaim()
        {
            _roster.Add("a");
            _roster.Add("b");
            var winch = new object();
            var halyard = _board.Submit(new FakeTask("Halyard", priority: 80, claim: winch));
            var swab = _board.Submit(new FakeTask("Swab", priority: 10));
            _board.Assign();
            var trim = _board.Submit(new FakeTask("Trim", priority: 60, claim: winch));
            _board.Assign();
            Assert.That(swab.Status, Is.EqualTo(CrewTaskStatus.Working), "freeing a deckhand would not free the winch");
            Assert.That(halyard.Status, Is.EqualTo(CrewTaskStatus.Working));
            Assert.That(trim.Status, Is.EqualTo(CrewTaskStatus.Open));
        }

        [Test]
        public void AssignNowTakesAPickedTeamAndTasksCanMoveAgain()
        {
            var a = _roster.Add("a");
            var b = _roster.Add("b");
            var c = _roster.Add("c");
            c.Elsewhere = true;
            var row = _board.Submit(new FakeTask("Skull") { WorkImmediately = false });
            Assert.That(_board.AssignNow(row, new ICrewMember[] { a, b, c }), Is.False, "one of the team is busy");
            Assert.That(a.Busy, Is.Null, "nobody taken on a refusal");
            Assert.That(_board.AssignNow(row, new ICrewMember[] { a, b }), Is.True);
            Assert.That(row.Assigned, Is.EqualTo(new[] { a, b }));
            row.Arrive();
            row.MoveAgain();
            Assert.That(row.Status, Is.EqualTo(CrewTaskStatus.Positioning));
            Assert.That(Seen<TaskStatusChanged>().Last(), Does.Contain("Working -> Positioning"));
            _board.Cancel(row);
            Assert.That(a.Busy, Is.Null);
            Assert.That(b.Busy, Is.Null);
        }

        [Test]
        public void OneOfATeamCanBeLetGoWhileTheRestCarryOn()
        {
            var a = _roster.Add("a");
            var b = _roster.Add("b");
            var row = _board.Submit(new FakeTask("Skull"));
            Assert.That(_board.AssignNow(row, new ICrewMember[] { a, b }), Is.True);
            Assert.That(row.Release(a), Is.True);
            Assert.That(a.Busy, Is.Null, "free for other work at once");
            Assert.That(b.Busy, Is.EqualTo(row));
            Assert.That(row.Assigned, Is.EqualTo(new[] { b }));
            Assert.That(row.Release(a), Is.False, "already gone");
            Assert.That(row.Status, Is.EqualTo(CrewTaskStatus.Working));
            _board.Cancel(row);
            Assert.That(b.Busy, Is.Null);
        }

        [Test]
        public void TeamPlacesAreFilledByTheirOwnCost()
        {
            var nearPort = _roster.Add("nearPort");
            var nearStarboard = _roster.Add("nearStarboard");
            var far = _roster.Add("far");
            var square = _board.Submit(new FakeTask("Square trim", crew: 2,
                cost: m => m == nearPort ? 1 : 10,
                priority: 60) { SlotCostOf = (m, slot) => slot == 1 ? (m == nearStarboard ? 1 : 10) : (m == nearPort ? 1 : 10) });
            _board.Assign();
            Assert.That(square.Assigned, Is.EqualTo(new ICrewMember[] { nearPort, nearStarboard }), "each winch gets the crewman nearest it");
            Assert.That(far.Busy, Is.Null);
        }

        [Test]
        public void NonPreemptibleTasksAreNeverTaken()
        {
            _roster.Add("a");
            var sleep = _board.Submit(new FakeTask("Sleep", priority: 0) { CanPreempt = false });
            _board.Assign();
            var bail = _board.Submit(new FakeTask("Bail", priority: 70));
            _board.Assign();
            _board.Tick(1);
            _board.Assign();
            Assert.That(sleep.Status, Is.EqualTo(CrewTaskStatus.Working), "asleep is not work to preempt");
            Assert.That(bail.Status, Is.EqualTo(CrewTaskStatus.Open));
        }

        [Test]
        public void AssignNowStartsWithThatCrewmanOnly()
        {
            var a = _roster.Add("a");
            var b = _roster.Add("b");
            var pilot = _roster.Add("pilot", "Pilot");
            var t = _board.Submit(new FakeTask("Philosophy"));
            Assert.That(_board.AssignNow(t, pilot), Is.False, "cannot do it");
            b.Elsewhere = true;
            Assert.That(_board.AssignNow(t, b), Is.False, "busy");
            Assert.That(t.Status, Is.EqualTo(CrewTaskStatus.Open));
            Assert.That(_board.AssignNow(t, a), Is.True);
            Assert.That(t.Assigned.Single(), Is.SameAs(a));
            Assert.That(a.Busy, Is.SameAs(t));
            Assert.That(Seen<TaskAssigned>(), Is.EqualTo(new[] { "#1 Philosophy -> a" }));
            Assert.That(_board.AssignNow(t, a), Is.False, "already started");
        }

        [Test]
        public void TasksDoneAsTheyBeginAllGoInOnePass()
        {
            // The navigator's readings while the Captain sleeps.
            var nav = _roster.Add("nav", "Navigator");
            var readings = new[] { "Chronometer", "Sun Compass", "Chip Log" }
                .Select(n => _board.Submit(new FakeTask(n, role: "Navigator") { Instant = true })).ToList();
            _board.Assign();
            Assert.That(readings.Select(t => t.Status), Is.All.EqualTo(CrewTaskStatus.Finished));
            Assert.That(Seen<TaskAssigned>(), Is.EqualTo(new[] { "#1 Chronometer -> nav", "#2 Sun Compass -> nav", "#3 Chip Log -> nav" }));
            Assert.That(nav.Busy, Is.Null);
        }

        [Test]
        public void WaitingTasksAreWatchedAndMayExpire()
        {
            var t = _board.Submit(new FakeTask("Haul & Sell"));
            _board.Tick(1);
            Assert.That(t.WaitingTicks, Is.EqualTo(1), "an open task is watched once a tick");
            Assert.That(t.Ticks, Is.EqualTo(0), "but not worked");
            t.ExpireWith = "the boat left port";
            _board.Tick(1);
            Assert.That(t.Result.Value.ToString(), Is.EqualTo("Failed (the boat left port)"));
            Assert.That(_board.Tasks, Is.Empty, "pruned in the same tick");
            var done = _board.Submit(new FakeTask("Swab") { ExpireWith = "never asked" });
            done.P = 0;
            _roster.Add("a");
            _board.Assign();
            _board.Tick(1);
            Assert.That(done.WaitingTicks, Is.EqualTo(0), "not watched once assigned");
        }
    }
}
