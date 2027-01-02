using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Json;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Crew API step H: mods' standing-order triggers and the first officer's routines.</summary>
    [TestFixture]
    public class TriggerTests
    {
        private StandingOrderTriggers _triggers;
        private StandingOrderDirector _director;

        [SetUp]
        public void SetUp()
        {
            _triggers = new StandingOrderTriggers();
            StandingOrderTriggers.Current = _triggers;
            _director = new StandingOrderDirector();
        }

        [TearDown]
        public void TearDown() => StandingOrderTriggers.Current = null;

        private List<StandingOrderWindState> Tick() => _director.Tick(0f, null, null, null, mods: _triggers);

        private StandingOrderWindState Register(string id, int sustain = 1, params string[] supersedes)
        {
            _triggers.Register(new TriggerDefinition { Id = id, DisplayName = id.Substring(id.IndexOf('.') + 1), SustainReadings = sustain, Supersedes = supersedes });
            return _triggers.StateFor(id);
        }

        [Test]
        public void RegistrationIsCheckedAndEachIdGetsAStateOfItsOwn()
        {
            Assert.Throws<ArgumentException>(() => _triggers.Register(new TriggerDefinition { Id = "grappled", DisplayName = "G" }), "no mod part");
            Assert.Throws<ArgumentException>(() => _triggers.Register(new TriggerDefinition { Id = "vc.fire", DisplayName = "F" }), "ours");
            Assert.Throws<ArgumentException>(() => _triggers.Register(new TriggerDefinition { Id = "dw.x" }), "no name");
            var a = Register("dw.grappled");
            var b = Register("dw.battle");
            Assert.Throws<ArgumentException>(() => Register("dw.grappled"), "once");
            Assert.That(a, Is.Not.EqualTo(b));
            Assert.That(StandingOrderTriggers.IsModState(a) && StandingOrderStates.IsSpecialTrigger(a), Is.True);
            Assert.That(StandingOrderStates.Label(a), Is.EqualTo("grappled"));
            Assert.That(_triggers.IdOf(b), Is.EqualTo("dw.battle"));
            Assert.That(_triggers.RegisteredCount, Is.EqualTo(2));
            Assert.Throws<ArgumentException>(() => _triggers.SetCondition("dw.nothing", true), "unregistered");
        }

        [Test]
        public void FiresOnceAfterItsReadingsAndRearmsWhenTheConditionStops()
        {
            var state = Register("dw.grappled", sustain: 2);
            Assert.That(Tick(), Is.Empty);
            _triggers.SetCondition("dw.grappled", true);
            Assert.That(Tick(), Is.Empty, "one reading");
            Assert.That(Tick(), Is.EqualTo(new[] { state }), "two");
            Assert.That(Tick(), Is.Empty, "fired once");
            _triggers.SetCondition("dw.grappled", false);
            Assert.That(Tick(), Is.Empty, "re-armed");
            _triggers.SetCondition("dw.grappled", true);
            Tick();
            Assert.That(Tick(), Is.EqualTo(new[] { state }), "again");
        }

        [Test]
        public void ALoadClearsTheConditionsAndTheyFireAgainWhenSet()
        {
            var state = Register("dw.grappled");
            _triggers.SetCondition("dw.grappled", true);
            Assert.That(Tick(), Is.EqualTo(new[] { state }));
            _triggers.ClearConditions();
            Assert.That(_triggers.GetCondition("dw.grappled"), Is.False);
            Assert.That(Tick(), Is.Empty);
            _triggers.SetCondition("dw.grappled", true);
            Assert.That(Tick(), Is.EqualTo(new[] { state }));
        }

        [Test]
        public void ATriggerStandsInForTheOnesItSupersedes()
        {
            var battle = Register("dw.battle");
            var grappled = Register("dw.grappled", 1, "dw.battle");
            _triggers.SetCondition("dw.battle", true);
            _triggers.SetCondition("dw.grappled", true);
            Assert.That(Tick(), Is.EqualTo(new[] { grappled }), "only the stronger, together");
            Assert.That(Tick(), Is.Empty, "the gentler counts as fired");
            _triggers.SetCondition("dw.battle", false);
            Tick();
            _triggers.SetCondition("dw.battle", true);
            Assert.That(Tick(), Is.EqualTo(new[] { battle }), "re-armed on its own");
        }

        [Test]
        public void BuiltInTriggersComeBeforeModsAndModsBeforeTheWind()
        {
            var state = Register("dw.grappled");
            for (int i = 0; i < 2; i++) _director.Tick(0f, null, 50f, null, mods: _triggers);
            _triggers.SetCondition("dw.grappled", true);
            var issued = _director.Tick(0f, 90f, 50f, null, mods: _triggers);
            Assert.That(issued, Is.EqualTo(new[] { StandingOrderWindState.HeelAbove40, state, StandingOrderWindState.StbdBeam }));
        }

        [Test]
        public void OrdersAreSavedByIdAndKeptForAMissingMod()
        {
            var orders = new List<StandingOrderConditionSaveData>();
            var book = new StandingOrderBook(() => orders, triggers: _triggers);
            var state = Register("dw.grappled");
            book.Set(state, StandingOrderBook.AllSailsId, new StandingOrderTargets { HasHalyard = true, Halyard = 0f });
            Assert.That(orders.Single().trigger, Is.EqualTo("dw.grappled"));
            Assert.That(orders.Single().windState, Is.EqualTo(StandingOrderWindState.None));

            // Next session: the ids come in another order, and the mod is missing.
            var json = JsonData.Serialize(orders);
            var loaded = JsonData.Deserialize<List<StandingOrderConditionSaveData>>(json);
            var later = new StandingOrderTriggers();
            later.StateFor("other.first");
            var book2 = new StandingOrderBook(() => loaded, triggers: later);
            Assert.That(book2.TryGet(later.StateFor("dw.grappled"), new StandingOrderSail("main", "simple"), out var t) && t.HasHalyard && t.Halyard == 0f, Is.True);
            Assert.That(book2.TryGet(StandingOrderWindState.PortBeam, new StandingOrderSail("main", "simple"), out _), Is.False, "not the wind's");
            Assert.That(JsonData.Serialize(loaded), Is.EqualTo(json), "written back as it was");
        }

        [Test]
        public void RoutinesRunOnTheirBeatWhileAFirstOfficerIsOnDuty()
        {
            var routines = new FirstOfficerRoutines();
            var ran = new List<double>();
            double now = 0;
            var handle = routines.Every(4, 2, () => ran.Add(now), "test");
            foreach (var h in new[] { 0.5, 1.9, 2.0, 3.0, 6.5, 7.0 })
                routines.Advance(now = h, true, null);
            Assert.That(ran, Is.EqualTo(new[] { 2.0, 6.5 }));

            routines.Advance(now = 10.5, false, null);
            Assert.That(ran.Count, Is.EqualTo(2), "passed over without a first officer");
            routines.Advance(now = 30, true, null);
            Assert.That(ran, Is.EqualTo(new[] { 2.0, 6.5, 30 }), "a jump runs it once");
            routines.Advance(now = 33, true, null);
            Assert.That(ran.Count, Is.EqualTo(3), "next at 34");
            routines.Advance(now = 3, true, null);
            routines.Advance(now = 6, true, null);
            Assert.That(ran.Last(), Is.EqualTo(6), "after a load back in time it keeps the beat");

            handle.Dispose();
            routines.Advance(now = 50, true, null);
            Assert.That(ran.Last(), Is.EqualTo(6), "stopped");
            Assert.Throws<ArgumentOutOfRangeException>(() => routines.Every(0, 0, () => { }, "x"));
        }

        [Test]
        public void AFailingRoutineIsReportedAndStopped()
        {
            var routines = new FirstOfficerRoutines();
            var failed = new List<string>();
            routines.Every(1, 0, () => throw new InvalidOperationException("boom"), "dw");
            routines.Advance(0.5, true, (who, ex) => failed.Add(who));
            routines.Advance(1.5, true, (who, ex) => failed.Add(who));
            Assert.That(failed, Is.EqualTo(new[] { "dw" }));
            Assert.That(routines.Count, Is.Zero);
        }
    }
}
