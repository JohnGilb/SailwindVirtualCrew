using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew
{
    internal static class SupercargoTradeService
    {
        private const float PortDudeRange = 150f;
        private const string SellStampName = "VC_HaulSellStamp";
        private const string KeepStampName = "VC_KeepCargoStamp";

        internal static bool CanOfferSellAtPort(ShipItem item)
        {
            return IsMarkedForHaulSell(item) || TryGetSellContext(item, out _, out _);
        }

        internal static bool IsMarkedForHaulSell(ShipItem item)
        {
            return HasMarker(item, SellStampName);
        }

        internal static bool CanMarkKeep(ShipItem item)
        {
            return IsEligibleCargo(item);
        }

        internal static bool IsMarkedKeep(ShipItem item)
        {
            var manager = VirtualCrewManager.Instance;
            if (manager == null)
                return false;
            // Another of the Captain's ships: her own list of what is kept.
            var other = CrewBoatContextResolver.Scope;
            if (other == null)
                return manager.IsCargoMarkedKeep(item);
            var saveable = item ? item.GetComponent<SaveablePrefab>() : null;
            return saveable && manager.Vessels.All.TryGetValue(VesselIdentity.KeyFor(other.TopBoat), out var record)
                && record?.keptCargoInstanceIds != null && record.keptCargoInstanceIds.Contains(saveable.instanceId);
        }

        internal static bool TryToggleSellAtPort(ShipItem item)
        {
            if (!item)
                return false;

            var manager = VirtualCrewManager.Instance;
            if (manager != null && manager.TryCancelHaulSellRequestForItem(item))
                return true;

            if (IsMarkedForHaulSell(item))
            {
                RemoveSellStamp(item);
                return true;
            }

            return TryQueueSellAtPort(item);
        }

        internal static bool TryToggleKeep(ShipItem item)
        {
            if (!CanMarkKeep(item))
                return false;

            if (IsMarkedKeep(item))
            {
                SetKeepState(item, false);
                return true;
            }

            var manager = VirtualCrewManager.Instance;
            manager?.TryCancelHaulSellRequestForItem(item);
            RemoveSellStamp(item);
            SetKeepState(item, true);
            return true;
        }

        internal static bool TryQueueSellAtPort(ShipItem item)
        {
            bool queued = TryQueueSellAtPort(item, out string refused);
            if (refused != null)
                TellRefused(item, refused);
            return queued;
        }

        private static void TellRefused(ShipItem item, string why) =>
            CrewAnnounce.Banner("Can't sell the " + (Core.BarkKeys.SpokenName(item.name) ?? "cargo") + ": " + why);

        // <paramref name="refused"/>: why another mod's rule won't have it sold.
        private static bool TryQueueSellAtPort(ShipItem item, out string refused)
        {
            refused = null;
            if (!TryGetSellContext(item, out var portDude, out int goodIndex))
                return false;

            if (Api.CrewTrade.HasRules && TryGetSellMarket(out _, out var market)
                && !Api.CrewTrade.MaySell(new Api.CargoSale(item, market, goodIndex, GameState.currentCurrency, null), out refused))
                return false;

            var manager = VirtualCrewManager.Instance;
            if (manager == null || manager.HasPendingHaulSellRequest(item))
                return false;

            SetKeepState(item, false);
            AttachSellStamp(item);
            manager.AddHaulSellTask(new HaulSellTask(item, portDude, goodIndex));
            RoleWatch.OnSellOrder(item);
            return true;
        }

        internal static bool CanBulkSellUnmarkedCargo()
        {
            if (!TryGetSellMarket(out _, out _))
                return false;

            return FindCurrentVesselCargo()
                .Any(item => !IsMarkedKeep(item) && !IsMarkedForHaulSell(item) && TryGetSellContext(item, out _, out _));
        }

        /// <summary>
        /// The player's "sell everything not kept" order (the Supercargo window's button, the command wheel): marks the
        /// cargo for sale and has the supercargo acknowledge it, or say there is nothing to sell.
        /// </summary>
        internal static int OrderSellAllUnmarked()
        {
            int queued = MarkAllUnkeptCargoForSale();
            TellOrdered(queued);
            return queued;
        }

        /// <summary>The cargo aboard that could be marked for sale here now: not KEEP, not marked already, not held back by a mod.</summary>
        internal static List<ShipItem> SellableHere() => SellableHere(FindCurrentVesselCargo());

        private static List<ShipItem> SellableHere(IEnumerable<ShipItem> cargo)
        {
            if (!TryGetSellMarket(out _, out var market))
                return new List<ShipItem>();

            return cargo.Where(item => !IsMarkedKeep(item) && !IsMarkedForHaulSell(item)
                && TryGetSellContext(item, out _, out int good)
                && (!Api.CrewTrade.HasRules || Api.CrewTrade.MaySell(new Api.CargoSale(item, market, good, GameState.currentCurrency, null), out _))).ToList();
        }

        private static Core.CargoPayRecord PlanRecord(ShipItem item)
        {
            var saveable = item ? item.GetComponent<SaveablePrefab>() : null;
            return saveable ? VirtualCrewManager.Instance?.Payroll.PlanRecord(saveable.instanceId) : null;
        }

        private static IEnumerable<ShipItem> PlanCargoAboard() =>
            VirtualCrewManager.Instance?.Payroll.AnyPlanCargo == true
                ? FindCurrentVesselCargo().Where(i => PlanRecord(i) != null) : Enumerable.Empty<ShipItem>();

        /// <summary>The names of the ports the cargo aboard that was bought by a plan is meant for.</summary>
        internal static List<string> PlanPortsAboard() =>
            PlanCargoAboard().Select(i => PlanRecord(i).PlanPortName).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();

        /// <summary>The cargo aboard that a plan meant for this market, neither KEEP nor marked for sale, whether or not it can be sold now.</summary>
        internal static IEnumerable<ShipItem> UnmarkedPlanCargoFor(IslandMarket market)
        {
            if (!market)
                return Enumerable.Empty<ShipItem>();
            int port = market.GetPortIndex();
            return PlanCargoAboard().Where(i => PlanRecord(i).PlanPort == port && !IsMarkedKeep(i) && !IsMarkedForHaulSell(i));
        }

        /// <summary>The cargo a plan meant for the port the ship is held at, as far as it can be marked for sale now.</summary>
        internal static List<ShipItem> PlanCargoToSellHere() =>
            TryGetSellMarket(out _, out var market) ? SellableHere(UnmarkedPlanCargoFor(market)) : new List<ShipItem>();

        /// <summary>
        /// The Captain's order to sell by the plan (or the standing one): marks the cargo that was bought to be sold at this
        /// port, and nothing else. Returns how many.
        /// </summary>
        internal static int OrderSellPlan()
        {
            var cargo = PlanCargoToSellHere();
            var places = CargoUnstowing.Places(cargo);
            int queued = Core.CargoSelling.Pick(cargo, KindOf, i => places[i], 100).Count(TryQueueSellAtPort);
            if (queued > 0)
                TellOrdered(queued);
            else
                CargoLoadService.Announce("bark.cargo.nothing_to_sell", null, "None of the plan's cargo can be sold here");
            return queued;
        }

        /// <summary>The kind a piece of cargo counts as, in words.</summary>
        internal static string KindOf(ShipItem item) => Core.BarkKeys.SpokenName(item.name) ?? "cargo";

        /// <summary>
        /// The Captain's order to sell a share of one kind of cargo (<paramref name="kind"/> null: of each kind). Marks the
        /// pieces that are easiest to get out (<see cref="Core.CargoSelling"/>). Returns how many.
        /// </summary>
        internal static int OrderSellShare(string kind, int percent)
        {
            var chosen = ChooseShare(kind, percent);
            var other = CrewBoatContextResolver.Scope;
            if (other != null)
                return RemoteCargo.Sell(VesselIdentity.KeyFor(other.TopBoat), chosen, out _);
            int queued = chosen.Count(TryQueueSellAtPort);
            TellOrdered(queued);
            return queued;
        }

        /// <summary>The pieces a share of one kind (null: of each) comes to, in the order they are best taken out.</summary>
        internal static List<ShipItem> ChooseShare(string kind, int percent)
        {
            var cargo = SellableHere();
            if (kind != null)
                cargo = cargo.Where(i => string.Equals(KindOf(i), kind, System.StringComparison.OrdinalIgnoreCase)).ToList();
            var places = CargoUnstowing.Places(cargo);
            return Core.CargoSelling.Pick(cargo, KindOf, i => places[i], percent).ToList();
        }

        private static void TellOrdered(int queued)
        {
            if (queued > 0)
                CrewAnnounce.UnlessSpoken("bark.cargo.sell_order", "Queued " + queued + " cargo for port sale");
            else
                CargoLoadService.Announce("bark.cargo.nothing_to_sell", null, "No unmarked cargo available to sell");
        }

        internal static int MarkAllUnkeptCargoForSale()
        {
            if (!TryGetSellMarket(out _, out _))
                return 0;

            int queued = 0;
            ShipItem held = null;
            string why = null;
            foreach (var item in FindCurrentVesselCargo())
            {
                if (IsMarkedKeep(item) || IsMarkedForHaulSell(item))
                    continue;

                if (TryQueueSellAtPort(item, out string refused))
                    queued++;
                else if (refused != null && held == null)
                {
                    held = item;
                    why = refused;
                }
            }

            // One of them stands for the rest: a hold full of refusals would bury the screen.
            if (held != null)
                TellRefused(held, why);
            return queued;
        }

        internal static int MarkCargoTypeForSale(Good sampleGood)
        {
            if (!sampleGood)
                return 0;

            var sampleItem = sampleGood.GetComponent<ShipItem>();
            if (!TryGetSellContext(sampleItem, out _, out _))
                return 0;

            var sampleSaveable = sampleGood.GetComponent<SaveablePrefab>();
            if (!sampleSaveable)
                return 0;

            int queued = 0;
            string why = null;
            int prefabIndex = sampleSaveable.prefabIndex;
            foreach (var item in FindCurrentVesselCargo())
            {
                if (IsMarkedKeep(item) || IsMarkedForHaulSell(item))
                    continue;

                var saveable = item.GetComponent<SaveablePrefab>();
                if (!saveable || saveable.prefabIndex != prefabIndex)
                    continue;

                if (TryQueueSellAtPort(item, out string refused))
                    queued++;
                else
                    why = why ?? refused;
            }

            if (why != null)
                TellRefused(sampleItem, why);
            return queued;
        }

        internal static int CountKeptCargoOnCurrentVessel()
        {
            return FindCurrentVesselCargo().Count(IsMarkedKeep);
        }

        internal static void RefreshPersistentKeepMarker(ShipItem item)
        {
            if (!item)
                return;

            if (IsMarkedKeep(item))
                AttachKeepStamp(item);
            else
                RemoveKeepStamp(item);
        }

        internal static bool ShowKeepStamps => Plugin.ShowKeepStamps != null && Plugin.ShowKeepStamps.Value;

        // The Supercargo window's "Show KEEP marks" toggle: re-stamp (or unstamp) every kept item in the scene.
        internal static void RefreshAllKeepMarkers()
        {
            foreach (var item in Object.FindObjectsOfType<ShipItem>())
                RefreshPersistentKeepMarker(item);
        }

        internal static bool TryGetSellContext(ShipItem item, out PortDude portDude, out int goodIndex)
        {
            portDude = null;
            goodIndex = -1;

            if (!IsEligibleCargo(item))
                return false;

            var manager = VirtualCrewManager.Instance;
            if (manager == null || manager.HasPendingHaulSellRequest(item))
                return false;

            if (!TryGetSellMarket(out portDude, out var market))
                return false;

            if (!CanSellCargoAtMarket(item, market))
                return false;

            var saveable = item.GetComponent<SaveablePrefab>();
            if (!saveable)
                return false;

            goodIndex = PrefabsDirectory.ItemToGoodIndex(saveable.prefabIndex);
            return goodIndex > 0;
        }

        internal static bool TryFindNearestPortDude(out PortDude nearest)
        {
            nearest = null;
            if (!CrewBoatContextResolver.TryResolveBoatTransforms(out var topBoat, out var worldBoat) || Port.ports == null)
                return false;

            Vector3 boatPosition = ShoreRoute.HeldAt(topBoat ? topBoat.position : worldBoat.position);
            float bestDistance = float.MaxValue;
            foreach (var port in Port.ports)
            {
                if (!GamePorts.IsReal(port))
                    continue;

                var dude = port.GetDude();
                if (!dude)
                    continue;

                float distance = Vector3.Distance(boatPosition, dude.transform.position);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    nearest = dude;
                }
            }

            return nearest != null && bestDistance <= PortDudeRange;
        }

        // The supercargo can bring the port's trade book or mission list aboard while the boat is held in place near a trader.
        internal static bool TryGetRemoteTradeDude(bool boatHeld, out PortDude portDude)
        {
            portDude = null;
            if (!boatHeld || !CrewRoleAvailability.HasAwakeCrew(ShipRole.Supercargo))
                return false;

            return TryFindNearestPortDude(out portDude);
        }

        internal static bool SellCargoAtPort(ShipItem item, IslandMarket market, int goodIndex, Crewman seller)
        {
            if (!item || goodIndex <= 0 || !CanSellCargoAtMarket(item, market))
            {
                // Whoever carried it to the trader says why; else the banner.
                CrewAnnounce.Say(seller, "bark.cargo.not_full", new Core.LineContext().Set("cargo", item ? Core.BarkKeys.SpokenName(item.name) ?? "it" : "it"),
                    "Failed to sell - crate/barrel not full");
                return false;
            }

            _sale = new Api.CargoSale(item, market, goodIndex, GameState.currentCurrency, seller?.Id);
            if (!Api.CrewTrade.MaySell(_sale, out string why))
            {
                _sale = null;
                TellRefused(item, why);
                return false;
            }
            _told = Api.CrewTrade.Selling(_sale);
            try
            {
                _received = 0;
                if (!TrySellCargoAtPort(item, market, goodIndex))
                    return false;
                // The crew's share of the profit, whoever carried it. Only now: Economy Overhaul repays a loan from what
                // the sale above left in the purse. The item is going, but can be read until the end of the frame.
                VirtualCrewManager.Instance?.RecordCargoSale(item, _received, _sale.Currency);
                return true;
            }
            finally
            {
                SettleSale(false, 0); // unless the sale already did
                _sale = null;
            }
        }

        // The sale in hand, and the mods' rules waiting to hear how it ends.
        private static Api.CargoSale _sale;
        private static List<Api.CargoSaleRule> _told;
        private static int _received;

        /// <summary>What the last piece sold brought in.</summary>
        internal static int LastReceived => _received;

        private static void SettleSale(bool sold, int received)
        {
            var told = _told;
            _told = null;
            if (told != null)
                Api.CrewTrade.Sold(told, _sale, sold, received);
        }

        /// <summary>What the crew would be paid for this cargo here, mods' rules included; null if it has no price.</summary>
        internal static int? PriceFor(ShipItem item, IslandMarket market)
        {
            var saveable = item ? item.GetComponent<SaveablePrefab>() : null;
            if (!saveable || !market || !CurrencyMarket.instance || market.knownPrices == null)
                return null;
            int goodIndex = PrefabsDirectory.ItemToGoodIndex(saveable.prefabIndex);
            int port = market.GetPortIndex(), currency = GameState.currentCurrency;
            if (goodIndex <= 0 || port < 0 || port >= market.knownPrices.Length || market.knownPrices[port]?.sellPrices == null
                || goodIndex >= market.knownPrices[port].sellPrices.Length)
                return null;
            return Api.CrewTrade.Price(new Api.CargoSale(item, market, goodIndex, currency, null), GetSellPrice(market, goodIndex, currency));
        }

        /// <summary>
        /// The sale itself. Economy Overhaul patches this and <see cref="GetSellPrice"/>, found by name and parameter types,
        /// to repay a financed crate's loan and to price its damage: keep both signatures (EconomyOverhaulLinkTests).
        /// </summary>
        private static bool TrySellCargoAtPort(ShipItem item, IslandMarket market, int goodIndex)
        {
            Port port = market.GetPort();
            if (port == null)
                return false;

            int currency = GameState.currentCurrency;
            if (PlayerGold.currency == null || currency < 0 || currency >= PlayerGold.currency.Length)
                return false;

            market.UpdateSelfPriceReportForPlayer();
            int sellPrice = GetSellPrice(market, goodIndex, currency);
            if (_sale != null)
                sellPrice = Api.CrewTrade.Price(_sale, sellPrice);
            market.SellGood(goodIndex);
            // Only this crate leaves the warehouse's count; Unity sends no trigger exit when it is destroyed.
            WarehouseLedger.ForgetSold(market, item);

            PlayerGold.currency[currency] += sellPrice;
            _received = sellPrice;
            LogTransaction(item, goodIndex, sellPrice, currency, market.GetPortName());
            RemoveSellStamp(item);
            SetKeepState(item, false);
            SettleSale(true, sellPrice);
            item.DestroyItem();
            UISoundPlayer.instance?.PlayGoldSound();
            // Shown beside what comes off it: the crew's share, a dockhand's fee, a loan repaid.
            if (MoneyNotification.instance)
                MoneyNotification.instance.PlayNotif(sellPrice, currency);
            return true;
        }

        internal static void AttachSellStamp(ShipItem item)
        {
            RemoveKeepStamp(item);
            AttachMarker(item, SellStampName, "SELL", new Color(0.75f, 0.05f, 0.03f, 1f));
        }

        internal static void RemoveSellStamp(ShipItem item)
        {
            RemoveMarker(item, SellStampName);
        }

        internal static void RemoveKeepStamp(ShipItem item)
        {
            RemoveMarker(item, KeepStampName);
        }

        private static void AttachKeepStamp(ShipItem item)
        {
            RemoveSellStamp(item);
            if (!ShowKeepStamps)
            {
                RemoveKeepStamp(item);
                return;
            }
            AttachMarker(item, KeepStampName, "KEEP", new Color(0.1f, 0.45f, 0.9f, 1f));
        }

        internal static void AttachMarker(ShipItem item, string markerName, string textValue, Color color)
        {
            if (!item)
                return;

            RemoveMarker(item, markerName);

            var marker = new GameObject(markerName);
            marker.transform.SetParent(item.transform, false);
            marker.transform.localPosition = GetStampLocalPosition(item);
            marker.transform.localRotation = Quaternion.Euler(75f, 0f, 0f);
            marker.transform.localScale = Vector3.one * 0.16f;

            var text = marker.AddComponent<TextMesh>();
            text.text = textValue;
            text.anchor = TextAnchor.MiddleCenter;
            text.alignment = TextAlignment.Center;
            text.characterSize = 0.2f;
            text.fontSize = 72;
            text.color = color;
            // Hide the stamp behind decks and hulls instead of drawing it on top of everything.
            DepthTestedTextMaterial.Apply(text);
        }

        internal static void RemoveMarker(ShipItem item, string markerName)
        {
            if (!item)
                return;

            var marker = item.transform.Find(markerName);
            if (marker)
                Object.Destroy(marker.gameObject);
        }

        internal static bool HasMarker(ShipItem item, string markerName)
        {
            return item && item.transform.Find(markerName) != null;
        }

        private static void SetKeepState(ShipItem item, bool keepMarked)
        {
            var manager = VirtualCrewManager.Instance;
            if (manager == null)
                return;

            manager.SetCargoKeepMark(item, keepMarked);
            if (keepMarked)
                AttachKeepStamp(item);
            else
                RemoveKeepStamp(item);
        }

        private static bool TryGetSellMarket(out PortDude portDude, out IslandMarket market)
        {
            portDude = null;
            market = null;

            var manager = VirtualCrewManager.Instance;
            if (manager == null)
                return false;

            if (!CrewRoleAvailability.HasAwakeCrew(ShipRole.Supercargo))
                return false;

            if (!CrewRoleAvailability.Has(ShipRole.Deckhand))
                return false;

            if (!ShoreRoute.IsBoatHeld())
                return false;

            if (!TryFindNearestPortDude(out portDude))
                return false;

            market = portDude.GetPort()?.GetComponent<IslandMarket>();
            return market != null;
        }

        /// <summary>Every trade good aboard, mission cargo and kept cargo too.</summary>
        internal static List<ShipItem> TradeGoodsAboard() =>
            OwnedItems.Of<ShipItem>().Where(i => i.sold && i.GetComponent<Good>() && IsCargoOnActiveVessel(i)).ToList();

        /// <summary>The trade goods aboard that a port would buy: full, not for a mission, not marked KEEP.</summary>
        internal static List<ShipItem> TradeGoodsForSale() =>
            FindCurrentVesselCargo().Where(i => IsCargoValidForSale(i) && !IsMarkedKeep(i)).ToList();

        /// <summary>
        /// The trade cargo aboard, for the supercargo's report: whole goods a port would buy, kept ones too. Not
        /// mission cargo, opened crates and barrels, or anything nailed down.
        /// </summary>
        internal static Core.CargoTally TallyTradeCargo()
        {
            var records = VirtualCrewManager.Instance?.Payroll.Records;
            var pieces = new List<Core.CargoPiece>();
            foreach (var item in FindCurrentVesselCargo().Where(IsCargoValidForSale))
            {
                var saveable = item.GetComponent<SaveablePrefab>();
                if (PrefabsDirectory.ItemToGoodIndex(saveable.prefabIndex) <= 0)
                    continue;
                var piece = new Core.CargoPiece
                {
                    Name = Core.BarkKeys.SpokenName(item.name) ?? "cargo",
                    Pounds = item.GetComponent<Good>().GetCargoWeight(),
                };
                if (records != null && records.TryGetValue(saveable.instanceId, out var record) && !record.Sold)
                {
                    piece.Price = record.PurchasePrice;
                    piece.Currency = record.PurchaseCurrency;
                }
                pieces.Add(piece);
            }
            return new Core.CargoTally(pieces);
        }

        /// <summary>The contract (mission) cargo aboard the ship in hand, and how long each contract has left.</summary>
        internal static Core.ContractTally TallyContractCargo()
        {
            var pieces = new List<Core.ContractPiece>();
            foreach (var item in OwnedItems.Of<ShipItem>())
            {
                var good = item ? item.GetComponent<Good>() : null;
                if (!good || item.held != null || good.GetMissionIndex() < 0 || !IsCargoOnActiveVessel(item))
                    continue;
                var mission = good.GetAssignedMission();
                if (mission == null)
                    continue;
                pieces.Add(new Core.ContractPiece
                {
                    Mission = mission.missionIndex,
                    Name = Core.BarkKeys.SpokenName(item.name) ?? "cargo",
                    Destination = mission.destinationPort ? mission.destinationPort.GetPortName() : "parts unknown",
                    Pounds = good.GetCargoWeight(),
                    DaysLeft = mission.dueDay - GameState.day,
                });
            }
            return new Core.ContractTally(pieces);
        }

        private static IEnumerable<ShipItem> FindCurrentVesselCargo()
        {
            return OwnedItems.Of<ShipItem>().Where(IsEligibleCargo);
        }

        private static bool IsEligibleCargo(ShipItem item)
        {
            if (!item)
                return false;

            if (!item.sold || item.nailed || item.held != null)
                return false;

            if (!IsCargoOnActiveVessel(item))
                return false;

            var good = item.GetComponent<Good>();
            return good != null && good.GetMissionIndex() == -1;
        }

        private static bool IsCargoOnActiveVessel(ShipItem item)
        {
            if (!item || !CrewBoatContextResolver.TryResolveBoatTransforms(out var topBoat, out var worldBoat))
                return false;

            if (item.currentActualBoat && item.currentActualBoat == worldBoat)
                return true;

            if (item.transform.IsChildOf(worldBoat) || item.transform.IsChildOf(topBoat))
                return true;

            var saveable = item.GetComponent<SaveablePrefab>();
            var vesselSaveable = topBoat ? topBoat.GetComponent<SaveableObject>() : null;
            return saveable && vesselSaveable && saveable.GetParentObject() == vesselSaveable.sceneIndex;
        }

        private static bool IsCargoValidForSale(ShipItem item)
        {
            if (!item)
                return false;

            var saveable = item.GetComponent<SaveablePrefab>();
            if (!saveable || PrefabsDirectory.instance == null || PrefabsDirectory.instance.directory == null)
                return false;

            var crate = item.GetComponent<ShipItemCrate>();
            if (crate)
            {
                float fullAmount = PrefabsDirectory.instance.directory[saveable.prefabIndex]
                    .GetComponent<ShipItemCrate>().amount;
                if (crate.amount < fullAmount)
                    return false;
            }

            var bottle = item.GetComponent<ShipItemBottle>();
            if (bottle)
            {
                float fullHealth = PrefabsDirectory.instance.directory[saveable.prefabIndex]
                    .GetComponent<ShipItemBottle>().health;
                if (bottle.health < fullHealth)
                    return false;
            }

            var salt = item.GetComponent<ShipItemSalt>();
            if (salt)
            {
                float fullAmount = PrefabsDirectory.instance.directory[saveable.prefabIndex]
                    .GetComponent<ShipItemSalt>().amount;
                if (salt.amount < fullAmount)
                    return false;
            }

            return true;
        }

        private static bool CanSellCargoAtMarket(ShipItem item, IslandMarket market)
        {
            if (market == null || market.GetPort() == null || !IsCargoValidForSale(item))
                return false;

            return GetMarketBlockReason(market) == null;
        }

        // Why the nearby market refuses every sale, for problems that apply to all cargo alike. Null when none applies.
        internal static string GetBulkSellBlockReason()
        {
            var manager = VirtualCrewManager.Instance;
            if (manager == null || !CrewRoleAvailability.HasAwakeCrew(ShipRole.Supercargo))
                return null;

            if (!ShoreRoute.IsBoatHeld() || !TryFindNearestPortDude(out var portDude))
                return null;

            if (!CrewRoleAvailability.Has(ShipRole.Deckhand))
                return "Can't sell: needs a Deckhand to carry cargo";

            var market = portDude.GetPort()?.GetComponent<IslandMarket>();
            return market != null ? GetMarketBlockReason(market) : null;
        }

        private static string GetMarketBlockReason(IslandMarket market)
        {
            Port port = market.GetPort();
            if (port != null && PlayerReputation.GetRepLevel(port.region) < 1)
                return "Can't sell: not enough reputation here";

            int currency = GameState.currentCurrency;
            if (!market.allowCurrencyConversion && currency != market.GetPortRegion())
                return "Can't sell: wrong currency (use " + PlayerGold.GetCurrencyName(market.GetPortRegion()) + ")";

            return null;
        }

        private static int GetSellPrice(IslandMarket market, int goodIndex, int currency)
        {
            int rawPrice = market.knownPrices[market.GetPortIndex()].sellPrices[goodIndex];
            bool withConversionFee = market.GetPort().region != (PortRegion)currency;
            return CurrencyMarket.instance.GetSellPriceInCurrency((Currency)currency, rawPrice, withConversionFee);
        }

        /// <summary>A crate the crew bought, in the day's log and on the port's receipt.</summary>
        internal static void LogPurchase(int goodIndex, int price, int currency, string portName)
        {
            LogDay(null, goodIndex, -price, currency);
            AddReceiptTransaction(goodIndex, 1, price, currency, portName);
        }

        private static void LogTransaction(ShipItem item, int goodIndex, int sellPrice, int currency, string portName)
        {
            LogDay(item, goodIndex, sellPrice, currency);
            AddReceiptTransaction(goodIndex, -1, sellPrice, currency, portName);
        }

        private static void LogDay(ShipItem item, int goodIndex, int amount, int currency)
        {
            if (DayLogs.instance != null
                && DayLogs.instance.dayLogs != null
                && currency >= 0
                && currency < DayLogs.instance.dayLogs.Length)
            {
                int prefabIndex = PrefabsDirectory.GoodToItemIndex(goodIndex);
                var prefab = PrefabsDirectory.instance.directory[prefabIndex];
                var logItem = prefab ? prefab.GetComponent<ShipItem>() : item;
                DayLogs.instance.dayLogs[currency].LogTransaction(amount, logItem);
            }
        }

        private static void AddReceiptTransaction(int goodIndex, int amount, int price, int currency, string portName)
        {
            var scribe = EconomyUIReceiptScribe.instance;
            if (scribe == null)
                return;

            if (scribe.currentReceipt == null
                || scribe.currentReceipt.day < GameState.day - 1
                || scribe.currentReceipt.portName != portName)
                scribe.currentReceipt = new TradeReceipt();

            var receipt = scribe.currentReceipt;
            int existing = -1;
            int empty = -1;
            for (int i = 0; i < receipt.goods.Length; i++)
            {
                if (receipt.goods[i] == goodIndex
                    && receipt.tradeCurrencies[i] == currency
                    && receipt.tradeAmounts[i] != 0 && receipt.tradeAmounts[i] < 0 == amount < 0)
                {
                    existing = i;
                    break;
                }

                if (empty == -1 && receipt.goods[i] <= 0)
                    empty = i;
            }

            int slot = existing;
            if (slot == -1)
            {
                if (empty == -1)
                {
                    TradeReceiptsUI.instance?.ReceiveReceipt(receipt);
                    receipt = new TradeReceipt();
                    scribe.currentReceipt = receipt;
                    slot = 0;
                }
                else
                {
                    slot = empty;
                }

                receipt.goods[slot] = goodIndex;
                receipt.tradeAmounts[slot] = amount;
                receipt.tradeTotals[slot] = price;
                receipt.tradeCurrencies[slot] = currency;
                receipt.day = GameState.day;
                receipt.portName = portName;
            }
            else
            {
                receipt.tradeTotals[slot] += price;
                receipt.tradeAmounts[slot] += amount;
                receipt.day = GameState.day;
            }
        }

        private static Vector3 GetStampLocalPosition(ShipItem item)
        {
            var renderer = item.GetComponent<Renderer>();
            if (renderer == null)
                return Vector3.up * 0.35f;

            Vector3 localTop = item.transform.InverseTransformPoint(renderer.bounds.center + Vector3.up * renderer.bounds.extents.y);
            return localTop + Vector3.up * 0.03f;
        }
    }
}
