using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class ModTextTests
    {
        [TestCase(null, null)]
        [TestCase(" \n ", null)]
        [TestCase("<>", null)]
        [TestCase("  Kite ", "Kite")]
        [TestCase("Old\r\n Faithful\tgaff (2)", "Old Faithful gaff (2)")]
        [TestCase("<size=99>Kite</size>", "size=99Kite/size")]
        public void ANameFromAModIsMadeFitToShow(string given, string shown) => Assert.That(ModText.Name(given), Is.EqualTo(shown));

        [Test]
        public void ALongOneIsCutButNotThroughACharacter()
        {
            string full = new string('a', ModText.LongestName);
            Assert.That(ModText.Name(full), Is.EqualTo(full));
            Assert.That(ModText.Name(full + "b"), Is.EqualTo(full));
            Assert.That(ModText.Name(full.Substring(1) + "\U0001F6A2"), Is.EqualTo(full.Substring(1)));
            Assert.That(ModText.Name(full.Substring(1) + " b"), Is.EqualTo(full.Substring(1)));
        }
    }
}
