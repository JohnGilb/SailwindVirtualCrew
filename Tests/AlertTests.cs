using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    // Ship-wide alerts (docs/CrewApi.md, step E): the board, the API over it, and the task board's battle rules.
    [TestFixture]
    public class AlertTests
    {
        private ManualClock _clock;
        private CrewCore _core;
        private List<string> _changes;

        [SetUp]
        public void SetUp()
        {
            _clock = new ManualClock { PlaySeconds = 100 };
            _core = new CrewCore(_clock);
            _changes = new List<string>();
            _core.Alerts.Changed += (from, to, e) => _changes.Add(e.AlertId + " " + e.How + " " + from + "->" + to);
        }

        [TearDown]
        public void TearDown() => ApiHost.Detach();

        [Test]
        public void TheHighestAlertSetsTheLevel()
        {
            var board = _core.Alerts;
            Assert.That(board.Level, Is.EqualTo(AlertLevel.None));
            board.Raise("dw.watch", AlertLevel.Watch, "sail sighted", "dw", 600);
            board.Raise("dw.battle", AlertLevel.BattleStations, "pirate closing", "dw", 600);
            board.Raise("other.storm", AlertLevel.Watch, null, "other", 600);
            Assert.That(board.Level, Is.EqualTo(AlertLevel.BattleStations));
            Assert.That(board.Top.Id, Is.EqualTo("dw.battle"));

            board.Clear("dw.battle");
            Assert.That(board.Level, Is.EqualTo(AlertLevel.Watch));
            Assert.That(board.Top.Id, Is.EqualTo("other.storm"), "the latest of equals");
            Assert.That(_changes, Is.EqualTo(new[]
            {
                "dw.watch raised None->Watch", "dw.battle raised Watch->BattleStations",
                "other.storm raised BattleStations->BattleStations", "dw.battle cleared BattleStations->Watch",
            }));
            Assert.That(board.Clear("dw.battle"), Is.False, "already down");
        }

        [Test]
        public void AlertsExpireInPlayTimeAndRenew()
        {
            var board = _core.Alerts;
            board.Raise("dw.battle", AlertLevel.BattleStations, "pirate", "dw", 60);
            _clock.PlaySeconds += 50;
            board.Tick();
            Assert.That(board.Remaining("dw.battle"), Is.EqualTo(10).Within(1e-9));

            board.Raise("dw.battle", AlertLevel.BattleStations, "still there", "dw", 60);   // renewed
            _clock.PlaySeconds += 30;
            board.Tick();
            Assert.That(board.IsUp("dw.battle"));
            Assert.That(board.Top.Reason, Is.EqualTo("still there"));

            _clock.PlaySeconds += 30;
            board.Tick();
            Assert.That(board.IsUp("dw.battle"), Is.False);
            Assert.That(_changes.Last(), Is.EqualTo("dw.battle expired BattleStations->None"));
        }

        [Test]
        public void StandingDownEndsEveryAlert()
        {
            var board = _core.Alerts;
            board.Raise("vc.allhands", AlertLevel.AllHands, null, "vc", 300);
            board.Raise("dw.battle", AlertLevel.BattleStations, null, "dw", 600);
            Assert.That(board.RemainingAt(AlertLevel.AllHands), Is.EqualTo(300).Within(1e-9));
            board.StandDown();
            Assert.That(board.Level, Is.EqualTo(AlertLevel.None));
            Assert.That(_changes.Where(c => c.Contains("stood down")).Count(), Is.EqualTo(2));
            Assert.That(board.RemainingAt(AlertLevel.AllHands), Is.EqualTo(0));
        }

        [Test]
        public void BadArgumentsAreRefused()
        {
            var board = _core.Alerts;
            Assert.Throws<ArgumentException>(() => board.Raise("", AlertLevel.Watch, null, "dw", 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => board.Raise("dw.x", AlertLevel.None, null, "dw", 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => board.Raise("dw.x", AlertLevel.Watch, null, "dw", 0));
            Assert.That(board.Level, Is.EqualTo(AlertLevel.None));
        }

        [Test]
        public void ModsRaiseThroughTheApiWithTheirPrefixAndTenMinutesByDefault()
        {
            ApiHost.Attach(_core, new CrewQueryService(() => Enumerable.Empty<Crewman>(), () => null, c => false));
            var seen = new List<CrewAlertChanged>();
            VirtualCrewApi.Events.Subscribe<CrewAlertChanged>(seen.Add);

            Assert.Throws<ArgumentException>(() => VirtualCrewApi.Alerts.Raise("battle", AlertLevel.BattleStations, null, "dw"));
            Assert.Throws<ArgumentException>(() => VirtualCrewApi.Alerts.Raise("dw.battle", AlertLevel.BattleStations, null, ""));
            VirtualCrewApi.Alerts.Raise("dw.battle", AlertLevel.BattleStations, "Sail ho!", "dw");

            Assert.That(VirtualCrewApi.Alerts.Level, Is.EqualTo(AlertLevel.BattleStations));
            var info = VirtualCrewApi.Alerts.Active.Single();
            Assert.That(info.RaisedBy, Is.EqualTo("dw"));
            Assert.That(info.Expires.Value, Is.EqualTo(100 + 600).Within(1e-9));
            Assert.That(seen.Single().To, Is.EqualTo(AlertLevel.BattleStations));
            Assert.That(seen.Single().How, Is.EqualTo("raised"));

            VirtualCrewApi.Alerts.Raise("dw.short", AlertLevel.Watch, null, "dw", new RealSeconds(5));
            Assert.That(_core.Alerts.Remaining("dw.short"), Is.EqualTo(5).Within(1e-9));
            VirtualCrewApi.Alerts.Clear("dw.battle");
            Assert.That(seen.Last().From, Is.EqualTo(AlertLevel.BattleStations));
            Assert.That(seen.Last().To, Is.EqualTo(AlertLevel.Watch));
        }

        [Test]
        public void BattleStationsHoldsLowWorkBackAndRanksTheModsHigher()
        {
            var board = _core.Tasks;
            var roster = new FakeRoster();
            board.Roster = roster;
            roster.Add("a");
            var swab = board.Submit(new FakeTask("Swab", priority: CrewPriorities.SwabDecks));
            var gun = board.Submit(new FakeTask("Serve gun", priority: CrewPriorities.Mooring - 2), CommandSource.Mod("dw"));
            var moor = board.Submit(new FakeTask("Moor", priority: CrewPriorities.Mooring));

            board.StartFloor = CrewPriorities.Mooring;
            board.PriorityBonus = t => t.Issuer.Kind == CommandSourceKind.Mod && t.Issuer.Detail == "dw" ? 5 : 0;
            Assert.That(board.PriorityOf(gun), Is.EqualTo(CrewPriorities.Mooring + 3));

            board.Assign();
            Assert.That(gun.Status, Is.Not.EqualTo(CrewTaskStatus.Open), "the mod's task, raised above mooring, goes first");
            Assert.That(moor.Status, Is.EqualTo(CrewTaskStatus.Open));
            gun.Done();
            board.Tick(1);
            board.Assign();
            Assert.That(moor.Status, Is.Not.EqualTo(CrewTaskStatus.Open));
            moor.Done();
            board.Tick(1);
            board.Assign();
            Assert.That(swab.Status, Is.EqualTo(CrewTaskStatus.Open), "below the floor: not started");
            Assert.That(board.AssignNow(swab, roster.Crew[0]), Is.True, "a direct order still is");

            board.StartFloor = int.MinValue;
            board.PriorityBonus = t => throw new InvalidOperationException();
            Assert.That(board.PriorityOf(swab), Is.EqualTo(CrewPriorities.SwabDecks), "a throwing bonus counts as none");
        }
    }
}
