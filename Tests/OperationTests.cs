using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Crew API step I: operations, their holds and tasks, and triggers that start them.</summary>
    [TestFixture]
    public class OperationTests
    {
        private ManualClock _clock;
        private CrewCore _core;
        private OperationRunner _runner;
        private List<string> _said, _events;

        private sealed class Drill : CrewOperation
        {
            public readonly List<ControlKey> Keys = new List<ControlKey>();
            public int Ticks, Frames;
            public bool Ended, ThrowOnTick, WindDown;
            public FakeTask Work;
            public string Refused;
            public override string Label => "Gun drill";
            public override IEnumerable<ControlKey> Holds => Keys;
            protected override void OnStart()
            {
                Stage = "running out";
                Work = Submit(new FakeTask("run out", claim: ControlKey.Helm));
                if (Work == null) Refused = LastRefusal;
            }
            protected override void OnTick(double dt) { Ticks++; if (ThrowOnTick) throw new InvalidOperationException("boom"); if (Ticks == 3) Finish("all guns out"); }
            protected override void OnFrame(double dt) => Frames++;
            protected override void OnStop(string why) { if (!WindDown) base.OnStop(why); }
            public void Done() => StopNow("wound down");
            protected override void OnEnded() => Ended = true;
        }

        [SetUp]
        public void SetUp()
        {
            _clock = new ManualClock { PlaySeconds = 100 };
            _core = new CrewCore(_clock);
            _runner = _core.Operations;
            _said = new List<string>();
            _events = new List<string>();
            _runner.Speak = (op, suffix, tokens) => { _said.Add(suffix + ":" + tokens["operation"]); return null; };
            _runner.FirstOfficerOnDuty = () => true;
            _core.Events.Subscribe<OperationChanged>(e => _events.Add(e.How));
        }

        private Drill Register(string id = "dw.drill", Func<OperationContext, string> canStart = null, Action<Drill> setUp = null)
        {
            _runner.Register(new OperationDefinition
            {
                Id = id, DisplayName = "Gun drill", CanStart = canStart,
                Create = () => { var d = new Drill(); setUp?.Invoke(d); return d; },
            });
            return null;
        }

        private sealed class Battery : CrewOperation
        {
            public bool Loaded, ThrowOnFire;
            public int Fired;
            public override string Id => "dw.battery";
            public override string Label => "Battery";
            protected override void OnStart() => SetCommands(
                new OperationCommand("fire", "Fire larboard", () => { if (ThrowOnFire) throw new InvalidOperationException("misfire"); Fired++; Loaded = false; }, () => Loaded ? null : "not loaded"),
                new OperationCommand("hold", "Hold fire", () => Stage = "holding"));
            public void Rearm(params OperationCommand[] commands) => SetCommands(commands);
        }

        [Test]
        public void OrdersAreGivenOnlyWhenTheyCanBe()
        {
            var op = new Battery();
            Assert.That(_runner.Run(op, CommandSource.Player(), out string why), Is.True, why);
            Assert.That(op.Commands.Select(c => c.Label), Is.EqualTo(new[] { "Fire larboard", "Hold fire" }));
            Assert.That(_runner.WhyNotCommand(op, op.Commands[0]), Is.EqualTo("not loaded"));
            Assert.That(op.Give("fire"), Is.EqualTo("not loaded"));
            Assert.That(op.Fired, Is.EqualTo(0));
            op.Loaded = true;
            Assert.That(_runner.Give(op, "fire", CommandSource.Player()), Is.Null);
            Assert.That(op.Fired, Is.EqualTo(1));
            Assert.That(_events, Does.Contain("order:fire"));
            Assert.That(op.Give("nothing"), Is.EqualTo("no such order"));
            Assert.That(op.Give("hold"), Is.Null);
            Assert.That(op.Stage, Is.EqualTo("holding"));
        }

        [Test]
        public void ChangingOrdersChangesTheShapeAndBadOrdersAreRefused()
        {
            var op = new Battery();
            _runner.Run(op, CommandSource.Player(), out _);
            int shape = _runner.Shape;
            op.Rearm(new OperationCommand("hold", "Hold fire", () => { }));
            Assert.That(_runner.Shape, Is.Not.EqualTo(shape), "the window rebuilds its buttons");
            Assert.Throws<ArgumentException>(() => op.Rearm(new OperationCommand("x", "X", null)));
            Assert.Throws<ArgumentException>(() => op.Rearm(new OperationCommand("x", "X", () => { }), new OperationCommand("x", "Y", () => { })));
        }

        [Test]
        public void AThrowingOrderFailsTheOperationAndOrdersEndWithIt()
        {
            var failed = new List<string>();
            _runner.Failed = (who, ex) => failed.Add(who + ":" + ex.Message);
            var op = new Battery { Loaded = true, ThrowOnFire = true };
            _runner.Run(op, CommandSource.Player(), out _);
            Assert.That(op.Give("fire"), Does.Contain("misfire"));
            Assert.That(op.Status, Is.EqualTo(OperationStatus.Failed));
            Assert.That(failed, Is.EqualTo(new[] { "dw:misfire" }));
            Assert.That(op.Give("hold"), Does.Contain("isn't under way"));
        }

        [Test]
        public void RegistrationIsChecked()
        {
            Assert.Throws<ArgumentException>(() => _runner.Register(new OperationDefinition { Id = "drill", DisplayName = "D", Create = () => new Drill() }));
            Assert.Throws<ArgumentException>(() => _runner.Register(new OperationDefinition { Id = "vc.drill", DisplayName = "D", Create = () => new Drill() }));
            Assert.Throws<ArgumentException>(() => _runner.Register(new OperationDefinition { Id = "dw.drill", DisplayName = "D" }), "no Create");
            Register();
            Assert.Throws<ArgumentException>(() => Register(), "once");
        }

        [Test]
        public void RunsInStagesAndEndsOnceWithItsLinesAndEvents()
        {
            Register();
            var op = (Drill)_runner.Start("dw.drill", CommandSource.Player(), out string why);
            Assert.That(op, Is.Not.Null, why);
            Assert.That(op.Id, Is.EqualTo("dw.drill"));
            Assert.That(op.Work.Board, Is.Not.Null, "its task is on the board");
            Assert.That(op.Work.Issuer.Kind, Is.EqualTo(CommandSourceKind.Mod), "as the mod");
            Assert.That(_runner.WhyNot("dw.drill", CommandSource.Player()), Does.Contain("under way"));
            _runner.Frame(0.02);
            for (int i = 0; i < 3; i++) _runner.Tick(1);
            Assert.That(op.Status, Is.EqualTo(OperationStatus.Finished));
            Assert.That(op.Outcome, Is.EqualTo("all guns out"));
            Assert.That(op.Ended && op.Frames == 1, Is.True);
            Assert.That(op.Work.Status, Is.EqualTo(CrewTaskStatus.Finished), "its task is cancelled with it");
            Assert.That(_runner.Running, Is.Empty);
            Assert.That(_said, Is.EqualTo(new[] { "start:Gun drill", "stage:Gun drill", "done:Gun drill" }));
            Assert.That(_events, Is.EqualTo(new[] { "started", "stage", "finished" }));
        }

        [Test]
        public void CanStartAndTheFirstOfficerAreAsked()
        {
            Register(canStart: ctx => ctx.Source.Kind == CommandSourceKind.Player ? null : "only the Captain");
            Assert.That(_runner.WhyNot("dw.drill", CommandSource.StandingOrders), Is.EqualTo("only the Captain"));
            _runner.FirstOfficerOnDuty = () => false;
            Assert.That(_runner.WhyNot("dw.drill", CommandSource.Player()), Does.Contain("first officer"));
            Assert.That(_runner.Start("dw.drill", CommandSource.Player(), out _), Is.Null);
            Assert.That(_runner.WhyNot("dw.nothing", CommandSource.Player()), Is.Not.Null);
        }

        [Test]
        public void HoldsAreTakenRenewedAndReleasedAndOneOperationPerControl()
        {
            Register(setUp: d => d.Keys.Add(ControlKey.Anchor));
            var op = (Drill)_runner.Start("dw.drill", CommandSource.Player(), out _);
            Assert.That(_core.Controls.CanAct(ControlKey.Anchor, CommandSource.AutoTrim), Is.False, "others are blocked");
            Assert.That(_core.Controls.CanAct(ControlKey.Anchor, CommandSource.Mod("dw")), Is.True, "its own mod is not");

            var second = new Drill();
            second.Keys.Add(ControlKey.Anchor);
            Assert.That(_runner.Run(SetId(second, "kite.launch"), CommandSource.Player(), out string why), Is.False);
            Assert.That(why, Does.Contain("Gun drill has the anchor"));

            _clock.PlaySeconds += OperationRunner.HoldSeconds * 0.8;
            _runner.Tick(1);
            _clock.PlaySeconds += OperationRunner.HoldSeconds * 0.8;
            _core.Controls.Tick();
            Assert.That(_core.Controls.CanAct(ControlKey.Anchor, CommandSource.AutoTrim), Is.False, "renewed each tick");

            op.Stop();
            Assert.That(op.Status, Is.EqualTo(OperationStatus.Stopped));
            Assert.That(_core.Controls.CanAct(ControlKey.Anchor, CommandSource.AutoTrim), Is.True, "released");
        }

        [Test]
        public void VcsOwnOperationsWorkAsTheirHolder()
        {
            var op = SetId(new Drill(), "vc.drill");
            op.Keys.Add(ControlKey.Helm);
            Assert.That(_runner.Run(op, CommandSource.Player(), out _), Is.True);
            Assert.That(_core.Controls.CanAct(ControlKey.Helm, CommandSource.Crew("op:vc.drill")), Is.True);
            Assert.That(_core.Controls.CanAct(ControlKey.Helm, CommandSource.Crew("pilot")), Is.False);
        }

        [Test]
        public void ABlockedTaskIsRefusedNotSubmitted()
        {
            _core.Tasks.ControlsOf = t => t.Claims.OfType<ControlKey>();
            _core.Controls.Hold(ControlKey.Helm, "kite.lines", "kite", HoldStrength.Block, "flying", 60);
            Register();
            var op = (Drill)_runner.Start("dw.drill", CommandSource.Player(), out _);
            Assert.That(op.Work, Is.Null);
            Assert.That(op.Refused, Does.Contain("held"));
        }

        [Test]
        public void AStopCanWindDownAndAThrowFailsIt()
        {
            Register(setUp: d => d.WindDown = true);
            var op = (Drill)_runner.Start("dw.drill", CommandSource.Player(), out _);
            op.Stop("all stop");
            Assert.That(op.IsRunning, Is.True, "winding down");
            op.Done();
            Assert.That(op.Status, Is.EqualTo(OperationStatus.Stopped));

            var failures = new List<string>();
            _runner.Failed = (who, ex) => failures.Add(who);
            var again = (Drill)_runner.Start("dw.drill", CommandSource.Player(), out _);
            again.ThrowOnTick = true;
            _runner.Tick(1);
            Assert.That(again.Status, Is.EqualTo(OperationStatus.Failed));
            Assert.That(failures, Is.EqualTo(new[] { "dw" }));
            Assert.That(_said.Last(), Is.EqualTo("failed:Gun drill"));
        }

        [Test]
        public void DiscardDropsEverythingWithoutEnding()
        {
            Register();
            var op = (Drill)_runner.Start("dw.drill", CommandSource.Player(), out _);
            _runner.Discard();
            Assert.That(_runner.Running, Is.Empty);
            Assert.That(op.Ended, Is.False);
            Assert.That(_events.Last(), Is.EqualTo("stage"));
        }

        [Test]
        public void ATriggerKeepsItsOperationsInTheSave()
        {
            var orders = new List<StandingOrderConditionSaveData>();
            var triggers = new StandingOrderTriggers();
            var book = new StandingOrderBook(() => orders, triggers: triggers);
            triggers.Register(new TriggerDefinition { Id = "dw.battle", DisplayName = "Battle" });
            var battle = triggers.StateFor("dw.battle");
            book.SetOperation(battle, "dw.clear_for_action", true);
            book.SetOperation(StandingOrderWindState.HeelAbove40, "kite.reel_in", true);
            Assert.That(book.OperationsFor(battle), Is.EqualTo(new[] { "dw.clear_for_action" }));
            Assert.That(orders.Count, Is.EqualTo(2), "a trigger with only an operation is kept");
            book.SetOperation(battle, "dw.clear_for_action", false);
            Assert.That(orders.Single().windState, Is.EqualTo(StandingOrderWindState.HeelAbove40), "and dropped when it has none");
        }

        private static Drill SetId(Drill d, string id)
        {
            typeof(CrewOperation).GetMethod("SetId", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(d, new object[] { id });
            return d;
        }
    }
}
