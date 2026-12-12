using System.Collections.Generic;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class CrateOwnerTests
    {
        [Test]
        public void TheKeyGoesRoundTheOwners()
        {
            Assert.That(CrateOwnerBook.Next(null), Is.EqualTo(ShipRole.Quartermaster));
            Assert.That(CrateOwnerBook.Next(ShipRole.Quartermaster), Is.Null);
            Assert.That(CrateOwnerBook.Next(ShipRole.Steward), Is.Null, "an owner not on the list goes to nobody");
        }

        [Test]
        public void ACrateIsNobodysUntilAssignedAndAgainOnceForgotten()
        {
            var book = new CrateOwnerBook();
            Assert.That(book.OwnerOf(7), Is.Null);
            book.Assign(7, ShipRole.Quartermaster);
            Assert.That(book.OwnerOf(7), Is.EqualTo(ShipRole.Quartermaster));
            Assert.That(book.OwnerOf(8), Is.Null);
            book.Forget(7);
            Assert.That(book.OwnerOf(7), Is.Null);
            book.Assign(7, ShipRole.Quartermaster);
            book.Assign(7, null);
            Assert.That(book.Snapshot(), Is.Empty);
        }

        [Test]
        public void OwnersSurviveTheSave()
        {
            var book = new CrateOwnerBook();
            book.Assign(1234567890, ShipRole.Quartermaster);
            var loaded = ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData { crateOwners = book.Snapshot() }));
            var restored = new CrateOwnerBook();
            restored.Restore(loaded.crateOwners);
            Assert.That(restored.OwnerOf(1234567890), Is.EqualTo(ShipRole.Quartermaster));
        }

        [Test]
        public void OlderSavesAndUnknownRolesAreNobodys()
        {
            var book = new CrateOwnerBook();
            book.Assign(1, ShipRole.Quartermaster);
            book.Restore(new Dictionary<int, string> { { 2, "Cooper" }, { 3, "99" }, { 4, null }, { 5, "Quartermaster" } });
            Assert.That(book.Snapshot().Keys, Is.EquivalentTo(new[] { 5 }));
            book.Restore(null);
            Assert.That(book.Snapshot(), Is.Empty);
        }
    }
}
