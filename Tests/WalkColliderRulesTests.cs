using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class WalkColliderRulesTests
    {
        [TestCase("trapdoor", true)]
        [TestCase("Trapdoor (2)", true)]
        [TestCase("hatch", true)]
        [TestCase("cargo_hatch_lid", true)]
        [TestCase("deck_with_hatches", false)]
        [TestCase("hatch_deck", false)]
        [TestCase("structure", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void MovingHatchNames(string name, bool moving) =>
            Assert.That(WalkColliderRules.IsMovingHatchName(name), Is.EqualTo(moving));
    }
}
