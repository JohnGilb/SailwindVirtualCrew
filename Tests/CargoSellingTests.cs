using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Selling a share of the cargo: how much, and which pieces.</summary>
    public class CargoSellingTests
    {
        private sealed class Piece
        {
            public string Id, Kind;
            public StowedPlace Place;
        }

        private static Piece At(string id, string kind, int level, int layer, double towardsBow) =>
            new Piece { Id = id, Kind = kind, Place = new StowedPlace { Level = level, Layer = layer, TowardsStart = towardsBow } };

        private static string[] Pick(int percent, params Piece[] pieces) =>
            CargoSelling.Pick(pieces, p => p.Kind, p => p.Place, percent).Select(p => p.Id).ToArray();

        [TestCase(20, 25, 5)]
        [TestCase(10, 25, 3)]
        [TestCase(15, 50, 8)]
        [TestCase(5, 75, 4)]
        [TestCase(1, 25, 1)]
        [TestCase(7, 100, 7)]
        [TestCase(0, 50, 0)]
        public void AShareIsTheNearestWholePieceAndAtLeastOne(int pieces, int percent, int expected) =>
            Assert.That(CargoSelling.Count(pieces, percent), Is.EqualTo(expected));

        [Test]
        public void TheTopDeckThenTheTopsOfStacksThenFromTheStern()
        {
            var cargo = new[]
            {
                At("hold bow floor", "fish", 0, 0, 5), At("hold stern floor", "fish", 0, 0, -5), At("hold bow top", "fish", 0, 1, 5),
                At("hold stern top", "fish", 0, 1, -5), At("deck bow", "fish", 1, 0, 5), At("deck stern", "fish", 1, 0, -5),
            };
            string[] order = { "deck stern", "deck bow", "hold stern top", "hold bow top", "hold stern floor", "hold bow floor" };
            Assert.That(Pick(100, cargo), Is.EqualTo(order));
            Assert.That(Pick(50, cargo), Is.EqualTo(order.Take(3)));
        }

        [Test]
        public void AShareOfAllTypesIsThatShareOfEach()
        {
            // All the fish is easier to get at than any of the gold; half of each goes all the same.
            var cargo = Enumerable.Range(0, 8).Select(i => At("f" + i, "fish", 1, 0, i))
                .Concat(Enumerable.Range(0, 4).Select(i => At("g" + i, "gold", 0, 0, i))).ToArray();
            Assert.That(Pick(50, cargo), Is.EqualTo(new[] { "f0", "f1", "f2", "f3", "g0", "g1" }));
        }

        [Test]
        public void TheQuestionCountsEachKindMostFirst()
        {
            var names = Enumerable.Repeat("gold", 10).Concat(Enumerable.Repeat("fish", 20)).Concat(Enumerable.Repeat("iron", 15));
            Assert.That(CargoSelling.Question(CargoSelling.Kinds(names)),
                Is.EqualTo("We have 20 fish, 15 iron and 10 gold on board. What should we sell here?"));
        }
    }
}
