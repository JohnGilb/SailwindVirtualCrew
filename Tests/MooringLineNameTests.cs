using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class MooringLineNameTests
    {
        [TestCase("mooring_rope_front_left", "Port", "port bow line")]
        [TestCase("front_mooring_rope_left (1)", null, "port bow line")]
        [TestCase("mooringRopeBackRight", "Starboard", "starboard stern line")]
        [TestCase("rope mid R", "Starboard", "starboard midships line")]
        [TestCase("Rope (3)", "Port", "port line")]
        [TestCase("Rope", null, "mooring line")]
        [TestCase(null, null, "mooring line")]
        public void AreASailors(string objectName, string side, string spoken) =>
            Assert.That(MooringLineNames.Spoken(objectName, side), Is.EqualTo(spoken));

        // Where her fairleads are, as on the cog and the Lowland yacht, whose lines are named end for end.
        [TestCase(3.2f, "Starboard", "mooring_rope_back_left", "starboard bow line")]
        [TestCase(-5f, "Port", "mooring_rope_front_right", "port stern line")]
        [TestCase(-1f, "Port", "mooring_rope_front_right", "port midships line")]
        public void TheHullOverrulesTheObjectName(float fore, string side, string objectName, string spoken) =>
            Assert.That(MooringLineNames.Spoken(objectName, side, MooringLineNames.EndOf(fore, -5f, 3.2f)), Is.EqualTo(spoken));

        [Test]
        public void ASingleLineIsNamedByItsObject() =>
            Assert.That(MooringLineNames.Spoken("mooring_rope_bow", "Port", MooringLineNames.EndOf(3.3f, 3.3f, 3.3f)), Is.EqualTo("port bow line"));
    }
}
