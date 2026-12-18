using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>One port's prices as the ship last had them, by good index, in the game's base units.</summary>
    [Serializable]
    public class PortPricesSaveData
    {
        public int port;
        /// <summary>The game day they are from; 0 or less when the report didn't say.</summary>
        public int day;
        /// <summary>Read off the port's own market, not heard of elsewhere.</summary>
        public bool seen;
        /// <summary>0: not for sale there.</summary>
        public int[] buy;
        public int[] sell;
        /// <summary>The stock itself, when <see cref="seen"/>; null for a report heard elsewhere.</summary>
        public float[] supply;
    }

    /// <summary>
    /// The ship's price book (docs/TradingOpportunities.md, 2): the latest prices known at each port, seen there or heard
    /// from another port's trader. The ship's, not the Supercargo's: a new one reads the same pages.
    /// </summary>
    public sealed class TradePriceBook
    {
        private readonly Dictionary<int, PortPricesSaveData> _ports = new Dictionary<int, PortPricesSaveData>();

        public IEnumerable<PortPricesSaveData> All => _ports.Values;
        public int Count => _ports.Count;

        public PortPricesSaveData Find(int port) => _ports.TryGetValue(port, out var p) ? p : null;

        /// <summary>Writes a report in if it is news: a later day, or the same day and not a worse source. True when written.</summary>
        public bool Record(PortPricesSaveData report)
        {
            if (!Usable(report))
                return false;
            if (_ports.TryGetValue(report.port, out var known)
                && (report.day < known.day || report.day == known.day && known.seen && !report.seen))
                return false;
            _ports[report.port] = report;
            return true;
        }

        private static bool Usable(PortPricesSaveData p) =>
            p != null && p.port >= 0 && p.buy != null && p.sell != null && p.sell.Any(price => price > 0);

        public List<PortPricesSaveData> Snapshot() => _ports.Values.OrderBy(p => p.port).ToList();

        /// <summary>Replaces every page; null (an older save) leaves none.</summary>
        public void Restore(List<PortPricesSaveData> saved)
        {
            _ports.Clear();
            if (saved == null)
                return;
            foreach (var p in saved)
                if (Usable(p))
                    _ports[p.port] = p;
        }
    }

    /// <summary>
    /// Reading a port's stock back from its price (docs/TradingOpportunities.md, 3). Price never rises with stock, but it is
    /// rounded to whole units and flat past the market's caps, so a price tells a range of stocks.
    /// </summary>
    public static class StockReading
    {
        // Past every market's cap, vanilla or Economy Overhaul's: the price is flat out there.
        private const float Bound = 2000f;
        private const float Precision = 0.02f;

        /// <summary>The least stock that gives the price: what to count on when buying.</summary>
        public static float Least(Func<float, int> priceAtStock, int price) => Search(s => priceAtStock(s) <= price);

        /// <summary>The most stock that gives the price: what to fear when selling.</summary>
        public static float Most(Func<float, int> priceAtStock, int price) => Search(s => priceAtStock(s) < price);

        // The stock where the test turns true (it stays true above); the bound when it never does.
        private static float Search(Func<float, bool> test)
        {
            float low = -Bound, high = Bound;
            while (high - low > Precision)
            {
                float mid = (low + high) * 0.5f;
                if (test(mid)) high = mid;
                else low = mid;
            }
            return (low + high) * 0.5f;
        }

        /// <summary>Crates for sale at this stock, as the trade book counts them.</summary>
        public static int ForSale(float stock, float purchaseLimit) =>
            Math.Max(0, (int)Math.Floor(stock - purchaseLimit + 1f));
    }
}
