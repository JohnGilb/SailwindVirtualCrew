using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    public class CargoTallyTests
    {
        private static string Coin(int currency) => new[] { "lions", "dragons", "crowns", "gold lions" }[currency];
        private static CargoPiece Piece(string name, double pounds, int? price = null, int currency = 0) =>
            new CargoPiece { Name = name, Pounds = pounds, Price = price, Currency = currency };

        [Test]
        public void EachKindIsCountedPricedAndWeighed()
        {
            var tally = new CargoTally(new[] { Piece("silk", 50, 900), Piece("dates", 600, 170), Piece("dates", 600, 170) });
            Assert.That(tally.Rows(Coin), Is.EqualTo(new[] { "2 dates: 340 lions, 1,200 pounds", "1 silk: 900 lions, 50 pounds" }));
            Assert.That((tally.Count, tally.Priced, tally.Spent(Coin), tally.Pounds), Is.EqualTo((3, "all", "1,240 lions", "1,250")));
        }

        [Test]
        public void ContractsAreListedMostPressingFirst()
        {
            ContractPiece Contract(int mission, string name, string to, double pounds, int days) =>
                new ContractPiece { Mission = mission, Name = name, Destination = to, Pounds = pounds, DaysLeft = days };
            var tally = new ContractTally(new[]
            {
                Contract(1, "dates", "Gold Rock City", 600, 5), Contract(1, "dates", "Gold Rock City", 600, 5),
                Contract(3, "silk", "Dragon Cliffs", 50, -2), Contract(0, "dates", "Neverdin", 600, 1),
            });
            Assert.That(tally.Rows(), Is.EqualTo(new[]
            {
                "1 silk for Dragon Cliffs: 50 pounds, 2 days late",
                "1 dates for Neverdin: 600 pounds, due tomorrow",
                "2 dates for Gold Rock City: 1,200 pounds, due in 5 days",
            }));
            Assert.That((tally.Count, tally.Contracts, tally.Pounds), Is.EqualTo((4, 3, "1,850")));
            Assert.That(ContractTally.Due(0), Is.EqualTo("due today"));
            Assert.That(ContractTally.Due(-1), Is.EqualTo("a day late"));
        }

        [Test]
        public void DifferentCoinsAreNotAddedTogether()
        {
            var tally = new CargoTally(new[] { Piece("dates", 10, 20, 2), Piece("dates", 10, 340), Piece("dates", 10, 5, 2) });
            Assert.That(tally.Rows(Coin), Is.EqualTo(new[] { "3 dates: 340 lions and 25 crowns, 30 pounds" }));
        }

        [Test]
        public void CargoWithNoPriceOnRecordSaysSo()
        {
            var tally = new CargoTally(new[] { Piece("dates", 10, 20), Piece("dates", 10), Piece("silk", 5) });
            Assert.That(tally.Rows(Coin), Is.EqualTo(new[] { "2 dates: 20 lions for 1 of them, 20 pounds", "1 silk: no price on record, 5 pounds" }));
            Assert.That(tally.Priced, Is.EqualTo("some"));
            Assert.That(new CargoTally(new[] { Piece("silk", 5) }).Priced, Is.EqualTo("none"));
        }
    }
}
