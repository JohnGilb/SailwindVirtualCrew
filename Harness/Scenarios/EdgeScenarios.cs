using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // Cargo hauling and edge cases for the step-0 safety net (Tags = "tasks"). The haul scenarios spawn their own crate
    // so they never sell or move the save's real cargo; they Require what the save must provide (a painted cargo area,
    // reputation at Gold Rock) with a message saying so.

    [Scenario("tasks.haul_load", "goldrock_dhow_moored", Tags = "tasks,cargo")]
    public sealed class HaulLoadScenario : Scenario
    {
        public override string Description => "A trade crate on the Gold Rock dock, marked LOAD the way the look prompt does it (CargoLoadService.TryToggleLoad -> a HaulLoadTask on the board), is planned into the cargo area, fetched by a deckhand and ends up aboard.";
        public override float TimeoutSec => 420f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("deckhands awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);

            s.Step("preconditions");
            s.Require(GameState.currentBoat != null, "player aboard the dhow");
            s.Require((bool)TaskKit.Internal("ShoreRoute", "IsBoatHeld"), "the boat is moored or anchored (the fixture docks it at Gold Rock)");
            object area = TaskKit.Internal("CargoAreaPainter", "GetActiveArea");
            int runs = area != null ? Convert.ToInt32(H.Get(area, "RunCount")) : 0;
            s.Note("cargoAreaRuns", runs);
            // Loading plans a spot inside the vessel's painted cargo area; a save without one can't load at all.
            s.Require(runs > 0, "the dhow has a painted cargo area (CargoAreaPainter.GetActiveArea; the fixture save must carry one)");
            PortDude dude = TaskKit.NearestPortDude(GameState.currentBoat.position, out float dudeDistance);
            s.Require(dude != null, "a port trader near the boat");
            s.Note("traderDistance", dudeDistance);
            int prefab = TaskKit.FindTradeCratePrefab();
            s.Require(prefab >= 0, "a trade-good crate prefab in the PrefabsDirectory");

            s.Step("a crate on the dock");
            // On the dock in front of the trader (where beside_port_trader stands the player), a little to the side.
            Vector3 spot = dude.transform.position + dude.transform.rotation * new Vector3(1f, 1.2f, 2.5f);
            float boatDistance = Vector3.Distance(spot, GameState.currentBoat.position);
            s.Note("crateToBoat", boatDistance);
            s.Require(boatDistance <= 55f, "the dock spot is within the 60 m loading range of the boat (" + boatDistance.ToString("F1") + " m)");
            yield return s.Cmd("spawnItem", new { item = prefab.ToString(), position = spot });
            ShipItem item = TaskKit.FindSpawned(prefab, spot, 3f);
            s.Require(item != null, "spawned crate found");
            Good good = item.GetComponent<Good>();
            if (good) good.RegisterAsMissionless();
            s.Note("crate", item.name);
            yield return s.Seconds(2f); // settle on the dock
            s.Check(!item.currentActualBoat, "the crate is on the dock, not aboard");

            s.Step("mark it LOAD");
            s.Require((bool)TaskKit.Internal("CargoLoadService", "CanOfferLoad", item), "the look prompt would offer LOAD for the crate (CargoLoadService.CanOfferLoad)");
            s.Require((bool)TaskKit.Internal("CargoLoadService", "TryToggleLoad", item), "TryToggleLoad queued the crate");
            var req = mgr.HaulLoadTasks.FirstOrDefault(r => r.Item == item);
            s.Require(req != null, "a HaulLoadTask for the crate");

            yield return TaskKit.WaitQuiet(() => req.HasSpot || H.Get(req, "planFailure") != null || req.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished, 30f);
            string planFailure = H.Get(req, "planFailure") as string;
            s.Note("planFailure", planFailure);
            s.Require(req.HasSpot, "the loader planned a spot for the crate" + (planFailure != null ? " (" + planFailure + ")" : ""));

            s.Step("deckhand loads it");
            yield return s.WaitUntil(() => req.AssignedCrewman != null || req.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished, 60f, "load assigned", timeScale: 3f);
            Crewman hand = req.AssignedCrewman;
            s.Check(hand != null && hand.Role == ShipRole.Deckhand, "load went to a deckhand");
            if (hand != null) s.Note("deckhand", hand.Name);
            yield return s.WaitUntil(() => req.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Working || req.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished, 60f, "deckhand reached the crate", timeScale: 3f);
            yield return TaskKit.ShowCrew(s, hand, "loader");
            yield return s.WaitUntil(() => req.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished, 300f, "load complete", timeScale: 3f);

            s.Note("statusLabel", req.StatusLabel);
            s.Check(item, "the crate still exists");
            s.Check(item && item.currentActualBoat != null && item.currentActualBoat == GameState.currentBoat,
                "the crate is aboard the dhow (currentActualBoat " + (item && item.currentActualBoat ? item.currentActualBoat.name : "none") + ")");
            yield return s.Seconds(1.5f); // the manager prunes finished requests on its 1 s tick
            s.Check(req.Result.HasValue && req.Result.Value.Outcome == SailwindVirtualCrew.Core.CrewTaskOutcome.Completed, "load completed (" + req.Result + ")");
            s.Check(!mgr.Tasks.Tasks.Contains(req), "finished load pruned from the board");
            s.Check(hand == null || !ReferenceEquals(hand.CurrentTask, req), "deckhand released");
            yield return s.Screenshot("loaded", new { target = TaskKit.BoatTarget(), distance = 30, elevation = 45, azimuth = 160 });

            // Leave the save as it was for the next scenario on this launch.
            if (item) item.DestroyItem();
        }
    }

    [Scenario("tasks.dockhands", "goldrock_dhow_moored", Tags = "tasks,cargo,citizens")]
    public sealed class DockhandsScenario : Scenario
    {
        public override string Description => "With Hire dockhands on and more crates to load than deckhands, citizens hauling on the quay put their crates down, load the rest and are paid the porters' price as the supercargo's charisma has it; they sell them again too, then go back among the citizens.";
        public override float TimeoutSec => 900f;

        private static int Hired => (int)H.Get("SailwindVirtualCrew.Dockhands.Count");
        private static List<string> Hands() => (List<string>)TaskKit.Internal("Dockhands", "Describe");
        private static bool IsHand(Crewman c) => c != null && c.Role == ShipRole.Other;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("crew awake, the town out");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);
            yield return TaskKit.ReadyRole(s, ShipRole.Supercargo, 1);
            yield return CitizenKit.WaitOut(s, 10f);
            object area = TaskKit.Internal("CargoAreaPainter", "GetActiveArea");
            s.Require(area != null && Convert.ToInt32(H.Get(area, "RunCount")) > 0, "the dhow has a painted cargo area");
            PortDude dude = TaskKit.NearestPortDude(GameState.currentBoat.position, out _);
            s.Require(dude != null, "a port trader near the boat");
            int prefab = TaskKit.FindTradeCratePrefab();
            s.Require(prefab >= 0, "a trade-good crate prefab in the PrefabsDirectory");

            // The price, worked out apart from the mod: this port's own porters, times the share for the charisma.
            var man = UnityEngine.Object.FindObjectsOfType<CargoTransportDude>().OrderBy(m => Vector3.Distance(m.transform.position, dude.transform.position)).FirstOrDefault();
            s.Require(man != null, "the port's cargo service");
            var porters = CargoCarrier.carriers[man.carrierIndex];
            int currency = (int)porters.currency;
            int charisma = mgr.Crew.Where(c => c.Role == ShipRole.Supercargo).Max(c => c.Charisma);
            s.Note("supercargoCharisma", charisma);
            int purse = PlayerGold.currency[currency];
            PlayerGold.currency[currency] = 100000;

            s.Step("crates on the dock, more than the deckhands can take");
            int deckhands = mgr.Crew.Count(c => c.Role == ShipRole.Deckhand);
            var items = new List<ShipItem>();
            for (int i = 0; i < deckhands + 2; i++)
            {
                Vector3 spot = dude.transform.position + dude.transform.rotation * new Vector3(1f + 1.1f * (i % 4), 1.2f, 2.5f + 1.1f * (i / 4));
                yield return s.Cmd("spawnItem", new { item = prefab.ToString(), position = spot });
                var item = TaskKit.FindSpawned(prefab, spot, 1f);
                s.Require(item != null, "crate " + i + " spawned");
                var good = item.GetComponent<Good>();
                if (good) good.RegisterAsMissionless();
                items.Add(item);
            }
            yield return s.Seconds(2f);

            s.Step("off by default: only the deckhands load");
            s.Check(!mgr.Settings.Supercargo.HireDockhands, "Hire dockhands is off in a save from before it");
            foreach (var item in items)
                s.Require((bool)TaskKit.Internal("CargoLoadService", "TryToggleLoad", item), "TryToggleLoad queued a crate");
            yield return s.Seconds(8f);
            s.Check(Hired == 0, "nobody hired while it's off");

            s.Step("hire dockhands");
            mgr.Settings.Supercargo.HireDockhands = true;
            var loads = mgr.HaulLoadTasks.Where(r => items.Contains(r.Item)).ToList();
            var byHand = new Dictionary<SailwindVirtualCrew.Core.CrewTask, string>();
            yield return s.WaitUntil(() => loads.Any(r => IsHand(r.AssignedCrewman)), 90f, "a load given to a dockhand", 1f);
            s.Note("hands", Hands());
            var first = loads.FirstOrDefault(r => IsHand(r.AssignedCrewman));
            s.Check(mgr.Crew.Where(c => c.Role == ShipRole.Deckhand).All(c => c.IsOccupied), "every deckhand is busy first");
            s.Check(!mgr.Crew.Any(IsHand), "dockhands aren't on the roster");
            if (first != null)
                yield return TaskKit.ShowCrew(s, first.AssignedCrewman, "dockhand");
            int price = SailwindVirtualCrew.Core.DockhandRules.Price(porters.GetTransportPrice(items[0]), charisma);
            s.Note("price", price + " (porters " + porters.GetTransportPrice(items[0]) + ")");

            yield return s.WaitUntil(() =>
            {
                foreach (var r in loads)
                    if (IsHand(r.AssignedCrewman)) byHand[r] = r.AssignedCrewman.Name;
                return loads.All(r => r.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished);
            }, 420f, "everything loaded", 1f);
            int stowed = loads.Count(r => byHand.ContainsKey(r) && r.Result.HasValue && r.Result.Value.Outcome == SailwindVirtualCrew.Core.CrewTaskOutcome.Completed);
            s.Note("loadedByDockhands", stowed);
            s.Check(stowed > 0, "dockhands stowed some of it");
            s.Check(items.All(i => i && i.currentActualBoat == GameState.currentBoat), "every crate is aboard");
            int paid = 100000 - PlayerGold.currency[currency];
            s.Check(paid == stowed * price, "paid for each one they stowed, and nothing else (" + paid + " = " + stowed + " x " + price + ")");

            s.Step("they go home");
            yield return s.WaitUntil(() => Hired == 0, 60f, "the dockhands ashore and let go", 1f);
            var people = CitizenKit.People();
            s.Check(byHand.Values.Distinct().All(n => people.Any(c => (string)H.Get(c, "Name") == n)), "they're still about the town");
            s.Check(people.All(c => CitizenKit.Root(c).parent && CitizenKit.Root(c).parent.name == "VC_Citizens"), "every body is back under the port");

            s.Step("selling");
            foreach (var item in items)
                s.Require((bool)TaskKit.Internal("SupercargoTradeService", "TryToggleSellAtPort", item), "TryToggleSellAtPort queued a crate");
            var sales = mgr.HaulSellTasks.Where(r => items.Contains(r.Item)).ToList();
            bool sold = false;
            yield return s.WaitUntil(() =>
            {
                sold |= sales.Any(r => IsHand(r.AssignedCrewman));
                return sales.All(r => r.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished);
            }, 420f, "everything sold", 1f);
            s.Check(sold, "a dockhand carried some of it");
            s.Check(sales.All(r => r.Result.HasValue && r.Result.Value.Outcome == SailwindVirtualCrew.Core.CrewTaskOutcome.Completed), "every sale completed");
            yield return s.WaitUntil(() => Hired == 0, 60f, "the dockhands let go", 1f);
            yield return s.Screenshot("after", new { target = TaskKit.BoatTarget(), distance = 35, elevation = 35, azimuth = 120 });

            mgr.Settings.Supercargo.HireDockhands = false;
            PlayerGold.currency[currency] = purse;
            foreach (var item in items)
                if (item) item.DestroyItem();
        }
    }

    [Scenario("tasks.haul_load_warehouse", "goldrock_dhow_moored", Tags = "tasks,cargo")]
    public sealed class HaulLoadWarehouseScenario : Scenario
    {
        public override string Description => "A crate in the Gold Rock warehouse area is counted there (IslandMarketWarehouseArea.goodsInArea, IslandMarket.currentPlayerGoods). A deckhand's pickup switches its colliders off, which sends no trigger exit: it must leave the count anyway, come back when a cancel puts it back on the dock, and leave it for good once loaded aboard.";
        public override float TimeoutSec => 600f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("deckhands awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);

            s.Step("preconditions");
            s.Require(GameState.currentBoat != null, "player aboard the dhow");
            s.Require((bool)TaskKit.Internal("ShoreRoute", "IsBoatHeld"), "the boat is moored or anchored");
            PortDude dude = TaskKit.NearestPortDude(GameState.currentBoat.position, out _);
            s.Require(dude != null, "a port trader near the boat");
            int prefab = TaskKit.FindTradeCratePrefab();
            s.Require(prefab >= 0, "a trade-good crate prefab");
            Vector3 spot = dude.transform.position + dude.transform.rotation * new Vector3(1f, 1.2f, 2.5f);
            var area = UnityEngine.Object.FindObjectsOfType<IslandMarketWarehouseArea>()
                .OrderBy(a => Vector3.Distance(a.transform.position, spot)).FirstOrDefault();
            s.Require(area != null, "a warehouse area near the trader");
            var trigger = area.GetComponent<Collider>();
            s.Require(trigger && (trigger.ClosestPoint(spot) - spot).sqrMagnitude < 1e-4f, "the dock spot is inside the warehouse trigger");
            var market = area.GetComponent<IslandMarket>();
            var goods = (List<Good>)H.Get(area, "goodsInArea");
            int goodIndex = PrefabsDirectory.ItemToGoodIndex(prefab);
            int baseline = market.currentPlayerGoods[goodIndex];
            s.Note("baselineCount", baseline);
            // CargoController's "Goods :: Port" list, in the builds that keep it from the same trigger events (the GitHub
            // release; run with that build via the harness plugin override to cover it).
            Good good = null;
            var ccTracker = HarmonyLib.AccessTools.TypeByName("CargoController.IslandMarketWarehouseAreaTracker");
            var ccPort = ccTracker != null ? HarmonyLib.AccessTools.Field(ccTracker, "nonMissionGoodsInArea")?.GetValue(null) as List<Good> : null;
            s.Note("cargoControllerTracker", ccPort != null);
            Action<bool, string> checkCargoController = (expected, when) =>
            {
                if (ccPort != null)
                    s.Check(ccPort.Contains(good) == expected, when + ": CargoController's port list " + (expected ? "shows" : "does not show") + " it");
            };

            s.Step("a crate in the warehouse area");
            yield return s.Cmd("spawnItem", new { item = prefab.ToString(), position = spot });
            ShipItem item = TaskKit.FindSpawned(prefab, spot, 3f);
            s.Require(item != null, "spawned crate found");
            good = item.GetComponent<Good>();
            good.RegisterAsMissionless();
            s.Note("spawnedSold", item.sold);
            if (!item.sold)
            {
                // Only bought goods count in the warehouse; re-enter it as bought.
                item.sold = true;
                H.Call(area, "OnTriggerEnter", item.GetComponent<Collider>());
            }
            yield return s.Seconds(2f);
            s.Require(goods.Contains(good), "the crate is counted in the warehouse");
            s.Check(market.currentPlayerGoods[goodIndex] == baseline + 1, "the trade book counts it (" + market.currentPlayerGoods[goodIndex] + ")");
            checkCargoController(true, "on the dock");

            s.Step("pickup leaves the warehouse");
            s.Require((bool)TaskKit.Internal("CargoLoadService", "TryToggleLoad", item), "TryToggleLoad queued the crate");
            var req = mgr.HaulLoadTasks.FirstOrDefault(r => r.Item == item);
            s.Require(req != null, "a HaulLoadTask for the crate");
            object cargo = H.Get(req, "cargo"); // CarriedCargo is internal to the mod
            Func<bool> carrying = () => (bool)H.Get(cargo, "IsSuspended");
            yield return s.WaitUntil(() => carrying() || req.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished, 120f, "crate picked up", timeScale: 3f);
            s.Require(carrying(), "the deckhand is carrying the crate (" + req.StatusLabel + ")");
            yield return s.Seconds(0.5f);
            s.Check(!goods.Contains(good), "picked up: off the warehouse list");
            s.Check(market.currentPlayerGoods[goodIndex] == baseline, "picked up: trade book count back to " + baseline + " (" + market.currentPlayerGoods[goodIndex] + ")");
            checkCargoController(false, "picked up");

            s.Step("cancel puts it back in the warehouse");
            yield return s.Seconds(1.5f); // a little way into the carry
            s.Require(mgr.TryCancelHaulLoadRequestForItem(item), "cancelled the load the player's way");
            yield return s.WaitUntil(() => req.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished, 180f, "cancel finished", timeScale: 3f);
            s.Note("cancelResult", req.Result?.ToString());
            s.Check(item && !item.currentActualBoat, "the crate is back on the dock");
            s.Check(item && (trigger.ClosestPoint(item.transform.position) - item.transform.position).sqrMagnitude < 1e-4f, "the crate is back inside the warehouse trigger");
            s.Check(goods.Contains(good), "returned: on the warehouse list again");
            s.Check(market.currentPlayerGoods[goodIndex] == baseline + 1, "returned: trade book counts it again (" + market.currentPlayerGoods[goodIndex] + ")");
            yield return s.Seconds(3f); // physics events after the colliders came back must not double it or drop it
            s.Check(goods.Count(g => g == good) == 1 && market.currentPlayerGoods[goodIndex] == baseline + 1,
                "still counted once after settling (" + market.currentPlayerGoods[goodIndex] + ")");
            checkCargoController(true, "returned");
            if (ccPort != null) s.Check(ccPort.Count(g => g == good) == 1, "returned: CargoController lists it once");

            s.Step("loaded aboard: gone from the warehouse");
            yield return s.Seconds(1.5f); // the cancelled request is pruned on the 1 s tick
            s.Require((bool)TaskKit.Internal("CargoLoadService", "TryToggleLoad", item), "TryToggleLoad queued the crate again");
            var load = mgr.HaulLoadTasks.FirstOrDefault(r => r.Item == item && r != req);
            s.Require(load != null, "a second HaulLoadTask for the crate");
            yield return s.WaitUntil(() => load.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished, 300f, "load complete", timeScale: 3f);
            s.Note("loadResult", load.Result?.ToString());
            s.Check(item && item.currentActualBoat == GameState.currentBoat, "the crate is aboard");
            yield return s.Seconds(3f);
            s.Check(!goods.Contains(good), "aboard: not on the warehouse list");
            s.Check(market.currentPlayerGoods[goodIndex] == baseline, "aboard: trade book count back to " + baseline + " (" + market.currentPlayerGoods[goodIndex] + ")");
            checkCargoController(false, "aboard");

            if (item) item.DestroyItem();
        }
    }

    [Scenario("tasks.haul_sell", "goldrock_dhow_moored", Tags = "tasks,cargo")]
    public sealed class HaulSellScenario : Scenario
    {
        public override string Description => "A trade crate on deck, marked for sale the way the look prompt does it (SupercargoTradeService.TryToggleSellAtPort -> a HaulSellTask on the board), is carried to the Gold Rock trader by a deckhand and sold for money.";
        public override float TimeoutSec => 420f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("crew awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);
            // Selling needs an awake supercargo aboard (CrewRoleAvailability.HasAwakeCrew).
            yield return TaskKit.ReadyRole(s, ShipRole.Supercargo, 1);

            s.Step("preconditions");
            s.Require(GameState.currentBoat != null, "player aboard the dhow");
            s.Require((bool)TaskKit.Internal("ShoreRoute", "IsBoatHeld"), "the boat is moored or anchored (the fixture docks it at Gold Rock)");
            PortDude dude = TaskKit.NearestPortDude(GameState.currentBoat.position, out float dudeDistance);
            s.Note("traderDistance", dudeDistance);
            s.Require(dude != null && dudeDistance <= 100f, "a port trader within 100 m of the boat");
            int prefab = TaskKit.FindTradeCratePrefab();
            s.Require(prefab >= 0, "a trade-good crate prefab in the PrefabsDirectory");

            s.Step("a crate on deck");
            yield return s.Cmd("look", new { pitch = -35f });
            yield return s.Cmd("spawnItem", new { item = prefab.ToString() });
            Vector3 spot = TaskKit.SpawnPosition(s);
            ShipItem item = TaskKit.FindSpawned(prefab, spot, 3f);
            s.Require(item != null, "spawned crate found");
            Good good = item.GetComponent<Good>();
            if (good) good.RegisterAsMissionless();
            s.Note("crate", item.name);
            yield return TaskKit.WaitQuiet(() => !item || item.currentActualBoat != null, 10f);
            s.Require(item && item.currentActualBoat == GameState.currentBoat, "the crate landed on the dhow's deck");
            yield return s.Seconds(1f);

            s.Step("mark it for sale");
            s.Note("bulkSellBlockReason", TaskKit.Internal("SupercargoTradeService", "GetBulkSellBlockReason") as string);
            s.Require((bool)TaskKit.Internal("SupercargoTradeService", "CanOfferSellAtPort", item),
                "the look prompt would offer selling the crate here (needs reputation at Gold Rock and the right currency; see bulkSellBlockReason)");
            int currency = GameState.currentCurrency;
            int moneyBefore = PlayerGold.currency[currency];
            s.Require((bool)TaskKit.Internal("SupercargoTradeService", "TryToggleSellAtPort", item), "TryToggleSellAtPort queued the crate");
            var req = mgr.HaulSellTasks.FirstOrDefault(r => r.Item == item);
            s.Require(req != null, "a HaulSellTask for the crate");

            s.Step("deckhand hauls and sells it");
            yield return s.WaitUntil(() => req.AssignedCrewman != null || req.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished, 60f, "sale assigned", timeScale: 3f);
            Crewman hand = req.AssignedCrewman;
            s.Check(hand != null && hand.Role == ShipRole.Deckhand, "sale went to a deckhand");
            if (hand != null) s.Note("deckhand", hand.Name);
            yield return s.WaitUntil(() => req.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Working || req.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished, 60f, "deckhand picked up the crate", timeScale: 3f);
            yield return TaskKit.ShowCrew(s, hand, "hauler");
            yield return s.WaitUntil(() => req.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished, 300f, "sale complete (haul, sell, return)", timeScale: 3f);

            int moneyAfter = PlayerGold.currency[currency];
            s.Note("money", moneyBefore + " -> " + moneyAfter + " (" + PlayerGold.GetCurrencyName(currency) + ")");
            s.Check(moneyAfter > moneyBefore, "the sale paid out");
            s.Note("crateAfterSale", item ? "still exists at " + item.transform.position : "destroyed");
            yield return s.Seconds(1.5f); // the manager prunes finished requests on its 1 s tick
            s.Check(req.Result.HasValue && req.Result.Value.Outcome == SailwindVirtualCrew.Core.CrewTaskOutcome.Completed, "sale completed (" + req.Result + ")");
            s.Check(!mgr.Tasks.Tasks.Contains(req), "finished sale pruned from the board");
            s.Check(hand == null || !ReferenceEquals(hand.CurrentTask, req), "deckhand released");
            yield return s.Screenshot("after-sale", new { target = TaskKit.BoatTarget(), distance = 35, elevation = 35, azimuth = 120 });

            if (item) item.DestroyItem();
            PlayerGold.currency[currency] = moneyBefore;

            // A slow cancel: cancelled mid-haul, the deckhand carries the crate back aboard before the task ends.
            s.Step("cancel a second sale mid-haul");
            yield return s.Cmd("spawnItem", new { item = prefab.ToString() });
            ShipItem second = TaskKit.FindSpawned(prefab, TaskKit.SpawnPosition(s), 3f);
            s.Require(second != null, "second crate spawned");
            Good good2 = second.GetComponent<Good>();
            if (good2) good2.RegisterAsMissionless();
            yield return TaskKit.WaitQuiet(() => !second || second.currentActualBoat != null, 10f);
            yield return s.Seconds(1f);
            s.Require((bool)TaskKit.Internal("SupercargoTradeService", "TryToggleSellAtPort", second), "second crate queued");
            var haul = mgr.HaulSellTasks.FirstOrDefault(r => r.Item == second);
            s.Require(haul != null, "a HaulSellTask for the second crate");
            yield return s.WaitUntil(() => haul.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Working || haul.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished, 120f, "second crate picked up", timeScale: 3f);
            s.Require(haul.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Working, "hauling when cancelled (" + haul.Result + ")");
            yield return s.Seconds(1.5f); // off the deck
            TaskKit.Internal("CrewCommands", "CancelTask", SailwindVirtualCrew.Core.CommandSource.Harness, haul);
            s.Check(haul.Cancelling && haul.Status != SailwindVirtualCrew.Core.CrewTaskStatus.Finished, "the cancel waits for the crate to come back (slow cancel)");
            s.Note("statusWhileCancelling", haul.StatusText);
            yield return s.WaitUntil(() => haul.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished, 120f, "cancelled sale finished", timeScale: 3f);
            s.Check(haul.Result.HasValue && haul.Result.Value.Outcome == SailwindVirtualCrew.Core.CrewTaskOutcome.Cancelled, "cancelled (" + haul.Result + ")");
            yield return s.Seconds(1f);
            s.Check(second && second.currentActualBoat == GameState.currentBoat, "the crate is back aboard");
            s.Check(PlayerGold.currency[currency] == moneyBefore, "nothing was sold");
            s.Check(!(bool)TaskKit.Internal("SupercargoTradeService", "IsMarkedForHaulSell", second), "the sale mark is off");
            if (second) second.DestroyItem();
        }
    }

    [Scenario("edge.fire_mid_task", "goldrock_dhow_moored", Tags = "tasks,crew", Dirties = true)]
    public sealed class FireMidTask : Scenario
    {
        public override string Description => "Deckhands busy with sail work, trim, bailing and unmooring are fired mid-task: every one of those tasks is abandoned (\"crewman fired\"), leaves the board and stops driving its winch, and no errors follow (architecture step 5).";
        public override float TimeoutSec => 300f;
        // Mod errors before the firing and after it are both checked below.
        public override bool FailOnModErrors => false;

        private sealed class Probe
        {
            public string Family;
            public Func<bool> InList;
            public Func<Crewman> Assigned;
            public Func<string> Status;
            public Action Cancel;
            public GPButtonRopeWinch Winch;
            public Crewman Fired;
        }

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            long startSeq = HarnessPlugin.Logs.NextSeq;
            s.Step("deckhands awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 5);

            var probes = new List<Probe>();
            var sails = mgr.AllSails.OfType<SimpleSail>()
                .Where(x => x.getRealSail() != null && x.getHalyardWinch() != null && x.getSheetWinch() != null && x.getSheetWinch().rope != null)
                .ToList();
            s.Note("simpleSails", sails.Count);

            BoatDamage bd = TaskKit.CurrentBoatDamage();
            float origLevel = bd ? bd.waterLevel : 0f;
            float origDrain = bd ? bd.waterDrainRate : 0f;
            try
            {
                s.Step("queue one long task per family");
                if (sails.Count > 0)
                {
                    // Sail work: move the halyard all the way, whichever way it isn't.
                    SimpleSail sail = sails[0];
                    GPButtonRopeWinch halyard = sail.getHalyardWinch();
                    float target = halyard.rope.currentLength > 0.5f ? 0f : 1f;
                    var work = new SailWorkTask(sail, "Halyard " + (target > 0.5f ? "raise" : "reef"), new WinchTarget(halyard, target));
                    mgr.AddWorkRequest(work);
                    if (mgr.SailWorkTasks.Contains(work))
                        probes.Add(new Probe
                        {
                            Family = "sail work", Winch = halyard,
                            InList = () => mgr.SailWorkTasks.Contains(work), Assigned = () => work.AssignedCrewman,
                            Status = () => work.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished ? "Complete" : work.Status.ToString(), Cancel = () => { if (mgr.SailWorkTasks.Contains(work)) mgr.CancelWorkRequest(work); },
                        });
                    else s.Note("sailWorkSkipped", "AddWorkRequest did not queue the halyard order");

                    // Trim: another sail's sheet when there is one, so the two orders don't share a winch.
                    SimpleSail trimSail = sails.Count > 1 ? sails[1] : sails[0];
                    var trim = new TrimTask(trimSail);
                    mgr.AddTrimRequest(trim);
                    if (mgr.TrimTasks.Contains(trim))
                        probes.Add(new Probe
                        {
                            Family = "trim", Winch = trimSail.getSheetWinch(),
                            InList = () => mgr.TrimTasks.Contains(trim), Assigned = () => trim.AssignedCrewman,
                            Status = () => trim.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished ? "Complete" : trim.Status.ToString(), Cancel = () => { if (mgr.TrimTasks.Contains(trim)) mgr.CancelTrimRequest(trim); },
                        });
                    else s.Note("trimSkipped", "AddTrimRequest did not queue (sheet already claimed)");
                }
                else s.Note("sailFamiliesSkipped", "no SimpleSail on the vessel");

                if (bd != null && bd.waterUnitsCapacity > 0f)
                {
                    // Bail: water held in the bilge (natural drain off), under the quartermaster's two-deckhand threshold.
                    bd.waterDrainRate = 0f;
                    bd.waterLevel = Mathf.Max(0.08f, Mathf.Min(0.3f, mgr.MaintenanceBailTwoDeckhandsThresholdPercent / 100f - 0.02f));
                    // On the task board since step 4: firing abandons it (TaskBoard.ReleaseMember).
                    var bail = mgr.Tasks.Submit(new SailwindVirtualCrew.BailTask(bd, 3f));
                    probes.Add(new Probe
                    {
                        Family = "bail",
                        InList = () => bail.Status != SailwindVirtualCrew.Core.CrewTaskStatus.Finished, Assigned = () => bail.AssignedCrewman,
                        Status = () => bail.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished ? "Complete" : bail.Status.ToString(),
                        Cancel = () => mgr.Tasks.Cancel(bail, "scenario cleanup"),
                    });
                }
                else s.Note("bailSkipped", "no BoatDamage with a bilge capacity");

                MooringSide? mooredSide = mgr.CanAddUnmooringRequest(MooringSide.Port) ? MooringSide.Port
                    : mgr.CanAddUnmooringRequest(MooringSide.Starboard) ? MooringSide.Starboard : (MooringSide?)null;
                if (mooredSide.HasValue)
                {
                    mgr.AddUnmooringRequests(mooredSide.Value);
                    var unmoor = mgr.MooringTasks.FirstOrDefault(r => r.Side == mooredSide.Value && r.Kind == MooringRequestKind.Unmoor);
                    if (unmoor != null)
                        probes.Add(new Probe
                        {
                            Family = "mooring",
                            InList = () => mgr.MooringTasks.Contains(unmoor), Assigned = () => unmoor.AssignedCrewman,
                            Status = () => unmoor.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished ? "Complete" : unmoor.Status.ToString(),
                            Cancel = () => mgr.Tasks.Cancel(unmoor, "scenario cleanup"),
                        });
                    s.Note("mooringSide", mooredSide.Value.ToString());
                }
                else s.Note("mooringSkipped", "no moored side");

                // Haul load / haul sell are left out here: they need a spawned crate, a painted cargo area and a
                // trader (see tasks.haul_load / tasks.haul_sell); FireCrew skips them the same way (no cancel either).
                s.Note("families", probes.Select(p => p.Family).ToList());
                s.Require(probes.Count > 0, "at least one task family could be queued");

                s.Step("wait for assignment");
                // Normal speed: they must still be mid-task when fired.
                yield return TaskKit.WaitQuiet(() => probes.All(p => p.Assigned() != null), 10f);
                foreach (Probe p in probes.Where(x => x.Assigned() == null))
                    s.Note(p.Family + "Unassigned", "not assigned within 10 s (status " + p.Status() + "); not judged");
                foreach (Probe p in probes.Where(x => x.Assigned() != null && !x.InList()))
                    s.Note(p.Family + "FinishedEarly", "finished before the firing (status " + p.Status() + "); not judged");
                // Only requests still running are judged: a finished one would read as "fixed".
                var assigned = probes.Where(p => p.Assigned() != null && p.InList() && p.Status() != "Complete").ToList();
                s.Require(assigned.Count > 0, "a deckhand was still busy with at least one of the tasks");
                foreach (Probe p in assigned)
                {
                    p.Fired = p.Assigned();
                    s.Note(p.Family, p.Fired.Name + " (" + p.Status() + ")");
                }

                var priorErrors = HarnessPlugin.Logs.Read(startSeq, "SailwindVirtualCrew", LogLevel.Error, 20, out _, out _);
                s.Check(priorErrors.Count == 0, "no mod errors before the firing" + (priorErrors.Count > 0 ? " (" + priorErrors[0].Text.Split('\n')[0] + ")" : ""));

                s.Step("fire them mid-task");
                long fireSeq = HarnessPlugin.Logs.NextSeq;
                foreach (Crewman c in assigned.Select(p => p.Fired).Distinct().ToList())
                {
                    mgr.FireCrew(c);
                    s.Check(!mgr.Crew.Contains(c), c.Name + " is off the roster");
                    s.Check(c.CurrentTask == null, c.Name + "'s CurrentTask cleared by FireCrew");
                }
                yield return s.Seconds(2.5f); // two manager ticks

                s.Step("every task they were on was abandoned");
                foreach (Probe p in assigned)
                {
                    bool inList = p.InList();
                    bool stillAssigned = ReferenceEquals(p.Assigned(), p.Fired);
                    bool winchDriven = p.Winch != null && mgr.crewWinchInstructions.ContainsKey(p.Winch);
                    s.Note(p.Family + "AfterFire", "inList=" + inList + " assignedToFired=" + stillAssigned + " status=" + p.Status()
                                                   + (p.Winch != null ? " winchInstruction=" + winchDriven : ""));
                    s.Check(!inList, p.Family + " task left the board after " + p.Fired.Name + " was fired");
                    s.Check(!stillAssigned || !inList, p.Family + " is no longer assigned to " + p.Fired.Name);
                    if (p.Winch != null)
                        s.Check(!winchDriven, p.Family + ": the winch is no longer driven by the fired crewman's instruction");
                }
                var firedBodies = assigned.Select(p => p.Fired).Distinct().Where(c => s.Body(c) != null).Select(c => c.Name).ToList();
                s.Note("firedBodiesStillPresent", firedBodies);

                s.Step("orphans a little later");
                yield return TaskKit.GameSeconds(s, 15f, 15f);
                foreach (Probe p in assigned)
                    s.Note(p.Family + "Later", "inList=" + p.InList() + " assignedToFired=" + ReferenceEquals(p.Assigned(), p.Fired) + " status=" + p.Status());
                var afterErrors = HarnessPlugin.Logs.Read(fireSeq, "SailwindVirtualCrew", LogLevel.Error, 20, out _, out _);
                s.Note("modErrorsAfterFiring", afterErrors.Select(e => e.Text.Split('\n')[0]).Distinct().ToList());
                s.Check(afterErrors.Count == 0, "no mod errors after the firing");
                yield return s.Screenshot("after-firing", new { target = TaskKit.BoatTarget(), distance = 35, elevation = 35, azimuth = 120 });
            }
            finally
            {
                foreach (Probe p in probes)
                {
                    try { p.Cancel(); }
                    catch (Exception e) { HarnessPlugin.Log.LogWarning("edge.fire_mid_task cleanup (" + p.Family + "): " + e.Message); }
                }
                if (bd)
                {
                    bd.waterLevel = origLevel;
                    bd.waterDrainRate = origDrain;
                }
            }
        }
    }

    [Scenario("edge.switch_boats", "goldrock_dhow_crewed", Tags = "tasks,movement", Dirties = true)]
    public sealed class SwitchBoats : Scenario
    {
        public override string Description => "The player boards another boat in Gold Rock harbour and comes back. A boat that is not the player's leaves the crew on the dhow; once it is marked bought the mod rescans the vessel each time, the sails it knows belong to the boat the player is on, a crewman left off the second boat (Ship Management) is off it and back on the dhow, pay and roster are untouched and no mod errors are logged. Checks the old proxy boat is released on each vessel change.";
        public override float TimeoutSec => 240f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("home boat");
            Transform homeTop = TaskKit.ActiveTopBoat();
            Transform homeWorld = GameState.currentBoat;
            s.Require(homeTop && homeWorld, "player aboard the dhow");
            BoatRefs homeRefs = homeTop.GetComponent<BoatRefs>();
            s.Require(homeRefs && homeRefs.walkCol && homeRefs.boatModel, "the dhow has BoatRefs with walk col and model");
            string homeKey = mgr.CurrentVesselKey;
            int homeSails = mgr.AllSails.Count;
            var roster = mgr.Crew.Select(c => c.Id).ToList();
            int dailyPay = mgr.DailySalaryPay;
            s.Note("homeVessel", homeKey);
            s.Note("homeSails", homeSails);

            // Wake the deckhands so the crew runtime (proxy boat + NavMesh) is built for the dhow first.
            yield return s.Cmd("crew", new { action = "wake", role = "Deckhand", shift = "AdHoc" });
            yield return s.Seconds(3f);
            int proxiesBefore = CountProxyRoots();
            s.Note("proxyRootsBefore", proxiesBefore);

            s.Step("find a second boat");
            var others = UnityEngine.Object.FindObjectsOfType<BoatRefs>()
                .Where(b => b && b.transform != homeTop && !b.transform.IsChildOf(homeTop) && b.walkCol && b.boatModel && b.boatModel.gameObject.activeInHierarchy)
                .OrderBy(b => Vector3.Distance(b.transform.position, homeTop.position))
                .ToList();
            s.Note("otherBoats", others.Take(6).Select(b => b.name + " " + Vector3.Distance(b.transform.position, homeTop.position).ToString("F0") + " m").ToList());
            BoatRefs other = others.FirstOrDefault();
            float otherDistance = other ? Vector3.Distance(other.transform.position, homeTop.position) : float.MaxValue;
            // A long teleport moves the floating origin and loads other scenery; only a boat in the same harbour is used.
            s.Require(other != null && otherDistance <= 400f,
                "a second boat within 400 m of the dhow to board (none in this fixture means boat switching can't be exercised here)");
            s.Require(TryDeckPoint(other, out Vector3 otherDeck), "found a deck point on " + other.name);

            // Whatever the fixture says, first as a boat that isn't the player's (cleared before boarding, since the
            // game notes the last owned boat as the player steps aboard), then bought (as PurchasableBoat.PurchaseBoat does).
            var otherSaveable = other.GetComponent<SaveableObject>();
            s.Require(otherSaveable != null, other.name + " has a SaveableObject");
            bool otherWasOwned = otherSaveable.extraSetting;
            s.Note("otherOwned", otherWasOwned);
            otherSaveable.extraSetting = false;

            s.Step("board " + other.name);
            yield return s.Cmd("teleport", new { position = otherDeck });
            s.Note("teleportOut", s.Last);
            yield return s.WaitUntil(() => GameState.currentBoat && GameState.currentBoat != homeWorld, 20f, "embarked on the second boat");
            s.Note("nowOn", GameState.currentBoat.name);
            s.Check(GameState.currentBoat == other.boatModel || GameState.currentBoat.IsChildOf(other.transform), "the player is on " + other.name);

            // Only the player's own boats are vessels the crew move to (Ship Management). A boat for sale is not.
            yield return s.Seconds(4f);
            s.Equal(homeKey, mgr.CurrentVesselKey, "boarding a boat that isn't the player's leaves the crew on the dhow");
            // The game does not save its last owned boat: after a load it is empty until the player boards one of theirs.
            GameState.lastOwnedBoat = null;
            yield return s.Seconds(4f);
            s.Equal(homeKey, mgr.CurrentVesselKey, "the crew stay on the dhow when the game has forgotten the last owned boat");
            otherSaveable.extraSetting = true;
            yield return s.WaitUntil(() => mgr.CurrentVesselKey != homeKey, 20f, "the mod rescanned for the new vessel");
            yield return s.Seconds(3f);
            s.Note("otherVessel", mgr.CurrentVesselKey);
            s.Note("otherSails", mgr.AllSails.Select(x => x.getDefaultIdentifier()).ToList());
            var strayOut = mgr.AllSails.Where(x => x.getRealSail() != null && !x.getRealSail().transform.IsChildOf(other.transform)).Select(x => x.getDefaultIdentifier()).ToList();
            s.Check(strayOut.Count == 0, "every live sail the mod lists belongs to " + other.name + (strayOut.Count > 0 ? " (stray: " + string.Join(", ", strayOut.ToArray()) + ")" : ""));
            s.Check(mgr.Crew.Select(c => c.Id).SequenceEqual(roster), "the whole crew serves on a vessel they have not been left off");
            string otherKey = mgr.CurrentVesselKey;
            s.Check(otherKey != null && otherKey.StartsWith("vessel#"), "vessels are keyed by save index (" + otherKey + ")");

            // Ship Management: leave one crewman off the second boat. They vanish from it at once; the roster and pay do not change.
            Crewman leftOff = mgr.Crew.LastOrDefault();
            s.Require(leftOff != null, "a crewman to leave off");
            mgr.SetCrewActiveOnVessel(leftOff, otherKey, false);
            s.Check(!mgr.Crew.Contains(leftOff), leftOff.Name + " is no longer aboard the second boat");
            s.Check(leftOff.CurrentTask == null, leftOff.Name + " dropped what they were doing");
            s.Check(mgr.Roster.All.Select(c => c.Id).SequenceEqual(roster), "roster unchanged while on the other boat");
            s.Equal(dailyPay, mgr.DailySalaryPay, "pay still covers the whole roster");
            yield return s.Seconds(2f);
            s.Check(s.Body(leftOff) == null, leftOff.Name + " has no body aboard");
            s.Note("proxyRootsOnOther", CountProxyRoots());
            yield return s.Screenshot("other-boat", new { target = H.Path(other.boatModel.gameObject), distance = 30, elevation = 30, azimuth = 200 });

            s.Step("back to the dhow");
            s.Require(TryDeckPoint(homeRefs, out Vector3 homeDeck), "found a deck point on the dhow");
            yield return s.Cmd("teleport", new { position = homeDeck });
            s.Note("teleportBack", s.Last);
            yield return s.WaitUntil(() => GameState.currentBoat == homeWorld, 20f, "embarked on the dhow again");
            yield return s.WaitUntil(() => mgr.CurrentVesselKey == homeKey, 20f, "the mod rescanned the dhow");
            yield return s.Seconds(4f);
            s.Equal(homeSails, mgr.AllSails.Count, "the dhow's sails re-resolved");
            var strayBack = mgr.AllSails.Where(x => x.getRealSail() != null && !x.getRealSail().transform.IsChildOf(homeTop)).Select(x => x.getDefaultIdentifier()).ToList();
            s.Check(strayBack.Count == 0, "every live sail belongs to the dhow" + (strayBack.Count > 0 ? " (stray: " + string.Join(", ", strayBack.ToArray()) + ")" : ""));
            s.Check(mgr.Crew.Select(c => c.Id).SequenceEqual(roster), "the whole crew is aboard the dhow again, " + leftOff.Name + " included");
            s.Equal(dailyPay, mgr.DailySalaryPay, "pay unchanged after the round trip");
            mgr.SetCrewActiveOnVessel(leftOff, otherKey, true);
            if (otherSaveable)
                otherSaveable.extraSetting = otherWasOwned;

            s.Step("crew still work on the dhow");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);
            // Idle crew only keep a body if they had one before; bodies are not rebuilt after a boat change until a
            // crewman is given work, so order some.
            s.Note("deckhandBodiesAfterReturn", mgr.Crew.Count(c => c.Role == ShipRole.Deckhand && s.Body(c) != null));
            var sail = mgr.AllSails.FirstOrDefault(x => x.getRealSail() != null && x.getHalyardWinch() != null);
            s.Require(sail != null, "the dhow has a sail with a halyard");
            var raise = new SailWorkTask(sail, "Halyard raise", new WinchTarget(sail.getHalyardWinch(), 0.3f));
            mgr.AddWorkRequest(raise);
            yield return s.WaitUntil(() => raise.AssignedCrewman != null, 30f, "a deckhand took the halyard order", timeScale: 3f);
            Crewman worker = raise.AssignedCrewman;
            yield return s.WaitUntil(() => s.Body(worker) != null, 30f, "the deckhand's body on the dhow", timeScale: 3f);
            Crewman shown = worker;
            s.Check(s.Body(shown).transform.IsChildOf(homeTop) || Vector3.Distance(s.Body(shown).transform.position, homeWorld.position) < 30f,
                shown.Name + "'s body is on the dhow");

            int proxiesAfter = CountProxyRoots();
            s.Note("proxyRootsAfter", proxiesAfter);
            // A boat change releases the old proxy and its NavMesh (CrewNavigationCoordinator.ReleaseProxy); before
            // the fix each change left one behind (1 root before the round trip, 3 after).
            s.Check(proxiesAfter <= Math.Max(1, proxiesBefore),
                "no proxy boats left behind: " + proxiesBefore + " VC_Proxy_Boat_ root(s) before the round trip, " + proxiesAfter + " after");
        }

        /// <summary>Root GameObjects of the crew runtime's proxy boats (ProxyBoatBuilder names them VC_Proxy_Boat_&lt;sceneIndex&gt;).</summary>
        private static int CountProxyRoots() =>
            H.FindAll("VC_Proxy_Boat_", includeInactive: true)
                .Count(g => g.name.StartsWith("VC_Proxy_Boat_", StringComparison.Ordinal)
                            && (g.transform.parent == null || !g.transform.parent.name.StartsWith("VC_Proxy_Boat_", StringComparison.Ordinal)));

        /// <summary>
        /// A standing point on a boat's deck: cast down onto its walk col (which shares the real boat's local layout,
        /// see Commands.TeleportAboard) and map the hit onto the real boat, 1 m up.
        /// </summary>
        internal static bool TryDeckPoint(BoatRefs refs, out Vector3 world)
        {
            world = Vector3.zero;
            Transform walk = refs.walkCol, model = refs.boatModel;
            var offsets = new[] { Vector3.zero, new Vector3(0f, 0f, 2f), new Vector3(0f, 0f, -2f), new Vector3(0f, 0f, 4f), new Vector3(0f, 0f, -4f) };
            foreach (Vector3 off in offsets)
            {
                Vector3 origin = walk.TransformPoint(off + Vector3.up * 30f);
                RaycastHit hit = Physics.RaycastAll(origin, -walk.up, 60f, ~0, QueryTriggerInteraction.Ignore)
                    .Where(h => h.collider && h.collider.transform.IsChildOf(walk))
                    .OrderBy(h => h.distance)
                    .FirstOrDefault();
                if (!hit.collider) continue;
                Vector3 local = walk.InverseTransformPoint(hit.point);
                world = model.TransformPoint(local + Vector3.up * 1f);
                return true;
            }
            return false;
        }
    }
}
