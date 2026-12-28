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

    /// <summary>One piece of contract (mission) cargo aboard.</summary>
    public sealed class ContractPiece
    {
        /// <summary>Pieces of the same contract share it.</summary>
        public int Mission;
        public string Name;
        public string Destination;
        public double Pounds;
        /// <summary>Days until it is due: 0 is today, negative is late.</summary>
        public int DaysLeft;
    }

    /// <summary>The supercargo's count of the contract cargo aboard: pieces, weight and days left, for each contract.</summary>
    public sealed class ContractTally
    {
        private readonly List<ContractPiece> _pieces;

        public ContractTally(IEnumerable<ContractPiece> pieces) { _pieces = pieces.ToList(); }

        public int Count => _pieces.Count;
        public int Contracts => _pieces.Select(p => p.Mission).Distinct().Count();
        public string Pounds => TradeWords.Number(_pieces.Sum(p => p.Pounds));

        /// <summary>A row for each contract, the most pressing first: "6 dates for Gold Rock City: 3,600 pounds, due in 5 days".</summary>
        public List<string> Rows() =>
            _pieces.GroupBy(p => p.Mission).OrderBy(g => g.Min(p => p.DaysLeft)).ThenBy(g => g.First().Destination, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.Count() + " " + g.First().Name + " for " + g.First().Destination + ": "
                             + TradeWords.Number(g.Sum(p => p.Pounds)) + " pounds, " + Due(g.Min(p => p.DaysLeft))).ToList();

        public static string Due(int daysLeft) =>
            daysLeft == 0 ? "due today"
            : daysLeft == 1 ? "due tomorrow"
            : daysLeft > 1 ? "due in " + daysLeft + " days"
            : daysLeft == -1 ? "a day late" : -daysLeft + " days late";
    }
}
