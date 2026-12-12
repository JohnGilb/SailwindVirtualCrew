using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew;

namespace SailwindVirtualCrew.Tests
{
    public class LogRingTests
    {
        [Test]
        public void KeepsNewestLinesWithinCapacity()
        {
            var ring = new LogRing(20);
            for (int i = 0; i < 10; i++)
                ring.Add("line" + i); // 5 characters each, 6 with the newline: three fit in 20
            Assert.That(ring.Size, Is.LessThanOrEqualTo(20));
            Assert.That(ring.Snapshot(), Is.EqualTo(new[] { "line7", "line8", "line9" }));
        }

        [Test]
        public void KeepsOneOverlongLine()
        {
            var ring = new LogRing(4);
            ring.Add("short");
            ring.Add("a much longer line");
            Assert.That(ring.Snapshot(), Is.EqualTo(new[] { "a much longer line" }));
        }

        [Test]
        public void ZeroCapacityKeepsNothing()
        {
            var ring = new LogRing(100);
            ring.Add("kept");
            ring.Capacity = 0;
            ring.Add("dropped");
            Assert.That(ring.Count, Is.EqualTo(0));
            Assert.That(ring.Size, Is.EqualTo(0));
        }

        [Test]
        public void EvictedHeaderLeadsTheDump()
        {
            var ring = new LogRing(30);
            ring.Add("HEADER-1", isHeader: true);
            ring.Add("record-a");
            ring.Add("record-b");
            ring.Add("record-c");
            ring.Add("record-d");
            var lines = ring.Snapshot();
            Assert.That(lines.First(), Is.EqualTo("HEADER-1"));
            Assert.That(lines.Last(), Is.EqualTo("record-d"));
            Assert.That(lines.Count(l => l == "HEADER-1"), Is.EqualTo(1));
        }

        [Test]
        public void NewerKeptHeaderReplacesEvictedOne()
        {
            var ring = new LogRing(30);
            ring.Add("HEADER-1", isHeader: true);
            ring.Add("record-a");
            ring.Add("record-b");
            ring.Add("HEADER-2", isHeader: true);
            ring.Add("record-c");
            // HEADER-1 and record-a have fallen off; HEADER-2 is still held, after record-b.
            var lines = ring.Snapshot();
            Assert.That(lines.First(), Is.EqualTo("HEADER-1"), "record-b still needs the header it was recorded under");
            Assert.That(lines, Does.Contain("HEADER-2"));

            ring.Add("record-d");
            ring.Add("record-e");
            Assert.That(ring.Snapshot().First(), Is.EqualTo("HEADER-2"));
        }
    }

    public class ReportScrubTests
    {
        [Test]
        public void ScrubsProfileWithEitherSlash()
        {
            string text = @"Loading C:\Users\Someone\AppData\x.dll and C:/users/someone/AppData/LocalLow/y";
            string scrubbed = CrewReport.Scrub(text, @"C:\Users\Someone");
            Assert.That(scrubbed, Is.EqualTo(@"Loading %USERPROFILE%\AppData\x.dll and %USERPROFILE%/AppData/LocalLow/y"));
        }

        [Test]
        public void LeavesTextWithoutProfileAlone()
        {
            Assert.That(CrewReport.Scrub("D:\\Games\\Sailwind", @"C:\Users\Someone"), Is.EqualTo("D:\\Games\\Sailwind"));
            Assert.That(CrewReport.Scrub("anything", null), Is.EqualTo("anything"));
        }
    }
}
