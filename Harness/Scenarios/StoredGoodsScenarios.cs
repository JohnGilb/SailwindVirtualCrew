using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // Goods kept the ways other mods add (PalletSlots, StoredGoods): these need the mods installed, and say so if not.

    [Scenario("cargo.pallets", "goldrock_dhow_moored", Tags = "cargo,mods", Dirties = true)]
    public sealed class PalletLoadScenario : Scenario
    {
        private const int Pallet = 645;

        public override string Description => "With Economy Overhaul: three standard crates loaded with a pallet nailed down in the hold. Two snap into its slots, the third is packed beside it as usual.";
        public override float TimeoutSec => 600f;

        private static object Eo(string method, params object[] args) =>
            AccessTools.Method(AccessTools.TypeByName("EconomyOverhaul.WoodPallets"), method).Invoke(null, args);

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Require(AccessTools.TypeByName("EconomyOverhaul.WoodPallets") != null, "Economy Overhaul is installed");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);
            PortDude dude = TaskKit.NearestPortDude(GameState.currentBoat.position, out _);
            s.Require(dude != null, "a port trader near the boat");
            var directory = PrefabsDirectory.instance.directory;
            int prefab = Array.FindIndex(directory, p => p && p.GetComponent<ShipItem>() && p.GetComponent<ShipItem>().big && p.GetComponent<Good>()
                && (p.GetComponent<Good>().sizeDescription ?? "").Trim().ToLowerInvariant() == "standard crate");
            s.Require(prefab >= 0, "a standard crate among the goods");

            s.Step("a pallet nailed down in the hold");
            yield return SuppliesKit.Spawn(s, Pallet);
            var pallet = SuppliesKit.Spawned;
            TaskKit.Internal("CargoPackingSolver", "Solve", pallet);
            yield return s.WaitUntil(() => (bool)H.Get("SailwindVirtualCrew.CargoPackingSolver.HasPlacement"), 30f, "a place for the pallet");
            TaskKit.Internal("CargoPackingSolver", "PlaceSelected");
            yield return s.Seconds(2f);
            if (Vector3.Dot(pallet.transform.up, GameState.currentBoat.up) < 0f)
            {
                // The solver doesn't mind which way up it goes; its slots do.
                Eo("Place", pallet, new Pose(pallet.transform.position - GameState.currentBoat.up * 0.25f, pallet.transform.rotation * Quaternion.Euler(0f, 0f, 180f)));
                yield return s.Seconds(1f);
            }
            pallet.nailed = true;
            yield return s.Seconds(0.5f);
            s.Require((bool)Eo("Holds", pallet), "the pallet holds crates");

            s.Step("three crates to load");
            var items = new List<ShipItem>();
            for (int i = 0; i < 3; i++)
            {
                Vector3 spot = dude.transform.position + dude.transform.rotation * new Vector3(1f + 1.5f * i, 1.2f, 2.5f);
                yield return s.Cmd("spawnItem", new { item = prefab.ToString(), position = spot });
                var item = TaskKit.FindSpawned(prefab, spot, 1f);
                s.Require(item != null, "crate " + i + " spawned");
                item.GetComponent<Good>().RegisterAsMissionless();
                items.Add(item);
            }
            yield return s.Seconds(2f);
            foreach (var item in items)
                s.Require((bool)TaskKit.Internal("CargoLoadService", "TryToggleLoad", item), "TryToggleLoad queued a crate");
            var loads = s.Mgr.HaulLoadTasks.Where(r => items.Contains(r.Item)).ToList();
            yield return s.WaitUntil(() => loads.All(r => r.Status == CrewTaskStatus.Finished), 420f, "everything loaded", 3f);
            yield return s.Seconds(3f);

            int snapped = items.Count(i => i && (bool)Eo("Snapped", i));
            s.Note("loaded", ((ICollection)Eo("Loaded", pallet, false, 0.02f)).Count);
            s.Check(snapped == 2, "two crates are snapped to the pallet (" + snapped + ")");
            s.Check(items.All(i => i && i.currentActualBoat == GameState.currentBoat), "all three are aboard");
            s.Check(items.Where(i => i && !(bool)Eo("Snapped", i)).All(i => !i.itemRigidbodyC.attached), "the other is not held fast");
            yield return s.Screenshot("pallet", new { target = new { position = pallet.transform.position }, distance = 4, elevation = 50, azimuth = 30 });
        }
    }

    [Scenario("stores.hung_food", "goldrock_dhow_crewed", Tags = "steward,mods", Dirties = true)]
    public sealed class HungFoodScenario : Scenario
    {
        public override string Description => "The only food aboard hangs on a hook. The steward takes it down; called off on the way, they hang it back up; then they fetch it again and the Captain eats it.";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            yield return s.ReadyCrew(ShipRole.Steward, c => { });
            mgr.SetStewardTuckInEnabled(false);
            PlayerNeeds.water = 100f;
            PlayerNeeds.food = 100f;
            mgr.CancelBoardTasks<StewardFoodTask>("scenario setup");
            yield return s.Seconds(1.5f);
            foreach (var other in UnityEngine.Object.FindObjectsOfType<ShipItemFood>().Where(f => f.sold).ToList())
                other.DestroyItem();

            s.Step("food on a hook");
            var hook = UnityEngine.Object.FindObjectsOfType<ShipItemLampHook>().FirstOrDefault(h => h.sold && h.currentActualBoat == GameState.currentBoat);
            s.Require(hook, "a lamp hook aboard");
            foreach (var on in UnityEngine.Object.FindObjectsOfType<HangableItem>().Where(h => h.IsHanging() && (Collider)H.Get(h, "currentHook") == hook.GetComponent<Collider>()).ToList())
                on.DisconnectJoint();
            yield return s.Seconds(0.5f);
            int prefab = Array.FindIndex(PrefabsDirectory.instance.directory, p => p && p.GetComponent<ShipItemFood>() && !p.GetComponent<ShipItem>().big);
            yield return SuppliesKit.Spawn(s, prefab);
            var food = (ShipItemFood)SuppliesKit.Spawned;
            var hang = food.GetComponent<HangableItem>() ? food.GetComponent<HangableItem>() : food.gameObject.AddComponent<HangableItem>();
            yield return s.Seconds(0.5f);
            hang.ConnectJoint(hook.GetComponent<Collider>());
            yield return s.Seconds(0.5f);
            s.Require(hang.IsHanging(), food.name + " hangs");

            s.Step("taken down, then called off");
            PlayerNeeds.food = 5f;
            StewardFoodTask task = null;
            yield return s.WaitUntil(() => (task = mgr.StewardFoodTasks.FirstOrDefault()) != null && !hang.IsHanging(), 60f, "taken off the hook", 1f);
            s.Check(task.Food == food, "it's what they carry");
            PlayerNeeds.food = 100f;
            mgr.CancelBoardTasks<StewardFoodTask>("scenario");
            yield return s.Seconds(1f);
            s.Check(hang && hang.IsHanging(), "hung back up");

            s.Step("eaten");
            PlayerNeeds.food = 5f;
            yield return s.WaitUntil(() => !food, 90f, "the food eaten", 1f);
            s.Check(PlayerNeeds.food > 5f, "the Captain is fed: " + PlayerNeeds.food.ToString("0.#"));
            s.Check(!(bool)H.Get(hook, "occupied"), "the hook is free");
        }
    }
}
