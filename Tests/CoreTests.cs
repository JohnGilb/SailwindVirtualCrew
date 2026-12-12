using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    // The core assembly (architecture step 3): no Unity, so everything here runs as plain unit tests.

    [TestFixture]
    public class EventBusTests
    {
        private sealed class Ping : ICrewEvent { public int N; }
        private sealed class Pong : ICrewEvent { }

        [Test]
        public void DeliversToSubscribersOfThatTypeOnly()
        {
            var bus = new EventBus();
            var pings = new List<int>();
            int pongs = 0;
            bus.Subscribe<Ping>(p => pings.Add(p.N));
            bus.Subscribe<Pong>(_ => pongs++);
            bus.Publish(new Ping { N = 1 });
            bus.Publish(new Ping { N = 2 });
            Assert.That(pings, Is.EqualTo(new[] { 1, 2 }));
            Assert.That(pongs, Is.EqualTo(0));
        }

        [Test]
        public void UnsubscribeStopsDelivery()
        {
            var bus = new EventBus();
            int count = 0;
            IDisposable sub = bus.Subscribe<Ping>(_ => count++);
            bus.Publish(new Ping());
            sub.Dispose();
            sub.Dispose(); // twice is harmless
            bus.Publish(new Ping());
            Assert.That(count, Is.EqualTo(1));
            Assert.That(bus.SubscriberCount<Ping>(), Is.EqualTo(0));
        }

        [Test]
        public void AFailingSubscriberDoesNotStopTheOthers()
        {
            var bus = new EventBus();
            var failures = new List<Exception>();
            bus.HandlerFailed += (ex, e) => failures.Add(ex);
            int reached = 0;
            bus.Subscribe<Ping>(_ => throw new InvalidOperationException("boom"));
            bus.Subscribe<Ping>(_ => reached++);
            bus.Publish(new Ping());
            Assert.That(reached, Is.EqualTo(1));
            Assert.That(failures.Single().Message, Is.EqualTo("boom"));
        }

        [Test]
        public void SubscribingDuringPublishTakesEffectNextTime()
        {
            var bus = new EventBus();
            int late = 0;
            bus.Subscribe<Ping>(_ => bus.Subscribe<Ping>(__ => late++));
            bus.Publish(new Ping());
            Assert.That(late, Is.EqualTo(0));
            bus.Publish(new Ping());
            Assert.That(late, Is.EqualTo(1));
        }

        [Test]
        public void PublishedSeesEveryEventAfterItsSubscribers()
        {
            var bus = new EventBus();
            var order = new List<string>();
            bus.Subscribe<Ping>(_ => order.Add("subscriber"));
            bus.Published += e => order.Add("published:" + e.GetType().Name);
            bus.Publish(new Ping());
            bus.Publish(new Pong());
            Assert.That(order, Is.EqualTo(new[] { "subscriber", "published:Ping", "published:Pong" }));
        }
    }

    [TestFixture]
    public class CommandLogTests
    {
        [Test]
        public void CommandsGetIdsSourcesAndNesting()
        {
            var bus = new EventBus();
            var log = new CommandLog(bus);
            var issued = new List<CommandIssued>();
            bus.Subscribe<CommandIssued>(issued.Add);

            using (var outer = log.Begin(CommandSource.Player("Piloting window"), "autopilot.engage"))
            {
                Assert.That(log.Current, Is.SameAs(outer));
                using (var inner = log.Begin(CommandSource.System("handoff"), "pilot.post", "Homer"))
                {
                    Assert.That(log.Current, Is.SameAs(inner));
                    Assert.That(inner.ParentId, Is.EqualTo(outer.Id));
                }
                Assert.That(log.Current, Is.SameAs(outer));
            }
            Assert.That(log.Current, Is.Null);

            Assert.That(issued.Select(i => i.Name), Is.EqualTo(new[] { "autopilot.engage", "pilot.post" }));
            Assert.That(issued[0].Source.Kind, Is.EqualTo(CommandSourceKind.Player));
            Assert.That(issued[0].Source.ToString(), Is.EqualTo("Player:Piloting window"));
            Assert.That(issued[1].Detail, Is.EqualTo("Homer"));
            Assert.That(issued[1].ParentId, Is.EqualTo(issued[0].CommandId));
        }

        [Test]
        public void RejectRecordsTheReasonOnceAndReturnsFalse()
        {
            var bus = new EventBus();
            var log = new CommandLog(bus);
            var rejected = new List<CommandRejected>();
            bus.Subscribe<CommandRejected>(rejected.Add);
            using (var cmd = log.Begin(CommandSource.Player(), "crew.fire"))
            {
                Assert.That(cmd.Reject("not in the crew"), Is.False);
                cmd.Reject("again");
                Assert.That(cmd.Rejected, Is.True);
                Assert.That(cmd.RejectReason, Is.EqualTo("not in the crew"));
            }
            Assert.That(rejected.Single().Reason, Is.EqualTo("not in the crew"));
            Assert.That(rejected.Single().Name, Is.EqualTo("crew.fire"));
            // Who gave the order goes with the refusal, so the Captain's own can be shown to them.
            Assert.That(rejected.Single().Source.Kind, Is.EqualTo(CommandSourceKind.Player));
        }

        [Test]
        public void EndingAnOuterScopeClosesForgottenInnerOnes()
        {
            var log = new CommandLog(new EventBus());
            var outer = log.Begin(CommandSource.Player(), "outer");
            log.Begin(CommandSource.Player(), "inner-never-disposed");
            outer.Dispose();
            Assert.That(log.Current, Is.Null);
        }
    }

    [TestFixture]
    public class TraceTests
    {
        [Test]
        public void RingBufferKeepsTheNewestRecords()
        {
            var trace = new TraceBuffer(4);
            for (int i = 1; i <= 6; i++)
                trace.Record(TraceKind.Note, "n" + i, i, i * 10, 0);
            Assert.That(trace.LastSeq, Is.EqualTo(6));
            Assert.That(trace.Count, Is.EqualTo(4));
            Assert.That(trace.Dropped, Is.EqualTo(2));
            Assert.That(trace.Since(0).Select(r => r.Payload), Is.EqualTo(new[] { "n3", "n4", "n5", "n6" }));
            Assert.That(trace.Since(4).Select(r => r.Seq), Is.EqualTo(new[] { 5L, 6L }));
            Assert.That(trace.Since(6), Is.Empty);
            Assert.That(trace.Since(0, max: 2).Select(r => r.Seq), Is.EqualTo(new[] { 3L, 4L }));
        }

        [Test]
        public void CoreRecordsEveryEventWithClockAndCommand()
        {
            var clock = new ManualClock { GameHours = 100.5, RealSeconds = 12 };
            var core = new CrewCore(clock, new SystemRandom(1), traceCapacity: 64);
            using (core.Commands.Begin(CommandSource.Player("Crew Roster"), "crew.fire", "Mira"))
                core.Events.Publish(new CrewFired { CrewId = "c1", Name = "Mira", Role = "Deckhand" });
            clock.GameHours = 101;
            core.Note("after");

            var records = core.Trace.Since(0);
            Assert.That(records.Select(r => r.Payload.GetType().Name), Is.EqualTo(new[] { "CommandIssued", "CrewFired", "String" }));
            Assert.That(records[1].CommandId, Is.EqualTo(((CommandIssued)records[0].Payload).CommandId));
            Assert.That(records[1].GameHours, Is.EqualTo(100.5));
            Assert.That(records[2].CommandId, Is.EqualTo(0), "the note was outside the command");
            Assert.That(records[2].GameHours, Is.EqualTo(101));
        }

        [Test]
        public void JsonLinesAreValidAndCarryEventFields()
        {
            var core = new CrewCore(new ManualClock { GameHours = 1.25, RealSeconds = 3 });
            using (core.Commands.Begin(CommandSource.Mod("dangerouswaters"), "cannon.fire", "aft \"quoted\""))
                core.Events.Publish(new AutopilotOrderChanged { Mode = "heading", Value = 45, Engaged = true });

            string text = TraceJson.Lines(core.Trace.Since(0));
            var lines = text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Assert.That(lines.Length, Is.EqualTo(2));
            var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
            var issued = (Dictionary<string, object>)serializer.DeserializeObject(lines[0]);
            var order = (Dictionary<string, object>)serializer.DeserializeObject(lines[1]);
            Assert.That(issued["type"], Is.EqualTo("CommandIssued"));
            Assert.That(((Dictionary<string, object>)issued["data"])["Detail"], Is.EqualTo("aft \"quoted\""));
            Assert.That(((Dictionary<string, object>)issued["data"])["Source"], Is.EqualTo("Mod:dangerouswaters"));
            Assert.That(order["type"], Is.EqualTo("AutopilotOrderChanged"));
            Assert.That(order["cmd"], Is.EqualTo(1));
            Assert.That(order["text"], Is.EqualTo("autopilot heading 45 (engaged)"));
            Assert.That(((Dictionary<string, object>)order["data"])["Engaged"], Is.EqualTo(true));
        }
    }
}
