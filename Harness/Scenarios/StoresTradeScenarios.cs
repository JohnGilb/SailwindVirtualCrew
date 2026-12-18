using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>A sale rule as Economy Overhaul would write it: some cargo is pledged, the rest is worth half.</summary>
    internal sealed class HalfPriceRule : CargoSaleRule
    {
        public bool Pledged;
        public ShipItem Sold_;
        public bool ItemAlive;
        public int Received = -1;
        public readonly List<string> Log = new List<string>();
        public override string Id => "harness.half_price";
        public override bool MaySell(CargoSale sale, out string why) { why = "it's pledged to the bank"; return !Pledged; }
        public override int Price(CargoSale sale, int price) => price / 2;
        public override void Selling(CargoSale sale) => Log.Add("selling");
        public override void Sold(CargoSale sale, bool sold, int received)
        {
            Log.Add(sold ? "sold" : "not sold");
            ItemAlive = sale.Item;
            Received = received;
        }
    }

    /// <summary>One item that counts as three: each piece is a copy, and the count is kept here.</summary>
    internal sealed class StackOfThree : IPieceSource
    {
        public ShipItem Stack;
        public int Left = 3;
        public readonly List<string> Log = new List<string>();
        public Func<ShipItem> Single;
        public string Id => "harness.stack";
        public bool Handles(ShipItem item) => item && item == Stack;
        public int Count(ShipItem item) => Left;
        public int Usable(ShipItem item) => Left;
        public ShipItem Take(ShipItem item, out object place)
        {
            Log.Add("take");
            Left--;
            place = this;
            return Single();
        }
        public bool PutBack(ShipItem piece, object place)
        {
            Log.Add(place == this ? "put back" : "put back somewhere else");
            Left++;
            piece.DestroyItem();
            return true;
        }
        public void Use(ShipItem piece) => Log.Add("use");
    }

    internal sealed class GrogRecipe : GalleyRecipe
    {
        public string Lacks = "no limes";
        public bool Served;
        public CrewTask Made;
        public override string Id => "harness.grog";
        public override string DisplayName => "grog";
        public override string WhyNot() => Lacks;
        public override CrewTask Make() => Made = new GrogTask(this);

        private sealed class GrogTask : StewardTask
        {
            private readonly GrogRecipe _recipe;
            public GrogTask(GrogRecipe recipe) : base(CrewStationRef.RandomDeckSpot()) { _recipe = recipe; }
            public override string Label => "Mix grog";
            protected override IEnumerable<WorkStage> Stages
            {
                get
                {
                    yield return WorkStage.Work("mixing", 2);
                    yield return new WorkStage { Label = "serving", MoveTo = CrewStationRef.Captain(), Duration = new GameSeconds(1), OnDone = c => _recipe.Served = true };
                }
            }
        }
    }

    [Scenario("api.stores_trade", "goldrock_dhow_moored", Tags = "api,cargo,steward", Dirties = true)]
    public sealed class StoresTradeScenario : Scenario
    {
        public override string Description => "A mod's hooks in stores, trade and hiring: a sale rule refuses then halves a price, vetoed firewood is left alone, a stack is used by the piece and put back, the quartermaster quotes a mod's store, crew are hired through the API and by adding to the list, and the steward serves a mod's recipe.";
        public override float TimeoutSec => 240f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            var dude = ResupplyKit.Trader(s);
            var market = dude.GetPort().GetComponent<IslandMarket>();
            var cleanup = new List<Action>();
            try
            {
                s.Step("selling");
                int prefab = TaskKit.FindTradeCratePrefab();
                yield return SuppliesKit.Spawn(s, prefab);
                var crate = SuppliesKit.Spawned;
                if (crate.GetComponent<Good>()) crate.GetComponent<Good>().RegisterAsMissionless();
                int good = PrefabsDirectory.ItemToGoodIndex(prefab), currency = GameState.currentCurrency;
                int? plain = CrewTrade.PriceFor(crate, market);
                s.Require(plain > 1, "the crate has a price here (" + plain + ")");
                var rule = new HalfPriceRule { Pledged = true };
                CrewTrade.Register(rule);
                cleanup.Add(() => CrewTrade.Unregister(rule));
                int money = PlayerGold.currency[currency];
                var seller = mgr.Crew[0];
                s.Check(!(bool)TaskKit.Internal("SupercargoTradeService", "SellCargoAtPort", crate, market, good, seller)
                    && crate && PlayerGold.currency[currency] == money && rule.Log.Count == 0, "a pledged crate isn't sold");
                rule.Pledged = false;
                CrewTrade.RecordPurchase(crate, 1, currency);
                int shareBefore = mgr.Payroll.TotalSharePaidByCurrency[currency];
                s.Equal(plain / 2, CrewTrade.PriceFor(crate, market), "the rule's price is the one quoted");
                s.Check((bool)TaskKit.Internal("SupercargoTradeService", "SellCargoAtPort", crate, market, good, seller), "then it is");
                s.Equal(string.Join(",", new[] { "selling", "sold" }), string.Join(",", rule.Log.ToArray()), "the rule heard how it ended");
                s.Check(rule.ItemAlive, "while the crate still existed");
                s.Check(Math.Abs(rule.Received - plain.Value / 2) <= 1, "half the price (" + rule.Received + " of " + plain + ")");
                int share = mgr.Payroll.TotalSharePaidByCurrency[currency] - shareBefore;
                s.Check(share > 0, "the crew took their share of the profit (" + share + ")");
                s.Equal(money + rule.Received - share, PlayerGold.currency[currency], "the rest is in the purse");
                PlayerGold.currency[currency] = money;

                s.Step("stores");
                int food = Array.FindIndex(PrefabsDirectory.instance.directory, p => p && p.GetComponent<ShipItemFood>() && !p.GetComponent<ShipItem>().big);
                yield return SuppliesKit.Spawn(s, food);
                var stack = new StackOfThree { Stack = SuppliesKit.Spawned };
                yield return SuppliesKit.Spawn(s, food);
                var single = SuppliesKit.Spawned;
                stack.Single = () => single;
                CrewStores.Register(stack);
                cleanup.Add(() => CrewStores.Unregister(stack));
                Func<int> cookable = () => ((IEnumerable)TaskKit.Internal("GalleyInventory", "Foods")).Cast<ShipItem>().Count(f => f == stack.Stack);
                s.Equal(3, cookable(), "the galley sees three pieces in the stack");
                using (CrewStores.AddVeto("harness.hands_off", (item, use) => use != StoreUse.Cook))
                    s.Equal(0, cookable(), "and none once vetoed for cooking");
                object place = null;
                var taken = TakeOne(stack.Stack, out place);
                s.Check(taken == single && stack.Left == 2 && place != null, "a piece taken leaves the stack");
                s.Check((bool)TaskKit.Internal("StoredGoods", "PutBack", taken, place) && stack.Left == 3, "and goes back");
                s.Equal("take,put back", string.Join(",", stack.Log.ToArray()), "with the source's own note of the place");

                s.Step("the quartermaster's stock");
                ResupplyKit.Only(s);
                var hooks = new StockKind { Id = "harness.spare_hooks", DisplayName = "Spare hooks", Matches = i => i is ShipItemFishingHook, Default = 100 };
                CrewStores.Register(hooks);
                cleanup.Add(() => CrewStores.Unregister(hooks));
                var quote = ResupplyKit.Quote(s, "a mod's store");
                s.Check((bool)H.Get(quote, "Wanted") && ResupplyKit.Text(quote).Contains("spare hooks"), "wanted, by its name: " + ResupplyKit.Text(quote));
                yield return s.ReadyCrew(ShipRole.Quartermaster, c => { });
                TaskKit.Internal("QuartermasterPoliciesDialog", "AskFor", mgr.Crew.First(c => c.Role == ShipRole.Quartermaster));
                string policies = (string)TaskKit.Internal("QuartermasterPoliciesDialog", "State");
                s.Check(policies.Contains("Spare hooks:  100"), "its row in the policies: " + policies);
                TaskKit.Internal("QuartermasterPoliciesDialog", "HarnessAnswer", 8);
                TaskKit.Internal("QuartermasterPoliciesDialog", "HarnessAnswer", 0);
                s.Equal(0, CrewStores.AmountToKeep(hooks), "turned off in the conversation");
                s.Equal("closed", TaskKit.Internal("QuartermasterPoliciesDialog", "HarnessAnswer", 9), "that's all");
                s.Check(!(bool)H.Get(ResupplyKit.Quote(s, "turned off"), "Wanted"), "then nothing is wanted");

                s.Step("hiring");
                var hired = new List<string>();
                cleanup.Add(VirtualCrewApi.Events.Subscribe<CrewMemberHired>(e => hired.Add(e.CrewId)).Dispose);
                var candidate = CrewHiring.Draw("Deckhand", 7);
                s.Check(CrewHiring.Hire(candidate, out string why), "hired " + candidate + " " + why);
                s.Check(!CrewHiring.Hire(candidate, out why), "only once: " + why);
                var pushed = new Crewman("Harriet", ShipRole.Deckhand, new System.Random(3));
                mgr.Crew.Add(pushed);
                yield return s.Seconds(2.5f);
                s.Check(mgr.Roster.All.Contains(pushed) && mgr.Crew.Contains(pushed), "someone added straight to the list is on the payroll");
                s.Equal(2, hired.Count, "both were announced");

                s.Step("a recipe");
                Crewman steward = null;
                yield return s.ReadyCrew(ShipRole.Steward, c => steward = c);
                mgr.SetStewardTuckInEnabled(false);
                PlayerNeeds.water = PlayerNeeds.food = 100f;
                var grog = new GrogRecipe();
                CrewGalley.Register(grog);
                cleanup.Add(() => CrewGalley.Unregister(grog));
                TaskKit.Internal("StewardOrderDialog", "AskFor", steward);
                string offered = (string)TaskKit.Internal("StewardOrderDialog", "State");
                s.Check(offered.Contains("Grog  (no limes)"), "offered, with what it lacks: " + offered);
                TaskKit.Internal("StewardOrderDialog", "HarnessAnswer", 0);
                s.Equal("no limes", CrewGalley.Order(grog), "refused for the recipe's own reason");
                grog.Lacks = null;
                s.Equal(null, CrewGalley.Order(grog), "ordered");
                s.Equal("already on it", CrewGalley.Order(grog), "not twice");
                yield return s.WaitUntil(() => grog.Made.Status == CrewTaskStatus.Finished, 90f, "grog made", 2f);
                s.Check(grog.Served && grog.Made.Result?.Outcome == CrewTaskOutcome.Completed, "and served (" + grog.Made.Result + ")");
            }
            finally
            {
                foreach (var undo in cleanup) undo();
            }
        }

        private static ShipItem TakeOne(ShipItem item, out object place)
        {
            var method = H.Type("SailwindVirtualCrew.StoredGoods").GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                .First(m => m.Name == "Take" && m.GetParameters().Length == 2).MakeGenericMethod(typeof(ShipItem));
            var args = new object[] { item, null };
            var taken = (ShipItem)method.Invoke(null, args);
            place = args[1];
            return taken;
        }
    }
}
