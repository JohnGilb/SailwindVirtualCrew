using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    [Scenario("supercargo.trade", "goldrock_dhow_moored", Tags = "cargo,supercargo,trade", Dirties = true)]
    public sealed class SupercargoTradeScenario : Scenario
    {
        public override string Description => "Trading Opportunities: an awake supercargo copies the port's prices and its news of other ports; stock and the price slide read from the book match the market; the conversation goes from destination to a plan within the purse, the weight and the hold, and notes it down.";
        public override float TimeoutSec => 240f;

        private static string State() => (string)TaskKit.Internal("SupercargoTradeDialog", "State");
        private static string Answer(int choice) => (string)TaskKit.Internal("SupercargoTradeDialog", "HarnessAnswer", choice);
        private static List<TradePlan> Plans() => (List<TradePlan>)H.Get("SailwindVirtualCrew.SupercargoTradeDialog.HarnessPlans");

        private static double Milliseconds(Action action)
        {
            var watch = Stopwatch.StartNew();
            action();
            return Math.Round(watch.Elapsed.TotalMilliseconds, 1);
        }

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            var book = mgr.PriceBook;

            // A window of its own that covers the shots.
            foreach (var checker in UnityEngine.Object.FindObjectsOfType<MonoBehaviour>().Where(b => b && b.GetType().Assembly.GetName().Name.Contains("ModUpdater")))
                checker.enabled = false;

            s.Step("the book is copied by itself");
            book.Restore(null);
            yield return TaskKit.ReadyRole(s, ShipRole.Supercargo, 1);
            yield return s.WaitUntil(() => book.Count > 0, 30f, "the supercargo copies the prices");
            var port = ResupplyKit.Trader(s).GetPort();
            var market = port.GetComponent<IslandMarket>();
            var page = book.Find(port.portIndex);
            s.Require(page != null && page.seen, "this port's page, seen in person");
            s.Note("ports in the book", book.Count);
            int wrong = Enumerable.Range(1, page.sell.Length - 1).Count(g => page.sell[g] > 0
                && (page.sell[g] != market.GetSellPrice(g) || page.buy[g] != (market.HasGood(g) ? market.GetBuyPrice(g) : 0)));
            s.Equal(0, wrong, "goods whose price in the book isn't the market's");
            var reports = market.knownPrices.Where((r, i) => r != null && r.approved && i != port.portIndex && i < Port.ports.Length && Port.ports[i]).Count();
            s.Note("reports at the trader", reports);
            s.Check(book.Count > 1 && book.Count <= reports + 1, "and the news the trader has");

            s.Step("stock read back from a price, and the slide");
            int good = Enumerable.Range(1, page.sell.Length - 1).First(g => page.buy[g] > 0 && page.sell[g] > 10 && market.currentSupply[g] > market.supplyPurchaseLimit + 5);
            s.Note("good", PrefabsDirectory.instance.GetGood(good).name);
            float stock = market.currentSupply[good];
            Func<float, int> sellAt = x => (int)TaskKit.Internal("TradeDesk", "SellAt", market, good, x);
            s.Equal(market.GetSellPrice(good), sellAt(stock), "the sell price now");
            s.Equal(market.GetBuyPrice(good), (int)TaskKit.Internal("TradeDesk", "BuyAt", market, good, stock), "the buy price now");
            float least = StockReading.Least(sellAt, page.sell[good]), most = StockReading.Most(sellAt, page.sell[good]);
            s.Note("stock " + stock, least + " to " + most);
            s.Check(least <= stock + 0.1f && most >= stock - 0.1f, "the true stock is between the cautious readings");
            try
            {
                market.currentSupply[good] = stock - 4f;
                s.Equal(market.GetBuyPrice(good), (int)TaskKit.Internal("TradeDesk", "BuyAt", market, good, stock - 4f), "the fifth crate's price, foreseen");
            }
            finally { market.currentSupply[good] = stock; }

            s.Step("goods and the hold");
            var made = Enumerable.Range(1, page.sell.Length - 1).Where(g => page.sell[g] > 0)
                .Select(g => (TradeGood)TaskKit.Internal("TradeDesk", "MakeGood", g)).ToList();
            s.Equal(0, made.Count(g => g == null), "goods with no size or weight");
            s.Note("goods (lb, w x l x h m)", string.Join("; ", made.Where(g => g != null).Select(g =>
                g.Name + " " + g.Weight.ToString("0") + " " + g.Width.ToString("0.00") + "x" + g.Length.ToString("0.00") + "x" + g.Height.ToString("0.00")).ToArray()));
            s.Check(made.All(g => g == null || g.Weight > 0 && g.Volume > 0.001 && g.Volume < 8), "believable sizes and weights");
            var args = new object[] { null };
            TradeHold hold = null;
            var free = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.TradeDesk").GetMethod("FreeHold", BindingFlags.NonPublic | BindingFlags.Static);
            s.Note("ms: free hold", Milliseconds(() => hold = (TradeHold)free.Invoke(null, args)));
            s.Require(hold != null && hold.FreeVolume > 0.1, "a painted hold with room in it");
            s.Note("free hold m3", hold.FreeVolume);
            s.Note("ms: copy the prices", Milliseconds(() => TaskKit.Internal("TradeDesk", "CopyPrices")));

            s.Step("ask");
            int currency = (int)port.region;
            for (int c = 0; c < PlayerGold.currency.Length; c++)
                PlayerGold.currency[c] = 0;
            PlayerGold.currency[currency] = 3000;
            var supercargo = mgr.Crew.First(c => c.Role == ShipRole.Supercargo && mgr.IsCrewAssignable(c));
            double ask = Milliseconds(() => s.Equal("asking", (string)TaskKit.Internal("SupercargoTradeDialog", "AskFor", supercargo), "the supercargo answers"));
            s.Note("ms: ask", ask);
            s.Note("1 destination", State());
            yield return s.Seconds(1f);
            yield return s.Screenshot("trade_destination", new { ui = true });

            // Try each destination group until one pays; buy right here.
            int groups = Options(State()).Length;
            bool found = false;
            for (int g = 0; g < groups && !found; g++)
            {
                if (g > 0)
                {
                    TaskKit.Internal("SupercargoTradeDialog", "AskFor", supercargo);
                }
                string state = Answer(g);
                if (state.StartsWith("SellPort"))
                    state = Answer(0);
                s.Require(state.StartsWith("BuyGroup") && state.Contains("Right here"), "asks where to buy: " + state);
                state = Answer(0);
                s.Require(state.StartsWith("Weight"), "asks for the weight: " + state);
                s.Note("3 weight", state);
                state = Answer(5); // 2,000 pounds
                s.Require(state.StartsWith("Space"), "asks for the room: " + state);
                s.Note("ms: start the plan", Milliseconds(() => state = Answer(1))); // 50%
                s.Check(state.StartsWith("Working"), "works it out: " + state);
                yield return s.WaitUntil(() => State().StartsWith("Plan"), 10f, "a plan");
                s.Note("plan " + g, State());
                found = Plans() != null && Plans().Count > 0;
                if (!found)
                    Answer(Options(State()).Length - 1);
            }
            s.Require(found, "a plan that pays somewhere");
            yield return s.Seconds(1f);
            yield return s.Screenshot("trade_plan", new { ui = true });

            s.Step("the plan keeps to its limits");
            foreach (var plan in Plans())
            {
                s.Check(plan.Weight <= 2000, "weight " + plan.Weight);
                s.Check(plan.Cost * plan.Lines[0].Port.CoinsPerUnit <= 3000.5, "cost " + plan.Cost * plan.Lines[0].Port.CoinsPerUnit);
                s.Check(plan.Volume <= hold.FreeVolume * 0.5 + 0.01, "volume " + plan.Volume + " of half of " + hold.FreeVolume);
                s.Check(plan.Lines.All(l => l.Port.Here), "bought here");
                s.Check(plan.Profit > 0, "profit " + plan.Profit);
            }
            s.Equal(3000, PlayerGold.currency[currency], "asking costs nothing");

            s.Step("note it down");
            string offer = Answer(0);
            s.Check(offer.StartsWith("Order") && offer.Contains("Still to buy here"), "here already, they offer to buy: " + offer);
            s.Equal("closed", Answer(2), "not now: the conversation ends");
            var order = mgr.Settings.Supercargo.TradeOrder;
            s.Check(order != null && order.lines.Count > 0 && order.lines.All(l => l.bought == 0), "the plan is noted, nothing bought");
            s.Equal(3000, PlayerGold.currency[currency], "nor paid");

            s.Step("the window: the plan noted, and the button with the mouse free");
            var window = UnityEngine.Object.FindObjectOfType<SupercargoWindow>();
            s.Require(window, "the Supercargo window exists");
            H.Set("SailwindVirtualCrew.WindowLayoutUtility._modLayerVisible", true);
            foreach (var other in UnityEngine.Object.FindObjectsOfType<SailwindVirtualCrew.UI.KitWindow>())
                H.Set(other, "showWindow", other == window);
            window.SetPosition(20f, 10f, 0f);
            TaskKit.Internal("FreeMouseMode", "Enable");
            yield return s.Seconds(1f);
            yield return s.Screenshot("supercargo_window", new { ui = true });
            PlayerGold.currency[currency] = 0;
            object button = H.Get(H.Get(window, "_opportunities"), "Button");
            s.Require((bool)H.Get(button, "interactable"), "the Trading Opportunities button can be clicked");
            H.Call(H.Get(button, "onClick"), "Invoke");
            yield return s.Seconds(0.5f);
            s.Check(State().StartsWith("Order"), "the button opens the conversation, at the plan: " + State());
            s.Check(Answer(1).StartsWith("SellGroup"), "other trades");
            H.Set(window, "showWindow", false);
            H.Set("SailwindVirtualCrew.WindowLayoutUtility._modLayerVisible", false);

            s.Step("no coin they'd take");
            string last = Answer(0);
            if (last.StartsWith("SellPort"))
                Answer(0);
            Answer(0);
            Answer(5);
            Answer(1);
            yield return s.WaitUntil(() => State().StartsWith("Plan"), 10f, "an answer");
            s.Note("no coin", State());
            s.Check(State().Contains("coin"), "says the purse is the trouble");
            Answer(Options(State()).Length - 1);
            s.Equal("closed", State(), "closed");
        }

        private static string[] Options(string state)
        {
            int from = state.LastIndexOf('[');
            return state.Substring(from + 1, state.Length - from - 2).Split(new[] { " / " }, StringSplitOptions.None);
        }
    }

    [Scenario("supercargo.buy_plan", "goldrock_dhow_moored", Tags = "cargo,supercargo,trade", Dirties = true)]
    public sealed class SupercargoBuyPlanScenario : Scenario
    {
        public override string Description => "The supercargo buys what the noted plan wants here: at the market's prices crate by crate, not what got too dear or can't be paid, counted off the plan, set down apart on the dock and loaded by the deckhands; under the policy, without asking, once a mooring.";
        public override float TimeoutSec => 480f;

        private static bool Busy => H.Get("SailwindVirtualCrew.TradeErrand._errand") != null;
        private static string Dialog(string method, params object[] args) => (string)TaskKit.Internal("SupercargoTradeDialog", method, args);

        private static TradeOrderSaveData Plan(Port port, params TradeOrderLineSaveData[] lines) => new TradeOrderSaveData
            { day = GameState.day, destination = 0, destinationName = "a port elsewhere", lines = lines.ToList() };

        private static TradeOrderLineSaveData Line(Port port, int good, int wanted, double worth) => new TradeOrderLineSaveData
            { port = port.portIndex, portName = port.GetPortName(), good = good, goodName = PrefabsDirectory.instance.GetGood(good).name, wanted = wanted, worth = worth };

        private static List<ShipItem> Cargo() => UnityEngine.Object.FindObjectsOfType<ShipItem>().Where(i => i.sold && i.GetComponent<Good>()).ToList();

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            var settings = mgr.Settings.Supercargo;
            settings.NoteTrade(null);
            settings.TradeAutomatic = false;
            settings.SellAutomatic = false;
            settings.SalaryReserveDays = 0;
            yield return TaskKit.ReadyRole(s, ShipRole.Supercargo, 1);
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 2);
            var port = ResupplyKit.Trader(s).GetPort();
            var market = port.GetComponent<IslandMarket>();
            s.Equal(null, (string)TaskKit.Internal("TradeErrand", "WhyNoLoading"), "a hold and hands to load it");
            int currency = (int)port.region;
            // Gold Rock changes money: no other coin to pay with, but for the step that tries it.
            for (int c = 0; c < PlayerGold.currency.Length; c++)
                PlayerGold.currency[c] = 0;
            PlayerGold.currency[currency] = 100000;
            foreach (var checker in UnityEngine.Object.FindObjectsOfType<MonoBehaviour>().Where(x => x && x.GetType().Assembly.GetName().Name.Contains("ModUpdater")))
                checker.enabled = false;

            // Small crates, so that they surely fit.
            var goods = Enumerable.Range(1, market.currentSupply.Length - 1).Where(g => market.HasGood(g) && market.currentSupply[g] > market.supplyPurchaseLimit + 8)
                .Select(g => (TradeGood)TaskKit.Internal("TradeDesk", "MakeGood", g)).Where(g => g != null).OrderBy(g => g.Volume).Select(g => g.Index).Take(3).ToList();
            s.Require(goods.Count == 3, "three goods for sale");
            int a = goods[0], b = goods[1], dear = goods[2];
            s.Note("goods", string.Join(", ", goods.Select(g => PrefabsDirectory.instance.GetGood(g).name).ToArray()));

            s.Step("on the Captain's word");
            var order = Plan(port, Line(port, a, 3, 1e6), Line(port, b, 2, 1e6), Line(port, dear, 1, 0.5));
            settings.NoteTrade(order);
            yield return s.Seconds(13f);
            s.Equal(100000, PlayerGold.currency[currency], "no policy, no word: nothing is bought");
            var before = Cargo();
            float stockA = market.currentSupply[a], stockB = market.currentSupply[b];
            double reckoned = (double)TaskKit.Internal("TradeDesk", "CostHere", market, a, 3, currency) + (double)TaskKit.Internal("TradeDesk", "CostHere", market, b, 2, currency);
            var supercargo = mgr.Crew.First(c => c.Role == ShipRole.Supercargo && mgr.IsCrewAssignable(c));
            Dialog("AskFor", supercargo);
            s.Note("offer", Dialog("State"));
            s.Check(Dialog("State").StartsWith("Order"), "they bring up the plan");
            yield return s.Seconds(1f);
            yield return s.Screenshot("buy_offer", new { ui = true });
            s.Equal("closed", Dialog("HarnessAnswer", 0), "buy it");
            s.Check(Busy, "off to the trader");
            yield return s.WaitUntil(() => order.lines.Sum(l => l.bought) == 5, 15f, "five crates bought");
            var bought = Cargo().Where(i => !before.Contains(i)).ToList();
            s.Equal(5, bought.Count, "crates on the dock");
            s.Note("where", string.Join("; ", bought.Select(i => (i.transform.position - market.transform.position).ToString("0.0")).ToArray()));
            // Economy Overhaul lays them out in blocks, which may have layers; we ourselves have room for five side by side.
            bool blocks = (bool)H.Get("SailwindVirtualCrew.EconomyDock.Available");
            s.Note("set out by Economy Overhaul", blocks);
            s.Check(bought.All(i => bought.All(j => i == j || (blocks ? i.transform.position - j.transform.position : Vector3.ProjectOnPlane(i.transform.position - j.transform.position, Vector3.up)).magnitude > 0.3f)), "set out apart");
            if (blocks)
                s.Check(bought.All(i => (i.transform.position - (market.transform.position + Vector3.up)).magnitude > 0.05f), "none left where they were made");
            yield return s.WaitUntil(() => !(bool)H.Get("SailwindVirtualCrew.TradeErrand.IsBuying"), 5f, "done buying");
            int spent = 100000 - PlayerGold.currency[currency];
            s.Note("spent / reckoned", spent + " / " + reckoned);
            s.Check(Math.Abs(spent - reckoned) < 1.5, "paid what was said");
            s.Check(Math.Abs(stockA - 3 - market.currentSupply[a]) < 1.5f && Math.Abs(stockB - 2 - market.currentSupply[b]) < 1.5f, "out of the port's stock");
            s.Equal(0, order.lines.Single(l => l.good == dear).bought, "not the one that costs more than it fetches");
            s.Equal(5, bought.Count(i => mgr.Payroll.Records.ContainsKey(i.GetComponent<SaveablePrefab>().instanceId)), "crates whose price the crew's shares know");
            s.Note("banners", string.Join(" | ", ((IEnumerable<string>)H.Get("SailwindVirtualCrew.CrewAnnounce.Banners")).ToArray()));
            s.Note("note", TradeOrders.Text(order));
            yield return s.Screenshot("bought", new { ui = true });

            s.Step("aboard");
            yield return s.WaitUntil(() => !Busy, 20f, "loading ordered");
            yield return s.WaitUntil(() => bought.All(i => i && i.currentActualBoat), 240f, "all five aboard", 3f);

            s.Step("sell the plan");
            Func<ShipItem, CargoPayRecord> record = i => mgr.Payroll.PlanRecord(i.GetComponent<SaveablePrefab>().instanceId);
            s.Check(bought.All(i => record(i) != null && record(i).PlanPort == 0), "each knows where the plan sells it");
            // Two of the five are meant for here; the plan's other cargo and what no plan bought must stay.
            foreach (var i in bought.Take(2))
                mgr.Payroll.BindToPlan(i.GetComponent<SaveablePrefab>().instanceId, port.portIndex, port.GetPortName());
            foreach (var i in bought.Skip(2))
                mgr.Payroll.BindToPlan(i.GetComponent<SaveablePrefab>().instanceId, port.portIndex + 1, "a port elsewhere");
            s.Equal(2, ((List<ShipItem>)TaskKit.Internal("SupercargoTradeService", "PlanCargoToSellHere")).Count, "two to sell here");
            settings.SellAutomatic = true;
            yield return s.WaitUntil(() => mgr.HaulSellTasks.Any() || bought.Take(2).All(i => !i), 20f, "sold without asking");
            yield return s.WaitUntil(() => bought.Take(2).All(i => !i), 120f, "both sold");
            s.Check(bought.Skip(2).All(i => i && !(bool)TaskKit.Internal("SupercargoTradeService", "IsMarkedForHaulSell", i)), "the rest stay aboard, unmarked");
            settings.SellAutomatic = false;

            s.Step("no coin");
            PlayerGold.currency[currency] = 0;
            settings.NoteTrade(order = Plan(port, Line(port, a, 2, 1e6)));
            s.Equal(null, Dialog("BuyByPlan", new object[] { null }), "they try");
            yield return s.WaitUntil(() => !Busy, 10f, "and are done");
            s.Equal(0, order.lines[0].bought, "nothing bought");
            s.Equal(0, PlayerGold.currency[currency], "nothing owed");

            s.Step("another coin, when ours is short");
            s.Check(market.allowCurrencyConversion, "this port changes money");
            int other = (currency + 1) % 3;
            PlayerGold.currency[currency] = 1;
            PlayerGold.currency[other] = 100000;
            s.Equal(null, Dialog("BuyByPlan", new object[] { null }), "they try again");
            yield return s.WaitUntil(() => !Busy, 20f, "and are done");
            s.Equal(2, order.lines[0].bought, "bought");
            s.Check(PlayerGold.currency[currency] == 1 && PlayerGold.currency[other] < 100000, "with the other coin");

            s.Step("the salary reserve");
            TaskKit.Internal("SupercargoPoliciesDialog", "HarnessAsk");
            s.Note("reserve", TaskKit.Internal("SupercargoPoliciesDialog", "HarnessAnswer", 3));
            yield return s.Seconds(0.5f);
            yield return s.Screenshot("reserve", new { ui = true });
            s.Equal("closed", (string)TaskKit.Internal("SupercargoPoliciesDialog", "HarnessAnswer", 2), "ten days' pay");
            s.Equal(10, settings.SalaryReserveDays, "the policy is set");
            for (int c = 0; c < PlayerGold.currency.Length; c++)
                PlayerGold.currency[c] = 0;
            int reserve = 10 * mgr.Roster.All.Count * CrewPayroll.SalaryPerCrewPerDay(currency);
            // Coin for two crates over the reserve, not for a third.
            PlayerGold.currency[currency] = reserve + (int)Math.Ceiling((double)TaskKit.Internal("TradeDesk", "CostHere", market, a, 2, currency)) + 1;
            settings.NoteTrade(order = Plan(port, Line(port, a, 4, 1e6), Line(port, b, 1, 1e5)));
            s.Equal(null, Dialog("BuyByPlan", new object[] { null }), "they buy");
            yield return s.WaitUntil(() => !Busy, 20f, "and are done");
            s.Equal(2, order.lines[0].bought, "two of four");
            s.Equal(0, order.lines[1].bought, "nor anything after them");
            s.Check(PlayerGold.currency[currency] >= reserve, "ten days' pay is left: " + PlayerGold.currency[currency] + " of " + reserve);
            settings.SalaryReserveDays = 0;

            s.Step("the policy");
            TaskKit.Internal("SupercargoPoliciesDialog", "HarnessAsk");
            s.Note("policies", TaskKit.Internal("SupercargoPoliciesDialog", "HarnessAnswer", 1));
            yield return s.Seconds(0.5f);
            yield return s.Screenshot("policy", new { ui = true });
            s.Equal("closed", (string)TaskKit.Internal("SupercargoPoliciesDialog", "HarnessAnswer", 1), "without asking");
            s.Check(settings.TradeAutomatic, "the policy is set");
            PlayerGold.currency[currency] = 100000;
            settings.NoteTrade(order = Plan(port, Line(port, b, 1, 1e6), Line(port, dear, 1, 0.5)));
            yield return s.WaitUntil(() => order.lines[0].bought == 1, 20f, "bought without asking");
            yield return s.WaitUntil(() => !Busy, 20f, "and sent aboard");
            int purse = PlayerGold.currency[currency];
            order.lines[1].worth = 1e6;
            yield return s.Seconds(5f);
            s.Equal(purse, PlayerGold.currency[currency], "what was passed over isn't tried again on the same mooring");
            s.Equal(0, order.lines[1].bought, "nor bought");
            settings.TradeAutomatic = false;
        }
    }

    [Scenario("supercargo.sell_share", "goldrock_dhow_moored", Tags = "cargo,supercargo,trade", Dirties = true)]
    public sealed class SupercargoSellShareScenario : Scenario
    {
        public override string Description => "The Cargo conversation: Plan alone with nothing to sell, Sell once there is a crate the port buys, then what and how much; half of it is marked for sale, tops of stacks first.";
        public override float TimeoutSec => 180f;

        private static string Dialog(string method, params object[] args) => (string)TaskKit.Internal("SupercargoTradeDialog", method, args);

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            yield return TaskKit.ReadyRole(s, ShipRole.Supercargo, 1);
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);
            var supercargo = mgr.Crew.First(c => c.Role == ShipRole.Supercargo && mgr.IsCrewAssignable(c));

            s.Step("nothing to sell");
            foreach (var item in (List<ShipItem>)TaskKit.Internal("SupercargoTradeService", "SellableHere"))
                TaskKit.Internal("SupercargoTradeService", "TryToggleKeep", item);
            s.Equal("asking", Dialog("AskAboutCargo", supercargo), "they answer");
            s.Check(Dialog("State").StartsWith("Cargo") && Dialog("State").EndsWith("[Plan]"), "only a plan: " + Dialog("State"));
            TaskKit.Internal("SupercargoTradeDialog", "HarnessAnswer", 0);
            s.Check(Dialog("State").StartsWith("SellGroup") || Dialog("State").StartsWith("Order"), "Plan leads to the trades: " + Dialog("State"));
            H.Call(H.Get("SailwindVirtualCrew.SupercargoTradeDialog._instance"), "Cancel");

            s.Step("crates aboard");
            int prefab = TaskKit.FindTradeCratePrefab();
            var crates = new List<ShipItem>();
            for (int i = 0; i < 4; i++)
            {
                yield return SuppliesKit.Spawn(s, prefab);
                SuppliesKit.Spawned.GetComponent<Good>().RegisterAsMissionless();
                crates.Add(SuppliesKit.Spawned);
            }
            yield return s.Seconds(2f);
            foreach (var crate in crates)
                s.Note("crate height", GameState.currentBoat.InverseTransformPoint(crate.transform.position).ToString("0.00"));

            s.Step("sell half");
            s.Equal("asking", Dialog("AskAboutCargo", supercargo), "they answer");
            s.Check(Dialog("State").EndsWith("[Plan / Sell]"), "plan or sell: " + Dialog("State"));
            yield return s.Seconds(1f);
            yield return s.Screenshot("cargo_menu", new { ui = true });
            string state = Dialog("HarnessAnswer", 1);
            s.Check(state.StartsWith("SellWhat") && state.Contains("We have 4 ") && state.Contains("All Types / "), "what to sell: " + state);
            yield return s.Seconds(0.5f);
            yield return s.Screenshot("sell_what", new { ui = true });
            state = Dialog("HarnessAnswer", 1);
            s.Check(state.StartsWith("SellHowMuch") && state.Contains("50%  (2)"), "how much: " + state);
            yield return s.Seconds(0.5f);
            yield return s.Screenshot("sell_how_much", new { ui = true });
            s.Equal("closed", Dialog("HarnessAnswer", 1), "half of it");
            var marked = mgr.HaulSellTasks.Select(t => t.Item).ToList();
            s.Equal(2, marked.Count, "crates marked for sale");
            s.Check(marked.All(crates.Contains), "of those put aboard");
        }
    }
}
