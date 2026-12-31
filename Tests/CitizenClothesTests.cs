using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class CitizenClothesTests
    {
        [TestCase("Chr_Head_Female_03", CitizenPiece.Head)]
        [TestCase("Chr_HeadCoverings_No_Hair_09", CitizenPiece.Head)]
        [TestCase("Chr_Torso_Male_08", CitizenPiece.Top)]
        [TestCase("Chr_ArmLowerLeft_Male_00", CitizenPiece.Top)]
        [TestCase("Chr_BackAttachment_15", CitizenPiece.Top)]
        [TestCase("Chr_Hips_Male_05", CitizenPiece.Legs)]
        [TestCase("Chr_LegRight_Male_04", CitizenPiece.Legs)]
        [TestCase("Chr_CapeMercy_Inuit_Coat", CitizenPiece.Top)]
        [TestCase("Chr_CapeMercy_Inuit_SleeveR", CitizenPiece.Top)]
        [TestCase("Chr_CapeMercy_Inuit_MittenL", CitizenPiece.Top)]
        [TestCase("Chr_CapeMercy_Inuit_HoodDown", CitizenPiece.Top)]
        [TestCase("Chr_CapeMercy_Inuit_Hood", CitizenPiece.Head)]
        [TestCase("Chr_CapeMercy_Inuit_Trousers", CitizenPiece.Legs)]
        [TestCase("Chr_CapeMercy_Inuit_BootR", CitizenPiece.Legs)]
        [TestCase("Something", CitizenPiece.Unknown)]
        public void APieceIsKnownByItsName(string name, CitizenPiece piece) => Assert.That(CitizenClothes.Of(name), Is.EqualTo(piece));

        [Test]
        public void ACapeOrABeltDressesNobody()
        {
            Assert.That(CitizenClothes.IsTorso("Chr_BackAttachment_15"), Is.False);
            Assert.That(CitizenClothes.IsTorso("Chr_CapeMercy_Inuit_Coat"), Is.True);
            Assert.That(CitizenClothes.IsHips("Chr_HipsAttachment_12"), Is.False);
            Assert.That(CitizenClothes.IsHips("Chr_CapeMercy_Inuit_Trousers"), Is.True);
        }
    }
}
