using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    // Control holds (docs/CrewApi.md, step F): the board's rule, time-outs, the API over it, and the task board refusing
    // and stopping held work.
    [TestFixture]
    public class ControlHoldTests
    {
        private ManualClock _clock;
        private CrewCore _core;
        private List<string> _changes;

        private static readonly ControlKey Main = ControlKey.Sail("mast_0 main @10.0");
        private static readonly ControlKey Jib = ControlKey.Sail("forestay jib @20.0");

        [SetUp]
        public void SetUp()
        {
            _clock = new ManualClock { PlaySeconds = 100 };
            _core = new CrewCore(_clock);
            _changes = new List<string>();
            _core.Controls.Changed += e => _changes.Add(e.HolderId + " " + e.How);
        }

        [TearDown]
        public void TearDown() => ApiHost.Detach();

        [Test]
        public void ABlockStopsAutomationButNeverThePlayerOrTheHolder()
        {
            var controls = _core.Controls;
            controls.Hold(Main, "dw.shot_away", "dw", HoldStrength.Block, "shot away", 60);

            Assert.That(controls.CanAct(Main, CommandSource.AutoTrim), Is.False);
            Assert.That(controls.CanAct(Main, CommandSource.StandingOrders), Is.False);
            Assert.That(controls.CanAct(Main, CommandSource.Crew("pilot")), Is.False);
            Assert.That(controls.CanAct(Main, CommandSource.Mod("other")), Is.False, "another mod");
            Assert.That(controls.CanAct(Main, CommandSource.Player()), Is.True, "the Captain");
            Assert.That(controls.CanAct(Main, CommandSource.Harness), Is.True);
            Assert.That(controls.CanAct(Main, CommandSource.Mod("dw")), Is.True, "the holder itself");
            Assert.That(controls.CanAct(Jib, CommandSource.AutoTrim), Is.True, "another sail");
            Assert.That(controls.CanAct(ControlKey.AllSails, CommandSource.AutoTrim), Is.False, "every sail includes it");
            Assert.That(controls.CanAct(ControlKey.Helm, CommandSource.Crew("pilot")), Is.True);
        }

        [Test]
        public void AHoldOnEverySailCoversEach()
        {
            var controls = _core.Controls;
            controls.Hold(ControlKey.AllSails, "dw.grappled", "dw", HoldStrength.Block, null, 60);
            Assert.That(controls.CanAct(Main, CommandSource.StandingOrders), Is.False);
            Assert.That(controls.CanAct(Jib, CommandSource.AutoTrim), Is.False);
            Assert.That(controls.CanAct(ControlKey.Anchor, CommandSource.Crew("kedging")), Is.True);
            Assert.That(controls.HoldsOn(Jib).Single().HolderId, Is.EqualTo("dw.grappled"));
        }

        [Test]
        public void AdviseOnlyShows()
        {
            var controls = _core.Controls;
            controls.Hold(ControlKey.Helm, "dw.aim", "dw", HoldStrength.Advise, "aiming", 60);
            Assert.That(controls.AnyBlock, Is.False);
            Assert.That(controls.CanAct(ControlKey.Helm, CommandSource.Crew("pilot")), Is.True);
            Assert.That(controls.HoldsOn(ControlKey.Helm).Single().Reason, Is.EqualTo("aiming"));
        }

        [Test]
        public void HoldsLapseUnlessRenewedAndLetGoWhenDisposed()
        {
            var controls = _core.Controls;
            var hold = controls.Hold(ControlKey.Helm, "dw.aim", "dw", HoldStrength.Block, null, 30);
            _clock.PlaySeconds += 20;
            hold.Renew();
            _clock.PlaySeconds += 20;
            controls.Tick();
            Assert.That(hold.IsActive, Is.True, "renewed at 20 s");
            _clock.PlaySeconds += 11;
            controls.Tick();
            Assert.That(hold.IsActive, Is.False);
            Assert.That(controls.AnyBlock, Is.False);
            Assert.That(_changes, Is.EqualTo(new[] { "dw.aim taken", "dw.aim lapsed" }));

            using (controls.Hold(ControlKey.Anchor, "dw.anchor", "dw", HoldStrength.Block, null, 30))
                Assert.That(controls.CanAct(ControlKey.Anchor, CommandSource.Crew("kedging")), Is.False);
            Assert.That(controls.CanAct(ControlKey.Anchor, CommandSource.Crew("kedging")), Is.True);
            Assert.That(_changes.Last(), Is.EqualTo("dw.anchor released"));
        }

        [Test]
        public void AnOldHandleDoesNotReleaseANewHold()
        {
            var controls = _core.Controls;
            var first = controls.Hold(ControlKey.Helm, "dw.aim", "dw", HoldStrength.Block, null, 30);
            first.Dispose();
            var second = controls.Hold(ControlKey.Helm, "dw.aim", "dw", HoldStrength.Block, null, 30);
            first.Dispose();
            Assert.That(second.IsActive, Is.True);

            // Taking it again renews it: no second event, the same hold.
            int seen = _changes.Count;
            controls.Hold(ControlKey.Helm, "dw.aim", "dw", HoldStrength.Block, null, 30);
            Assert.That(_changes.Count, Is.EqualTo(seen));
            Assert.That(second.IsActive, Is.True);
            controls.Hold(ControlKey.Helm, "dw.aim", "dw", HoldStrength.Advise, null, 30);
            Assert.That(controls.AnyBlock, Is.False, "weakened to advise");
        }

        [Test]
        public void TheApiChecksIdsAndDefaultsToAMinute()
        {
            ApiHost.Attach(_core, new CrewQueryService(() => Enumerable.Empty<Crewman>(), () => null, c => false));
            var api = VirtualCrewApi.Controls;
            Assert.Throws<ArgumentException>(() => api.Hold(Main, "shot_away", HoldStrength.Block, "dw"));
            Assert.Throws<ArgumentException>(() => api.Hold(Main, "other.shot_away", HoldStrength.Block, "dw"));
            Assert.Throws<ArgumentException>(() => api.Hold(Main, "dw.x", HoldStrength.Block, ""));
            Assert.Throws<ArgumentOutOfRangeException>(() => api.Hold(Main, "dw.x", HoldStrength.Block, "dw", null, new RealSeconds(0)));
            Assert.Throws<ArgumentException>(() => ControlKey.Sail(""));

            var seen = new List<CrewControlChanged>();
            using (VirtualCrewApi.Events.Subscribe<CrewControlChanged>(seen.Add))
            {
                var hold = api.Hold(Main, "dw.shot_away", HoldStrength.Block, "dw", "shot away");
                Assert.That(api.HoldsOn(Main).Single().Expires.Value, Is.EqualTo(160).Within(1e-9));
                Assert.That(api.CanAct(Main, CommandSource.AutoTrim), Is.False);
                hold.Dispose();
                Assert.That(api.Release(Main, "dw.shot_away"), Is.False, "already let go");
            }
            Assert.That(seen.Select(e => e.How), Is.EqualTo(new[] { "taken", "released" }));
            Assert.That(seen[0].Key, Is.EqualTo(Main));
            Assert.That(seen[0].Strength, Is.EqualTo(HoldStrength.Block));
        }

        [Test]
        public void TheBoardRefusesHeldOrdersAndStopsHeldWork()
        {
            var board = _core.Tasks;
            var roster = new FakeRoster();
            board.Roster = roster;
            roster.Add("a");
            roster.Add("b");
            roster.Add("c");
            board.ControlsOf = t => t.Claims.OfType<ControlKey>();

            var trim = board.Submit(new FakeTask("Trim main", claim: Main), CommandSource.AutoTrim);
            var captains = board.Submit(new FakeTask("Captain's jib", claim: Jib), CommandSource.Player());
            board.Assign();
            Assert.That(trim.Status, Is.EqualTo(CrewTaskStatus.Working));

            var hold = _core.Controls.Hold(ControlKey.AllSails, "dw.grappled", "dw", HoldStrength.Block, "alongside", 60);
            board.Tick(1);
            Assert.That(trim.Status, Is.EqualTo(CrewTaskStatus.Finished));
            Assert.That(trim.Result.Value.Reason, Does.Contain("dw.grappled"));
            Assert.That(captains.Status, Is.EqualTo(CrewTaskStatus.Working), "the Captain's own work goes on");

            var order = new FakeTask("Standing order main", claim: Main);
            var refused = board.SubmitOrder(order, CommandSource.StandingOrders);
            Assert.That(refused.Accepted, Is.False);
            Assert.That(refused.Reason, Does.Contain("held by dw.grappled"));
            Assert.That(refused.RefusedBy, Is.Null);
            Assert.That(board.SubmitOrder(new FakeTask("DW reefs main", claim: Main), CommandSource.Mod("dw")).Accepted, Is.True, "the holder may");

            hold.Dispose();
            Assert.That(board.SubmitOrder(new FakeTask("Trim main again", claim: Main), CommandSource.AutoTrim).Accepted, Is.True);

            board.ControlsOf = t => throw new InvalidOperationException();
            _core.Controls.Hold(ControlKey.AllSails, "dw.grappled", "dw", HoldStrength.Block, null, 60);
            Assert.That(board.SubmitOrder(new FakeTask("Trim jib", claim: Jib), CommandSource.AutoTrim).Accepted, Is.True,
                "a throwing mapping holds nothing");
        }
    }
}
