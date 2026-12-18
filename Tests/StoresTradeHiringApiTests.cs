using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Other mods' hooks into stores, trade, hiring and upkeep (docs/CrewApi.md, step L), without the game.</summary>
    public class StoresTradeHiringApiTests
    {
        private readonly List<string> _failures = new List<string>();
        private HookList<Func<int, int>> Hooks() => new HookList<Func<int, int>>((id, ex) => _failures.Add(id));

        [SetUp]
        public void SetUp() => _failures.Clear();

        // ------------------------------------------------------------------ the hook list

        [TestCase(null), TestCase(""), TestCase("powder"), TestCase(".powder"), TestCase("dw."), TestCase("dw.a|b"), TestCase("vc.powder")]
        public void ABadIdIsRefused(string id) =>
            Assert.Throws<ArgumentException>(() => Hooks().Add(id, x => x));

        [Test]
        public void AnIdIsTakenUntilItsHookIsRemoved()
        {
            var hooks = Hooks();
            var first = hooks.Add("dw.one", x => x);
            Assert.Throws<ArgumentException>(() => hooks.Add("dw.one", x => x));
            first.Dispose();
            hooks.Add("dw.one", x => x);
            Assert.That(hooks.Count, Is.EqualTo(1));
        }

        [Test]
        public void ValuesPassThroughEachHookInOrderAndBadAnswersAreDropped()
        {
            var hooks = Hooks();
            hooks.Add("a.double", x => x * 2);
            hooks.Add("b.nonsense", x => -1);
            hooks.Add("c.add", x => x + 1);
            Assert.That(hooks.Through(10, (h, v) => h(v), v => v >= 0), Is.EqualTo(21));
        }

        [Test]
        public void AHookThatThrowsIsReportedOnceAndLeftOutUntilTheNextLoad()
        {
            int calls = 0;
            var hooks = Hooks();
            hooks.Add("a.broken", x => { calls++; throw new InvalidOperationException(); });
            hooks.Add("b.add", x => x + 1);
            Assert.That(hooks.Through(1, (h, v) => h(v)), Is.EqualTo(2));
            Assert.That(hooks.Through(1, (h, v) => h(v)), Is.EqualTo(2));
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(_failures, Is.EqualTo(new[] { "a.broken" }));
            hooks.Reset();
            hooks.Through(1, (h, v) => h(v));
            Assert.That(calls, Is.EqualTo(2));
        }

        [Test]
        public void AHookThatThrowsHasNoVeto()
        {
            var hooks = Hooks();
            Assert.That(hooks.All(h => false), Is.True, "nobody to say no");
            hooks.Add("a.broken", x => throw new InvalidOperationException());
            Assert.That(hooks.All(h => h(1) > 0), Is.True);
            hooks.Add("b.no", x => 0);
            Assert.That(hooks.All(h => h(1) > 0), Is.False);
        }

        // ------------------------------------------------------------------ sales

        private sealed class Rule : CargoSaleRule
        {
            internal Func<int, int> OnPrice = p => p;
            internal string Refuse;
            internal readonly List<string> Log = new List<string>();
            internal bool ThrowWhenSelling;
            private readonly string _id;
            internal Rule(string id) { _id = id; }
            public override string Id => _id;
            public override bool MaySell(CargoSale sale, out string why) { why = Refuse; return Refuse == null; }
            public override int Price(CargoSale sale, int price) => OnPrice(price);
            public override void Selling(CargoSale sale)
            {
                Log.Add("selling");
                if (ThrowWhenSelling) throw new InvalidOperationException();
            }
            public override void Sold(CargoSale sale, bool sold, int received) => Log.Add(sold ? "sold " + received : "not sold");
        }

        private static void With(Action<Rule, Rule> test)
        {
            Rule a = new Rule("a.rule"), b = new Rule("b.rule");
            CrewTrade.Register(a);
            CrewTrade.Register(b);
            try { test(a, b); }
            finally
            {
                CrewTrade.Unregister(a);
                CrewTrade.Unregister(b);
            }
        }

        private static CargoSale Sale() => new CargoSale(null, null, 5, 1, null);

        [Test]
        public void SaleRulesPriceInTurnAndAnyMayRefuse() => With((a, b) =>
        {
            a.OnPrice = p => p / 2;
            b.OnPrice = p => p + 3;
            Assert.That(CrewTrade.Price(Sale(), 100), Is.EqualTo(53));
            a.OnPrice = p => -5;
            Assert.That(CrewTrade.Price(Sale(), 100), Is.EqualTo(103), "a price below nothing keeps the price so far");
            Assert.That(CrewTrade.MaySell(Sale(), out string why), Is.True);
            Assert.That(why, Is.Null);
            b.Refuse = "it's pledged";
            Assert.That(CrewTrade.MaySell(Sale(), out why), Is.False);
            Assert.That(why, Is.EqualTo("it's pledged"));
        });

        [Test]
        public void EveryRuleToldOfASaleHearsHowItEnded() => With((a, b) =>
        {
            a.ThrowWhenSelling = true;
            var told = CrewTrade.Selling(Sale());
            CrewTrade.Sold(told, Sale(), true, 40);
            Assert.That(a.Log, Is.EqualTo(new[] { "selling", "sold 40" }), "even the one that threw");
            Assert.That(b.Log, Is.EqualTo(new[] { "selling", "sold 40" }));
            CrewTrade.NewGame();
        });

        [Test]
        public void TheTradeBookIsOursAgainOnceGivenBack()
        {
            Assert.That(CrewTrade.TradeBookTaken, Is.False);
            var one = CrewTrade.TakeOverTradeBook("eo");
            var two = CrewTrade.TakeOverTradeBook("other");
            one.Dispose();
            Assert.That(CrewTrade.TradeBookTaken, Is.True);
            two.Dispose();
            Assert.That(CrewTrade.TradeBookTaken, Is.False);
        }

        // ------------------------------------------------------------------ hiring

        [Test]
        public void TheSameSeedDrawsTheSamePerson()
        {
            var one = CrewHiring.Draw("Deckhand", 12);
            var again = CrewHiring.Draw("Deckhand", 12);
            var named = CrewHiring.Draw("Deckhand", 12, "Anne");
            Assert.That(again.Name, Is.EqualTo(one.Name));
            Assert.That(again.Stats, Is.EqualTo(one.Stats));
            Assert.That(named.Name, Is.EqualTo("Anne"));
            Assert.That(named.Stats, Is.EqualTo(one.Stats), "a name of the mod's own changes nothing else");
            Assert.That(one.RoleId, Is.EqualTo("Deckhand"));
            Assert.Throws<ArgumentException>(() => CrewHiring.Draw("nobody.knows", 1));
        }

        [Test]
        public void CrewAnotherModAddsAreTakenOntoTheRoster()
        {
            var roster = new CrewRoster(new Random(1));
            var ours = new Crewman("Petra", ShipRole.Deckhand, new Random(1));
            roster.Add(ours);
            Assert.That(roster.TakeAdopted(), Is.Empty);

            var theirs = new Crewman("Oswin", ShipRole.Pilot, new Random(2));
            roster.Members.Add(theirs);
            roster.RefreshAboard();
            Assert.That(roster.Members, Does.Contain(theirs), "not dropped at the next refresh");
            Assert.That(roster.All, Is.EqualTo(new[] { ours, theirs }), "paid and saved");
            Assert.That(roster.TakeAdopted(), Is.EqualTo(new[] { theirs }));
            Assert.That(roster.TakeAdopted(), Is.Empty, "taken on once");

            roster.Remove(theirs);
            Assert.That(roster.TakeAdopted(), Is.Empty, "and can be let go");
        }

        // ------------------------------------------------------------------ upkeep

        [Test]
        public void UrgencyMovesTheThresholds()
        {
            var settings = new MaintenanceSettings();
            float one = settings.BailOneDeckhandPercent / 100f;
            Assert.That(MaintenanceRules.BailersWanted(one * 0.6f, 3, 0, settings, out _), Is.EqualTo(0));
            Assert.That(MaintenanceRules.BailersWanted(one * 0.6f, 3, 0, settings, out _, 0.5), Is.EqualTo(1));
            Assert.That(MaintenanceRules.BailersWanted(one * 1.5f, 3, 0, settings, out _, 2), Is.EqualTo(0));
        }

        [Test]
        public void UrgenciesMultiplyWithinLimits()
        {
            Assert.That(CrewUpkeep.ThresholdScale(UpkeepWork.Bail, 0.1), Is.EqualTo(1));
            using (CrewUpkeep.AddUrgency("a.battle", (work, level) => work == UpkeepWork.Bail ? 0.5 : 1))
            using (CrewUpkeep.AddUrgency("b.storm", (work, level) => 0.5))
            {
                Assert.That(CrewUpkeep.ThresholdScale(UpkeepWork.Bail, 0.1), Is.EqualTo(0.25));
                Assert.That(CrewUpkeep.ThresholdScale(UpkeepWork.Caulk, 0.1), Is.EqualTo(0.5));
                using (CrewUpkeep.AddUrgency("c.silly", (work, level) => 0))
                using (CrewUpkeep.AddUrgency("d.tiny", (work, level) => 0.0001))
                    Assert.That(CrewUpkeep.ThresholdScale(UpkeepWork.Bail, 0.1), Is.EqualTo(0.05), "nought is ignored, the rest held to a limit");
            }
        }

        // ------------------------------------------------------------------ stores

        [Test]
        public void AVetoNeedsOnlyOneNo()
        {
            Assert.That(CrewStores.MayUse(null, StoreUse.Burn), Is.True);
            using (CrewStores.AddVeto("a.yes", (item, use) => true))
            using (CrewStores.AddVeto("b.masts", (item, use) => use != StoreUse.Burn))
            {
                Assert.That(CrewStores.MayUse(null, StoreUse.Burn), Is.False);
                Assert.That(CrewStores.MayUse(null, StoreUse.Eat), Is.True);
            }
            Assert.That(CrewStores.MayUse(null, StoreUse.Burn), Is.True);
        }

        [Test]
        public void AmountsOfModsStoresAreKeptWhileTheModIsMissing()
        {
            var settings = new QuartermasterSettings();
            Assert.That(settings.ModAmount("dw.shot", 20), Is.EqualTo(20));
            settings.SetModAmount("dw.shot", 0);
            settings.SetModAmount("dw.powder", 50);
            var loaded = new QuartermasterSettings();
            loaded.SetModAmount("old.game", 5);
            loaded.RestoreModAmounts(settings.SaveModAmounts());
            Assert.That(loaded.ModAmount("dw.shot", 20), Is.EqualTo(0), "off is a choice too");
            Assert.That(loaded.ModAmount("dw.powder", 0), Is.EqualTo(50));
            Assert.That(loaded.ModAmount("old.game", 1), Is.EqualTo(1), "not the previous game's");
            loaded.RestoreModAmounts(null);
            Assert.That(loaded.SaveModAmounts(), Is.Empty);
        }

        [Test]
        public void AStoreMustSayWhatItIs()
        {
            Assert.Throws<ArgumentException>(() => CrewStores.Register(new StockKind { Id = "dw.shot", Matches = i => true }));
            Assert.Throws<ArgumentException>(() => CrewStores.Register(new StockKind { Id = "dw.shot", DisplayName = "Round shot" }));
            var kind = new StockKind { Id = "dw.shot", DisplayName = "Round shot", Matches = i => true };
            CrewStores.Register(kind);
            Assert.That(CrewStores.StockKinds, Is.EqualTo(new[] { kind }));
            Assert.That(kind.Amounts.First(), Is.EqualTo(0));
            Assert.That(CrewStores.Unregister(kind), Is.True);
        }

        private sealed class Bundles : IPieceSource
        {
            public string Id => "bundleup.bundles";
            public bool Handles(ShipItem item) => false;
            public int Count(ShipItem item) => 1;
            public int Usable(ShipItem item) => 1;
            public ShipItem Take(ShipItem item, out object place) { place = null; return null; }
            public bool PutBack(ShipItem piece, object place) => false;
            public void Use(ShipItem piece) { }
        }

        [Test]
        public void OursStandsAsideOnlyWhileTheModsSourceIsRegistered()
        {
            var source = new Bundles();
            CrewStores.Register(source, "com.example.bundles");
            Assert.That(CrewStores.IsReplaced("com.example.bundles"), Is.True);
            CrewStores.Unregister(source);
            Assert.That(CrewStores.IsReplaced("com.example.bundles"), Is.False);
        }
    }
}
