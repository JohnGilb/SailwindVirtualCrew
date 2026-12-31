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
        public void TheReserveIsBrokenByTheFirstCoinTooMany()
        {
            _purse.Coins[0] = 1000; // 5 crew, 10 days: 500
            Assert.That(_pay.BreaksReserve(10, 5, 0, 500), Is.False, "down to the reserve");
            Assert.That(_pay.BreaksReserve(10, 5, 0, 501), Is.True);
            Assert.That(_pay.BreaksReserve(0, 5, 0, 1000), Is.False, "no reserve");
            Assert.That(_pay.BreaksReserve(10, 0, 0, 1000), Is.False, "nobody to pay");
            Assert.That(_pay.BreaksReserve(100, 5, 0, 1), Is.True, "already short of it");
            Assert.That(_purse.Coins[0], Is.EqualTo(1000), "asking costs nothing");
        }

        [Test]
        public void TheReserveCountsEveryCoinTheCrewTake()
        {
            _purse.Coins[0] = 100; _purse.Coins[2] = 200; _purse.Coins[3] = 50; // 1 crewman: 10 days in Lions, 10 in Crowns
            Assert.That(_pay.BreaksReserve(10, 1, 0, 100), Is.False, "the Crowns cover it");
            Assert.That(_pay.BreaksReserve(20, 1, 0, 1), Is.True);
            Assert.That(_pay.BreaksReserve(100, 1, 3, 50), Is.False, "gold never paid them");
        }

        [Test]
        public void WhatTheReserveAllowsPaysTheCrewInFull()
        {
            _purse.Coins[0] = 700; _purse.Coins[1] = 5000; _purse.Coins[2] = 900;
            int most = Enumerable.Range(1, 5000).Last(n => !_pay.BreaksReserve(10, 4, 1, n));
            _purse.Coins[1] -= most;
            for (int day = 0; day < 10; day++)
                _pay.PayDailySalaries(4);
            Assert.That(_pay.UnpaidDays, Is.EqualTo(0));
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

        [Test]
        public void GoodsBoughtByAPlanKnowWhereTheyAreToBeSoldUntilTheyAre()
        {
            _purse.Coins[0] = 1000;
            _pay.RecordPurchase(1, 0, 100, 0, 1);
            _pay.RecordPurchase(2, 0, 100, 0, 1);
            Assert.That(_pay.AnyPlanCargo, Is.False);
            _pay.BindToPlan(1, 0, "Gold Rock City");
            _pay.BindToPlan(7, 0, "Gold Rock City");
            Assert.That(_pay.AnyPlanCargo);
            Assert.That(_pay.PlanRecord(1).PlanPort, Is.EqualTo(0), "port 0 is a port like any other");
            Assert.That(_pay.PlanRecord(1).PlanPortName, Is.EqualTo("Gold Rock City"));
            Assert.That(_pay.PlanRecord(2), Is.Null, "bought by no plan");
            Assert.That(_pay.PlanRecord(7), Is.Null, "not tracked");
            _pay.RecordSale(1, 200, 0, 2, new[] { 7 });
            Assert.That(_pay.PlanRecord(1), Is.Null, "sold");
            Assert.That(_pay.AnyPlanCargo, Is.False);
        }

        // ------------------------------------------------------------------ arrears (docs/CrewPay.md)

        [Test]
        public void ADayPaidShortCountsAsUnpaidUntilADayIsPaidInFull()
        {
            _purse.Coins[0] = 25;
            _pay.PayDailySalaries(3);
            Assert.That(_pay.UnpaidDays, Is.EqualTo(1), "25 of 30 is short");
            _pay.PayDailySalaries(3);
            _pay.PayDailySalaries(3);
            Assert.That(_pay.UnpaidDays, Is.EqualTo(3), "nothing at all, two more days");
            _purse.Coins[0] = 30;
            _pay.PayDailySalaries(3);
            Assert.That(_pay.UnpaidDays, Is.EqualTo(0), "paid in full clears it at once");
            _pay.PayDailySalaries(3);
            Assert.That(_pay.UnpaidDays, Is.EqualTo(1));
            _pay.PayDailySalaries(0);
            Assert.That(_pay.UnpaidDays, Is.EqualTo(0), "nobody to pay is nobody owed");
        }

        [Test]
        public void TheLastShareDayFollowsSalesThatPaidAShare()
        {
            Assert.That(_pay.LastShareDay, Is.EqualTo(-1));
            Assert.That(_pay.DaysSinceShare(10), Is.Null, "never had one");
            _purse.Coins[0] = 1000;
            _pay.RecordPurchase(1, 0, 100, 0, 1);
            _pay.RecordSale(1, 90, 0, 4, new[] { 7 });
            Assert.That(_pay.LastShareDay, Is.EqualTo(-1), "a loss pays no share");
            _pay.RecordPurchase(2, 0, 100, 0, 1);
            _pay.RecordSale(2, 200, 0, 6, new[] { 7 });
            Assert.That(_pay.LastShareDay, Is.EqualTo(6));
            Assert.That(_pay.DaysSinceShare(9), Is.EqualTo(3));
        }

        [Test]
        public void ArrearsRestoreAndOlderSavesFindTheLastShareInTheRecords()
        {
            var records = new[]
            {
                new CargoPayRecord { InstanceId = 1, Sold = true, SharePaid = 4, SaleDay = 12 },
                new CargoPayRecord { InstanceId = 2, Sold = true, SharePaid = 0, SaleDay = 20 },
                new CargoPayRecord { InstanceId = 3, Sold = false, SaleDay = 30 },
            };
            _pay.Restore(0, null, null, records);
            Assert.That(_pay.UnpaidDays, Is.EqualTo(0));
            Assert.That(_pay.LastShareDay, Is.EqualTo(12), "the latest sale that paid a share");
            _pay.Restore(0, null, null, records, unpaidDays: 6, lastShareDay: 15);
            Assert.That((_pay.UnpaidDays, _pay.LastShareDay), Is.EqualTo((6, 15)), "saved figures win");
            _pay.Restore(0, null, null, null, unpaidDays: -2);
            Assert.That((_pay.UnpaidDays, _pay.LastShareDay), Is.EqualTo((0, -1)));
        }

        [TestCase(0, 0)]
        [TestCase(1, -1)]
        [TestCase(4, -1)]
        [TestCase(5, -2)]
        [TestCase(40, -2)]
        public void ThePenaltyDeepensAfterFiveDays(int unpaid, int penalty) =>
            Assert.That(PayArrears.StatPenalty(unpaid), Is.EqualTo(penalty));

        [TestCase(null, 0, "grim")]
        [TestCase(30, 0, "grim")]
        [TestCase(21, 0, "uneasy")]
        [TestCase(null, 1, "uneasy")]
        [TestCase(8, 9, "uneasy")]
        [TestCase(7, 0, "hopeful")]
        [TestCase(null, 10, "hopeful")]
        public void TheOutlookFollowsRecentSharesAndTheHold(int? daysSinceShare, int cargo, string outlook) =>
            Assert.That(PayArrears.Outlook(daysSinceShare, cargo), Is.EqualTo(outlook));

        [TestCase(0, 0, null)]
        [TestCase(0, 1, "react.pay_missed")]
        [TestCase(1, 2, null)]
        [TestCase(4, 5, "react.pay_missed_long")]
        [TestCase(5, 6, null)]
        [TestCase(9, 10, "react.pay_missed_long")]
        [TestCase(3, 0, "react.pay_resumed")]
        public void BarksMarkTheFirstMissedDayEveryFifthAndTheReturnOfPay(int before, int now, string bark) =>
            Assert.That(PayArrears.BarkAfterPayday(before, now), Is.EqualTo(bark));
    }
}
