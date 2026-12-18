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
            s.Equal("closed", Answer(0), "the conversation ends");
            s.Check((mgr.Settings.Supercargo.TradeNote ?? "").Contains("Sell at"), "the plan is noted");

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
            s.Check(State().StartsWith("SellGroup"), "the button opens the conversation: " + State());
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
}
