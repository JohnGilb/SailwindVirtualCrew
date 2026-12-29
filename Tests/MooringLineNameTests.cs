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
    }
}
