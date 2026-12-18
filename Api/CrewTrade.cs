using System;
using System.Collections.Generic;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>A crate or barrel the crew are selling at a port's trader.</summary>
    public sealed class CargoSale
    {
        internal CargoSale(ShipItem item, IslandMarket market, int goodIndex, int currency, string sellerId)
        {
            Item = item;
            Market = market;
            GoodIndex = goodIndex;
            Currency = currency;
            SellerId = sellerId;
        }

        public ShipItem Item { get; }
        public IslandMarket Market { get; }
        /// <summary>The trade good, as the game numbers them.</summary>
        public int GoodIndex { get; }
        /// <summary>The currency it is paid in (a <c>Currency</c>).</summary>
        public int Currency { get; }
        /// <summary>The crewman who carried it there; null when nobody has yet (<see cref="CrewTrade.PriceFor"/>, or the order being given).</summary>
        public string SellerId { get; }
    }

    /// <summary>
    /// A mod's say in the crew's sales (docs/CrewApi.md, Stores, trade and hiring). Derive from it and override what you
    /// need. Rules are asked in the order they were registered.
    /// </summary>
    public abstract class CargoSaleRule
    {
        /// <summary>The mod's id, a dot and a name: "eo.loans".</summary>
        public abstract string Id { get; }

        /// <summary>
        /// May this be sold? Asked when the player orders the sale, and again at the trader. Change nothing here.
        /// <paramref name="why"/>: "it's pledged to the bank", said to the player.
        /// </summary>
        public virtual bool MaySell(CargoSale sale, out string why)
        {
            why = null;
            return true;
        }

        /// <summary>
        /// The price, given the price so far. Below 0 is ignored. Change nothing here: <see cref="CrewTrade.PriceFor"/>
        /// asks it without a sale.
        /// </summary>
        public virtual int Price(CargoSale sale, int price) => price;

        /// <summary>The sale is about to be made, every rule having agreed; nothing has changed yet.</summary>
        public virtual void Selling(CargoSale sale) { }

        /// <summary>
        /// Always called after <see cref="Selling"/>, sold or not. The item still exists (it is destroyed next).
        /// <paramref name="received"/> is what went into the purse; 0 when not sold.
        /// </summary>
        public virtual void Sold(CargoSale sale, bool sold, int received) { }
    }

    /// <summary>
    /// Trade, for other mods: rules for what the crew sell, and records of trades the mod makes itself, so the crew get
    /// their share.
    /// </summary>
    public static class CrewTrade
    {
        private static readonly HookList<CargoSaleRule> Rules = new HookList<CargoSaleRule>(ApiHost.ReportFailure);
        private static readonly List<BookTaker> Takers = new List<BookTaker>();

        /// <summary>Adds a rule for the crew's sales. Throws for a bad or taken id.</summary>
        public static void Register(CargoSaleRule rule)
        {
            if (rule == null) throw new ArgumentNullException(nameof(rule));
            Rules.Add(rule.Id, rule);
        }

        public static bool Unregister(CargoSaleRule rule) => Rules.Remove(rule);

        /// <summary>
        /// What the crew would get for this cargo at this market now, in the currency the player uses, the rules' prices
        /// included; null when the market can't price it. It may still refuse the sale.
        /// </summary>
        public static int? PriceFor(ShipItem item, IslandMarket market) => SupercargoTradeService.PriceFor(item, market);

        /// <summary>
        /// Cargo was bought in a way of the mod's own: the crew's share of the profit is worked out from it when it's sold.
        /// </summary>
        /// <param name="currency">A <c>Currency</c>, as an int.</param>
        public static void RecordPurchase(ShipItem item, int price, int currency)
        {
            if (!item) throw new ArgumentNullException(nameof(item));
            VirtualCrewManager.Instance?.RecordCargoPurchase(item, price, currency);
        }

        /// <summary>
        /// Cargo was sold in a way of the mod's own: the crew get their share. Call it while the item still exists. Not for
        /// what the crew or dockhands sell (<see cref="CargoSaleRule"/>): that is recorded by us.
        /// </summary>
        /// <param name="currency">A <c>Currency</c>, as an int.</param>
        public static void RecordSale(ShipItem item, int price, int currency)
        {
            if (!item) throw new ArgumentNullException(nameof(item));
            VirtualCrewManager.Instance?.RecordCargoSale(item, price, currency);
        }

        /// <summary>
        /// The mod records trades made in the game's trade book itself (it changes their number or price): ours leaves
        /// them alone until the result is disposed. Trades with shopkeepers are still recorded by us.
        /// </summary>
        public static IDisposable TakeOverTradeBook(string modId)
        {
            if (string.IsNullOrEmpty(modId)) throw new ArgumentException("give your mod's id", nameof(modId));
            var taker = new BookTaker();
            Takers.Add(taker);
            CrewDebugLog.Info("Api", modId + " records the trade book's trades itself.");
            return taker;
        }

        private sealed class BookTaker : IDisposable
        {
            public void Dispose() => Takers.Remove(this);
        }

        // ------------------------------------------------------------------ the crew's side

        internal static bool TradeBookTaken => Takers.Count > 0;
        internal static bool HasRules => Rules.Count > 0;

        internal static bool MaySell(CargoSale sale, out string why)
        {
            string reason = null;
            bool may = Rules.All(r => r.MaySell(sale, out reason));
            why = may ? null : string.IsNullOrEmpty(reason) ? "it can't be sold" : reason;
            return may;
        }

        internal static int Price(CargoSale sale, int price) => Rules.Through(price, (r, p) => r.Price(sale, p), p => p >= 0);

        /// <summary>Tells every rule, and returns those told: each hears how it ended (<see cref="Sold"/>).</summary>
        internal static List<CargoSaleRule> Selling(CargoSale sale)
        {
            var told = Rules.Live;
            foreach (var rule in told)
                Rules.Ask(rule, r => { r.Selling(sale); return true; }, false);
            return told;
        }

        internal static void Sold(List<CargoSaleRule> told, CargoSale sale, bool sold, int received)
        {
            foreach (var rule in told)
                Rules.Ask(rule, r => { r.Sold(sale, sold, received); return true; }, false, evenIfOff: true);
        }

        internal static void NewGame() => Rules.Reset();
    }
}
