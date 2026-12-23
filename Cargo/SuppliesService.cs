using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>A resupply worked out but not yet paid for: nothing aboard has changed.</summary>
    internal sealed class SuppliesQuote
    {
        internal SuppliesMarket Market;
        internal PortDude Trader;
        internal int Currency, Total;
        /// <summary>The bill before the exchange rate.</summary>
        internal double BasePrice;
        /// <summary>Something the policies ask for is short, whether or not it can be had here.</summary>
        internal bool Wanted;
        /// <summary>What can't be had, or stowed.</summary>
        internal readonly List<string> Remarks = new List<string>();
        internal readonly List<Fill> Fills = new List<Fill>();
        internal readonly List<Delivery> Deliveries = new List<Delivery>();
        /// <summary>Whole barrels and crates that leave the port's supply, by good.</summary>
        internal readonly Dictionary<int, int> Stock = new Dictionary<int, int>();

        internal bool HasAnything => Fills.Count + Deliveries.Count > 0;
        internal int Purse => PlayerGold.currency != null && Currency < PlayerGold.currency.Length ? PlayerGold.currency[Currency] : 0;
        internal bool CanPay => Purse >= Total;
        internal string Text => SuppliesWords.Quote(Total, Purse, SuppliesService.CoinWord(Currency), HasAnything, Wanted, Remarks, CrewSpeech.Title);

        /// <summary>A container to fill to the top.</summary>
        internal sealed class Fill
        {
            internal ShipItem Item;
            internal Func<float> Missing;
            internal float Quoted;
            internal Action Apply;
        }

        /// <summary>New pieces for a crate.</summary>
        internal sealed class Delivery
        {
            internal SuppliesMarket.PieceSource Source;
            internal CrateInventory Crate;
            internal int Count;
            /// <summary>It goes there because the crate is the quartermaster's.</summary>
            internal bool ToQuartermaster;
        }
    }

    /// <summary>
    /// The quartermaster's resupply at a port (docs/SuppliesRefresh.md): <see cref="Quote"/> works out what the policies
    /// want, what the port sells and what it costs; <see cref="Buy"/> pays all of it or nothing and puts it aboard.
    /// </summary>
    internal static class SuppliesService
    {
        private const string Phase = "Supplies";
        private const int DeliveriesPerFrame = 15;
        /// <summary>A quote stands although a sip was taken or a lamp filled since.</summary>
        private const float QuoteSlack = 2f;
        /// <summary>What unsealing a crate of smoked goods cooks them to.</summary>
        private const float SmokedCooking = 1.01f;

        internal enum Result { Bought, Changed, CannotPay }

        /// <summary>Null when the ship is held near a trader (<paramref name="trader"/>), else why a resupply can't be had.</summary>
        internal static string WhyNot(out PortDude trader)
        {
            trader = null;
            if (!ShoreRoute.IsBoatHeld())
                return "the ship is neither moored nor anchored";
            return SupercargoTradeService.TryFindNearestPortDude(out trader) ? null : "there is no trader near the ship";
        }

        internal static string CoinWord(int currency)
        {
            switch (currency)
            {
                case 0: return "lions";
                case 1: return "dragons";
                case 2: return "crowns";
                case 3: return "gold lions";
                default: return "coins";
            }
        }

        // ------------------------------------------------------------------ the quote

        /// <summary>The free water a visit is due first, if water is kept, then the price of the rest.</summary>
        internal static SuppliesQuote QuoteAfterFreeWater(PortDude trader)
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr.Settings.Quartermaster.IsKept(SupplyFill.Water))
                mgr.TryQuartermasterRefillWaterAtPort(trader.GetPort());
            return Quote(trader);
        }

        internal static void StartCooldown(PortDude trader) =>
            VirtualCrewManager.Instance.Resupplies.Start(trader.GetPort().GetPortName(), SuppliesRules.ResupplyCooldownMinutes);

        internal static SuppliesQuote Quote(PortDude trader)
        {
            var settings = VirtualCrewManager.Instance.Settings.Quartermaster;
            var quote = new SuppliesQuote { Trader = trader, Market = new SuppliesMarket(trader) };
            quote.Currency = quote.Market.Currency;

            var survey = SuppliesSurvey.Take();
            if (!survey.HasVessel)
                return quote;
            var items = UnityEngine.Object.FindObjectsOfType<ShipItem>().Where(SuppliesSurvey.IsOurs).ToList();
            var hold = Hold.Aboard(items);
            var notSold = new List<string>();
            var noCrate = new List<string>();
            var noRoom = new List<string>();

            if (settings.IsKept(SupplyFill.Water))
                FillBarrels(quote, items, kind => kind == GalleyRules.Water, notSold);
            if (settings.IsKept(SupplyFill.Alcohol))
                FillBarrels(quote, items, kind => kind != GalleyRules.Water && Liquids.GetLiquidAlcohol(kind) > 0, notSold);
            if (settings.IsKept(SupplyFill.Light))
            {
                FillOil(quote, items, notSold);
                FillCandleBoxes(quote, items, hold, notSold);
            }
            if (settings.IsKept(SupplyFill.Oakum))
                FillOakum(quote, items, notSold);

            AddFood(quote, settings.Amount(SupplyAmount.Food), hold, notSold, noCrate);
            AddPieces(quote, "firewood", settings.Amount(SupplyAmount.Firewood) - survey.Firewood,
                i => i is ShipItemStoveFuel, hold, notSold, noCrate, noRoom);
            AddPieces(quote, "fishing hooks", settings.Amount(SupplyAmount.Hooks) - survey.Hooks,
                i => i is ShipItemFishingHook, hold, notSold, noCrate, noRoom);
            foreach (var store in survey.ModStores)
                AddPieces(quote, store.Key.DisplayName.ToLowerInvariant(), Api.CrewStores.AmountToKeep(store.Key) - store.Value,
                    i => Api.CrewStores.IsStock(store.Key, i), hold, notSold, noCrate, noRoom);

            if (notSold.Count > 0)
                quote.Remarks.Insert(0, "No " + SuppliesWords.Any(notSold.Distinct().ToList()) + " for sale here.");
            if (noCrate.Count > 0)
                quote.Remarks.Add("I need a crate of my own for " + SuppliesWords.Any(noCrate) + ".");
            if (noRoom.Count > 0)
                quote.Remarks.Add("There's no room in my crates for all the " + SuppliesWords.Any(noRoom) + ".");
            quote.Total = SuppliesPrices.InCoin(quote.BasePrice, quote.Market.CoinsPerUnit);
            CrewDebugLog.Info(Phase, "Quote: " + Describe(quote));
            return quote;
        }

        private static void FillBarrels(SuppliesQuote quote, List<ShipItem> items, Func<int, bool> kinds, List<string> notSold)
        {
            var barrels = items.OfType<ShipItemBottle>()
                .Where(b => b.GetCapacity() >= SuppliesSurvey.BarrelMinCapacity && b.health < b.GetCapacity() && !GalleyInventory.IsInCrate(b))
                .Select(b => new { Barrel = b, Kind = BarrelKinds.MadeFor(b) })
                .Where(b => b.Kind > 0 && kinds(b.Kind) && (b.Barrel.health <= 0f || Mathf.RoundToInt(b.Barrel.amount) == b.Kind));
            foreach (var group in barrels.GroupBy(b => b.Kind))
            {
                quote.Wanted = true;
                int liquid = group.Key;
                string name = Liquids.GetLiquidName(liquid);
                var source = quote.Market.CheapestLiquid(liquid);
                if (source == null)
                {
                    notSold.Add(name);
                    continue;
                }
                // Part-used ones, and any filled from bottles, are paid for by the unit and take nothing from the supply.
                var all = group.Select(b => b.Barrel).ToList();
                float full = all[0].GetCapacity();
                var missing = all.Select(b => (double)(b.GetCapacity() - b.health) / b.GetCapacity()).ToList();
                quote.BasePrice += SuppliesPrices.Barrels(missing, bought => source.UnitPrice(source.IsBarrel ? bought : 0) * full,
                    source.IsBarrel ? source.Available : int.MaxValue, out var filled, out int whole);
                if (source.IsBarrel)
                    AddStock(quote, source.Good, whole);
                for (int i = 0; i < all.Count; i++)
                {
                    if (!filled[i])
                        continue;
                    var barrel = all[i];
                    AddFill(quote, barrel, () => barrel.GetCapacity() - barrel.health, () =>
                    {
                        barrel.amount = liquid;
                        barrel.health = barrel.GetCapacity();
                    });
                }
                if (filled.Any(f => !f))
                    quote.Remarks.Add("They haven't enough " + name + " for every barrel.");
            }
        }

        private static void FillOil(SuppliesQuote quote, List<ShipItem> items, List<string> notSold)
        {
            var bottles = items.OfType<ShipItemLanternFuel>().Where(f => f.oilBottle && !f.IsFull()).ToList();
            if (bottles.Count == 0)
                return;
            quote.Wanted = true;
            var price = quote.Market.CheapestOil();
            if (price == null)
            {
                notSold.Add("lamp oil");
                return;
            }
            foreach (var bottle in bottles)
            {
                float full = SuppliesSurvey.FullOilBottle(bottle);
                quote.BasePrice += price.Value * (full - bottle.health);
                AddFill(quote, bottle, () => full - bottle.health, () => bottle.health = full);
            }
        }

        private static void FillOakum(SuppliesQuote quote, List<ShipItem> items, List<string> notSold)
        {
            var bales = items.OfType<ShipItemOakum>().Where(o => o.maxAmount - o.amount > 0.01f).ToList();
            if (bales.Count == 0)
                return;
            quote.Wanted = true;
            var price = quote.Market.CheapestOakum();
            if (price == null)
            {
                notSold.Add("oakum");
                return;
            }
            foreach (var bale in bales)
            {
                quote.BasePrice += price.Value * (bale.maxAmount - bale.amount);
                AddFill(quote, bale, () => bale.maxAmount - bale.amount, () => bale.amount = bale.maxAmount);
            }
        }

        // Opened candle boxes, whoever's care they are in, back to the candles they are sold with.
        private static void FillCandleBoxes(SuppliesQuote quote, List<ShipItem> items, Hold hold, List<string> notSold)
        {
            foreach (var crate in items.OfType<ShipItemCrate>().Where(c => c.amount <= 0f))
            {
                var candle = crate.GetContainedPrefab() ? crate.GetContainedPrefab().GetComponent<ShipItemLanternFuel>() : null;
                var inventory = crate.GetComponent<CrateInventory>();
                if (!candle || candle.oilBottle || !inventory)
                    continue;
                int kind = candle.GetComponent<SaveablePrefab>().prefabIndex;
                int full = Mathf.FloorToInt(PrefabsDirectory.instance.directory[crate.GetPrefabIndex()].GetComponent<ShipItem>().amount);
                int wanted = Mathf.Min(full - inventory.containedItems.Count(i => i && i.GetPrefabIndex() == kind),
                    IslandScavengeService.FreeSlots(inventory));
                if (wanted <= 0)
                    continue;
                quote.Wanted = true;
                var source = quote.Market.CheapestPiece(i => i.GetComponent<SaveablePrefab>() && i.GetComponent<SaveablePrefab>().prefabIndex == kind);
                if (source == null)
                {
                    notSold.Add("candles");
                    continue;
                }
                quote.BasePrice += source.PiecePrice * wanted;
                quote.Deliveries.Add(new SuppliesQuote.Delivery { Source = source, Crate = inventory, Count = wanted });
                hold.Take(inventory, kind, wanted);
            }
        }

        private static void AddFood(SuppliesQuote quote, int days, Hold hold, List<string> notSold, List<string> noCrate)
        {
            if (days <= 0)
                return;
            var sources = quote.Market.KeepingFood();
            var offers = sources.Select(s => new FoodOffer(NutritionOf(s), s.PiecePrice, s.Available)).ToList();
            var plan = SuppliesPlanner.Plan(offers, VirtualCrewManager.NutritionAboard(), days, hold.FreeSlots);
            if (plan.Pieces == 0 && plan.Days >= days && !plan.NoFood && !plan.ShortOfVitamins && !plan.ShortOfProtein)
                return;
            quote.Wanted = true;
            if (plan.NoFood)
            {
                notSold.Add("food that keeps");
                return;
            }
            if (hold.Crates == 0)
            {
                noCrate.Add("food");
                return;
            }
            for (int i = 0; i < sources.Count; i++)
                BuyPieces(quote, sources[i], plan.Counts[i], hold);
            if (plan.Days < days)
                quote.Remarks.Add(plan.Pieces == 0 ? "There's no room in my crates for more food."
                    : "I've only room for " + plan.Days + " day" + (plan.Days == 1 ? "" : "s") + " of food.");
            if (plan.ShortOfVitamins)
                quote.Remarks.Add("There isn't the fruit for sale to keep you in vitamins.");
            if (plan.ShortOfProtein)
                quote.Remarks.Add("There isn't the meat or cheese for sale to keep you in protein.");
        }

        private static void AddPieces(SuppliesQuote quote, string name, int wanted, Func<ShipItem, bool> which, Hold hold,
                                      List<string> notSold, List<string> noCrate, List<string> noRoom)
        {
            if (wanted <= 0)
                return;
            quote.Wanted = true;
            var source = quote.Market.CheapestPiece(which);
            if (source == null)
            {
                notSold.Add(name);
                return;
            }
            if (hold.Crates == 0)
            {
                noCrate.Add(name);
                return;
            }
            if (hold.FreeSlots < wanted)
                noRoom.Add(name);
            BuyPieces(quote, source, Mathf.Min(wanted, Mathf.Min(hold.FreeSlots, source.Available)), hold);
        }

        private static void BuyPieces(SuppliesQuote quote, SuppliesMarket.PieceSource source, int count, Hold hold)
        {
            if (count <= 0)
                return;
            quote.BasePrice += SuppliesPrices.Pieces(count, source.PerCrate, source.CratePrice, out int whole);
            AddStock(quote, source.Good, whole);
            foreach (var place in hold.Stow(source.PrefabIndex, count))
                quote.Deliveries.Add(new SuppliesQuote.Delivery
                {
                    Source = source,
                    Crate = place.Key,
                    Count = place.Value,
                    ToQuartermaster = true,
                });
        }

        private static void AddStock(SuppliesQuote quote, int good, int count)
        {
            if (good <= 0 || count <= 0)
                return;
            quote.Stock.TryGetValue(good, out int already);
            quote.Stock[good] = already + count;
        }

        private static void AddFill(SuppliesQuote quote, ShipItem item, Func<float> missing, Action apply) =>
            quote.Fills.Add(new SuppliesQuote.Fill { Item = item, Missing = missing, Quoted = missing(), Apply = apply });

        private static Nutrition NutritionOf(SuppliesMarket.PieceSource source)
        {
            var food = source.Piece.GetComponent<ShipItemFood>();
            bool smoked = source.Smoked && food.GetComponent<CookableFood>();
            return new Nutrition(VirtualCrewManager.EnergyAsEaten(food, smoked ? SmokedCooking : food.amount, 0f),
                food.GetProtein(), food.GetVitamins());
        }

        // ------------------------------------------------------------------ the quartermaster's crates

        /// <summary>The free slots of the quartermaster's crates, as the quote fills them.</summary>
        private sealed class Hold
        {
            private sealed class Place
            {
                internal CrateInventory Crate;
                internal int Free, MadeFor;
                internal bool Empty;
                internal Dictionary<int, int> Kinds;
            }

            private readonly List<Place> _places = new List<Place>();

            internal int Crates => _places.Count;
            internal int FreeSlots => _places.Sum(p => p.Free);

            internal static Hold Aboard(IEnumerable<ShipItem> items)
            {
                var hold = new Hold();
                foreach (var crate in items.OfType<ShipItemCrate>())
                {
                    var inventory = crate.GetComponent<CrateInventory>();
                    if (!CrateOwners.IsOwnedBy(inventory, ShipRole.Quartermaster) || !CrateOwners.CanAssign(crate))
                        continue;
                    var contained = crate.GetContainedPrefab() ? crate.GetContainedPrefab().GetComponent<SaveablePrefab>() : null;
                    var inside = inventory.containedItems.Where(i => i).ToList();
                    hold._places.Add(new Place
                    {
                        Crate = inventory,
                        Free = Mathf.Max(0, IslandScavengeService.FreeSlots(inventory)),
                        MadeFor = contained ? contained.prefabIndex : -1,
                        Empty = inside.Count == 0,
                        Kinds = inside.GroupBy(i => i.GetPrefabIndex()).ToDictionary(g => g.Key, g => g.Count()),
                    });
                }
                return hold;
            }

            /// <summary>Slots of <paramref name="crate"/> spoken for, if it is the quartermaster's.</summary>
            internal void Take(CrateInventory crate, int kind, int count)
            {
                var place = _places.FirstOrDefault(p => p.Crate == crate);
                if (place != null)
                    Put(place, kind, count);
            }

            /// <summary>
            /// Where so many of a kind go: with most of their own kind first, then an empty crate made for them, then any
            /// empty one, then wherever there is room.
            /// </summary>
            internal List<KeyValuePair<CrateInventory, int>> Stow(int kind, int count)
            {
                var stowed = new List<KeyValuePair<CrateInventory, int>>();
                while (count > 0)
                {
                    var place = _places.Where(p => p.Free > 0)
                        .OrderByDescending(p => p.Kinds.TryGetValue(kind, out int same) ? same : 0)
                        .ThenByDescending(p => p.Empty && p.MadeFor == kind)
                        .ThenByDescending(p => p.Empty)
                        .ThenByDescending(p => p.Free)
                        .FirstOrDefault();
                    if (place == null)
                        break;
                    int here = Mathf.Min(count, place.Free);
                    Put(place, kind, here);
                    stowed.Add(new KeyValuePair<CrateInventory, int>(place.Crate, here));
                    count -= here;
                }
                return stowed;
            }

            private static void Put(Place place, int kind, int count)
            {
                place.Free -= count;
                place.Empty = false;
                place.Kinds.TryGetValue(kind, out int already);
                place.Kinds[kind] = already + count;
            }
        }

        // ------------------------------------------------------------------ paying and delivering

        /// <summary>
        /// Pays for <paramref name="quote"/> and puts it aboard, all of it or none. <see cref="Result.Changed"/> when the
        /// ship or a container is no longer as it was quoted: ask for a new one.
        /// </summary>
        internal static Result Buy(SuppliesQuote quote)
        {
            if (!quote.HasAnything || !StillStands(quote))
                return Result.Changed;
            if (!quote.CanPay)
                return Result.CannotPay;

            PlayerGold.currency[quote.Currency] -= quote.Total;
            if (DayLogs.instance != null && DayLogs.instance.dayLogs != null && quote.Currency < DayLogs.instance.dayLogs.Length)
                DayLogs.instance.dayLogs[quote.Currency].LogTransaction(-quote.Total, TransactionCategory.toolsAndSupplies);
            if (MoneyNotification.instance)
                MoneyNotification.instance.PlayNotif(-quote.Total, quote.Currency);
            if (UISoundPlayer.instance)
                UISoundPlayer.instance.PlayGoldSound();
            foreach (var bought in quote.Stock)
                quote.Market.TakeFromSupply(bought.Key, bought.Value);

            foreach (var fill in quote.Fills)
            {
                fill.Apply();
                fill.Item.UpdateLookText();
                if (fill.Item.itemRigidbodyC != null)
                    fill.Item.itemRigidbodyC.UpdateMass();
            }
            Plugin.Instance.StartCoroutine(Deliver(quote.Deliveries));
            StartCooldown(quote.Trader);
            CrewDebugLog.Info(Phase, "Bought: " + Describe(quote));
            return Result.Bought;
        }

        private static bool StillStands(SuppliesQuote quote)
        {
            if (WhyNot(out var trader) != null || trader != quote.Trader)
                return false;
            foreach (var fill in quote.Fills)
            {
                if (!fill.Item || !SuppliesSurvey.IsOurs(fill.Item))
                    return false;
                float missing = fill.Missing();
                if (missing <= 0f || missing > fill.Quoted + QuoteSlack)
                    return false;
            }
            foreach (var crate in quote.Deliveries.GroupBy(d => d.Crate))
            {
                var item = crate.Key ? crate.Key.GetComponent<ShipItemCrate>() : null;
                if (!item || item.amount > 0f || !SuppliesSurvey.IsOurs(item)
                    || IslandScavengeService.FreeSlots(crate.Key) < crate.Sum(d => d.Count)
                    || crate.Any(d => d.ToQuartermaster) && !CrateOwners.IsOwnedBy(crate.Key, ShipRole.Quartermaster))
                    return false;
            }
            return true;
        }

        // Made as unsealing a crate makes its contents (ShipItemCrate.UnsealCrate): clear of the ship, marked sold once
        // they have woken, then into the crate.
        private static IEnumerator Deliver(List<SuppliesQuote.Delivery> deliveries)
        {
            var batch = new List<KeyValuePair<ShipItem, CrateInventory>>();
            foreach (var delivery in deliveries)
            {
                for (int i = 0; i < delivery.Count && delivery.Crate; i++)
                {
                    batch.Add(new KeyValuePair<ShipItem, CrateInventory>(Make(delivery), delivery.Crate));
                    if (batch.Count < DeliveriesPerFrame)
                        continue;
                    yield return new WaitForEndOfFrame();
                    PutAway(batch);
                }
            }
            if (batch.Count == 0)
                yield break;
            yield return new WaitForEndOfFrame();
            PutAway(batch);
        }

        private static ShipItem Make(SuppliesQuote.Delivery delivery)
        {
            var crate = delivery.Crate.transform;
            var made = UnityEngine.Object.Instantiate(delivery.Source.Piece, crate.position + new Vector3(0f, 100.5f, 0f), crate.rotation);
            made.GetComponent<SaveablePrefab>().RegisterToSave();
            var item = made.GetComponent<ShipItem>();
            var cookable = made.GetComponent<CookableFood>();
            if (delivery.Source.FromCrate && cookable)
            {
                var state = made.GetComponent<FoodState>();
                if (delivery.Source.Smoked)
                {
                    state.smoked = 1f;
                    item.amount = SmokedCooking;
                }
                state.dried = 1f;
                cookable.UpdateMaterial();
            }
            return item;
        }

        private static void PutAway(List<KeyValuePair<ShipItem, CrateInventory>> batch)
        {
            foreach (var pair in batch)
            {
                if (!pair.Key)
                    continue;
                pair.Key.sold = true;
                if (pair.Value)
                    IslandScavengeService.InsertIntoCrate(pair.Value, pair.Key);
                else
                    pair.Key.DestroyItem();
            }
            batch.Clear();
        }

        // ------------------------------------------------------------------ for the log and the harness

        internal static string Describe(SuppliesQuote quote) =>
            quote.Total + " " + CoinWord(quote.Currency) + " (purse " + quote.Purse + "); fills: "
            + string.Join(", ", quote.Fills.Select(f => f.Item.name + " " + f.Quoted.ToString("0.##")).ToArray())
            + "; stows: " + string.Join(", ", quote.Deliveries.Select(d => d.Count + " " + d.Source.Piece.name).ToArray())
            + "; from supply: " + string.Join(", ", quote.Stock.Select(s => s.Value + " of good " + s.Key).ToArray())
            + (quote.Remarks.Count > 0 ? "; " + string.Join(" ", quote.Remarks.ToArray()) : "");
    }
}
