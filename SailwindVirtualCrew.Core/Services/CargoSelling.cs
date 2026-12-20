using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>Where a piece of cargo is stowed, as far as it matters for getting it out.</summary>
    public struct StowedPlace
    {
        /// <summary>The level of the ship: 0 the lowest (the hold), the top deck the highest.</summary>
        public int Level;
        /// <summary>How far up a stack it is: 0 on the floor.</summary>
        public int Layer;
        /// <summary>How near the end stowing starts from (the bow, unless the Cargo Load Direction says otherwise).</summary>
        public double TowardsStart;
    }

    /// <summary>
    /// Selling part of the cargo: how much a share of it is, and which pieces go. They go in about the reverse of the order
    /// they were stowed in: the top deck first, the tops of the stacks first, then from the end that was filled last.
    /// </summary>
    public static class CargoSelling
    {
        public static readonly int[] Shares = { 25, 50, 75, 100 };

        /// <summary>A share of some pieces, to the nearest whole one, and at least one.</summary>
        public static int Count(int pieces, int percent) =>
            pieces <= 0 ? 0 : Math.Max(1, Math.Min(pieces, (pieces * percent + 50) / 100));

        /// <summary>The pieces to sell: that share of each kind by itself, not of them all together.</summary>
        public static List<T> Pick<T>(IEnumerable<T> pieces, Func<T, string> kind, Func<T, StowedPlace> place, int percent) =>
            InOrder(pieces.GroupBy(kind, StringComparer.OrdinalIgnoreCase)
                .SelectMany(g => InOrder(g, place).Take(Count(g.Count(), percent))), place).ToList();

        private static IEnumerable<T> InOrder<T>(IEnumerable<T> pieces, Func<T, StowedPlace> place) =>
            pieces.Select(p => new { Piece = p, Place = place(p) })
                .OrderByDescending(p => p.Place.Level).ThenByDescending(p => p.Place.Layer).ThenBy(p => p.Place.TowardsStart)
                .Select(p => p.Piece);

        /// <summary>Each kind and how many there are of it, most first.</summary>
        public static List<KeyValuePair<string, int>> Kinds(IEnumerable<string> names) =>
            names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new KeyValuePair<string, int>(g.Key, g.Count())).ToList();

        /// <summary>"We have 20 fish, 15 iron and 10 gold on board. What should we sell here?"</summary>
        public static string Question(IEnumerable<KeyValuePair<string, int>> kinds) =>
            "We have " + LookoutSightings.JoinWords(kinds.Select(k => k.Value + " " + k.Key)) + " on board. What should we sell here?";
    }
}
