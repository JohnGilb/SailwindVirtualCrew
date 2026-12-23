using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>What the resupply scenarios share: an order for only what is under test, and the quote's parts.</summary>
    internal static class ResupplyKit
    {
        public const int WaterBarrel = 10, RumBarrel = 11, HookCrate = 104, OilBottle = 132, Oakum = 166, CandleBox = 131;
        private static readonly SupplyAmount[] Amounts = { SupplyAmount.Food, SupplyAmount.Firewood, SupplyAmount.Hooks };
        private static readonly SupplyFill[] Fills = { SupplyFill.Water, SupplyFill.Alcohol, SupplyFill.Light, SupplyFill.Oakum };

        /// <summary>Policies: these kept full, no food, firewood or hooks.</summary>
        public static void Only(ScenarioContext s, params SupplyFill[] kept)
        {
            foreach (var fill in Fills) s.Mgr.Settings.Quartermaster.SetKept(fill, kept.Contains(fill));
            foreach (var amount in Amounts) s.Mgr.Settings.Quartermaster.Set(amount, 0);
        }

        public static PortDude Trader(ScenarioContext s)
        {
            var dude = TaskKit.NearestPortDude(GameState.currentBoat.position, out float distance);
            s.Require(dude != null && distance <= 100f, "moored near a trader (" + distance.ToString("0") + " m)");
            return dude;
        }

        public static object Quote(ScenarioContext s, string note)
        {
            object quote = TaskKit.Internal("SuppliesService", "Quote", Trader(s));
            s.Note(note, TaskKit.Internal("SuppliesService", "Describe", quote));
            return quote;
        }

        public static int Total(object quote) => (int)H.Get(quote, "Total");
        public static int Currency(object quote) => (int)H.Get(quote, "Currency");
        public static Dictionary<int, int> Stock(object quote) => (Dictionary<int, int>)H.Get(quote, "Stock");
        public static string Text(object quote) => (string)H.Get(quote, "Text");

        public static string Buy(ScenarioContext s, object quote) =>
            TaskKit.Internal("SuppliesService", "Buy", quote).ToString();

        /// <summary>Fills or empties everything of a kind already aboard, so only what the scenario adds is short.</summary>
        public static void FillWhatIsAboard()
        {
            foreach (var bottle in Object.FindObjectsOfType<ShipItemBottle>())
                if (bottle.sold && bottle.GetCapacity() >= 30f && bottle.amount > 0f)
                    bottle.health = bottle.GetCapacity();
        }
    }

    [Scenario("supplies.part_prices", "goldrock_dhow_moored", Tags = "supplies,resupply", Dirties = true)]
    public sealed class PartPricesScenario : Scenario
    {
        public override string Description => "A half-used rum barrel costs half and takes nothing from the port; an empty one costs a whole barrel, takes one from the supply and raises the price. A purse one coin short buys nothing.";
        public override float TimeoutSec => 120f;

        public override IEnumerator Run(ScenarioContext s)
        {
            ResupplyKit.Only(s, SupplyFill.Alcohol);
            ResupplyKit.FillWhatIsAboard();
            foreach (var empty in Object.FindObjectsOfType<ShipItemBottle>().Where(b => b.sold && b.GetCapacity() >= 30f && b.health <= 0f).ToList())
                empty.DestroyItem();
            yield return s.Seconds(0.5f);
            var market = ResupplyKit.Trader(s).GetPort().GetComponent<IslandMarket>();
            s.Require(market.HasGood(ResupplyKit.RumBarrel), "rum for sale at this port");
            var none = ResupplyKit.Quote(s, "nothing short");
            s.Check(!(bool)H.Get(none, "Wanted"), "full barrels want nothing: " + ResupplyKit.Text(none));

            yield return SuppliesKit.Spawn(s, ResupplyKit.RumBarrel);
            var barrel = (ShipItemBottle)SuppliesKit.Spawned;
            float rate = CurrencyMarket.instance.currentPrices[(int)ResupplyKit.Trader(s).GetPort().region];

            s.Step("half a barrel");
            barrel.health = 30f;
            float supply = market.currentSupply[ResupplyKit.RumBarrel];
            int price = market.GetBuyPrice(ResupplyKit.RumBarrel);
            var quote = ResupplyKit.Quote(s, "half");
            int currency = ResupplyKit.Currency(quote), total = ResupplyKit.Total(quote);
            s.Check(Mathf.Abs(total - price * rate / 2f) <= 1f, "half the price: " + total + " of " + price * rate);
            PlayerGold.currency[currency] = total - 1;
            s.Equal("CannotPay", ResupplyKit.Buy(s, quote), "a purse one coin short");
            s.Check(barrel.health == 30f && PlayerGold.currency[currency] == total - 1, "buys nothing: " + ResupplyKit.Text(quote));
            PlayerGold.currency[currency] = total;
            s.Equal("Bought", ResupplyKit.Buy(s, quote), "exactly enough");
            s.Check(barrel.health == 60f && Mathf.RoundToInt(barrel.amount) == 2 && PlayerGold.currency[currency] == 0, "the barrel is full of rum and the purse is empty");
            s.Check(Mathf.Abs(market.currentSupply[ResupplyKit.RumBarrel] - supply) < 0.5f, "the port's supply is as it was");

            s.Step("an empty barrel");
            barrel.health = 0f;
            barrel.amount = 0f;
            supply = market.currentSupply[ResupplyKit.RumBarrel];
            price = market.GetBuyPrice(ResupplyKit.RumBarrel);
            quote = ResupplyKit.Quote(s, "empty");
            total = ResupplyKit.Total(quote);
            s.Check(Mathf.Abs(total - price * rate) <= 1f, "the whole price: " + total + " of " + price * rate);
            s.Check(ResupplyKit.Stock(quote).Count == 1 && ResupplyKit.Stock(quote)[ResupplyKit.RumBarrel] == 1, "one rum barrel from the supply");
            PlayerGold.currency[currency] = total + 5;
            s.Equal("Bought", ResupplyKit.Buy(s, quote), "bought");
            s.Check(barrel.health == 60f && PlayerGold.currency[currency] == 5, "filled and paid");
            s.Check(Mathf.Abs(market.currentSupply[ResupplyKit.RumBarrel] - (supply - 1f)) < 0.5f, "the port has one fewer");
            s.Check(market.GetBuyPrice(ResupplyKit.RumBarrel) >= price, "and asks no less for the next");
            s.Equal("Changed", ResupplyKit.Buy(s, quote), "the same quote can't be used twice");
            s.Check(PlayerGold.currency[currency] == 5, "nor paid twice");
        }
    }

    [Scenario("supplies.resupply", "goldrock_dhow_moored", Tags = "supplies,resupply", Dirties = true)]
    public sealed class ResupplyScenario : Scenario
    {
        public override string Description => "A whole resupply through the conversation: water, oil, oakum and candles are filled, food that keeps, firewood and hooks go into the quartermaster's crates within the visible slots, and the purse pays the price stated.";
        public override float TimeoutSec => 240f;

        private static string State() => (string)TaskKit.Internal("QuartermasterSupplyDialog", "State");

        public override IEnumerator Run(ScenarioContext s)
        {
            var settings = s.Mgr.Settings.Quartermaster;
            s.Require(s.Mgr.Crew.Any(c => c.Role == ShipRole.Quartermaster), "a quartermaster aboard");
            ResupplyKit.Only(s, SupplyFill.Water, SupplyFill.Light, SupplyFill.Oakum);
            settings.Set(SupplyAmount.Food, 30);
            settings.Set(SupplyAmount.Firewood, 30);
            settings.Set(SupplyAmount.Hooks, 100);

            s.Step("run the stores down");
            yield return SuppliesKit.Spawn(s, ResupplyKit.WaterBarrel);
            var water = SuppliesKit.Spawned;
            yield return SuppliesKit.Spawn(s, ResupplyKit.OilBottle);
            var oil = SuppliesKit.Spawned;
            oil.health *= 0.25f;
            yield return SuppliesKit.Spawn(s, ResupplyKit.Oakum);
            var oakum = (ShipItemOakum)SuppliesKit.Spawned;
            oakum.amount = 50f;
            yield return SuppliesKit.Spawn(s, ResupplyKit.CandleBox);
            var candles = SuppliesKit.Spawned.GetComponent<CrateInventory>();
            yield return SuppliesKit.Unseal(s, SuppliesKit.Spawned);
            for (int i = 0; i < 2; i++)
            {
                var candle = candles.containedItems[0];
                candles.WithdrawItem(candle);
                candle.DestroyItem();
            }

            // Four emptied crates for the quartermaster.
            var crates = new List<CrateInventory>();
            for (int i = 0; i < 4; i++)
            {
                yield return SuppliesKit.Spawn(s, ResupplyKit.HookCrate);
                var crate = SuppliesKit.Spawned;
                yield return SuppliesKit.Unseal(s, crate);
                var inventory = crate.GetComponent<CrateInventory>();
                foreach (var hook in inventory.containedItems.ToList())
                {
                    inventory.WithdrawItem(hook);
                    hook.DestroyItem();
                }
                s.Mgr.CrateOwners.Assign(SuppliesKit.IdOf(crate), ShipRole.Quartermaster);
                crates.Add(inventory);
            }
            yield return s.Seconds(0.5f);

            s.Step("ask");
            var dude = ResupplyKit.Trader(s);
            int currency = (int)dude.GetPort().region;
            PlayerGold.currency[currency] = 100000;
            s.Check((bool)TaskKit.Internal("CrewCommands", "Resupply", CommandSource.Harness, null), "the quartermaster answers");
            s.Note("conversation", State());
            object quote = H.Get("SailwindVirtualCrew.QuartermasterSupplyDialog.CurrentQuote");
            s.Require(quote != null, "a quote: " + State());
            s.Note("quote", TaskKit.Internal("SuppliesService", "Describe", quote));
            int total = ResupplyKit.Total(quote);
            // The free barrels may have filled the water already; the oil, oakum and candles are never free.
            water.health = Mathf.Min(water.health, 60f);
            yield return s.Seconds(1f);
            yield return s.Screenshot("resupply_conversation", new { ui = true });
            s.Check(PlayerGold.currency[currency] == 100000 && oakum.amount == 50f, "asking costs and changes nothing");

            s.Step("approve");
            TaskKit.Internal("QuartermasterSupplyDialog", "HarnessAnswer", 0);
            s.Equal("closed", State(), "the conversation ends");
            s.Equal(100000 - total, PlayerGold.currency[currency], "the price stated is the price paid");
            yield return s.Seconds(1f);
            s.Check(oakum.amount == oakum.maxAmount && ((ShipItemLanternFuel)oil).IsFull() && water.health == 60f, "oakum, oil and water are full");
            s.Equal(6, candles.containedItems.Count(i => i), "the candle box has its six candles");

            var stowed = crates.SelectMany(c => c.containedItems).ToList();
            s.Note("stowed", string.Join(", ", stowed.GroupBy(i => i.name).Select(g => g.Count() + " " + g.Key).ToArray()));
            s.Check(stowed.Count > 0 && crates.All(c => c.containedItems.Count <= 12), "nothing past the visible slots: " + string.Join(", ", crates.Select(c => c.containedItems.Count.ToString()).ToArray()));
            s.Check(stowed.All(i => i && i.sold && i.GetComponent<SaveablePrefab>().currentCrateId > 0), "every piece is ours and in its crate");
            var foods = stowed.OfType<ShipItemFood>().ToList();
            s.Check(foods.Count > 0 && foods.All(f => f.GetComponent<FoodState>().dried >= 1f || f.GetComponent<FoodState>().smoked >= 1f), foods.Count + " foods, all of which keep");

            s.Step("keeps");
            // Two days' spoiling, as the game works it out.
            float before = foods.Max(f => f.GetComponent<FoodState>().spoiled);
            yield return s.Seconds(5f);
            s.Check(foods.Max(f => f.GetComponent<FoodState>().spoiled) == before, "no food spoils at all");

            s.Step("again");
            var again = ResupplyKit.Quote(s, "again");
            s.Check(((IList)H.Get(again, "Fills")).Count == 0, "nothing left to fill: " + ResupplyKit.Text(again));
        }
    }

    [Scenario("supplies.resupply_refused", "goldrock_dhow_moored", Tags = "supplies,resupply", Dirties = true)]
    public sealed class ResupplyRefusedScenario : Scenario
    {
        public override string Description => "With no crate of their own the quartermaster says so and stows nothing; a declined quote buys nothing; the policies conversation changes the policies.";
        public override float TimeoutSec => 120f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var settings = s.Mgr.Settings.Quartermaster;
            ResupplyKit.Only(s, SupplyFill.Oakum);
            settings.Set(SupplyAmount.Hooks, 100);
            yield return SuppliesKit.Spawn(s, ResupplyKit.Oakum);
            var oakum = (ShipItemOakum)SuppliesKit.Spawned;
            oakum.amount = 100f;
            int currency = (int)ResupplyKit.Trader(s).GetPort().region;
            PlayerGold.currency[currency] = 100000;

            TaskKit.Internal("CrewCommands", "Resupply", CommandSource.Harness, null);
            string said = (string)TaskKit.Internal("QuartermasterSupplyDialog", "State");
            s.Check(said.Contains("I need a crate of my own for fishing hooks.") && said.Contains("I approve the expense."), said);
            TaskKit.Internal("QuartermasterSupplyDialog", "HarnessAnswer", 1);
            s.Check(oakum.amount == 100f && PlayerGold.currency[currency] == 100000, "declined: nothing bought");

            PlayerGold.currency[currency] = 0;
            TaskKit.Internal("CrewCommands", "Resupply", CommandSource.Harness, null);
            said = (string)TaskKit.Internal("QuartermasterSupplyDialog", "State");
            s.Check(said.Contains("we've only 0") && said.Contains("[Very well.]"), said);
            TaskKit.Internal("QuartermasterSupplyDialog", "HarnessAnswer", 0);
            s.Check(oakum.amount == 100f, "no money: nothing bought");

            s.Step("policies");
            var quartermaster = s.Mgr.Crew.First(c => c.Role == ShipRole.Quartermaster);
            TaskKit.Internal("QuartermasterPoliciesDialog", "AskFor", quartermaster);
            yield return s.Seconds(0.5f);
            yield return s.Screenshot("policies_conversation", new { ui = true });
            TaskKit.Internal("QuartermasterPoliciesDialog", "HarnessAnswer", 0);
            s.Check(settings.Automatic, "automatic resupply turned on");
            TaskKit.Internal("QuartermasterPoliciesDialog", "HarnessAnswer", 0);
            s.Check(!settings.Automatic, "and off");
            TaskKit.Internal("QuartermasterPoliciesDialog", "HarnessAnswer", 2);
            s.Check(settings.IsKept(SupplyFill.Alcohol), "alcohol turned on");
            TaskKit.Internal("QuartermasterPoliciesDialog", "HarnessAnswer", 5);
            s.Note("food", TaskKit.Internal("QuartermasterPoliciesDialog", "State"));
            TaskKit.Internal("QuartermasterPoliciesDialog", "HarnessAnswer", 5);
            s.Equal(50, settings.Amount(SupplyAmount.Food), "fifty days of food");
            s.Equal("closed", TaskKit.Internal("QuartermasterPoliciesDialog", "HarnessAnswer", 8), "that's all");

            s.Step("everything off");
            ResupplyKit.Only(s);
            s.Check((bool)TaskKit.Internal("CrewCommands", "Resupply", CommandSource.Harness, null), "with everything off they still answer");
            said = (string)TaskKit.Internal("QuartermasterSupplyDialog", "State");
            s.Check(said.Contains("We want for nothing"), said);
            TaskKit.Internal("QuartermasterSupplyDialog", "HarnessAnswer", 0);
        }
    }

    [Scenario("supplies.resupply_button", "goldrock_dhow_moored", Tags = "supplies,resupply", Dirties = true)]
    public sealed class ResupplyButtonScenario : Scenario
    {
        public override string Description => "The Quartermaster window's Resupply button, clicked in free-mouse mode, opens the conversation; the window shows the policies, and greys them and the button without a quartermaster.";
        public override float TimeoutSec => 90f;

        public override IEnumerator Run(ScenarioContext s)
        {
            ResupplyKit.Only(s, SupplyFill.Oakum);
            s.Mgr.Settings.Quartermaster.Set(SupplyAmount.Food, 20);
            yield return SuppliesKit.Spawn(s, ResupplyKit.Oakum);
            ((ShipItemOakum)SuppliesKit.Spawned).amount = 100f;

            var window = Object.FindObjectOfType<QuartermasterWindow>();
            s.Require(window, "the Quartermaster window exists");
            // The update checker's window opens over everything at the start of a game.
            if (BepInEx.Bootstrap.Chainloader.PluginInfos.Values.FirstOrDefault(i => i.Metadata.Name.Contains("Update")) is BepInEx.PluginInfo checker && checker.Instance)
                checker.Instance.enabled = false;
            H.Set("SailwindVirtualCrew.WindowLayoutUtility._modLayerVisible", true);
            foreach (var other in Object.FindObjectsOfType<SailwindVirtualCrew.UI.KitWindow>())
                H.Set(other, "showWindow", other == window);
            window.SetPosition(20f, 10f, 0f);
            TaskKit.Internal("FreeMouseMode", "Enable");
            yield return s.Seconds(2.5f);
            yield return s.Screenshot("window_at_port", new { ui = true });
            s.Check(GameState.inCursorMenu, "the mouse is free");
            s.Check((bool)H.Get(window, "_resupply.Interactable"), "the button is on");

            ((UnityEngine.Events.UnityEvent)H.Get(window, "_resupply.Button.onClick")).Invoke();
            yield return s.Seconds(0.5f);
            string said = (string)TaskKit.Internal("QuartermasterSupplyDialog", "State");
            s.Check(said.Contains("Resupply will run us"), "the conversation opens and stays open: " + said);
            yield return s.Screenshot("conversation_from_button", new { ui = true });
            TaskKit.Internal("QuartermasterSupplyDialog", "HarnessAnswer", 1);
            yield return s.Seconds(0.5f);
            s.Check(FreeMouseOn() && Cursor.lockState != CursorLockMode.Locked, "the mouse stays free after the conversation");

            s.Step("from the inventory");
            // The way players freed the mouse before hold-B: open the inventory and click the windows over it.
            TaskKit.Internal("FreeMouseMode", "Disable");
            yield return s.Seconds(0.3f);
            s.Check(!GameState.inCursorMenu && Cursor.lockState == CursorLockMode.Locked, "B: the cursor goes back to the game");
            VirtualInput.Schedule("Inventory", 1);
            yield return s.Seconds(0.5f);
            s.Check(InventoryOpen() && GameState.inCursorMenu && !FreeMouseOn(), "the inventory is open and has the cursor");
            yield return s.Seconds(1.2f);
            s.Check((bool)H.Get(window, "_resupply.Interactable"), "the button is on over the inventory: " + H.Get(window, "_resupply._value"));
            ((UnityEngine.Events.UnityEvent)H.Get(window, "_resupply.Button.onClick")).Invoke();
            yield return s.Seconds(0.5f);
            said = (string)TaskKit.Internal("QuartermasterSupplyDialog", "State");
            s.Check(said.Contains("Resupply will run us"), "the conversation opens: " + said);
            s.Check(!InventoryOpen(), "the inventory closes");
            s.Check(!((string)H.Get(window, "_resupply._value")).Contains("menu"), "the button doesn't take the conversation for a game menu: " + H.Get(window, "_resupply._value"));
            yield return s.Screenshot("conversation_from_inventory", new { ui = true });
            TaskKit.Internal("QuartermasterSupplyDialog", "HarnessAnswer", 1);
            yield return s.Seconds(0.5f);
            s.Check(FreeMouseOn() && GameState.inCursorMenu && Cursor.lockState != CursorLockMode.Locked, "the mouse stays free");

            s.Step("inventory again");
            VirtualInput.Schedule("Inventory", 1);
            yield return s.Seconds(0.5f);
            s.Check(InventoryOpen() && !FreeMouseOn(), "Tab opens the inventory from free mouse");
            VirtualInput.Schedule("Inventory", 1);
            yield return s.Seconds(0.5f);
            s.Check(!InventoryOpen() && !GameState.inCursorMenu && Cursor.lockState == CursorLockMode.Locked, "Tab again closes it and the cursor goes back to the game");

            s.Step("no quartermaster");
            var kept = s.Mgr.Crew.Where(c => c.Role == ShipRole.Quartermaster).ToList();
            foreach (var c in kept) s.Mgr.Crew.Remove(c);
            yield return s.Seconds(2.5f);
            s.Check(!(bool)H.Get(window, "_resupply.Interactable") && !((System.Array)H.Get(window, "_keep")).Cast<object>().Any(t => (bool)H.Get(t, "Interactable")), "the button and the policies are greyed");
            yield return s.Screenshot("no_quartermaster", new { ui = true });
            foreach (var c in kept) s.Mgr.Crew.Add(c);
            H.Set(window, "showWindow", false);
            H.Set("SailwindVirtualCrew.WindowLayoutUtility._modLayerVisible", false);
        }

        private static bool FreeMouseOn() => (bool)H.Get("SailwindVirtualCrew.FreeMouseMode.IsActive");
        private static bool InventoryOpen() => PlayerNeedsUI.instance.IsActive();
    }

    [Scenario("supplies.auto_resupply", "goldrock_dhow_moored", Tags = "supplies,resupply", Dirties = true)]
    public sealed class AutoResupplyScenario : Scenario
    {
        public override string Description => "With the policy on, the quartermaster buys once on mooring and not again for 48 game hours: not after recasting the lines, nor after the save is restored; then again if still moored. Off, exhausted, or with the lines cast off, they buy nothing, and a short purse is told once.";
        public override float TimeoutSec => 240f;

        private const float Settled = 13f;

        private ShipItemOakum _oakum;

        private bool Full => _oakum.amount == _oakum.maxAmount;

        // The crew don't live through the jump: two days' work in a second would send them all to bed.
        private static void Hours(ScenarioContext s, float hours)
        {
            float time = Sun.sun.globalTime + hours;
            GameState.day += Mathf.FloorToInt(time / 24f);
            Sun.sun.globalTime = time % 24f;
            H.Set(s.Mgr, "_lastGlobalTime", Sun.sun.globalTime);
        }

        // Brought aboard too: a line let go where it lies touches its cleat and makes fast again.
        private static void CastOff(List<PickupableBoatMooringRope> lines)
        {
            foreach (var line in lines)
            {
                line.Unmoor();
                line.ResetRopePos();
            }
        }

        public override IEnumerator Run(ScenarioContext s)
        {
            var settings = s.Mgr.Settings.Quartermaster;
            ResupplyKit.Only(s, SupplyFill.Oakum);
            settings.Automatic = false;
            yield return SuppliesKit.Spawn(s, ResupplyKit.Oakum);
            _oakum = (ShipItemOakum)SuppliesKit.Spawned;
            foreach (var other in Object.FindObjectsOfType<ShipItemOakum>()) other.amount = other.maxAmount;
            _oakum.amount = 100f;
            int currency = (int)ResupplyKit.Trader(s).GetPort().region;
            PlayerGold.currency[currency] = 1000;
            // The free mouse or a menu holds it back; the harness leaves the cursor as the game does.
            s.Check((bool)H.Get("SailwindVirtualCrew.ConversationRules.CanBegin"), "the Captain is free");

            yield return s.Seconds(Settled);
            s.Check(!Full && PlayerGold.currency[currency] == 1000, "policy off: nothing is bought");

            s.Step("on");
            settings.Automatic = true;
            yield return s.WaitUntil(() => Full, Settled, "the oakum filled without asking");
            int cost = 1000 - PlayerGold.currency[currency];
            s.Check(cost > 0, "for " + cost + " lions");
            yield return s.Seconds(1f);
            yield return s.Screenshot("report", new { ui = true });
            s.Note("banners", string.Join(" | ", ((IEnumerable<string>)H.Get("SailwindVirtualCrew.CrewAnnounce.Banners")).ToArray()));

            s.Step("recast a line");
            _oakum.amount = 100f;
            int purse = PlayerGold.currency[currency];
            var ropes = Object.FindObjectsOfType<BoatMooringRopes>().First(b => b.ropes.Any(r => r && r.IsMoored()));
            var moored = ropes.ropes.Where(r => r && r.IsMoored()).ToList();
            var cleats = moored.Select(r => Object.FindObjectsOfType<GPButtonDockMooring>()
                .Where(d => d.spring && d.spring.connectedBody == r.GetBoatRigidbody())
                .OrderBy(d => Vector3.Distance(d.transform.position, r.transform.position)).FirstOrDefault()).ToList();
            s.Require(cleats.All(c => c), "the lines' cleats");
            CastOff(moored);
            s.Check(!ropes.AnyRopeMoored(), "the lines are off");
            yield return s.Seconds(2f);
            for (int i = 0; i < moored.Count; i++) moored[i].MoorTo(cleats[i]);
            yield return s.Seconds(Settled);
            s.Check(!Full && PlayerGold.currency[currency] == purse, "not again on the same visit");

            s.Step("save");
            var saved = TaskKit.Internal("ModSaveIO", "FromJson", TaskKit.Internal("ModSaveIO", "ToJson", TaskKit.Internal("ModSaveIO", "Capture")));
            var next = (Dictionary<string, int>)H.Get(saved, "quartermasterResupplyNextAllowedMinute");
            s.Check(next.Count == 1 && (bool)H.Get(saved, "quartermasterAutomatic"), "the cooldown and the policy are saved");
            s.Mgr.Resupplies.Restore(next);
            Hours(s, 47f);
            yield return s.Seconds(3f);
            s.Check(!Full, "not after 47 hours, nor for a load");

            s.Step("48 hours on");
            Hours(s, 1.1f);
            yield return s.WaitUntil(() => Full, Settled, "again after 48 hours, still moored");

            s.Step("short purse");
            _oakum.amount = 100f;
            PlayerGold.currency[currency] = 1;
            Hours(s, 48.1f);
            yield return s.Seconds(4f);
            s.Check(!Full && PlayerGold.currency[currency] == 1, "buys nothing");
            PlayerGold.currency[currency] = 1000;
            yield return s.Seconds(4f);
            s.Check(!Full, "nor when money comes in during the cooldown");
            s.Note("banners after", string.Join(" | ", ((IEnumerable<string>)H.Get("SailwindVirtualCrew.CrewAnnounce.Banners")).ToArray()));

            s.Step("in person");
            s.Check((bool)TaskKit.Internal("CrewCommands", "Resupply", CommandSource.Harness, null), "they can still be asked");
            TaskKit.Internal("QuartermasterSupplyDialog", "HarnessAnswer", 0);
            s.Check(Full, "and buy on the Captain's word");

            s.Step("exhausted");
            _oakum.amount = 100f;
            Hours(s, 48.1f);
            var quartermasters = s.Mgr.Crew.Where(c => c.Role == ShipRole.Quartermaster).ToList();
            foreach (var c in quartermasters) c.SetStaminaToZero();
            yield return s.Seconds(4f);
            s.Check(!Full, "an exhausted or sleeping quartermaster buys nothing");
            foreach (var c in quartermasters)
            {
                foreach (var task in s.Mgr.SleepTasks.Where(t => t.AssignedCrewman == c).ToList()) s.Mgr.Tasks.Cancel(task, "scenario: rested");
                c.SetStaminaToMax();
            }
            yield return s.WaitUntil(() => Full, 5f, "bought once they are up");

            s.Step("unmoored");
            _oakum.amount = 100f;
            purse = PlayerGold.currency[currency];
            CastOff(moored);
            s.Check(!ropes.AnyRopeMoored(), "the lines are off");
            Hours(s, 48.1f);
            yield return s.Seconds(Settled);
            s.Check(!ropes.AnyRopeMoored(), "and stay off");
            s.Check(!Full && PlayerGold.currency[currency] == purse, "not with the lines off");
            settings.Automatic = false;
        }
    }
}
