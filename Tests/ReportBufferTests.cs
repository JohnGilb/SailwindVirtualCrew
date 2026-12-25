using NUnit.Framework;

namespace SailwindVirtualCrew.Tests
{
    public class ReportBufferTests
    {
        // What the buffers keep is Black Box's, tested there. It is not loaded here.
        [Test]
        public void WithoutBlackBoxNothingIsRecordedAndNothingFails()
        {
            Assert.That(ReportBuffers.Box.Installed, Is.False);
            Assert.That(ReportBuffers.VesselEnabled, Is.False);
            var buffer = new ReportBuffer(ReportBuffers.Box, "a.txt", 1000);
            buffer.Add("header", true);
            buffer.Add("line");
            Assert.That(buffer.Capacity, Is.EqualTo(0));
            Assert.That(buffer.Size, Is.EqualTo(0));
            Assert.That(buffer.Snapshot(), Is.Empty);
        }
    }
}
