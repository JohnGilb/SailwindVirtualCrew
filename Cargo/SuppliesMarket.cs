using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What a port sells that the quartermaster could fill stores with, and at what price (docs/SuppliesRefresh.md, 5):
    /// its trade goods, and the wares of the shops round its trader. Prices are the game's base prices, before the
    /// exchange rate, with the Captain's discount where the shops give one.
    /// </summary>
    internal sealed class SuppliesMarket
    {
        /// <summary>A crate's own worth within its price (ShipItemCrate.OnLoad, IslandMarket.GetGoodPriceAtSupply).</summary>
        private const double CrateWorth = 20.0;
        private const float SmokedMarkup = 1.2f;
        /// <summary>Shops this near the trader are the port's.</summary>
        private const float ShopRange = 600f;

        /// <summary>One thing on sale, whole.</summary>
        private sealed class Sale
        {
            internal ShipItem Item;
            /// <summary>Its trade good index, 0 for a shop ware that isn't one.</summary>
            internal int Good;
            /// <summary>The price once this many have been bought.</summary>
            internal Func<int, double> Price;
            /// <summary>How many the port will sell.</summary>
            internal int Available;
        }

        /// <summary>Somewhere to get a liquid, by the unit.</summary>
        internal sealed class LiquidSource
        {
            internal int Good;
            internal bool IsBarrel;
            internal int Available;
            /// <summary>The price of a unit, once this many barrels have been bought.</summary>
            internal Func<int, double> UnitPrice;
        }

        /// <summary>Somewhere to get a thing that is bought by the piece, loose or out of a crate.</summary>
        internal sealed class PieceSource
        {
            internal GameObject Piece;
            internal int PrefabIndex;
            /// <summary>Out of a crate, food comes dried, and smoked goods smoked (ShipItemCrate.UnsealCrate).</summary>
            internal bool FromCrate, Smoked;
            internal int Good;
            internal int PerCrate;
            internal int Available;
            /// <summary>The price of a crate's worth, without the crate, once this many crates have been bought.</summary>
            internal Func<int, double> CratePrice;

            internal double PiecePrice => CratePrice(0) / PerCrate;
        }

        private readonly Port _port;
        private readonly IslandMarket _market;
        private readonly List<Sale> _sales = new List<Sale>();

        internal int Currency { get; }
        internal double CoinsPerUnit { get; }

        internal SuppliesMarket(PortDude dude)
        {
            _port = dude.GetPort();
            _market = _port.GetComponent<IslandMarket>();
            int region = (int)_port.region;
            Currency = PlayerGold.currency != null && region >= 0 && region < PlayerGold.currency.Length ? region : GameState.currentCurrency;
            var rates = CurrencyMarket.instance ? CurrencyMarket.instance.currentPrices : null;
            CoinsPerUnit = rates != null && Currency >= 0 && Currency < rates.Length ? rates[Currency] : 1.0;
            AddGoods();
            AddShops(dude.transform.position);
        }

        internal void TakeFromSupply(int good, int count)
        {
            if (_market == null || good <= 0)
                return;
            for (int i = 0; i < count; i++)
                _market.PurchaseGood(good);
        }

        // ------------------------------------------------------------------ what is on sale

        private void AddGoods()
        {
            if (_market == null || _market.currentSupply == null)
                return;
            for (int good = 1; good < _market.currentSupply.Length; good++)
            {
                var item = PrefabsDirectory.instance.GetGood(good);
                if (!item || !_market.HasGood(good))
                    continue;
                _sales.Add(new Sale
                {
                    Item = item,
                    Good = good,
                    Price = GoodPrice(good),
                    // The port sells until its supply falls below the limit (IslandMarket.HasGood).
                    Available = Mathf.FloorToInt(_market.currentSupply[good] - _market.supplyPurchaseLimit) + 1,
                });
            }
        }

        // A ware sold out for the moment is still sold here, so the shops' places are read rather than the goods on them.
        private void AddShops(Vector3 trader)
        {
            foreach (var group in UnityEngine.Object.FindObjectsOfType<ShopItemSpawner>()
                .Where(s => s.itemPrefab && Vector3.Distance(s.transform.position, trader) <= ShopRange)
                .GroupBy(s => s.itemPrefab))
            {
                var item = group.Key.GetComponent<ShipItem>();
                var saveable = group.Key.GetComponent<SaveablePrefab>();
                if (!item || !saveable)
                    continue;
                int good = _market != null && group.Key.GetComponent<Good>() ? PrefabsDirectory.ItemToGoodIndex(saveable.prefabIndex) : 0;
                if (good > 0 && good < _market.currentSupply.Length)
                {
                    // Shopkeepers sell trade goods at the trader's price, whatever the port's supply.
                    var traded = _sales.FirstOrDefault(s => s.Good == good);
                    if (traded != null)
                        traded.Available = int.MaxValue;
                    else
                        _sales.Add(new Sale { Item = item, Good = good, Price = GoodPrice(good), Available = int.MaxValue });
                    continue;
                }
                double price = ShopPrice(item, saveable.prefabIndex, group.Min(s => s.priceMult));
                _sales.Add(new Sale { Item = item, Price = _ => price, Available = int.MaxValue });
            }
        }

        // The trade price with that many fewer in supply: read through the game, so mods that change prices count.
        private Func<int, double> GoodPrice(int good)
        {
            var known = new Dictionary<int, double>();
            return bought =>
            {
                if (known.TryGetValue(bought, out double price))
                    return price;
                float supply = _market.currentSupply[good];
                try
                {
                    _market.currentSupply[good] = supply - bought;
                    price = _market.GetBuyPrice(good);
                }
                finally
                {
                    _market.currentSupply[good] = supply;
                }
                return known[bought] = price;
            };
        }

        // Shopkeeper.GetPrice, for a ware not yet sold.
        private double ShopPrice(ShipItem item, int prefabIndex, float priceMult)
        {
            double value = item is ShipItemCrate crate ? ContentsWorth(crate) + CrateWorth : item.value;
            if (item.IsBulk())
            {
                var economy = _market != null ? _market.GetComponent<IslandEconomy>() : null;
                return value * (1.0 + (economy ? economy.GetDemand(prefabIndex) : 0) * 0.25);
            }
            if (item.GetComponent<CookableFood>())
                value *= 0.75;
            var discounts = PlayerReputation.retailDiscounts;
            int region = (int)_port.region;
            double discount = discounts != null && region >= 0 && region < discounts.Length ? discounts[region] : 0.0;
            return value * priceMult * (1.0 - discount);
        }

        private static double ContentsWorth(ShipItemCrate crate)
        {
            var contained = crate.GetContainedPrefab() ? crate.GetContainedPrefab().GetComponent<ShipItem>() : null;
            return contained ? contained.value * (crate.smokedFood ? SmokedMarkup : 1f) * crate.amount : 0.0;
        }

        // ------------------------------------------------------------------ where to get a supply

        /// <summary>The cheapest way to buy <paramref name="liquid"/> by the unit, or null.</summary>
        internal LiquidSource CheapestLiquid(int liquid)
        {
            var sources = new List<LiquidSource>();
            foreach (var sale in _sales)
            {
                if (!(sale.Item is ShipItemBottle bottle) || bottle.health < 1f || Mathf.RoundToInt(bottle.amount) != liquid)
                    continue;
                var price = sale.Price;
                float units = bottle.health;
                sources.Add(new LiquidSource
                {
                    Good = sale.Good,
                    IsBarrel = bottle.GetCapacity() >= SuppliesSurvey.BarrelMinCapacity,
                    Available = sale.Available,
                    UnitPrice = bought => price(bought) / units,
                });
            }
            return sources.OrderBy(s => s.UnitPrice(0)).FirstOrDefault();
        }

        /// <summary>The cheapest lamp oil by the unit, or null.</summary>
        internal double? CheapestOil() =>
            _sales.Where(s => s.Item is ShipItemLanternFuel fuel && fuel.oilBottle && SuppliesSurvey.FullOilBottle(fuel) > 0f)
                .Select(s => (double?)(s.Price(0) / SuppliesSurvey.FullOilBottle((ShipItemLanternFuel)s.Item)))
                .Min();

        /// <summary>The cheapest oakum by the unit, or null.</summary>
        internal double? CheapestOakum() =>
            _sales.Where(s => s.Item is ShipItemOakum oakum && oakum.maxAmount > 0f)
                .Select(s => (double?)(s.Price(0) / ((ShipItemOakum)s.Item).maxAmount))
                .Min();

        /// <summary>The cheapest pieces <paramref name="which"/> accepts, or null.</summary>
        internal PieceSource CheapestPiece(Func<ShipItem, bool> which) =>
            Pieces(which).OrderBy(p => p.PiecePrice).FirstOrDefault();

        /// <summary>Food that keeps: out of a crate, or already dried or smoked on the stall.</summary>
        internal List<PieceSource> KeepingFood() =>
            Pieces(i => i is ShipItemFood).Where(p => p.FromCrate || Keeps(p.Piece)).ToList();

        private static bool Keeps(GameObject food)
        {
            var state = food.GetComponent<FoodState>();
            return state && (state.dried >= 1f || state.smoked >= 1f);
        }

        private IEnumerable<PieceSource> Pieces(Func<ShipItem, bool> which)
        {
            foreach (var sale in _sales)
            {
                if (sale.Item is ShipItemCrate crate)
                {
                    var contained = crate.GetContainedPrefab() ? crate.GetContainedPrefab().GetComponent<ShipItem>() : null;
                    int perCrate = Mathf.FloorToInt(crate.amount);
                    if (!contained || perCrate < 1 || !which(contained) || !contained.GetComponent<SaveablePrefab>())
                        continue;
                    // The goods' price without the crate's share of it.
                    double worth = ContentsWorth(crate), share = worth / (worth + CrateWorth);
                    var price = sale.Price;
                    yield return new PieceSource
                    {
                        Piece = contained.gameObject,
                        PrefabIndex = contained.GetComponent<SaveablePrefab>().prefabIndex,
                        FromCrate = true,
                        Smoked = crate.smokedFood,
                        Good = sale.Good,
                        PerCrate = perCrate,
                        Available = sale.Available >= int.MaxValue / perCrate ? int.MaxValue : sale.Available * perCrate,
                        CratePrice = bought => price(bought) * share,
                    };
                }
                else if (which(sale.Item) && sale.Item.GetComponent<SaveablePrefab>())
                {
                    yield return new PieceSource
                    {
                        Piece = sale.Item.gameObject,
                        PrefabIndex = sale.Item.GetComponent<SaveablePrefab>().prefabIndex,
                        Good = sale.Good,
                        PerCrate = 1,
                        Available = sale.Available,
                        CratePrice = sale.Price,
                    };
                }
            }
        }
    }
}
