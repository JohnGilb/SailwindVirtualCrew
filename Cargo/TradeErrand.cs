using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The Supercargo buys what the noted plan wants at the port the ship lies at, and has it loaded
    /// (docs/TradingOpportunities.md, 9): on the Captain's word, or unasked under their policy. A crate at a time, each at
    /// the price the trade book asks at that moment and each paid for as it is set down, so whatever interrupts the
    /// errand, what was paid for is there. They pass over a crate that costs more than they reckon it will fetch, and stop
    /// at one that would eat into the Salary Reserve (<see cref="SupercargoSettings.SalaryReserveDays"/>).
    /// </summary>
    internal static class TradeErrand
    {
        private const float SecondsPerCrate = 0.25f;
        // A block set out by Economy Overhaul comes to rest before the next is fitted around it.
        private const float SecondsPerBlock = 1f;
        // Unpaused real time: lines still being made fast and shops still loading; the last crates coming to rest.
        private const float AutomaticAfterSeconds = 10f;
        private const float SettleSeconds = 2f;
        private const float CheckSeconds = 1f;

        private sealed class Errand
        {
            public Crewman By;
            public TradeOrderSaveData Order;
            public IslandMarket Market;
            public Port Port;
            public int Currency, Spent;
            // The lines still being bought, and how many of each the errand may yet buy: fewer than wanted when the hold is short.
            public List<TradeOrderLineSaveData> Lines;
            public readonly Dictionary<TradeOrderLineSaveData, int> May = new Dictionary<TradeOrderLineSaveData, int>();
            public readonly Dictionary<TradeOrderLineSaveData, int> Got = new Dictionary<TradeOrderLineSaveData, int>();
            public readonly Dictionary<TradeBuy, List<TradeCount>> Missed = new Dictionary<TradeBuy, List<TradeCount>>();
            public readonly List<ShipItem> Bought = new List<ShipItem>();
            public float Next;
            public bool Loading;
        }

        private static Errand _errand;
        private static float _nextCheck;
        private static float _mooredSince = -1f;
        // The plan already seen to unasked since the ship was moored: once is enough, whatever came of it.
        private static TradeOrderSaveData _seenTo;
        // The same for selling the cargo a plan meant for this port.
        private static bool _sold;

        private static SupercargoSettings Settings => VirtualCrewManager.Instance.Settings.Supercargo;

        internal static bool IsBuying => _errand != null && !_errand.Loading;

        /// <summary>The port goods are being bought at, while one is.</summary>
        private static int? _buyingAt;

        /// <summary>A game was loaded, or the mod stops: what was bought is on the dock and the plan knows it.</summary>
        internal static void Clear()
        {
            _errand = null;
            _seenTo = null;
            _sold = false;
            _mooredSince = -1f;
        }

        // ------------------------------------------------------------------ may we

        /// <summary>Why nothing of the plan can be bought now, or null.</summary>
        internal static string WhyNot(out IslandMarket market, out List<TradeOrderLineSaveData> left)
        {
            market = null;
            left = null;
            if (CrewBoatContextResolver.Scope != null)
                return "only the ship the Captain is with buys by the plan";
            if (Settings.TradeOrder == null)
                return "no plan noted";
            if (_errand != null)
                return _errand.Loading ? "loading the last of it" : "buying now";
            if (!CrewRoleAvailability.HasAwakeCrew(ShipRole.Supercargo))
                return "no supercargo awake";
            if (!MooringLocator.IsCurrentBoatMooredFast())
                return "not moored";
            market = TradeDesk.MarketHere();
            if (!market)
                return "no trader near";
            left = TradeOrders.LeftAt(Settings.TradeOrder, market.GetPortIndex());
            return left.Count == 0 ? "nothing to buy here" : null;
        }

        /// <summary>Why bought goods would have to stay on the dock, or null.</summary>
        internal static string WhyNoLoading() =>
            !VirtualCrewManager.Instance.Crew.Any(c => c.Role == ShipRole.Deckhand) ? "we've no deckhands to load it"
            : !TradeDesk.HasHold ? "there's no cargo area marked"
            : null;

        /// <summary>What they would buy here and roughly what it costs, in words; null when there is nothing to do.</summary>
        internal static string Offer()
        {
            if (WhyNot(out var market, out var left) != null)
                return null;
            int currency = CoinHere(market, left);
            double cost = Cost(market, left, currency);
            return TradeOrders.Offer(left.Select(l => new TradeCount(l.Left, l.goodName)).ToList(), Settings.TradeOrder.destinationName,
                cost, PlayerGold.currency[currency], SuppliesService.CoinWord(currency), WhyNoLoading(), CrewSpeech.Title,
                BreaksReserve(currency, cost) ? Settings.SalaryReserveDays : 0);
        }

        // The whole roster is paid, whichever ship they are on.
        private static bool BreaksReserve(int currency, double coins)
        {
            var mgr = VirtualCrewManager.Instance;
            return mgr.Payroll.BreaksReserve(Settings.SalaryReserveDays, mgr.Roster.All.Count, currency, (int)Math.Ceiling(coins));
        }

        private static double Cost(IslandMarket market, List<TradeOrderLineSaveData> left, int currency) =>
            left.Sum(l => TradeDesk.CostHere(market, l.good, l.Left, currency));

        // The port's own coin when it covers the lot and leaves the reserve whole: another costs the fee for changing it.
        private static int CoinHere(IslandMarket market, List<TradeOrderLineSaveData> left)
        {
            int own = (int)market.GetPort().region;
            double cost = Cost(market, left, own);
            return PlayerGold.currency[own] >= cost && !BreaksReserve(own, cost) ? own : TradeDesk.CoinFor(market.GetPort());
        }

        // ------------------------------------------------------------------ the errand

        /// <summary>Begins buying. Null, or why not.</summary>
        internal static string Begin(Crewman supercargo = null)
        {
            string why = WhyNot(out var market, out var left);
            if (why != null)
                return why;
            supercargo = supercargo ?? Awake();
            var errand = new Errand
            {
                By = supercargo, Order = Settings.TradeOrder, Market = market, Port = market.GetPort(), Lines = left,
                Currency = CoinHere(market, left), Next = PlayClock.Now,
            };
            MeasureRoom(errand);
            _errand = errand;
            CrewDebugLog.Info(TradeDesk.Phase, (supercargo != null ? supercargo.Name : "The supercargo") + " buys at " + market.GetPortName() + " by the plan of day " + errand.Order.day + ".");
            return null;
        }

        private static Crewman Awake() => VirtualCrewManager.Instance.Crew
            .Where(c => c.Role == ShipRole.Supercargo && !c.IsExhausted && !(c.CurrentTask?.IsRest ?? false) && !ShoreLeave.IsOnLeave(c))
            .OrderByDescending(c => c.CurrentStamina).FirstOrDefault();

        // Nothing is bought that wouldn't go in the hold as it is now. With no hold marked, or nobody to load it, the Captain
        // has been told that it stays on the dock.
        private static void MeasureRoom(Errand errand)
        {
            foreach (var line in errand.Lines)
                errand.May[line] = line.Left;
            var hold = WhyNoLoading() == null ? TradeDesk.FreeHold(out _) : null;
            if (hold == null)
                return;
            var sized = errand.Lines.Select(l => new { Line = l, Good = TradeDesk.MakeGood(l.good) }).Where(x => x.Good != null).ToList();
            var fits = hold.Stow(sized.Select(x => x.Good).ToList(), sized.Select(x => x.Line.Left).ToList());
            for (int i = 0; i < sized.Count; i++)
            {
                var line = sized[i].Line;
                errand.May[line] = fits[i];
                if (fits[i] < line.Left)
                    Miss(errand, TradeBuy.NoRoom, line, line.Left - fits[i]);
            }
        }

        private static void Miss(Errand errand, TradeBuy why, TradeOrderLineSaveData line, int count)
        {
            if (!errand.Missed.TryGetValue(why, out var missed))
                errand.Missed[why] = missed = new List<TradeCount>();
            missed.Add(new TradeCount(count, line.goodName));
        }

        internal static void Tick()
        {
            if (!GameState.playing || GameState.currentlyLoading || GameState.justStarted || GameState.recovering)
            {
                _mooredSince = -1f;
                return;
            }
            if (_errand == null)
                Automatic();
            else if (PlayClock.Now >= _errand.Next)
                Step(_errand);
        }

        private static void Step(Errand errand)
        {
            if (errand.Loading)
            {
                Load(errand);
                return;
            }
            errand.Next = PlayClock.Now + SecondsPerCrate;
            // Cast off, struck out, replaced, or nobody left awake to do it: what was bought is loaded all the same.
            if (Settings.TradeOrder != errand.Order || !MooringLocator.IsCurrentBoatMooredFast()
                || !CrewRoleAvailability.HasAwakeCrew(ShipRole.Supercargo))
            {
                Finish(errand);
                return;
            }
            // The Captain may have bought some by hand meanwhile: never more than the plan wants.
            var line = errand.Lines.FirstOrDefault(l => l.Left > 0 && errand.May[l] > 0);
            if (line == null)
            {
                Finish(errand);
                return;
            }
            bool block = EconomyDock.Available;
            int before = errand.Bought.Count;
            var result = TradeBuy.Buy;
            try
            {
                for (int n = block ? EconomyDock.BlockSize : 1; n > 0 && line.Left > 0 && errand.May[line] > 0; n--)
                {
                    result = BuyOne(errand, line, block);
                    if (result != TradeBuy.Buy)
                        break;
                    errand.May[line]--;
                    errand.Got[line] = (errand.Got.TryGetValue(line, out int got) ? got : 0) + 1;
                }
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(TradeDesk.Phase, "Buying " + line.goodName + " failed: " + e);
                Finish(errand);
                return;
            }
            finally
            {
                if (block && errand.Bought.Count > before)
                {
                    EconomyDock.SetOut(errand.Market, errand.Bought.Skip(before).ToList());
                    errand.Next = Mathf.Max(errand.Next, PlayClock.Now + SecondsPerBlock);
                }
            }
            if (result == TradeBuy.Buy)
                return;
            // The reserve ends the errand; anything else, only this line of it.
            foreach (var missed in result == TradeBuy.Reserve ? errand.Lines.Where(l => l.Left > 0 && errand.May[l] > 0).ToList() : new List<TradeOrderLineSaveData> { line })
            {
                Miss(errand, result, missed, Math.Min(missed.Left, errand.May[missed]));
                errand.May[missed] = 0;
            }
        }

        // As EconomyUI.BuyGood does it. The crate comes first and the coin last, so a failure costs nothing.
        private static TradeBuy BuyOne(Errand errand, TradeOrderLineSaveData line, bool block)
        {
            var market = errand.Market;
            bool forSale = market.HasGood(line.good);
            int price = forSale ? market.GetBuyPrice(line.good) : 0;
            int coins = TradeDesk.InCoin(price, errand.Port, errand.Currency);
            var decision = TradeOrders.Decide(line, forSale, price, coins, PlayerGold.currency[errand.Currency], BreaksReserve(errand.Currency, coins));
            if (decision != TradeBuy.Buy)
                return decision;

            var prefab = PrefabsDirectory.instance.GetGood(line.good);
            var rotation = market.transform.rotation;
            var made = UnityEngine.Object.Instantiate(prefab.gameObject, block ? EconomyDock.Start(market) : DockSpot.Find(market.transform, prefab), rotation);
            var item = made.GetComponent<ShipItem>();
            item.sold = true;
            made.GetComponent<SaveablePrefab>().RegisterToSave();
            made.GetComponent<Good>().RegisterAsMissionless();

            market.PurchaseGood(line.good);
            PlayerGold.currency[errand.Currency] -= coins;
            errand.Spent += coins;
            errand.Bought.Add(item);
            SupercargoTradeService.LogPurchase(line.good, coins, errand.Currency, market.GetPortName());
            try
            {
                // Pays the crew their share when it is sold, and strikes the crate off the plan.
                _buyingAt = line.port;
                VirtualCrewManager.Instance.RecordCargoPurchase(item, coins, errand.Currency);
            }
            finally { _buyingAt = null; }
            return TradeBuy.Buy;
        }

        /// <summary>A crate was bought, by anyone: strikes it off the plan if the plan wanted it from here.</summary>
        internal static void Purchased(ShipItem item)
        {
            var saveable = item ? item.GetComponent<SaveablePrefab>() : null;
            int? port = _buyingAt ?? (GameState.lastVisitedPort ? GameState.lastVisitedPort.portIndex : (int?)null);
            var order = Settings.TradeOrder;
            // Marked with where the plan sells it, whoever bought it: Sell the Plan goes by that, even once the plan is struck out.
            if (saveable && port.HasValue && TradeOrders.Count(order, port.Value, PrefabsDirectory.ItemToGoodIndex(saveable.prefabIndex)))
                VirtualCrewManager.Instance.Payroll.BindToPlan(saveable.instanceId, order.destination, order.destinationName);
        }

        private static void Finish(Errand errand)
        {
            string trouble = WhyNoLoading();
            string coin = SuppliesService.CoinWord(errand.Currency);
            string report = TradeOrders.Report(errand.Got.Select(g => new TradeCount(g.Value, g.Key.goodName)).ToList(),
                errand.Spent, coin, errand.Missed, trouble, Settings.SalaryReserveDays);
            CrewDebugLog.Info(TradeDesk.Phase, report);
            if (errand.Spent > 0)
            {
                if (MoneyNotification.instance)
                    MoneyNotification.instance.PlayNotif(-errand.Spent, errand.Currency);
                if (UISoundPlayer.instance)
                    UISoundPlayer.instance.PlayGoldSound();
            }
            string key = errand.Bought.Count > 0 ? "supercargo.trade.bought" : "supercargo.trade.bought_nothing";
            if (errand.By != null)
                CrewAnnounce.Yell(errand.By, key, new LineContext().Set("report", report), errand.By.Name + ": " + report);
            if (errand.Bought.Count == 0 || trouble != null)
            {
                _errand = null;
                return;
            }
            errand.Loading = true;
            errand.Next = PlayClock.Now + SettleSeconds;
        }

        private static void Load(Errand errand)
        {
            // A load-all already being planned goes first; the dock's other cargo is the Captain's to order.
            if (CargoLoadService.IsLoadingAll)
                return;
            _errand = null;
            int count = CargoLoadService.StartLoading(errand.Bought, announce: false);
            CrewDebugLog.Debug(TradeDesk.Phase, "Loading " + count + " of " + errand.Bought.Count + " bought.");
        }

        // ------------------------------------------------------------------ unasked

        private static void Automatic()
        {
            if (PlayClock.Now < _nextCheck)
                return;
            _nextCheck = PlayClock.Now + CheckSeconds;
            if (!MooringLocator.IsCurrentBoatMooredFast())
            {
                _mooredSince = -1f;
                _seenTo = null;
                _sold = false;
                return;
            }
            if (_mooredSince < 0f)
                _mooredSince = PlayClock.Now;
            // Asleep, the Captain would miss the report; in a menu or a conversation, the purse isn't to change under them.
            if (PlayClock.Now - _mooredSince < AutomaticAfterSeconds || GameState.sleeping || !ConversationRules.CanBegin || Awake() == null)
                return;
            if (Settings.SellAutomatic && !_sold)
                SellUnasked();
            if (!Settings.TradeAutomatic || _seenTo == Settings.TradeOrder || WhyNot(out _, out _) != null)
                return;
            // What is sold first pays for what is bought, and leaves room for it.
            if (_sold && VirtualCrewManager.Instance.HaulSellTasks.Any())
                return;
            _seenTo = Settings.TradeOrder;
            string trouble = WhyNoLoading();
            if (trouble == null)
            {
                Begin();
                return;
            }
            // Unasked, they don't buy what can't be brought aboard.
            var by = Awake();
            string report = "There's cargo to buy here by the plan, but " + trouble + ".";
            CrewAnnounce.Yell(by, "supercargo.trade.bought_nothing", new LineContext().Set("report", report), by.Name + ": " + report);
        }

        // Once a mooring, as soon as there is something to sell: what the Captain unmarks after that stays aboard.
        private static void SellUnasked()
        {
            if (!SupercargoTradeService.UnmarkedPlanCargoFor(TradeDesk.MarketHere()).Any())
                return;
            _sold = true;
            if (SupercargoTradeService.PlanCargoToSellHere().Count > 0)
            {
                int queued = SupercargoTradeService.OrderSellPlan();
                CrewDebugLog.Info(TradeDesk.Phase, "Selling " + queued + " by the plan, unasked.");
                return;
            }
            string why = SupercargoTradeService.GetBulkSellBlockReason();
            if (why != null)
                CrewAnnounce.Banner(why);
        }
    }

    /// <summary>
    /// Where a bought crate is set down: clear ground around the spot the game drops all bought goods on, so that a
    /// dozen of them don't burst out of one another. Stacked when the ground is full.
    /// </summary>
    internal static class DockSpot
    {
        private const float Gap = 0.2f;
        private const int Rings = 4;
        // Above and below the game's spot: the dock itself, and crates stacked on it; not the sea bed, nor a roof.
        private const float Above = 2.5f, Below = 0.8f;
        private const float Level = 0.15f;
        // What a metre above (or below) the dock is worth in steps to the side: a crate's height outweighs the furthest
        // spot, an uneven dock hardly counts.
        private const float StepsPerMetre = 20f;

        internal static Vector3 Find(Transform market, ShipItem prefab)
        {
            Vector3 fallback = market.position + Vector3.up;
            if (!CargoPackingSolver.TryGetPrefabBounds(prefab, out Bounds bounds))
                return fallback;
            Vector3 half = bounds.extents;
            float step = 2f * Mathf.Max(half.x, half.z) + Gap;
            // The dock itself, not a crate on it: the lowest ground close by.
            float dock = float.MaxValue;
            for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++)
                    if (Ground(market, market.position + market.rotation * new Vector3(x * step, 0f, z * step), out float low))
                        dock = Mathf.Min(dock, low);
            if (dock == float.MaxValue)
                return fallback;
            Vector3 best = fallback;
            float bestCost = float.MaxValue;
            for (int x = -Rings; x <= Rings; x++)
                for (int z = -Rings; z <= Rings; z++)
                {
                    Vector3 over = market.position + market.rotation * new Vector3(x * step, 0f, z * step);
                    if (!Ground(market, over, out float y))
                        continue;
                    // Low before near: a second layer only when the first is full.
                    float cost = Mathf.Abs(y - dock) * StepsPerMetre + new Vector2(x, z).magnitude;
                    if (cost >= bestCost || !IsLevel(market, over, half, y))
                        continue;
                    Vector3 center = new Vector3(over.x, y + half.y + 0.06f, over.z);
                    if (Physics.CheckBox(center, half * 0.97f, market.rotation, ~0, QueryTriggerInteraction.Ignore))
                        continue;
                    best = center - market.rotation * bounds.center;
                    bestCost = cost;
                }
            return best;
        }

        private static bool Ground(Transform market, Vector3 over, out float y)
        {
            y = 0f;
            if (!Physics.Raycast(new Vector3(over.x, market.position.y + Above, over.z), Vector3.down, out var hit, Above + Below, ~0, QueryTriggerInteraction.Ignore)
                || hit.normal.y < 0.9f)
                return false;
            y = hit.point.y;
            return true;
        }

        private static bool IsLevel(Transform market, Vector3 over, Vector3 half, float y)
        {
            for (int sx = -1; sx <= 1; sx += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                    if (!Ground(market, over + market.rotation * new Vector3(sx * half.x * 0.9f, 0f, sz * half.z * 0.9f), out float corner)
                        || Mathf.Abs(corner - y) > Level)
                        return false;
            return true;
        }
    }
}
