using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>Ports that can be chosen together: a region, a Scrambled Seas island group, or one island on its own.</summary>
    internal sealed class TradeGroup
    {
        internal string Name;
        internal List<Port> Ports;
        internal bool IsSingle => Ports.Count == 1;
    }

    /// <summary>
    /// The Supercargo's trade desk (docs/TradingOpportunities.md): keeps the price book up to date while the ship is
    /// moored, and turns the book, the purse and the free hold into what <see cref="TradePlanner"/> needs.
    /// </summary>
    internal static class TradeDesk
    {
        internal const string Phase = "Trade";
        // Lines still being made fast, and a port still loading, are given this long (unpaused real time).
        private const float SettleSeconds = 5f;
        private const float CheckSeconds = 1f;
        // Mail: in the goods list, but not traded.
        private const int Mail = 51;
        // More crates of one good than this change nothing: the price is long flat.
        private const int LongestCurve = 400;

        private static readonly Func<IslandMarket, float, float> Spread =
            AccessTools.MethodDelegate<Func<IslandMarket, float, float>>(AccessTools.Method(typeof(IslandMarket), "GetSpread"));

        private static float _nextCheck;
        private static float _readySince = -1f;
        private static bool _copied;
        private static bool _traded;

        private static TradePriceBook Book => VirtualCrewManager.Instance.PriceBook;

        // ------------------------------------------------------------------ keeping the book

        /// <summary>
        /// Copies the prices once a Supercargo is awake with the ship moored at a trader: on mooring, or on waking if they
        /// slept through it; and again after a trade there.
        /// </summary>
        internal static void Tick()
        {
            if (PlayClock.Now < _nextCheck)
                return;
            _nextCheck = PlayClock.Now + CheckSeconds;

            if (!GameState.playing || GameState.currentlyLoading || GameState.justStarted || GameState.recovering
                || !MooringLocator.IsCurrentBoatMooredFast() || !CrewRoleAvailability.HasAwakeCrew(ShipRole.Supercargo))
            {
                _readySince = -1f;
                return;
            }
            if (_readySince < 0f)
            {
                _readySince = PlayClock.Now;
                _copied = false;
            }
            if (PlayClock.Now - _readySince < SettleSeconds || _copied && !_traded)
                return;
            _copied = CopyPrices();
            _traded = false;
        }

        /// <summary>Something was bought or sold at the port the Captain is at: its prices have moved.</summary>
        internal static void Traded() => _traded = true;

        /// <summary>Copies the nearest trader's prices, and what they have heard of other ports. False with no trader near.</summary>
        internal static bool CopyPrices()
        {
            var market = MarketHere();
            if (!market || market.currentSupply == null)
                return false;
            int here = market.GetPortIndex(), news = 0;
            var live = new PortPricesSaveData
            {
                port = here, day = GameState.day, seen = true, supply = (float[])market.currentSupply.Clone(),
                buy = new int[market.currentSupply.Length], sell = new int[market.currentSupply.Length],
            };
            for (int g = 1; g < live.sell.Length; g++)
            {
                if (g == Mail || !GoodPrefab(g))
                    continue;
                live.sell[g] = market.GetSellPrice(g);
                live.buy[g] = market.HasGood(g) ? market.GetBuyPrice(g) : 0;
            }
            Book.Record(live);

            var heard = market.knownPrices;
            for (int p = 0; heard != null && p < heard.Length && p < Port.ports.Length; p++)
            {
                var report = heard[p];
                if (p == here || report == null || !report.approved || report.buyPrices == null || report.sellPrices == null || !MarketOf(Port.ports[p]))
                    continue;
                var known = Book.Find(p);
                if (known != null && known.day >= report.day)
                    continue;
                if (Book.Record(new PortPricesSaveData
                    { port = p, day = report.day, buy = (int[])report.buyPrices.Clone(), sell = (int[])report.sellPrices.Clone() }))
                    news++;
            }
            CrewDebugLog.Debug(Phase, "Copied the prices at " + market.GetPortName() + ", and news of " + news + " other ports (" + Book.Count + " in the book).");
            return true;
        }

        /// <summary>The market the ship is moored at, or null.</summary>
        internal static IslandMarket MarketHere() =>
            MooringLocator.IsCurrentBoatMooredFast() && SupercargoTradeService.TryFindNearestPortDude(out var dude) ? MarketOf(dude.GetPort()) : null;

        private static IslandMarket MarketOf(Port port) => port ? port.GetComponent<IslandMarket>() : null;

        private static ShipItem GoodPrefab(int good)
        {
            var directory = PrefabsDirectory.instance;
            int item = PrefabsDirectory.GoodToItemIndex(good);
            return directory && directory.shipItems != null && item > 0 && item < directory.shipItems.Length ? directory.GetItem(item) : null;
        }

        // ------------------------------------------------------------------ where to

        /// <summary>The ports with a page in the book, by region or island group; those with no neighbours on their own, last.</summary>
        internal static List<TradeGroup> Groups()
        {
            var known = Book.All.Select(p => p.port < Port.ports.Length ? Port.ports[p.port] : null).Where(p => MarketOf(p)).ToList();
            var scrambled = ScrambledGroups();
            var groups = new List<TradeGroup>();
            var names = new HashSet<string>();
            foreach (var g in known.GroupBy(p => scrambled != null ? ScrambledKey(scrambled, p) : RegionKey(p)))
            {
                var ports = g.OrderBy(p => p.GetPortName()).ToList();
                if (g.Key == null)
                {
                    groups.AddRange(ports.Select(p => new TradeGroup { Name = p.GetPortName(), Ports = new List<Port> { p } }));
                    continue;
                }
                string name = ports.Count == 1 ? ports[0].GetPortName() : GroupName(ports);
                if (!names.Add(name))
                    name = PortNames(ports);
                groups.Add(new TradeGroup { Name = name, Ports = ports });
            }
            return groups.OrderBy(g => g.IsSingle).ThenBy(g => g.Name).ToList();
        }

        /// <summary>The ports in the same region or island group as <paramref name="here"/>, itself left out; none for one that lies on its own.</summary>
        internal static List<Port> Neighbours(Port here)
        {
            var scrambled = ScrambledGroups();
            string Key(Port p) => scrambled != null ? ScrambledKey(scrambled, p) : RegionKey(p);
            string group = here ? Key(here) : null;
            return group == null || Port.ports == null ? new List<Port>()
                : Port.ports.Where(p => p != here && GamePorts.IsReal(p) && p.GetDude() && Key(p) == group).ToList();
        }

        private static string PortNames(List<Port> ports) => string.Join(" and ", ports.Select(p => p.GetPortName()).ToArray());

        private static ChartRegion RegionOf(Port port) => ChartRegions.Classify(port.localMap.ToString(), port.region.ToString(), null);

        // The Distant Lands are near nothing, each other included: singly.
        private static string RegionKey(Port port)
        {
            var region = RegionOf(port);
            return region == ChartRegion.Distant ? null : region.ToString();
        }

        private static string GroupName(List<Port> ports)
        {
            var region = ports.Select(RegionOf).Where(r => r != ChartRegion.Distant).GroupBy(r => r).OrderByDescending(r => r.Count()).FirstOrDefault();
            return region != null ? ChartRegions.Name(region.Key) : PortNames(ports);
        }

        private static string ScrambledKey(Dictionary<int, string> groupByIsland, Port port)
        {
            var islands = IslandDistanceTracker.instance ? IslandDistanceTracker.instance.islands : null;
            if (islands != null && port.island)
                foreach (var island in islands)
                    if (island != null && island.economy == port.island)
                        return groupByIsland.TryGetValue(island.islandIndex, out string key) ? key : null;
            return null;
        }

        /// <summary>The island groups Scrambled Seas moves together, by island index (its regions.json, which a player may edit); null without it.</summary>
        private static Dictionary<int, string> ScrambledGroups()
        {
            if (!ScrambledSeasCharting.Active)
                return null;
            try
            {
                var scrambler = AccessTools.TypeByName("ScrambledSeas.WorldScrambler") ?? AccessTools.TypeByName("WorldScrambler");
                if (!(AccessTools.Field(scrambler, "regionDefs")?.GetValue(null) is IEnumerable defs))
                    throw new MissingFieldException("WorldScrambler.regionDefs");
                var byIsland = new Dictionary<int, string>();
                foreach (object def in defs)
                {
                    var t = Traverse.Create(def);
                    string key = "group " + t.Property("index").GetValue<int>();
                    foreach (int island in t.Property("islands").GetValue<List<int>>())
                        byIsland[island] = key;
                }
                return byIsland.Count > 0 ? byIsland : null;
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Couldn't read Scrambled Seas' island groups; going by the game's regions: " + e.Message);
                return null;
            }
        }

        // ------------------------------------------------------------------ what there is

        internal static bool HasHold
        {
            get
            {
                var area = CargoAreaPainter.GetActiveArea();
                return area != null && area.RunCount > 0;
            }
        }

        /// <summary>Pounds of trade goods aboard, kept ones and mission cargo included.</summary>
        internal static double WeightAboard() => SupercargoTradeService.TradeGoodsAboard().Sum(i => (double)i.GetComponent<Good>().GetCargoWeight());

        /// <summary>The painted area less the cargo in it and the spots promised to cargo on its way; null when none is painted.</summary>
        internal static TradeHold FreeHold(out Vector3 from)
        {
            from = Vector3.forward;
            var context = CrewBoatContextResolver.Resolve();
            var area = CargoAreaPainter.GetActiveArea();
            if (context == null || area == null || area.RunCount == 0)
                return null;
            var hold = new TradeHold(CargoArea.CellSize);
            foreach (var painted in area.EnumerateRuns())
                hold.Open(painted.Ix, painted.Iz, painted.Run.FloorY, area.EffectiveCeiling(painted.Run),
                    area.ZoneAt(painted.Ix, painted.Iz, painted.Run.FloorY)?.Barred ?? CargoKinds.None);
            CargoPackingSolver.ForEachCargoColumn(context.WalkCol, hold.Fill);
            from = CargoPackingSolver.ResolveFillAxis(context);
            return hold;
        }

        internal static TradeGood MakeGood(int index)
        {
            var prefab = GoodPrefab(index);
            var good = prefab ? prefab.GetComponent<Good>() : null;
            if (!good || !CargoPackingSolver.TryGetPrefabSize(prefab, out Vector3 size, out int upright, out bool round))
                return null;
            // As the stowing prefers it: a barrel on end, a crate with its shortest side up and its longest along the ship.
            float height = size[upright], a = size[(upright + 1) % 3], b = size[(upright + 2) % 3];
            return new TradeGood(index, prefab.name, good.GetCargoWeight(), Mathf.Min(a, b), Mathf.Max(a, b), height, round) { Kinds = CargoKindOf.Of(prefab) };
        }

        // ------------------------------------------------------------------ planning

        /// <summary>A plan being worked out off the game's thread; read the rest once <see cref="Done"/>.</summary>
        internal sealed class Job
        {
            internal volatile bool Done;
            internal List<TradePlan> Plans;
            /// <summary>There are goods for sale, but not for any coin we carry.</summary>
            internal bool NoCoin;
            internal Exception Error;
        }

        /// <summary>
        /// Starts on the best plans for buying at <paramref name="sources"/> and selling at one of <paramref name="destinations"/>.
        /// Everything is read from the game here; the rest is arithmetic.
        /// </summary>
        internal static Job Start(Crewman supercargo, List<Port> sources, List<Port> destinations, double weight, double holdShare)
        {
            var here = MarketHere();
            var goods = new Dictionary<int, TradeGood>();
            TradeGood GoodOf(int index)
            {
                if (!goods.TryGetValue(index, out var good))
                    goods[index] = good = MakeGood(index);
                return good;
            }

            var offers = new List<TradeOffer>();
            foreach (var port in sources)
                AddOffers(offers, port, here, GoodOf);
            var most = offers.GroupBy(o => o.Good.Index).ToDictionary(g => g.Key, g => Math.Min(LongestCurve, g.Sum(o => o.Available)));
            var aboard = SupercargoTradeService.TradeGoodsForSale()
                .GroupBy(i => PrefabsDirectory.ItemToGoodIndex(i.GetComponent<SaveablePrefab>().prefabIndex)).ToDictionary(g => g.Key, g => g.Count());
            var outlets = destinations.Select(p => MakeOutlet(p, here, most, aboard)).Where(o => o != null).ToList();

            var limits = new TradeLimits { Weight = weight, HoldShare = holdShare, Hold = FreeHold(out Vector3 from), HoldFromX = from.x, HoldFromZ = from.z };
            for (int c = 0; PlayerGold.currency != null && c < PlayerGold.currency.Length; c++)
                limits.Purse[c] = PlayerGold.currency[c] / CoinsPerUnit(c);
            var skill = new TradeSkill(supercargo.Intelligence, TradeSkill.SeedOf(supercargo.Id));

            var job = new Job { NoCoin = offers.Count > 0 && offers.All(o => limits.Purse[o.Port.Currency] < o.Price[0]) };
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { job.Plans = TradePlanner.Plan(offers, outlets, limits, skill); }
                catch (Exception e) { job.Error = e; }
                job.Done = true;
            });
            return job;
        }

        /// <summary>A market's price in a coin: the trade book's sum (EconomyUI.GetBuyPrice), with its fee for changing money.</summary>
        internal static int InCoin(int price, Port port, int currency) =>
            CurrencyMarket.instance.GetBuyPriceInCurrency((Currency)currency, price, withConversionFee: (int)port.region != currency);

        /// <summary>About what the next <paramref name="count"/> crates of a good cost at the market we're at, or as many as it has.</summary>
        internal static double CostHere(IslandMarket market, int good, int count, int currency)
        {
            if (!market.HasGood(good))
                return 0;
            float stock = market.currentSupply[good];
            return Enumerable.Range(0, Math.Min(count, Math.Max(1, StockReading.ForSale(stock, market.supplyPurchaseLimit))))
                .Sum(n => (double)InCoin(BuyAt(market, good, stock - n), market.GetPort(), currency));
        }

        private static double CoinsPerUnit(int currency)
        {
            var prices = CurrencyMarket.instance ? CurrencyMarket.instance.currentPrices : null;
            return prices != null && currency >= 0 && currency < prices.Length && prices[currency] > 0f ? prices[currency] : 1.0;
        }

        // A port takes its own region's coin; a few change money on the spot, and there we pay with what we have most of.
        // (The game's fee for that isn't counted: the figures are "about".)
        internal static int CoinFor(Port port)
        {
            int own = (int)port.region;
            if (!MarketOf(port).allowCurrencyConversion || PlayerGold.currency == null)
                return own;
            return Enumerable.Range(0, PlayerGold.currency.Length).OrderByDescending(c => PlayerGold.currency[c] / CoinsPerUnit(c))
                .ThenBy(c => c == own ? 0 : 1).First();
        }

        private static TradePort MakePort(Port port, PortPricesSaveData page, IslandMarket here)
        {
            int currency = CoinFor(port);
            return new TradePort(port.portIndex, port.GetPortName(), currency, CoinsPerUnit(currency),
                page.day > 0 ? Math.Max(0, GameState.day - page.day) : (int?)null, page.day, here && here.GetPort() == port);
        }

        private static void AddOffers(List<TradeOffer> offers, Port port, IslandMarket here, Func<int, TradeGood> goodOf)
        {
            var page = Book.Find(port.portIndex);
            var market = MarketOf(port);
            if (page == null || !market)
                return;
            var tradePort = MakePort(port, page, here);
            for (int g = 1; g < page.buy.Length && g < page.sell.Length; g++)
            {
                if (g == Mail || page.buy[g] <= 0 || page.sell[g] <= 0 || goodOf(g) == null)
                    continue;
                int good = g;
                float stock = Stock(page, g) ?? StockReading.Least(s => SellAt(market, good, s), page.sell[g]);
                // It was for sale, so there was one at least, whatever the rounding says.
                int available = Math.Max(1, Math.Min(LongestCurve, StockReading.ForSale(stock, market.supplyPurchaseLimit)));
                var prices = new double[available];
                for (int n = 0; n < available; n++)
                    prices[n] = n == 0 ? page.buy[g] : BuyAt(market, g, stock - n);
                offers.Add(new TradeOffer(tradePort, goodOf(g), available, Curve(prices)));
            }
        }

        private static TradeOutlet MakeOutlet(Port port, IslandMarket here, Dictionary<int, int> most, Dictionary<int, int> aboard)
        {
            var page = Book.Find(port.portIndex);
            var market = MarketOf(port);
            if (page == null || !market)
                return null;
            var pays = new Dictionary<int, TradeCurve>();
            foreach (var kv in most)
            {
                int g = kv.Key;
                if (g >= page.sell.Length || page.sell[g] <= 0)
                    continue;
                float stock = Stock(page, g) ?? StockReading.Most(s => SellAt(market, g, s), page.sell[g]);
                aboard.TryGetValue(g, out int ours);
                var prices = new double[kv.Value + ours + 1];
                for (int n = 0; n < prices.Length; n++)
                    prices[n] = n == 0 ? page.sell[g] : SellAt(market, g, stock + n);
                pays[g] = Curve(prices);
            }
            return new TradeOutlet(MakePort(port, page, here), pays, aboard);
        }

        // Worked out beforehand: the planner runs off the game's thread and may not ask the game.
        private static TradeCurve Curve(double[] prices) => new TradeCurve(n => prices[Math.Min(n, prices.Length - 1)]);

        private static float? Stock(PortPricesSaveData page, int good) =>
            page.supply != null && good < page.supply.Length ? page.supply[good] : (float?)null;

        // IslandMarket.GetBuyPrice and GetSellPrice, at a stock of our choosing. The price itself is the game's method (which
        // Economy Overhaul changes); a port's present stock is never looked at here, only the page's.
        private static int BuyAt(IslandMarket market, int good, float stock)
        {
            float price = market.GetGoodPriceAtSupply(good, stock);
            return Mathf.RoundToInt(price * (1f + Spread(market, price)));
        }

        private static int SellAt(IslandMarket market, int good, float stock)
        {
            float price = market.GetGoodPriceAtSupply(good, stock + 1f);
            return Mathf.RoundToInt(price * (1f - Spread(market, price)));
        }
    }
}
