using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A noted plan: what to buy where, and how much of it has been bought. In the save as it is.</summary>
    [Serializable]
    public sealed class TradeOrderSaveData
    {
        /// <summary>The game day it was noted.</summary>
        public int day;
        public int destination;
        public string destinationName;
        /// <summary>The outlay, profit and weight as the Supercargo reckoned them that day.</summary>
        public string reckoned;
        public List<TradeOrderLineSaveData> lines = new List<TradeOrderLineSaveData>();
    }

    [Serializable]
    public sealed class TradeOrderLineSaveData
    {
        public int port;
        public string portName;
        public int good;
        public string goodName;
        public int wanted;
        public int bought;
        /// <summary>The least the Supercargo reckons any of these crates will fetch, in base units: more than this isn't paid for one.</summary>
        public double worth;

        /// <summary>Still to buy.</summary>
        public int Left => Math.Max(0, wanted - bought);
    }

    public enum TradeBuy { Buy, NoStock, TooDear, NoCoin, NoRoom, Reserve }

    /// <summary>A crate count and what it is of, for the words.</summary>
    public sealed class TradeCount
    {
        public TradeCount(int count, string name) { Count = count; Name = name; }
        public int Count { get; }
        public string Name { get; }
        public override string ToString() => Count + " " + Name;
    }

    /// <summary>Buying by a noted plan (docs/TradingOpportunities.md, 9).</summary>
    public static class TradeOrders
    {
        public static TradeOrderSaveData From(TradePlan plan, int day, Func<int, string> coin) => new TradeOrderSaveData
        {
            day = day,
            destination = plan.Destination.Index,
            destinationName = plan.Destination.Name,
            reckoned = TradeWords.Figures(plan, coin),
            lines = plan.Lines.Select(l => new TradeOrderLineSaveData
            {
                port = l.Port.Index, portName = l.Port.Name, good = l.Good.Index, goodName = l.Good.Name,
                wanted = l.Count, worth = l.LeastPay,
            }).ToList(),
        };

        /// <summary>What is still to buy at a port, dearest crates first: they are what the plan is for if the coin runs short.</summary>
        public static List<TradeOrderLineSaveData> LeftAt(TradeOrderSaveData order, int port) =>
            order?.lines == null ? new List<TradeOrderLineSaveData>()
                : order.lines.Where(l => l.port == port && l.Left > 0).OrderByDescending(l => l.worth).ToList();

        public static bool IsBought(TradeOrderSaveData order) => order?.lines != null && order.lines.All(l => l.Left == 0);

        /// <summary>A crate was bought at a port, by the crew or by the Captain's own hand: it counts if the plan wanted it.</summary>
        public static bool Count(TradeOrderSaveData order, int port, int good)
        {
            var line = order?.lines?.FirstOrDefault(l => l.port == port && l.good == good && l.Left > 0);
            if (line == null)
                return false;
            line.bought++;
            return true;
        }

        /// <param name="price">What the port asks for the next crate, in base units.</param>
        /// <param name="coins">The same in the coin it is paid in.</param>
        /// <param name="breaksReserve">Paying it would eat into the Salary Reserve (<see cref="CrewPayroll.BreaksReserve"/>).</param>
        public static TradeBuy Decide(TradeOrderLineSaveData line, bool forSale, double price, int coins, int purse, bool breaksReserve = false) =>
            !forSale || price <= 0 ? TradeBuy.NoStock
            : price >= line.worth ? TradeBuy.TooDear
            : breaksReserve ? TradeBuy.Reserve
            : coins > purse ? TradeBuy.NoCoin
            : TradeBuy.Buy;

        // ------------------------------------------------------------------ in words

        /// <summary>The plan as it stands, for the Supercargo window: a shopping list, so what is bought is off it.</summary>
        public static string Text(TradeOrderSaveData order)
        {
            var text = new List<string> { "Noted on day " + order.day + ": sell at " + order.destinationName + "." };
            foreach (var port in order.lines.Where(l => l.Left > 0).GroupBy(l => l.portName))
                text.Add("To buy at " + port.Key + ": " + List(port.Select(l => new TradeCount(l.Left, l.goodName)).ToList()) + ".");
            if (IsBought(order))
                text.Add("Everything on it is bought.");
            if (!string.IsNullOrEmpty(order.reckoned))
                text.Add("Reckoned that day: " + order.reckoned);
            return string.Join("\n", text.ToArray());
        }

        /// <summary>What the Supercargo says of buying here, before they do.</summary>
        /// <param name="trouble">Why it can't be loaded, or null.</param>
        /// <param name="reserveDays">The Salary Reserve, when buying the lot would eat into it; otherwise 0.</param>
        public static string Offer(IList<TradeCount> left, string destination, double coins, int purse, string coin, string trouble, string title = PlayerTitles.Default,
            int reserveDays = 0) =>
            "There's our plan for " + destination + ", " + title + ". Still to buy here: " + List(left) + ". About "
            + TradeWords.Number(coins) + " " + coin + ", and we have " + TradeWords.Number(purse) + "."
            + (reserveDays > 0 ? " I'd stop short of all of it, to keep " + reserveDays + " days' pay for the crew." : "")
            + (trouble == null ? "" : "\n" + LeftOnDock(trouble));

        private static string LeftOnDock(string trouble) => "It would have to wait on the dock: " + trouble + ".";

        /// <summary>What came of it.</summary>
        /// <param name="missed">What was left unbought, by why.</param>
        /// <param name="trouble">Why it can't be loaded, or null.</param>
        /// <param name="reserveDays">The Salary Reserve they stopped at, for what was left because of it.</param>
        public static string Report(IList<TradeCount> bought, int spent, string coin, IDictionary<TradeBuy, List<TradeCount>> missed, string trouble,
            int reserveDays = 0)
        {
            var text = new List<string>
            {
                bought.Count == 0 ? "I bought nothing." : "I bought " + List(bought) + " for " + TradeWords.Number(spent) + " " + coin + ".",
            };
            foreach (var why in missed.Where(m => m.Value.Count > 0).OrderBy(m => m.Key))
                text.Add(Missed(why.Key, List(why.Value), reserveDays));
            if (bought.Count > 0)
                text.Add(trouble == null ? "We'll get it aboard." : "It's on the dock: " + trouble + ".");
            return string.Join(" ", text.ToArray());
        }

        private static string Missed(TradeBuy why, string what, int reserveDays)
        {
            switch (why)
            {
                case TradeBuy.NoStock: return "They couldn't sell us " + what + ".";
                case TradeBuy.TooDear: return "They want too much now for " + what + ".";
                case TradeBuy.NoCoin: return "We hadn't the coin for " + what + ".";
                case TradeBuy.Reserve: return "To keep " + reserveDays + " days' pay for the crew, I left " + what + ".";
                default: return "There's no room aboard for " + what + ".";
            }
        }

        private static string List(IList<TradeCount> counts) =>
            counts.Count == 1 ? counts[0].ToString()
                : string.Join(", ", counts.Take(counts.Count - 1).Select(c => c.ToString()).ToArray()) + " and " + counts[counts.Count - 1];
    }
}
