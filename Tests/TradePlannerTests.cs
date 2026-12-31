using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Trading Opportunities (docs/TradingOpportunities.md): the price book, stock from prices, and the plans.</summary>
    [TestFixture]
    public class TradePlannerTests
    {
        // The game's curve (IslandMarket.GetGoodPriceAtSupply), with round numbers for its settings.
        private const float Cap = 60f;

        private static int Price(double value, float stock)
        {
            double t = Math.Min(1.0, Math.Abs(stock) / Cap);
            double bend = 1.0 - (1.0 - t) * (1.0 - t);
            return (int)Math.Round(stock >= 0 ? value * (1 - 0.6 * bend) : value * (1 + 0.8 * bend));
        }

        private static TradePort Port(int index, bool here = false) => new TradePort(index, "Port " + index, 0, 1.0, 3, 10, here);

        private static TradeOffer Offer(TradePort port, TradeGood good, double value, float stock) =>
            new TradeOffer(port, good, (int)stock, new TradeCurve(n => Price(value, stock - n)));

        private static TradeCurve Pays(double value, float stock) => new TradeCurve(n => Price(value, stock + n + 1));

        private static TradeGood Good(int index, double weight, float size) => new TradeGood(index, "good " + index, weight, size, size, size);

        private static TradeLimits Limits(double weight = 1e9, double purse = 1e9, TradeHold hold = null) =>
            new TradeLimits { Weight = weight, Purse = new Dictionary<int, double> { { 0, purse } }, Hold = hold };

        private static TradeHold Hold(int x, int z, float height)
        {
            var hold = new TradeHold(0.1f);
            for (int i = 0; i < x; i++)
                for (int j = 0; j < z; j++)
                    hold.Open(i, j, 0f, height);
            return hold;
        }

        private static readonly TradeSkill Sharp = new TradeSkill(6, 1);

        // ---------------------------------------------------------------- the price book

        private static PortPricesSaveData Report(int port, int day, bool seen, int price = 5) =>
            new PortPricesSaveData { port = port, day = day, seen = seen, buy = new[] { 0, price }, sell = new[] { 0, price } };

        [Test]
        public void TheBookKeepsTheLatestNewsAndPrefersWhatWasSeen()
        {
            var book = new TradePriceBook();
            Assert.That(book.Record(Report(3, 10, seen: true, price: 7)));
            Assert.That(book.Record(Report(3, 9, seen: true)), Is.False, "older");
            Assert.That(book.Record(Report(3, 10, seen: false)), Is.False, "same day, only heard");
            Assert.That(book.Find(3).sell[1], Is.EqualTo(7));
            Assert.That(book.Record(Report(3, 10, seen: true, price: 8)), "same day, seen again");
            Assert.That(book.Record(Report(3, 12, seen: false, price: 9)), "newer");
            Assert.That(book.Record(Report(4, 1, false, price: 0)), Is.False, "an empty report");
            var again = new TradePriceBook();
            again.Restore(book.Snapshot());
            Assert.That(again.Count, Is.EqualTo(1));
            Assert.That(again.Find(3).sell[1], Is.EqualTo(9));
            again.Restore(null);
            Assert.That(again.Count, Is.EqualTo(0));
        }

        [Test]
        public void StockIsReadBackFromAPriceCautiously()
        {
            foreach (float stock in new[] { -80f, -35f, -3f, 0f, 4f, 22f, 47f, 58f, 75f })
            {
                int price = Price(40, stock);
                float least = StockReading.Least(s => Price(40, s), price), most = StockReading.Most(s => Price(40, s), price);
                Assert.That(least, Is.LessThanOrEqualTo(stock + 0.05f), "least at " + stock);
                Assert.That(most, Is.GreaterThanOrEqualTo(stock - 0.05f), "most at " + stock);
                Assert.That(Price(40, least + 0.05f), Is.EqualTo(price).Within(1));
            }
            Assert.That(StockReading.ForSale(12.4f, 3f), Is.EqualTo(10));
            Assert.That(StockReading.ForSale(1f, 3f), Is.EqualTo(0));
        }

        // ---------------------------------------------------------------- the hold

        [Test]
        public void CratesFillAHoldButNotTheGaps()
        {
            var goods = new[] { Good(1, 1, 0.5f) };
            Assert.That(Hold(20, 10, 1.0f).Stow(goods, new[] { 100 })[0], Is.EqualTo(16), "4 x 2 x 2 high");
            Assert.That(Hold(19, 9, 0.95f).Stow(goods, new[] { 100 })[0], Is.EqualTo(3), "3 x 1 x 1 high");
            Assert.That(Hold(20, 10, 1.0f).Stow(goods, new[] { 5 })[0], Is.EqualTo(5));
        }

        [Test]
        public void CargoAboardAndTheShareTakeSpace()
        {
            var hold = Hold(20, 10, 1.0f);
            Assert.That(hold.FreeVolume, Is.EqualTo(2.0).Within(0.001));
            Assert.That(hold.Share(0.25, 1, 0).FreeVolume, Is.EqualTo(0.5).Within(0.11));
            for (int x = 0; x < 10; x++)
                for (int z = 0; z < 10; z++)
                    hold.Fill(x, z, 0f, 0.5f);
            Assert.That(hold.FreeVolume, Is.EqualTo(1.5).Within(0.001));
            Assert.That(hold.Stow(new[] { Good(1, 1, 0.5f) }, new[] { 100 })[0], Is.EqualTo(12));
        }

        [Test]
        public void ACrateNeedsHalfItsBaseHeldUpButABarrelDoesNot()
        {
            // A ridge two columns wide with the floor 10 cm lower on both sides.
            var hold = new TradeHold(0.1f);
            for (int x = 0; x < 10; x++)
                for (int z = 0; z < 10; z++)
                    hold.Open(x, z, x == 4 || x == 5 ? 0.1f : 0f, 1.2f);
            Assert.That(hold.Stow(new[] { new TradeGood(1, "crate", 1, 1f, 1f, 1f) }, new[] { 1 })[0], Is.EqualTo(0));
            Assert.That(hold.Stow(new[] { new TradeGood(1, "barrel", 1, 1f, 1f, 1f, round: true) }, new[] { 1 })[0], Is.EqualTo(1));
        }

        [Test]
        public void ALongCrateIsTurnedToFit()
        {
            var kept = new TradeHold(0.1f);
            for (int x = 0; x < 10; x++)
                for (int z = 0; z < 10; z++)
                    kept.Open(x, z, 0f, 1.2f, CargoKinds.Heavy);
            Assert.That(kept.Stow(new[] { new TradeGood(1, "crate", 1, 1f, 1f, 1f) { Kinds = CargoKinds.Heavy } }, new[] { 1 })[0], Is.EqualTo(0));
            Assert.That(kept.Stow(new[] { new TradeGood(1, "crate", 1, 1f, 1f, 1f) { Kinds = CargoKinds.WaterSensitive } }, new[] { 1 })[0], Is.EqualTo(1));

            var plank = new TradeGood(1, "planks", 10, 1.5f, 0.3f, 0.3f);
            Assert.That(Hold(3, 15, 0.3f).Stow(new[] { plank }, new[] { 2 })[0], Is.EqualTo(1));
        }

        // ---------------------------------------------------------------- plans

        [Test]
        public void TheLastCrateBoughtStillPays()
        {
            var port = Port(1);
            var good = Good(1, 10, 0.5f);
            var offers = new[] { Offer(port, good, 100, 50) };
            var outlet = new TradeOutlet(Port(2), new Dictionary<int, TradeCurve> { { 1, Pays(100, -20) } });
            var plan = TradePlanner.Plan(offers, new[] { outlet }, Limits(), Sharp).Single();
            int n = plan.Crates;
            Assert.That(n, Is.InRange(5, 49));
            Assert.That(outlet.Pays[1][n - 1], Is.GreaterThan(offers[0].Price[n - 1]));
            Assert.That(outlet.Pays[1][n], Is.LessThanOrEqualTo(offers[0].Price[n]));
            Assert.That(plan.Stop, Is.EqualTo(TradeStop.NothingPays));
            Assert.That(TradePlanner.TrueProfit(plan, offers, outlet), Is.EqualTo(plan.Profit).Within(0.001), "the sharpest reckon right");
        }

        [Test]
        public void CargoAboardSellsFirst()
        {
            var good = Good(1, 10, 0.5f);
            var offers = new[] { Offer(Port(1), good, 100, 50) };
            var pays = new Dictionary<int, TradeCurve> { { 1, Pays(100, -20) } };
            int without = TradePlanner.Plan(offers, new[] { new TradeOutlet(Port(2), pays) }, Limits(), Sharp).Single().Crates;
            int with = TradePlanner.Plan(offers, new[] { new TradeOutlet(Port(2), pays, new Dictionary<int, int> { { 1, 10 } }) }, Limits(), Sharp).Single().Crates;
            Assert.That(with, Is.LessThan(without));
        }

        [Test]
        public void EachLimitHoldsAndIsNamed([Range(1, 6)] int intelligence)
        {
            var skill = new TradeSkill(intelligence, 5);
            var random = new Random(3);
            for (int round = 0; round < 20; round++)
            {
                var world = World.Make(random);
                foreach (var plan in TradePlanner.Plan(world.Offers, world.Outlets, world.Limits, skill))
                {
                    Assert.That(plan.Weight, Is.LessThanOrEqualTo(world.Limits.Weight));
                    Assert.That(plan.Cost, Is.LessThanOrEqualTo(world.Limits.Purse[0] + 0.001));
                    Assert.That(plan.Volume, Is.LessThanOrEqualTo(world.Limits.Hold.FreeVolume));
                    var placed = world.Limits.Hold.Stow(plan.Lines.Select(l => l.Good).ToList(), plan.Lines.Select(l => l.Count).ToList());
                    Assert.That(placed.Sum(), Is.GreaterThanOrEqualTo(plan.Crates * 0.97), "fits the whole hold");
                    Assert.That(plan.Lines.All(l => l.Count <= world.Offers.First(o => o.Port == l.Port && o.Good == l.Good).Available));
                    Assert.That(plan.Profit, Is.GreaterThan(0));
                }
            }
            var good = Good(1, 100, 0.5f);
            var offers = new[] { Offer(Port(1, here: true), good, 100, 50) };
            var outlets = new[] { new TradeOutlet(Port(2, here: true), new Dictionary<int, TradeCurve> { { 1, Pays(200, -50) } }) };
            TradePlan Only(TradeLimits limits) => TradePlanner.Plan(offers, outlets, limits, skill).Single();
            Assert.That(Only(Limits(weight: 350)).Crates, Is.EqualTo(3));
            Assert.That(Only(Limits(weight: 350)).Stop, Is.EqualTo(TradeStop.Weight));
            Assert.That(Only(Limits(purse: 200)).Stop, Is.EqualTo(TradeStop.Purse));
            Assert.That(Only(Limits(hold: Hold(20, 10, 0.5f))).Stop, Is.EqualTo(TradeStop.Space));
            Assert.That(Only(Limits()).Stop, Is.EqualTo(TradeStop.Stock));
        }

        [Test]
        public void ADullSupercargoChasesTheMargin()
        {
            // The feather has the best margin and no density; the gold sinks the ship; the silk is the cargo to carry.
            var port = Port(1, here: true);
            var feathers = Good(1, 5, 1.0f);
            var gold = Good(2, 900, 0.2f);
            var silk = Good(3, 40, 0.4f);
            var offers = new[] { Offer(port, feathers, 20, 50), Offer(port, gold, 900, 50), Offer(port, silk, 150, 50) };
            var outlets = new[] { new TradeOutlet(Port(2, here: true), new Dictionary<int, TradeCurve>
                { { 1, Pays(70, -30) }, { 2, Pays(1100, -20) }, { 3, Pays(250, -20) } }) };
            var limits = Limits(weight: 2500, purse: 8000, hold: Hold(40, 20, 1.2f));
            var dull = TradePlanner.Plan(offers, outlets, limits, new TradeSkill(1, 9)).Single();
            var sharp = TradePlanner.Plan(offers, outlets, limits, Sharp).Single();
            Assert.That(dull.Lines.Any(l => l.Good == feathers));
            Assert.That(sharp.Lines.Any(l => l.Good == silk));
            Assert.That(TradePlanner.TrueProfit(sharp, offers, outlets[0]), Is.GreaterThan(1.3 * TradePlanner.TrueProfit(dull, offers, outlets[0])));
        }

        [Test]
        public void TheSameOneMisremembersTheSameWay()
        {
            var a = new TradeSkill(2, TradeSkill.SeedOf("ann"));
            var heard = Port(4);
            Assert.That(a.Remembered(heard, 7, true), Is.EqualTo(new TradeSkill(2, TradeSkill.SeedOf("ann")).Remembered(heard, 7, true)));
            Assert.That(a.Remembered(heard, 7, true), Is.Not.EqualTo(new TradeSkill(2, TradeSkill.SeedOf("bo")).Remembered(heard, 7, true)));
            Assert.That(a.Remembered(Port(4, here: true), 7, true), Is.EqualTo(1.0), "prices in front of them are read right");
            var all = Enumerable.Range(0, 2000).Select(g => a.Remembered(heard, g, true) - 1).ToList();
            Assert.That(all.Max(Math.Abs), Is.LessThanOrEqualTo(a.MemoryError + 1e-9).And.GreaterThan(a.MemoryError * 0.95));
            Assert.That(all.Average(), Is.EqualTo(0).Within(a.MemoryError * 0.06));
            Assert.That(Sharp.Remembered(heard, 7, true), Is.EqualTo(1.0));
        }

        /// <summary>
        /// The point of hiring a sharp one: over many made-up markets each point of Intelligence makes more money, and the
        /// dull ones promise more than they deliver.
        /// </summary>
        [Test]
        public void IntelligenceShowsInTheTakings()
        {
            var made = new double[7];
            var promised = new double[7];
            var losses = new int[7];
            const int Worlds = 60;
            double slowest = 0;
            // A world of its own for each thread: the curves remember prices as they are asked for.
            Parallel.For(0, Worlds, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, w =>
            {
                var world = World.Make(new Random(100 + w));
                for (int i = 1; i <= 6; i++)
                {
                    var watch = Stopwatch.StartNew();
                    var plan = TradePlanner.Plan(world.Offers, world.Outlets, world.Limits, new TradeSkill(i, w)).FirstOrDefault();
                    double took = watch.Elapsed.TotalMilliseconds;
                    double real = plan == null ? 0 : TradePlanner.TrueProfit(plan, world.Offers, world.Outlets.First(o => o.Port == plan.Destination));
                    lock (made)
                    {
                        slowest = Math.Max(slowest, took);
                        made[i] += real;
                        promised[i] += plan?.Profit ?? 0;
                        if (real < 0) losses[i]++;
                    }
                }
            });
            for (int i = 1; i <= 6; i++)
                TestContext.WriteLine("Int " + i + ": makes " + (made[i] / made[6]).ToString("P0") + " of the best; promised/made "
                    + (promised[i] / made[i]).ToString("0.00") + "; losses " + losses[i] + " of " + Worlds);
            TestContext.WriteLine("slowest plan " + slowest.ToString("0") + " ms");
            for (int i = 2; i <= 6; i++)
                Assert.That(made[i], Is.GreaterThan(made[i - 1] * 0.995), "Int " + i + " against " + (i - 1));
            Assert.That(made[1] / made[6], Is.InRange(0.35, 0.8));
            Assert.That(promised[1] / made[1], Is.GreaterThan(1.15));
            Assert.That(promised[6] / made[6], Is.EqualTo(1.0).Within(0.001));
            Assert.That(losses[1], Is.LessThan(Worlds / 10), "dull, not ruinous");
        }

        [Test]
        public void TheWordsGiveThePlanAndItsLimit()
        {
            var plan = TradePlanner.Plan(new[] { Offer(Port(1, here: true), Good(1, 100, 0.5f), 100, 50) },
                new[] { new TradeOutlet(Port(2), new Dictionary<int, TradeCurve> { { 1, Pays(200, -50) } }) }, Limits(weight: 350), Sharp).Single();
            string said = TradeWords.Plan(plan, c => "lions");
            StringAssert.Contains("Sell at Port 2 (prices 3 days old).", said);
            StringAssert.Contains("Buy here: 3 good 1.", said);
            StringAssert.Contains("300 pounds", said);
            StringAssert.Contains("all the weight", said);
        }

        // ---------------------------------------------------------------- buying by a noted plan

        private static TradeOrderSaveData Order()
        {
            var plan = TradePlanner.Plan(
                new[] { Offer(Port(1, here: true), Good(1, 100, 0.5f), 100, 50), Offer(Port(3), Good(2, 100, 0.5f), 500, 2) },
                new[] { new TradeOutlet(Port(2), new Dictionary<int, TradeCurve> { { 1, Pays(200, -50) }, { 2, Pays(1000, -50) } }) },
                Limits(weight: 550), Sharp).Single();
            return TradeOrders.From(plan, 12, c => "lions");
        }

        [Test]
        public void ANotedPlanKnowsWhatIsLeftToBuyWhere()
        {
            var order = Order();
            Assert.That(order.lines.Select(l => l.portName + " " + l.wanted + " " + l.goodName), Is.EquivalentTo(new[] { "Port 1 3 good 1", "Port 3 2 good 2" }));
            Assert.That(TradeOrders.LeftAt(order, 1).Single().good, Is.EqualTo(1));
            Assert.That(TradeOrders.LeftAt(order, 2), Is.Empty, "only sold there");
            Assert.That(TradeOrders.LeftAt(null, 1), Is.Empty);

            Assert.That(TradeOrders.Count(order, 2, 1), Is.False, "the right good at the wrong port");
            Assert.That(TradeOrders.Count(order, 1, 2), Is.False, "the wrong good");
            for (int i = 0; i < 3; i++)
                Assert.That(TradeOrders.Count(order, 1, 1));
            Assert.That(TradeOrders.Count(order, 1, 1), Is.False, "the Captain bought more than the plan wanted");
            Assert.That(order.lines.Single(l => l.port == 1).bought, Is.EqualTo(3));
            Assert.That(TradeOrders.LeftAt(order, 1), Is.Empty);
            Assert.That(TradeOrders.IsBought(order), Is.False);
            TradeOrders.Count(order, 3, 2);
            StringAssert.Contains("To buy at Port 3: 1 good 2.", TradeOrders.Text(order));
            StringAssert.DoesNotContain("good 1", TradeOrders.Text(order), "bought, so off the list");
            StringAssert.Contains("Noted on day 12: sell at Port 2.", TradeOrders.Text(order));
            TradeOrders.Count(order, 3, 2);
            Assert.That(TradeOrders.IsBought(order));
            StringAssert.DoesNotContain("To buy", TradeOrders.Text(order));
            StringAssert.Contains("sell at Port 2.\nEverything on it is bought.", TradeOrders.Text(order));
        }

        [Test]
        public void EveryCrateOfAFreshPlanIsWorthBuying()
        {
            // At the prices it was planned with, the last and dearest crate still costs less than the least any fetches.
            var order = Order();
            var line = order.lines.Single(l => l.port == 1);
            Assert.That(line.worth, Is.EqualTo(Price(200, -50 + 3)).Within(0.001));
            for (int n = 0; n < line.wanted; n++)
                Assert.That(TradeOrders.Decide(line, true, Price(100, 50 - n), Price(100, 50 - n), 100000), Is.EqualTo(TradeBuy.Buy));
        }

        [Test]
        public void ACrateIsBoughtOnlyWhenThereIsOneThatPaysAndCoinForIt()
        {
            var line = new TradeOrderLineSaveData { wanted = 5, worth = 100 };
            Assert.That(TradeOrders.Decide(line, true, 99, 20, 20), Is.EqualTo(TradeBuy.Buy), "the last coin may go");
            Assert.That(TradeOrders.Decide(line, true, 99, 20, 19), Is.EqualTo(TradeBuy.NoCoin));
            Assert.That(TradeOrders.Decide(line, true, 100, 20, 1000), Is.EqualTo(TradeBuy.TooDear));
            Assert.That(TradeOrders.Decide(line, false, 99, 20, 1000), Is.EqualTo(TradeBuy.NoStock));
            Assert.That(TradeOrders.Decide(line, true, 99, 20, 1000, breaksReserve: true), Is.EqualTo(TradeBuy.Reserve));
            Assert.That(TradeOrders.Decide(line, true, 100, 20, 1000, breaksReserve: true), Is.EqualTo(TradeBuy.TooDear), "not worth it anyway");
        }

        [Test]
        public void TheReportSaysWhatWasBoughtAndWhatWasNot()
        {
            var none = new Dictionary<TradeBuy, List<TradeCount>>();
            Assert.That(TradeOrders.Report(new[] { new TradeCount(3, "silk"), new TradeCount(2, "tea") }, 1250, "lions", none, null),
                Is.EqualTo("I bought 3 silk and 2 tea for 1,250 lions. We'll get it aboard."));
            var missed = new Dictionary<TradeBuy, List<TradeCount>>
            {
                { TradeBuy.NoCoin, new List<TradeCount> { new TradeCount(1, "gold") } }, { TradeBuy.TooDear, new List<TradeCount> { new TradeCount(4, "salt") } },
            };
            Assert.That(TradeOrders.Report(new TradeCount[0], 0, "lions", missed, null),
                Is.EqualTo("I bought nothing. They want too much now for 4 salt. We hadn't the coin for 1 gold."));
            StringAssert.EndsWith("It's on the dock: we've no deckhands to load it.",
                TradeOrders.Report(new[] { new TradeCount(1, "silk") }, 10, "lions", none, "we've no deckhands to load it"));
            var left = new Dictionary<TradeBuy, List<TradeCount>> { { TradeBuy.Reserve, new List<TradeCount> { new TradeCount(2, "silk"), new TradeCount(4, "tea") } } };
            Assert.That(TradeOrders.Report(new[] { new TradeCount(1, "silk") }, 10, "lions", left, null, 30),
                Is.EqualTo("I bought 1 silk for 10 lions. To keep 30 days' pay for the crew, I left 2 silk and 4 tea. We'll get it aboard."));
        }

        [Test]
        public void TheSalaryReserveIsSavedAndIsOffInOlderSaves()
        {
            var back = ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData { supercargoSalaryReserveDays = 30 }));
            Assert.That(back.supercargoSalaryReserveDays, Is.EqualTo(30));
            Assert.That(ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData())).supercargoSalaryReserveDays, Is.EqualTo(0));
            Assert.That(new SupercargoSettings().SalaryReserveDays, Is.EqualTo(0));
        }

        [Test]
        public void WhereAPlansCargoIsToBeSoldAndTheSellingPolicyAreSaved()
        {
            var back = ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData
            {
                supercargoSellAutomatic = true,
                cargoPayRecords = new Dictionary<int, CargoPaySaveData>
                {
                    { 1, new CargoPaySaveData { instanceId = 1, planPort = 0, planPortName = "Gold Rock City" } },
                    { 2, new CargoPaySaveData { instanceId = 2 } },
                },
            }));
            Assert.That(back.supercargoSellAutomatic);
            Assert.That(back.cargoPayRecords[1].planPort, Is.EqualTo(0));
            Assert.That(back.cargoPayRecords[1].planPortName, Is.EqualTo("Gold Rock City"));
            Assert.That(back.cargoPayRecords[2].planPort, Is.Null, "bought by no plan, and not port 0");
            Assert.That(ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData())).supercargoSellAutomatic, Is.False);
        }

        [Test]
        public void ANotedPlanAndThePolicyAreSaved()
        {
            var order = Order();
            TradeOrders.Count(order, 1, 1);
            var back = ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData { supercargoTradeOrder = order, supercargoTradeAutomatic = true }));
            var settings = new SupercargoSettings();
            settings.RestoreTrade(back.supercargoTradeWeightLimit, back.supercargoTradeHoldShare, back.supercargoTradeNote, back.supercargoTradeOrder, back.supercargoTradeAutomatic);
            Assert.That(settings.TradeAutomatic);
            Assert.That(TradeOrders.Text(settings.TradeOrder), Is.EqualTo(TradeOrders.Text(order)));
            Assert.That(settings.TradeOrder.lines[0].worth, Is.EqualTo(order.lines[0].worth));

            // A save from before: the words of the old note, no plan to buy by, and no buying unasked.
            var old = ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData { supercargoTradeNote = "Sell at Port 2." }));
            settings.RestoreTrade(0, 0, old.supercargoTradeNote, old.supercargoTradeOrder, old.supercargoTradeAutomatic);
            Assert.That(settings.TradeNote, Is.EqualTo("Sell at Port 2."));
            Assert.That(settings.TradeOrder, Is.Null);
            Assert.That(settings.TradeAutomatic, Is.False);
            settings.NoteTrade(order);
            Assert.That(settings.TradeNote, Is.Null, "a new plan takes the old one's place");
        }

        /// <summary>A made-up region: goods that are dear, heavy or bulky in every mix, and a ship that can't take them all.</summary>
        private sealed class World
        {
            public List<TradeOffer> Offers = new List<TradeOffer>();
            public List<TradeOutlet> Outlets = new List<TradeOutlet>();
            public TradeLimits Limits;

            public static World Make(Random random)
            {
                double Log(double low, double high) => low * Math.Pow(high / low, random.NextDouble());
                var world = new World();
                var goods = Enumerable.Range(1, 25).Select(i => Good(i, Log(10, 500), (float)Log(0.25, 0.9))).ToList();
                var values = goods.ToDictionary(g => g, g => Log(20, 1500));
                for (int p = 1; p <= 4; p++)
                {
                    var port = Port(p);
                    foreach (var good in goods.Where(_ => random.NextDouble() < 0.5))
                        world.Offers.Add(Offer(port, good, values[good], 5 + random.Next(60)));
                }
                for (int p = 11; p <= 14; p++)
                    world.Outlets.Add(new TradeOutlet(Port(p), goods.ToDictionary(g => g.Index, g => Pays(values[g], random.Next(-60, 40)))));
                world.Limits = Limits(Log(1500, 8000), Log(2000, 40000), Hold(25 + random.Next(40), 15 + random.Next(15), 0.8f + (float)random.NextDouble()));
                return world;
            }
        }
    }
}
