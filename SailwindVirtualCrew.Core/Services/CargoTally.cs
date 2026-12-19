using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>One piece of trade cargo aboard.</summary>
    public sealed class CargoPiece
    {
        public string Name;
        public double Pounds;
        /// <summary>What was paid for it; null when there is no record of that (found, or bought before the crew kept one).</summary>
        public int? Price;
        public int Currency;
    }

    /// <summary>The supercargo's count of the trade cargo aboard: pieces, what was paid for them and their weight, of each kind and in all.</summary>
    public sealed class CargoTally
    {
        private readonly List<CargoPiece> _pieces;

        public CargoTally(IEnumerable<CargoPiece> pieces) { _pieces = pieces.ToList(); }

        public int Count => _pieces.Count;
        public string Pounds => Weight(_pieces);
        /// <summary>"340 lions and 20 crowns"; empty when no price is on record.</summary>
        public string Spent(Func<int, string> coin) => Spent(_pieces, coin);
        /// <summary>How many of the pieces have a price on record: all, some or none.</summary>
        public string Priced
        {
            get
            {
                int priced = _pieces.Count(p => p.Price.HasValue);
                return priced == 0 ? "none" : priced == _pieces.Count ? "all" : "some";
            }
        }

        /// <summary>A row for each kind, most pieces first: "12 dates: 340 lions, 1,200 pounds".</summary>
        public List<string> Rows(Func<int, string> coin) =>
            _pieces.GroupBy(p => p.Name).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.Count() + " " + g.Key + ": " + Cost(g.ToList(), coin) + ", " + Weight(g) + " pounds").ToList();

        private static string Cost(List<CargoPiece> pieces, Func<int, string> coin)
        {
            int priced = pieces.Count(p => p.Price.HasValue);
            if (priced == 0)
                return "no price on record";
            return Spent(pieces, coin) + (priced < pieces.Count ? " for " + priced + " of them" : "");
        }

        // Coins of different kinds are never added together.
        private static string Spent(IEnumerable<CargoPiece> pieces, Func<int, string> coin) =>
            LookoutSightings.JoinWords(pieces.Where(p => p.Price.HasValue).GroupBy(p => p.Currency).OrderBy(g => g.Key)
                .Select(g => TradeWords.Number(g.Sum(p => (double)p.Price.Value)) + " " + coin(g.Key)));

        private static string Weight(IEnumerable<CargoPiece> pieces) => TradeWords.Number(pieces.Sum(p => p.Pounds));
    }
}
