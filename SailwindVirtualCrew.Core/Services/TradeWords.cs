using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The Supercargo's words for a trade plan. The same for a sharp one and a dull one: nothing here may give away how
    /// good the plan is (docs/TradingOpportunities.md, 7).
    /// </summary>
    public static class TradeWords
    {
        /// <param name="coin">What a currency's coins are called.</param>
        public static string Plan(TradePlan plan, Func<int, string> coin)
        {
            var text = new List<string> { "Sell at " + plan.Destination.Name + Age(plan.Destination) + "." };
            foreach (var port in plan.Lines.GroupBy(l => l.Port))
                text.Add((port.Key.Here ? "Buy here: " : "Buy at " + port.Key.Name + Age(port.Key) + ": ")
                    + string.Join(", ", port.OrderByDescending(l => l.Cost).Select(l => l.Count + " " + l.Good.Name).ToArray()) + ".");
            text.Add(Figures(plan, coin));
            text.Add(Stop(plan.Stop));
            return string.Join("\n", text.ToArray());
        }

        /// <summary>The outlay, the profit and the weight, as reckoned.</summary>
        public static string Figures(TradePlan plan, Func<int, string> coin)
        {
            // Each port is paid in its own coin; the profit is told in the first one's, to be set against the outlay.
            var outlay = plan.Lines.GroupBy(l => l.Port.Currency)
                .Select(c => Coins(c.Sum(l => l.Cost * l.Port.CoinsPerUnit), c.Key, coin)).ToArray();
            var first = plan.Lines[0].Port;
            return "Outlay about " + string.Join(" and ", outlay) + ", for a profit of some "
                + Coins(plan.Profit * first.CoinsPerUnit, first.Currency, coin) + ". "
                + Number(plan.Weight) + " pounds of cargo.";
        }

        private static string Age(TradePort port)
        {
            if (port.Here)
                return "";
            return !port.AgeDays.HasValue ? " (prices of unknown age)"
                : port.AgeDays.Value <= 0 ? " (today's prices)"
                : port.AgeDays.Value == 1 ? " (yesterday's prices)"
                : " (prices " + port.AgeDays.Value + " days old)";
        }

        private static string Stop(TradeStop stop)
        {
            switch (stop)
            {
                case TradeStop.Purse: return "It's the purse that stops us there.";
                case TradeStop.Weight: return "That's all the weight you'll allow.";
                case TradeStop.Space: return "That's all the room I have for it.";
                case TradeStop.Stock: return "That's all they'll have for sale.";
                default: return "Any more wouldn't pay.";
            }
        }

        private static string Coins(double amount, int currency, Func<int, string> coin) =>
            Number(amount) + " " + coin(currency);

        public static string Number(double n) => Math.Round(n).ToString("#,0", CultureInfo.InvariantCulture);
    }
}
