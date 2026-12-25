using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    // The Crew API facade (docs/CrewApi.md, steps A and B) over a core with a fake roster: no game.
    [TestFixture]
    public class ApiTests
    {
        private ManualClock _clock;
        private CrewCore _core;
        private FakeRoster _roster;
        private readonly List<string> _failures = new List<string>();

        [SetUp]
        public void SetUp()
        {
            _clock = new ManualClock { GameHours = 30, WorldSeconds = 100, PlaySeconds = 50, RealSeconds = 60 };
            _core = new CrewCore(_clock);
            _roster = new FakeRoster();
            _core.Tasks.Roster = _roster;
            _failures.Clear();
            ApiHost.HandlerFailed += OnFailed;
        }

        [TearDown]
        public void TearDown()
        {
            ApiHost.Detach();
            ApiHost.HandlerFailed -= OnFailed;
        }

        private void OnFailed(string who, Exception ex) => _failures.Add(ex.Message);

        private void Attach() => ApiHost.Attach(_core, new CrewQueryService(() => Enumerable.Empty<Crewman>(), () => _roster, c => false));

        // ------------------------------------------------------------------ entry point

        [Test]
        public void ReadyFiresOnAttachAndAtOnceForLateSubscribers()
        {
            int early = 0, late = 0;
            Action onEarly = () => early++;
            VirtualCrewApi.Ready += onEarly;
            try
            {
                Assert.That(VirtualCrewApi.IsReady, Is.False);
                Attach();
                Assert.That(VirtualCrewApi.IsReady, Is.True);
                Assert.That(early, Is.EqualTo(1));

                Action onLate = () => late++;
                VirtualCrewApi.Ready += onLate;
                VirtualCrewApi.Ready -= onLate;
                Assert.That(late, Is.EqualTo(1), "a late subscriber is called at once");

                ApiHost.Detach();
                Assert.That(VirtualCrewApi.IsReady, Is.False);
                Assert.That(VirtualCrewApi.Tasks, Is.Null);
            }
            finally
            {
                VirtualCrewApi.Ready -= onEarly;
            }
        }

        [Test]
        public void AThrowingReadyHandlerIsReportedAndTheOthersStillRun()
        {
            int ran = 0;
            Action bad = () => throw new InvalidOperationException("boom");
            Action good = () => ran++;
            VirtualCrewApi.Ready += bad;
            VirtualCrewApi.Ready += good;
            try
            {
                Attach();
                Assert.That(ran, Is.EqualTo(1));
                Assert.That(_failures, Is.EqualTo(new[] { "boom" }));
            }
            finally
            {
                VirtualCrewApi.Ready -= bad;
                VirtualCrewApi.Ready -= good;
            }
        }

        [Test]
        public void VersionIsOnePointSomething()
        {
            Assert.That(VirtualCrewApi.ApiVersion.Major, Is.EqualTo(1));
            Assert.That(VirtualCrewApi.PluginGuid, Is.EqualTo("com.zorkinian.virtualcrew"));
        }

        // ------------------------------------------------------------------ tasks

        [Test]
        public void SubmittedTasksAreIssuedByTheModAndShowInTheSnapshot()
        {
            Attach();
            var task = VirtualCrewApi.Tasks.Submit(new FakeTask("Serve gun", priority: 68), "com.roy.dangerouswaters");

            Assert.That(task.Issuer.Kind, Is.EqualTo(CommandSourceKind.Mod));
            Assert.That(task.Issuer.Detail, Is.EqualTo("com.roy.dangerouswaters"));
            var row = VirtualCrewApi.Tasks.Snapshot().Single();
            Assert.That(row.Label, Is.EqualTo("Serve gun"));
            Assert.That(row.Priority, Is.EqualTo(68));
            Assert.That(row.Status, Is.EqualTo(CrewTaskStatus.Open));
            Assert.That(row.Issuer, Is.EqualTo("Mod:com.roy.dangerouswaters"));
            Assert.That(row.CrewIds, Is.Empty);
        }

        [Test]
        public void SubmitNeedsAModId()
        {
            Attach();
            Assert.Throws<ArgumentException>(() => VirtualCrewApi.Tasks.Submit(new FakeTask("x"), ""));
        }

        [Test]
        public void OnFinishedIsCalledOnceWithTheResult()
        {
            Attach();
            _roster.Add("a");
            var task = VirtualCrewApi.Tasks.Submit(new FakeTask("Serve gun"), "dw");
            var seen = new List<CrewTaskResult>();
            VirtualCrewApi.Tasks.OnFinished(task, (t, r) => seen.Add(r));

            _core.Tasks.Assign();
            _core.Tasks.Tick(1);
            Assert.That(seen, Is.Empty, "still working");
            task.Done();
            _core.Tasks.Tick(1);

            Assert.That(seen.Select(r => r.Outcome), Is.EqualTo(new[] { CrewTaskOutcome.Completed }));
            Assert.That(VirtualCrewApi.Tasks.Snapshot(), Is.Empty);
        }

        [Test]
        public void OnFinishedForAFinishedTaskCallsAtOnce()
        {
            Attach();
            var task = VirtualCrewApi.Tasks.Submit(new FakeTask("Serve gun"), "dw");
            VirtualCrewApi.Tasks.Cancel(task, "pirate gone");

            CrewTaskResult? seen = null;
            VirtualCrewApi.Tasks.OnFinished(task, (t, r) => seen = r);
            Assert.That(seen?.Outcome, Is.EqualTo(CrewTaskOutcome.Cancelled));
            Assert.That(seen?.Reason, Is.EqualTo("pirate gone"));
        }

        [Test]
        public void AThrowingFinishCallbackIsReportedAndOthersStillRun()
        {
            Attach();
            var task = VirtualCrewApi.Tasks.Submit(new FakeTask("Serve gun"), "dw");
            int ran = 0;
            VirtualCrewApi.Tasks.OnFinished(task, (t, r) => throw new InvalidOperationException("bad callback"));
            VirtualCrewApi.Tasks.OnFinished(task, (t, r) => ran++);
            VirtualCrewApi.Tasks.Cancel(task);
            Assert.That(ran, Is.EqualTo(1));
            Assert.That(_failures, Is.EqualTo(new[] { "bad callback" }));
        }

        // ------------------------------------------------------------------ roles

        [Test]
        public void ModRolesNeedAnOwnerAndAPrefixedId()
        {
            Attach();
            Assert.Throws<ArgumentException>(() => VirtualCrewApi.Roles.Register(new RoleDefinition { Id = "dw.gunner" }));
            Assert.Throws<ArgumentException>(() => VirtualCrewApi.Roles.Register(new RoleDefinition { Id = "Gunner", OwnerModId = "dw" }));
            Assert.Throws<ArgumentException>(() => VirtualCrewApi.Roles.Register(new RoleDefinition { Id = "dw.", OwnerModId = "dw" }));

            VirtualCrewApi.Roles.Register(new RoleDefinition { Id = "dw.gunner", DisplayName = "Gunner", OwnerModId = "dw", HireWeight = 4 });
            Assert.That(VirtualCrewApi.Roles.IsKnown("dw.gunner"));
            Assert.Throws<InvalidOperationException>(() =>
                VirtualCrewApi.Roles.Register(new RoleDefinition { Id = "dw.gunner", OwnerModId = "dw" }));
        }

        [Test]
        public void HireFiltersDecideWhereARoleIsOffered()
        {
            var roles = new RoleRegistry();
            roles.Register(new RoleDefinition { Id = "Deckhand", HireWeight = 1, HubHireWeight = 1 });
            roles.Register(new RoleDefinition
            {
                Id = "dw.gunner", OwnerModId = "dw", HireWeight = 1000, HubHireWeight = 1000,
                HireFilter = port => port.Name == "Fort Aestrin",
            });
            Func<int, int> last = n => n - 1;   // always the last offered role

            Assert.That(roles.PickForHire(new PortInfo("Fort Aestrin", false), last).Id, Is.EqualTo("dw.gunner"));
            Assert.That(roles.PickForHire(new PortInfo("Oasis", false), last).Id, Is.EqualTo("Deckhand"));
            Assert.That(roles.PickForHire(true, last).Id, Is.EqualTo("dw.gunner"), "an unknown port passes every filter");
        }

        [Test]
        public void AThrowingHireFilterCountsAsNo()
        {
            var roles = new RoleRegistry();
            roles.Register(new RoleDefinition { Id = "Deckhand", HireWeight = 1 });
            roles.Register(new RoleDefinition { Id = "dw.gunner", OwnerModId = "dw", HireWeight = 1000, HireFilter = port => throw new Exception("filter broke") });
            var failed = new List<string>();
            roles.HireFilterFailed += (role, ex) => failed.Add(role.Id);

            Assert.That(roles.PickForHire(new PortInfo("Oasis", false), n => n - 1).Id, Is.EqualTo("Deckhand"));
            Assert.That(failed, Is.EqualTo(new[] { "dw.gunner" }));
        }

        [Test]
        public void PoolsTellTheRecruiterWhichPort()
        {
            var asked = new List<string>();
            var pools = new PortCrewPools(() => 1, (port, hub) =>
            {
                asked.Add(port + (hub ? "/hub" : ""));
                return new Crewman("Ann", ShipRole.Deckhand, new Random(1));
            }, id => false);

            pools.PoolAt("Oasis", false);
            pools.RefreshAll(new Dictionary<string, bool> { { "Gold Rock City", true } });

            Assert.That(asked.Distinct(), Is.EquivalentTo(new[] { "Oasis", "Gold Rock City/hub" }));
        }

        [Test]
        public void AModRoleCrewmanReportsTheRoleIdToTasks()
        {
            var c = new Crewman("Ann", ShipRole.Other, new Random(1));
            c.SetRoleId("dw.gunner");
            Assert.That(((ICrewMember)c).Role, Is.EqualTo("dw.gunner"));
            var d = new Crewman("Bo", ShipRole.Deckhand, new Random(1));
            Assert.That(((ICrewMember)d).Role, Is.EqualTo("Deckhand"));
        }

        // ------------------------------------------------------------------ events

        [Test]
        public void EventsArriveAsTheApisOwnTypes()
        {
            Attach();
            var finished = new List<CrewTaskFinished>();
            var created = new List<CrewTaskCreated>();
            using (VirtualCrewApi.Events.Subscribe<CrewTaskFinished>(finished.Add))
            using (VirtualCrewApi.Events.Subscribe<CrewTaskCreated>(created.Add))
            {
                var task = VirtualCrewApi.Tasks.Submit(new FakeTask("Serve gun"), "dw");
                VirtualCrewApi.Tasks.Cancel(task, "stood down");
            }
            Assert.That(created.Single().Issuer, Is.EqualTo("Mod:dw"));
            Assert.That(finished.Single().Outcome, Is.EqualTo(CrewTaskOutcome.Cancelled));
            Assert.That(finished.Single().Reason, Is.EqualTo("stood down"));

            // Unsubscribed: nothing more arrives.
            VirtualCrewApi.Tasks.Cancel(VirtualCrewApi.Tasks.Submit(new FakeTask("again"), "dw"));
            Assert.That(finished.Count, Is.EqualTo(1));
        }

        [Test]
        public void HireAndPostEventsCarryRoleIds()
        {
            Attach();
            var hired = new List<CrewMemberHired>();
            var posts = new List<CrewPostChanged>();
            VirtualCrewApi.Events.Subscribe<CrewMemberHired>(hired.Add);
            VirtualCrewApi.Events.Subscribe<CrewPostChanged>(posts.Add);
            _core.Events.Publish(new CrewHired { CrewId = "c1", Name = "Ann", Role = "dw.gunner" });
            _core.Events.Publish(new PostChanged { Post = "lookout" });

            Assert.That(hired.Single().RoleId, Is.EqualTo("dw.gunner"));
            Assert.That(posts.Single().CrewId, Is.Null);
        }

        [Test]
        public void NavigatorEventsCarryReadingsAndRecordChanges()
        {
            Attach();
            var readings = new List<CrewNavigatorReading>();
            var records = new List<CrewNavigatorRecordsChanged>();
            VirtualCrewApi.Events.Subscribe<CrewNavigatorReading>(readings.Add);
            VirtualCrewApi.Events.Subscribe<CrewNavigatorRecordsChanged>(records.Add);
            _core.Events.Publish(new NavigationReading { CrewId = "n1", Method = "Chronocompass", Hours = 50.5, HasLatitude = true, Latitude = 31.2,
                HasLongitude = true, Longitude = -2.5, Island = "Gold Rock", IslandKey = "port:1", ErrorDegrees = 0.5 });
            _core.Events.Publish(new NavigationReading { CrewId = "n1", Method = "ChipLog", HasSpeed = true, Knots = 4.5 });
            _core.Events.Publish(new NavigationReading { CrewId = "n1", Method = "Quadrant", Failed = true, Reason = "rain" });
            _core.Events.Publish(new NavigatorRecordsChanged { What = "island_sighted", IslandKey = "port:1" });
            _core.Events.Publish(new NavigatorRecordsChanged { What = "reckoning_leg", ChainId = 3 });
            _core.Events.Publish(new NavigatorRecordsChanged { What = "loaded" });

            Assert.That(readings.Select(r => r.Instrument), Is.EqualTo(new[] { NavigatorInstrument.Chronocompass, NavigatorInstrument.ChipLog, NavigatorInstrument.Quadrant }));
            Assert.That(readings[0].At.Value, Is.EqualTo(50.5));
            Assert.That(readings[0].IslandKey, Is.EqualTo("port:1"));
            Assert.That(readings[0].ErrorDegrees, Is.EqualTo(0.5));
            Assert.That(readings[1].Knots, Is.EqualTo(4.5));
            Assert.That(readings[2].Failed && readings[2].Reason == "rain");
            Assert.That(records.Select(r => r.Change + " " + r.IslandKey + " " + r.ChainId),
                Is.EqualTo(new[] { "IslandSighted port:1 0", "ReckoningLeg  3", "Loaded  0" }));
        }

        [Test]
        public void ANavigatorReadingNamesItsInstrumentAndSession()
        {
            Attach();
            var readings = new List<CrewNavigatorReading>();
            VirtualCrewApi.Events.Subscribe<CrewNavigatorReading>(readings.Add);
            _core.Events.Publish(new NavigationReading { Method = "other.star_fix", InstrumentId = "other.star_fix", InstrumentName = "Star Fix",
                HasLatitude = true, Latitude = 20.1, Session = "D5-Night-1", SessionHasLatitude = true, SessionLatitude = 20.2, SessionErrorDegrees = 0.1,
                SessionReadings = new List<SightReadingSaveData>
                {
                    new SightReadingSaveData { method = "Chronocompass", hours = 130, hasLatitude = true, latitude = 20.5f, hasLongitude = true, longitude = 3f },
                    new SightReadingSaveData { method = "Star Fix", instrument = "other.star_fix", measured = "Vega", precision = 0.02, hours = 131, hasLatitude = true, latitude = 20f },
                } });
            _core.Events.Publish(new NavigationReading { Method = "SunCompass", Failed = true, Reason = "rain" });

            var star = readings[0];
            Assert.That((star.Instrument, star.InstrumentId, star.InstrumentName), Is.EqualTo((NavigatorInstrument.Other, "other.star_fix", "Star Fix")));
            Assert.That((star.SessionLabel, star.SessionHasLatitude, star.SessionLatitude, star.SessionHasLongitude), Is.EqualTo(("D5-Night-1", true, 20.2, false)));
            Assert.That(star.Lines.Select(l => (l.InstrumentId, l.Kind, l.Name, l.Read, l.At.Value)), Is.EqualTo(new[]
            {
                (NavigatorInstrumentIds.Chronocompass, MeasurementKind.Latitude, "the latitude", 20.5, 130.0),
                (NavigatorInstrumentIds.Chronocompass, MeasurementKind.Longitude, "the longitude", 3.0, 130.0),
                ("other.star_fix", MeasurementKind.Latitude, "Vega", 20.0, 131.0),
            }));
            Assert.That((readings[1].Instrument, readings[1].InstrumentId, readings[1].InstrumentName), Is.EqualTo((NavigatorInstrument.SunCompass, NavigatorInstrumentIds.SunCompass, "Sun Compass")));
            Assert.That(readings[1].Lines, Is.Empty);
        }

        [Test]
        public void PilotEventsCarryTheOrderAndItsDestination()
        {
            Attach();
            var orders = new List<CrewPilotOrderChanged>();
            var courses = new List<CrewPilotCourseChanged>();
            var arrivals = new List<CrewPilotArrived>();
            VirtualCrewApi.Events.Subscribe<CrewPilotOrderChanged>(orders.Add);
            VirtualCrewApi.Events.Subscribe<CrewPilotCourseChanged>(courses.Add);
            VirtualCrewApi.Events.Subscribe<CrewPilotArrived>(arrivals.Add);
            _core.Events.Publish(new AutopilotOrderChanged { Mode = "heading", Value = 270, Engaged = true });
            _core.Events.Publish(new AutopilotOrderChanged { Mode = "wind", Value = -60, Engaged = true });
            _core.Events.Publish(new AutopilotOrderChanged { Mode = "destination", Destination = "Gold Rock", DestinationKey = "port:1", Engaged = true });
            _core.Events.Publish(new AutopilotOrderChanged { Mode = "none", Engaged = false, Cause = "player_wheel" });
            _core.Events.Publish(new AutopilotRerouted { Destination = "Gold Rock", DestinationKey = "port:1", From = 10, To = 80, Reason = "tack" });
            _core.Events.Publish(new AutopilotArrived { Destination = "Gold Rock", DestinationKey = "port:1" });

            Assert.That(orders.Select(o => o.Mode), Is.EqualTo(new[] { PilotOrderMode.Heading, PilotOrderMode.WindAngle, PilotOrderMode.Destination, PilotOrderMode.None }));
            Assert.That(orders[0].HeadingDegrees, Is.EqualTo(270));
            Assert.That(orders[1].WindAngleDegrees, Is.EqualTo(-60));
            Assert.That(orders[1].HeadingDegrees, Is.EqualTo(0));
            Assert.That(orders[2].DestinationKey, Is.EqualTo("port:1"));
            Assert.That(orders[3].Cause, Is.EqualTo("player_wheel"));
            Assert.That(courses.Single().ToDegrees, Is.EqualTo(80));
            Assert.That(arrivals.Single().DestinationKey, Is.EqualTo("port:1"));
        }

        [Test]
        public void FigureEventsCarryTheCrewIdAndHowItChanged()
        {
            Attach();
            var figures = new List<CrewFigureChanged>();
            VirtualCrewApi.Events.Subscribe<CrewFigureChanged>(figures.Add);
            _core.Events.Publish(new FigureChanged { CrewId = "c1", How = "built" });
            _core.Events.Publish(new FigureChanged { CrewId = "c1", How = "redressed" });
            _core.Events.Publish(new FigureChanged { CrewId = "c2", How = "removed" });

            Assert.That(figures.Select(f => f.CrewId + " " + f.How), Is.EqualTo(new[] { "c1 Built", "c1 Redressed", "c2 Removed" }));
        }

        [Test]
        public void KnockDownEventsSayDownAndUp()
        {
            Attach();
            var seen = new List<CrewKnockDownChanged>();
            VirtualCrewApi.Events.Subscribe<CrewKnockDownChanged>(seen.Add);
            _core.Events.Publish(new KnockDownChanged { CrewId = "c1", Down = true, Reason = "splinters" });
            _core.Events.Publish(new KnockDownChanged { CrewId = "c1", Down = false, Reason = "splinters" });

            Assert.That(seen.Select(e => e.CrewId + " " + e.Down + " " + e.Reason), Is.EqualTo(new[] { "c1 True splinters", "c1 False splinters" }));
        }

        [Test]
        public void AThrowingEventHandlerIsReportedAndOthersStillRun()
        {
            Attach();
            int ran = 0;
            VirtualCrewApi.Events.Subscribe<CrewTaskCreated>(e => throw new InvalidOperationException("bad handler"));
            VirtualCrewApi.Events.Subscribe<CrewTaskCreated>(e => ran++);
            VirtualCrewApi.Tasks.Submit(new FakeTask("x"), "dw");
            Assert.That(ran, Is.EqualTo(1));
            Assert.That(_failures, Is.EqualTo(new[] { "bad handler" }));
        }

        [Test]
        public void DetachDropsSubscriptions()
        {
            Attach();
            int seen = 0;
            VirtualCrewApi.Events.Subscribe<CrewTaskCreated>(e => seen++);
            var events = VirtualCrewApi.Events;
            ApiHost.Detach();
            _core.Tasks.Submit(new FakeTask("after"));
            Assert.That(seen, Is.EqualTo(0));
            Assert.Throws<InvalidOperationException>(() => events.Subscribe<CrewTaskCreated>(e => { }));
        }

        // ------------------------------------------------------------------ crew queries

        [Test]
        public void CrewSnapshotsReadTheRoster()
        {
            var gunner = new Crewman("Ann", ShipRole.Other, new Random(1));
            gunner.SetRoleId("dw.gunner");
            var hand = new Crewman("Bo", ShipRole.Deckhand, new Random(2));
            var crew = new List<Crewman> { gunner, hand };
            var query = new CrewQueryService(() => crew, () => null, c => c.Role == ShipRole.Deckhand);

            var aboard = query.Aboard();
            Assert.That(aboard.Select(m => m.RoleId), Is.EqualTo(new[] { "dw.gunner", "Deckhand" }));
            Assert.That(aboard.All(m => m.Awake && m.Free && m.TaskId == null));
            Assert.That(aboard[0].Effective.Dexterity, Is.EqualTo(gunner.Dexterity));
            Assert.That(aboard[0].Effective["D"], Is.EqualTo(gunner.Dexterity));
            Assert.That(query.IsRole(gunner, "dw.gunner"));
            Assert.That(query.IsDeckhand(hand) && !query.IsDeckhand(gunner));
            Assert.That(query.CanDo(m => m.Role == "dw.gunner"));
            Assert.That(query.CanDo(m => m.Role == "Navigator"), Is.False);
        }

        [Test]
        public void SayPassesTheLineToThePluginsSpeech()
        {
            var ann = new Crewman("Ann", ShipRole.Deckhand, new Random(1));
            var query = new CrewQueryService(() => new[] { ann }, () => null, c => true);
            Assert.That(query.Say(ann, "dw.fire"), Is.False, "nothing to speak with");
            string said = null;
            query.Speak = (c, section, tokens) => { said = c.Name + " " + section + " " + tokens["thing"]; return true; };
            Assert.That(query.Say(ann, "dw.fire", new Dictionary<string, string> { { "thing", "the brig" } }));
            Assert.That(said, Is.EqualTo("Ann dw.fire the brig"));
            Assert.That(query.Say(null, "dw.fire"), Is.False);
            Assert.Throws<ArgumentException>(() => query.Say(ann, ""));
        }

        [TestCase("Serve gun", "bark.task.serve_gun bark.task.servetask bark.task")]
        [TestCase("Stow (larboard) guns!", "bark.task.stow_larboard_guns bark.task.servetask bark.task")]
        [TestCase("", "bark.task.servetask bark.task")]
        public void ATasksLinesGoByItsLabelThenItsClass(string label, string expected) =>
            Assert.That(string.Join(" ", TaskBarks.Sections(label, "ServeTask")), Is.EqualTo(expected));

        [TestCase("shanty.sing", "bark.downtime.shanty.sing")]
        [TestCase("my-mod.Play_dice", "bark.downtime.my_mod.play_dice")]
        public void ADowntimeActivitysLinesGoByItsId(string id, string expected)
        {
            Assert.That(TaskBarks.Downtime(id), Is.EqualTo(expected));
            var lib = LineLibrary.Parse("[" + expected + "]\nHeave ho!");
            Assert.That(lib.Warnings, Is.Empty, lib.Summary());
            Assert.That(lib.Section(TaskBarks.Downtime(id)), Is.Not.Null);
        }

        // ------------------------------------------------------------------ priorities

        // The published values must be the built-in tasks' own (the plugin's constants are internal).
        [TestCase("BailTask", "PriorityBail", nameof(CrewPriorities.Bailing))]
        [TestCase("CaulkHullTask", "PriorityCaulk", nameof(CrewPriorities.Idle))]
        [TestCase("HaulLoadTask", "PriorityHaulLoad", nameof(CrewPriorities.HaulCargo))]
        [TestCase("HaulSellTask", "PriorityHaulSell", nameof(CrewPriorities.HaulCargo))]
        [TestCase("LanternTask", "PriorityLantern", nameof(CrewPriorities.Lanterns))]
        [TestCase("MooringTask", "PriorityMooring", nameof(CrewPriorities.Mooring))]
        [TestCase("MooringTask", "PriorityThrowLine", nameof(CrewPriorities.ThrowLine))]
        [TestCase("OverboardLineTask", "PriorityRescueLine", nameof(CrewPriorities.RescueLine))]
        [TestCase("SailStorageTask", "PrioritySailStorage", nameof(CrewPriorities.SailStorage))]
        [TestCase("SailWorkTask", "PrioritySailWork", nameof(CrewPriorities.SailOrders))]
        [TestCase("ShoreLeaveTask", "PriorityShoreLeave", nameof(CrewPriorities.ShoreLeave))]
        [TestCase("SwabDecksTask", "PrioritySwabDecks", nameof(CrewPriorities.SwabDecks))]
        [TestCase("TrimTask", "PriorityAutoTrim", nameof(CrewPriorities.AutoTrim))]
        public void PublishedPrioritiesMatchTheBuiltInTasks(string type, string constant, string published)
        {
            var taskType = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew." + type, throwOnError: true);
            var field = taskType.GetField(constant, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.That(field, Is.Not.Null, type + "." + constant);
            int builtIn = (int)field.GetRawConstantValue();
            int value = (int)typeof(CrewPriorities).GetField(published).GetValue(null);
            Assert.That(value, Is.EqualTo(builtIn), "CrewPriorities." + published + " vs " + type + "." + constant);
        }

        // ------------------------------------------------------------------ stat curves

        private static CrewStats Stats(int s = 3, int d = 3) => new CrewStats(s, d, 3, 3, 3, 3);

        [Test]
        public void LinearCurvesRunThroughBothEndsAndBeyond()
        {
            var curve = StatCurves.Linear("D", atOne: 1.6, atFive: 0.7);
            Assert.That(curve(Stats(d: 1)), Is.EqualTo(1.6).Within(1e-9));
            Assert.That(curve(Stats(d: 5)), Is.EqualTo(0.7).Within(1e-9));
            Assert.That(curve(Stats(d: 3)), Is.EqualTo(1.15).Within(1e-9));
            Assert.That(curve(Stats(d: 7)), Is.EqualTo(0.25).Within(1e-9), "no clamp past 5");
            Assert.Throws<ArgumentException>(() => StatCurves.Linear("Dex", 1, 1));
        }

        [Test]
        public void BlendsWeighTheirStats()
        {
            var curve = StatCurves.Blend(2.0, 1.0, ("D", 3), ("S", 1));   // weights normalised to 0.75 / 0.25
            Assert.That(curve(Stats(s: 1, d: 5)), Is.EqualTo(2.0 - 0.25 * 4 * 0.75 - 0).Within(1e-9));
            Assert.That(curve(Stats(s: 5, d: 5)), Is.EqualTo(1.0).Within(1e-9));
            Assert.Throws<ArgumentException>(() => StatCurves.Blend(1, 1));
            Assert.Throws<ArgumentException>(() => StatCurves.Blend(1, 1, ("D", 0)));
        }

        [Test]
        public void ScalingTrustsTheCurveButSurvivesABrokenOne()
        {
            var ten = new GameSeconds(10);
            Assert.That(StatCurves.Scale(StatCurves.Linear("S", 2, 0.5), Stats(s: 5), ten, out var p1).Value, Is.EqualTo(5).Within(1e-9));
            Assert.That(p1, Is.Null);
            Assert.That(StatCurves.Scale(null, Stats(), ten, out _), Is.EqualTo(ten));
            Assert.That(StatCurves.Scale(StatCurves.Fixed, Stats(), ten, out _), Is.EqualTo(ten));
            Assert.That(StatCurves.Scale(s => 0, Stats(), ten, out var p2).Value, Is.EqualTo(0), "instant is allowed");
            Assert.That(p2, Is.Null);

            Assert.That(StatCurves.Scale(s => -1, Stats(), ten, out var p3), Is.EqualTo(ten));
            Assert.That(p3, Does.Contain("-1"));
            Assert.That(StatCurves.Scale(s => double.NaN, Stats(), ten, out var p4), Is.EqualTo(ten));
            Assert.That(p4, Is.Not.Null);
            Assert.That(StatCurves.Scale(s => throw new InvalidOperationException("oops"), Stats(), ten, out var p5), Is.EqualTo(ten));
            Assert.That(p5, Does.Contain("oops"));
        }

        [TestCase(CrewPose.Stand, "None")]
        [TestCase(CrewPose.Carry, "None")]
        [TestCase(CrewPose.Work, "Push")]
        [TestCase(CrewPose.Heave, "Rope")]
        [TestCase(CrewPose.Crank, "Crank")]
        [TestCase(CrewPose.Crouch, "Push")]
        [TestCase(CrewPose.Ram, "Push")]
        public void PosesMapOntoTheBodysActions(CrewPose pose, string action)
        {
            var map = typeof(StationTask).GetMethod("ToBodyAction", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(map.Invoke(null, new object[] { pose }).ToString(), Is.EqualTo(action));
        }

        // ------------------------------------------------------------------ stations

        [TestCase("dw", "dw.gun@1,2", null)]
        [TestCase("dw", "dw.", "must start with")]
        [TestCase("dw", "gun@1,2", "must start with")]
        [TestCase("dw", "dwx.gun", "must start with")]
        [TestCase("dw", "dw.helm|path", "reserved")]
        [TestCase("dw", "", "no Key")]
        [TestCase("", "dw.gun", "no ModId")]
        public void StationKeysCarryTheModsPrefix(string mod, string key, string problem)
        {
            string found = StationCatalog.CheckKey(mod, key);
            if (problem == null) Assert.That(found, Is.Null);
            else Assert.That(found, Does.Contain(problem));
        }

        [Test]
        public void TheFirstProviderToGiveAKeyKeepsIt()
        {
            var catalog = new StationCatalog();
            var problems = new List<string>();
            catalog.Problem += (mod, message) => problems.Add(mod + ": " + message);

            catalog.BeginScan();
            Assert.That(catalog.Accept("dw", "dw.gun1"));
            Assert.That(catalog.Accept("dw", "dw.gun1"), Is.False);
            Assert.That(catalog.Accept("dw", "other.gun"), Is.False);
            Assert.That(problems.Count, Is.EqualTo(2));

            // A new scan frees the keys; the same problem isn't reported twice.
            catalog.BeginScan();
            Assert.That(catalog.Accept("dw", "dw.gun1"));
            Assert.That(catalog.Accept("dw", "dw.gun1"), Is.False);
            Assert.That(problems.Count, Is.EqualTo(2));
            Assert.That(StationCatalog.TypeNameFor("dw"), Is.EqualTo("mod:dw"));
        }

        // ------------------------------------------------------------------ time

        [Test]
        public void ClocksReadTheirOwnSourceAndAreZeroWithoutOne()
        {
            Assert.That(GameSeconds.Now, Is.EqualTo(GameSeconds.Zero));
            Attach();
            Assert.That(GameSeconds.Now.Value, Is.EqualTo(100));
            Assert.That(GameHours.Now.Value, Is.EqualTo(30));
            Assert.That(GameHours.Now.HourOfDay, Is.EqualTo(6));
            Assert.That(RealSeconds.Now.Value, Is.EqualTo(50), "play time, not raw real time");

            _clock.WorldSeconds = 130;
            var until = GameSeconds.Now + new GameSeconds(20);
            Assert.That(until > GameSeconds.Now && until.Value == 150);
            Assert.That(RealSeconds.FromMinutes(10).Value, Is.EqualTo(600));
            Assert.That(new GameHours(-1).HourOfDay, Is.EqualTo(23));
        }
    }
}
