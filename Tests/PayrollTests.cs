using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Crew pay as a core service (architecture step 6).</summary>
    [TestFixture]
    public class PayrollTests
    {
        private sealed class FakePurse : IPurse, ICurrencyExchange
        {
            public readonly int[] Coins = new int[4];
            public readonly List<string> Log = new List<string>();
            public float Rate = 1f; // currency 1 is worth this many of currency 0
            public int Balance(int currency) => Coins[currency];
            public void Take(int currency, int amount) => Coins[currency] -= amount;
            public void Record(int amount, int currency) => Log.Add(amount + "@" + currency);
            public int Convert(int amount, int from, int to) =>
                from == to ? amount : from == 1 && to == 0 ? (int)(amount * Rate) : (int)(amount / Rate);
        }

        private FakePurse _purse;
        private CrewPayroll _pay;

        [SetUp]
        public void SetUp()
        {
            _purse = new FakePurse();
            _pay = new CrewPayroll(_purse, _purse);
        }

        [Test]
        public void SalariesArePaidAsFarAsThePurseGoes()
        {
            _purse.Coins[0] = 25;
            Assert.That(_pay.PayDailySalaries(3), Is.EqualTo(25), "10 + 10 + the last 5");
            Assert.That(_purse.Coins[0], Is.EqualTo(0));
            Assert.That(_pay.TotalSalaryPaidByCurrency, Is.EqualTo(new[] { 25, 0, 0, 0 }));
            Assert.That(_purse.Log, Is.EqualTo(new[] { "-25@0" }), "one log entry for the day");
            Assert.That(_pay.PayDailySalaries(3), Is.EqualTo(0));
            Assert.That(_purse.Log.Count, Is.EqualTo(1), "nothing paid, nothing logged");
        }

        [Test]
        public void SalaryIsDrawnFromTheCoinThePlayerHasMostOfAtStartingRates()
        {
            Assert.That(_pay.SalaryCurrency, Is.EqualTo(0), "an empty purse names Al'Ankh Lions");

            // Starting rates: 10 A = 45.5 units, 80 E = 42.1, 20 C = 40. Al'Ankh wins.
            _purse.Coins[0] = 10; _purse.Coins[1] = 80; _purse.Coins[2] = 20;
            Assert.That(_pay.SalaryCurrency, Is.EqualTo(0));
            _purse.Coins[1] = 90; // 47.4 units
            Assert.That(_pay.SalaryCurrency, Is.EqualTo(1));
            _purse.Coins[2] = 24; // 48 units
            Assert.That(_pay.SalaryCurrency, Is.EqualTo(2));

            Assert.That(_pay.PayDailySalaries(2), Is.EqualTo(24), "20 + the last 4 Crowns");
            Assert.That(_purse.Coins[2], Is.EqualTo(0));
            Assert.That(_purse.Log, Is.EqualTo(new[] { "-24@2" }));
            Assert.That(_pay.TotalSalaryPaidByCurrency, Is.EqualTo(new[] { 0, 0, 24, 0 }));

            Assert.That(_pay.SalaryCurrency, Is.EqualTo(1), "next day: Dragons now");
            Assert.That(_pay.PayDailySalaries(1), Is.EqualTo(80));
            Assert.That(_purse.Coins[1], Is.EqualTo(10));
        }

        [Test]
        public void GoldIsNeverTakenAsSalary()
        {
            _purse.Coins[3] = 1000;
            _purse.Coins[1] = 5;
            Assert.That(_pay.SalaryCurrency, Is.EqualTo(1), "gold is ignored however much there is");
            Assert.That(CrewPayroll.SalaryPerCrewPerDay(3), Is.EqualTo(0));
            Assert.That(_pay.PayDailySalaries(1), Is.EqualTo(5));
            Assert.That(_purse.Coins[3], Is.EqualTo(1000));
        }

        [Test]
        public void SharesArePaidOnProfitRoundedUpPerCrewman()
        {
            _purse.Coins[0] = 1000;
            _pay.RecordPurchase(5, 77, price: 100, currency: 0, day: 3);
            // Profit 150: 1% -> 1.5 -> 2, 7% -> 10.5 -> 11, 4% -> 6.
            int paid = _pay.RecordSale(5, 250, 0, day: 9, crewSharePercents: new[] { 1, 7, 4 });
            Assert.That(paid, Is.EqualTo(19));
            Assert.That(_purse.Coins[0], Is.EqualTo(981));
            Assert.That(_pay.TotalSharePaidByCurrency[0], Is.EqualTo(19));
            var r = _pay.Records[5];
            Assert.That(r.Sold && r.Profit == 150 && r.SharePaid == 19 && r.SaleDay == 9, Is.True);
            Assert.That(_pay.RecordSale(5, 250, 0, 10, new[] { 1 }), Is.EqualTo(0), "sold once only");
        }

        [Test]
        public void NoShareWithoutProfitOrForUntrackedGoods()
        {
            _purse.Coins[0] = 1000;
            _pay.RecordPurchase(1, 0, 100, 0, 1);
            Assert.That(_pay.RecordSale(1, 90, 0, 2, new[] { 7 }), Is.EqualTo(0), "sold at a loss");
            Assert.That(_pay.Records[1].Profit, Is.EqualTo(-10));
            Assert.That(_pay.RecordSale(2, 500, 0, 2, new[] { 7 }), Is.EqualTo(0), "never bought while tracked");
            _pay.RecordPurchase(3, 0, 0, 0, 1);
            Assert.That(_pay.Records.ContainsKey(3), Is.False, "free goods are not tracked");
            _pay.RecordPurchase(4, 0, 10, 9, 1);
            Assert.That(_pay.Records.ContainsKey(4), Is.False, "unknown currency");
        }

        [Test]
        public void ProfitIsMeasuredInTheSaleCurrency()
        {
            _purse.Coins[0] = 1000;
            _purse.Rate = 2f; // bought for 50 of currency 1 = 100 of currency 0
            _pay.RecordPurchase(8, 0, 50, 1, 1);
            _pay.RecordSale(8, 300, 0, 2, new[] { 10 });
            Assert.That(_pay.Records[8].Profit, Is.EqualTo(200));
            Assert.That(_pay.TotalSharePaidByCurrency[0], Is.EqualTo(20));
        }

        [Test]
        public void DestroyedUnsoldGoodsAreForgottenAndStateRestores()
        {
            _pay.RecordPurchase(1, 0, 100, 0, 1);
            _pay.Forget(1);
            Assert.That(_pay.Records, Is.Empty);
            _pay.Restore(40, null, new[] { 3, 0, -5 }, new[] { new CargoPayRecord { InstanceId = 9, PurchasePrice = 5 }, null });
            Assert.That(_pay.TotalSalaryPaidByCurrency, Is.EqualTo(new[] { 40, 0, 0, 0 }), "an older save's total was all Al'Ankh");
            Assert.That(_pay.TotalSharePaidByCurrency, Is.EqualTo(new[] { 3, 0, 0, 0 }), "negatives clamp, missing entries are 0");
            Assert.That(_pay.Records.Keys, Is.EqualTo(new[] { 9 }));
            Assert.That(_pay.SharePaySummary(i => "c" + i), Is.EqualTo("3 c0"));
            _pay.Restore(0, null, null, null);
            Assert.That(_pay.SharePaySummary(i => "c" + i), Is.EqualTo("0"));
            _pay.Restore(40, new[] { 7, 160, -1 }, null, null);
            Assert.That(_pay.TotalSalaryPaidByCurrency, Is.EqualTo(new[] { 7, 160, 0, 0 }), "the per-currency totals win");
        }
    }
}
