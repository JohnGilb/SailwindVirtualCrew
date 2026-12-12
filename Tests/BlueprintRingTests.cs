using System;
using System.Linq;
using NUnit.Framework;

namespace SailwindVirtualCrew.Tests
{
    public class BlueprintRingTests
    {
        private static BlueprintRing.Entry Entry(string hash, int bytes, int minute = 0) => new BlueprintRing.Entry
        {
            Hash = hash,
            VesselName = "boat " + hash,
            FirstLocal = new DateTime(2026, 12, 3, 14, minute, 0),
            LastLocal = new DateTime(2026, 12, 3, 14, minute, 0),
            Gzip = new byte[bytes],
        };

        [Test]
        public void DropsOldestPastBudgetButKeepsNewest()
        {
            var ring = new BlueprintRing(250);
            ring.Add(Entry("a", 100));
            ring.Add(Entry("b", 100));
            ring.Add(Entry("c", 100));
            Assert.That(ring.Snapshot().Select(e => e.Hash), Is.EqualTo(new[] { "b", "c" }));
            Assert.That(ring.Size, Is.EqualTo(200));

            ring.Add(Entry("huge", 1000));
            Assert.That(ring.Snapshot().Select(e => e.Hash), Is.EqualTo(new[] { "huge" }));
        }

        [Test]
        public void TouchMovesAKeptBlueprintNewestAndCountsIt()
        {
            var ring = new BlueprintRing(1000);
            ring.Add(Entry("a", 10));
            ring.Add(Entry("b", 10));
            var later = new DateTime(2026, 12, 3, 15, 0, 0);
            Assert.That(ring.Touch("a", later, "vessel change"), Is.True);
            Assert.That(ring.Touch("zzz", later, "vessel change"), Is.False);

            var list = ring.Snapshot();
            Assert.That(list.Select(e => e.Hash), Is.EqualTo(new[] { "b", "a" }));
            Assert.That(list[1].Seen, Is.EqualTo(2));
            Assert.That(list[1].LastLocal, Is.EqualTo(later));
            Assert.That(list[1].FileName, Is.EqualTo("20261203-140000-a.json"));
        }

        [Test]
        public void AddingTheSameHashReplacesIt()
        {
            var ring = new BlueprintRing(1000);
            ring.Add(Entry("a", 10));
            ring.Add(Entry("a", 30));
            Assert.That(ring.Count, Is.EqualTo(1));
            Assert.That(ring.Size, Is.EqualTo(30));
        }

        [Test]
        public void ZeroCapacityKeepsNothing()
        {
            var ring = new BlueprintRing(1000);
            ring.Add(Entry("a", 10));
            ring.Capacity = 0;
            ring.Add(Entry("b", 10));
            Assert.That(ring.Count, Is.EqualTo(0));
        }

        [Test]
        public void CompressRoundTrips()
        {
            string json = "{\"walk\":[" + string.Join(",", Enumerable.Repeat("1.234", 1000).ToArray()) + "]}";
            byte[] gz = BlueprintRing.Compress(json);
            Assert.That(gz.Length, Is.LessThan(json.Length / 4));
            Assert.That(BlueprintRing.Decompress(gz), Is.EqualTo(json));
        }
    }

    public class SessionLabelTests
    {
        [Test]
        public void LabelShowsTimesAndAnUncleanEnd()
        {
            var info = new SessionArchive.Info
            {
                Start = new DateTime(2026, 12, 3, 14, 2, 0),
                End = new DateTime(2026, 12, 3, 16, 40, 0),
                Ended = true,
            };
            Assert.That(info.Label, Is.EqualTo("Thu 3 Dec, 14:02 – 16:40"));
            info.Ended = false;
            info.End = new DateTime(2026, 12, 4, 1, 5, 0);
            Assert.That(info.Label, Is.EqualTo("Thu 3 Dec, 14:02 – Fri 4 Dec, 01:05 (didn't close normally)"));
        }
    }
}
