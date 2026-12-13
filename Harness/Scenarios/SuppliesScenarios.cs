using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    internal static class SuppliesKit
    {
        /// <summary>The item the last <see cref="Spawn"/> put aboard.</summary>
        public static ShipItem Spawned;

        /// <summary>Spawns a bought item in front of the player and waits for it to be aboard.</summary>
        public static IEnumerator Spawn(ScenarioContext s, int prefab)
        {
            var before = Object.FindObjectsOfType<ShipItem>();
            yield return s.Cmd("spawnItem", new { item = prefab.ToString() });
            yield return s.Seconds(1f);
            Spawned = Object.FindObjectsOfType<ShipItem>().Except(before)
                .FirstOrDefault(i => i.GetComponent<SaveablePrefab>() && i.GetComponent<SaveablePrefab>().prefabIndex == prefab);
            s.Require(Spawned, "item " + prefab + " spawned");
            var item = Spawned;
            yield return s.WaitUntil(() => (bool)H.CallStatic("SailwindVirtualCrew.VirtualCrewManager", "IsItemOnActiveVessel", item),
                15f, "item " + prefab + " aboard");
        }

        /// <summary>Breaks the crate's seal as the Captain would and closes its window again.</summary>
        public static IEnumerator Unseal(ScenarioContext s, ShipItem crate)
        {
            int count = (int)crate.amount;
            ((ShipItemCrate)crate).UnsealCrate();
            var inventory = crate.GetComponent<CrateInventory>();
            yield return s.WaitUntil(() => inventory.containedItems.Count == count, 5f, count + " items in the crate");
            yield return s.Seconds(1f);
            CrateInventoryUI.instance.HideInventory(false);
        }

        public static int IdOf(ShipItem item) => item.GetComponent<SaveablePrefab>().instanceId;
    }

    [Scenario("supplies.crate_owners", "goldrock_dhow_crewed", Tags = "supplies,quick,save", Dirties = true)]
    public sealed class CrateOwnerScenario : Scenario
    {
        private const int HookCrate = 104;

        public override string Description => "Only an unsealed crate can be given an owner; the look text names the owner and the next one; the owner survives the save and goes when the crate is destroyed.";
        public override float TimeoutSec => 90f;

        private static object Call(string method, params object[] args) => TaskKit.Internal("CrateOwners", method, args);

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return SuppliesKit.Spawn(s, HookCrate);
            var crate = SuppliesKit.Spawned;
            int id = SuppliesKit.IdOf(crate);
            var book = s.Mgr.CrateOwners;
            s.Check(!(bool)Call("CanAssign", crate), "a sealed crate can't be assigned");
            s.Check(!(bool)Call("TryAssignNext", crate), "and the key does nothing to it");

            yield return SuppliesKit.Unseal(s, crate);
            s.Check((bool)Call("CanAssign", crate), "an unsealed one can");

            s.Step("look text");
            yield return s.Cmd("look", new { at = crate.transform.position });
            yield return s.Seconds(1f);
            s.Check(HintText().Contains("(Current: Nobody) Assign to Quartermaster"), "before: " + HintText());
            s.Check((bool)Call("TryAssignNext", crate), "assigned");
            s.Check(book.OwnerOf(id) == ShipRole.Quartermaster, "to the quartermaster");
            yield return s.Seconds(0.5f);
            s.Check(HintText().Contains("(Current: Quartermaster) Assign to Nobody"), "after: " + HintText());
            yield return s.Screenshot("crate_owner", new { ui = true });

            s.Step("save");
            string json = (string)TaskKit.Internal("ModSaveIO", "ToJson", TaskKit.Internal("ModSaveIO", "Capture"));
            var saved = (VirtualCrewSaveData)TaskKit.Internal("ModSaveIO", "FromJson", json);
            s.Check(saved.crateOwners != null && saved.crateOwners.ContainsKey(id) && saved.crateOwners[id] == "Quartermaster", "the owner is in the save");

            s.Step("round and gone");
            Call("TryAssignNext", crate);
            s.Check(book.OwnerOf(id) == null, "the next press gives it to nobody");
            Call("TryAssignNext", crate);
            crate.DestroyItem();
            yield return s.Seconds(0.5f);
            s.Check(book.OwnerOf(id) == null, "a destroyed crate's entry is dropped");
        }

        private static string HintText()
        {
            var text = Object.FindObjectsOfType<TextMesh>().FirstOrDefault(t => t.name == "VC hint text");
            return text ? text.text.Replace("\n", " | ") : "(no hints)";
        }
    }

    [Scenario("supplies.crate_slots", "goldrock_dhow_crewed", Tags = "supplies,cargo,quick", Dirties = true)]
    public sealed class CrateSlotsScenario : Scenario
    {
        private const int Candle = 130, CandleBox = 131;

        public override string Description => "Visible slots match the game's crate window for every crate prefab, and for one another mod resizes; scavenging claims no more than those slots, and between equal crates takes the quartermaster's.";
        public override float TimeoutSec => 120f;

        // As Kemy's Furniture sizes its 4 by 4 sea chest, whose mesh the game doesn't know.
        private static CrateInventory _resized;

        private static void Resize(CrateInventoryUI __instance, ref Vector2 __result)
        {
            if (_resized && __instance.currentCrate == _resized)
                __result = new Vector2(4f, 4f);
        }

        public override IEnumerator Run(ScenarioContext s)
        {
            var ui = CrateInventoryUI.instance;
            s.Step("slots per crate");
            int kinds = 0;
            var wrong = new List<string>();
            var was = ui.currentCrate;
            foreach (var prefab in PrefabsDirectory.instance.directory.Where(p => p && p.GetComponent<ShipItemCrate>()))
            {
                // Prefabs get their CrateInventory when spawned, so measure a bare stand-in with the crate's mesh.
                var probe = new GameObject("VC slots probe");
                probe.SetActive(false);
                probe.AddComponent<MeshFilter>().sharedMesh = prefab.GetComponent<MeshFilter>().sharedMesh;
                var inventory = probe.AddComponent<CrateInventory>();
                ui.currentCrate = inventory;
                var size = (Vector2)H.Call(ui, "GetCrateDimensions");
                int visible = (int)TaskKit.Internal("CrateSlots", "Visible", inventory);
                if (visible != (int)(size.x * size.y)) wrong.Add(prefab.name + " " + visible + " not " + size);
                Object.Destroy(probe);
                kinds++;
            }
            ui.currentCrate = was;
            s.Note("crateKinds", kinds);
            s.Check(kinds > 0 && wrong.Count == 0, "visible slots match the game (" + string.Join("; ", wrong.ToArray()) + ")");

            s.Step("a crate another mod resizes");
            var chest = new GameObject("VC resized chest probe");
            chest.SetActive(false);
            chest.AddComponent<MeshFilter>().sharedMesh = new Mesh();
            _resized = chest.AddComponent<CrateInventory>();
            var harmony = new HarmonyLib.Harmony("vc.harness.crate_slots");
            try
            {
                s.Check((int)TaskKit.Internal("CrateSlots", "Visible", _resized) == 30, "a mesh the game doesn't know has 30 slots");
                harmony.Patch(AccessTools.Method(typeof(CrateInventoryUI), "GetCrateDimensions"),
                    postfix: new HarmonyMethod(AccessTools.Method(typeof(CrateSlotsScenario), nameof(Resize))));
                int visible = (int)TaskKit.Internal("CrateSlots", "Visible", _resized);
                s.Check(visible == 16, "resized to 4 by 4 it has 16 (" + visible + ")");
                s.Check(ui.currentCrate == was, "the crate window is left on the crate it was on");
            }
            finally
            {
                harmony.UnpatchSelf();
                _resized = null;
                Object.Destroy(chest.GetComponent<MeshFilter>().sharedMesh);
                Object.Destroy(chest);
            }

            s.Step("claims");
            yield return SuppliesKit.Spawn(s, CandleBox);
            var first = SuppliesKit.Spawned;
            yield return SuppliesKit.Unseal(s, first);
            yield return SuppliesKit.Spawn(s, CandleBox);
            var second = SuppliesKit.Spawned;
            yield return SuppliesKit.Unseal(s, second);
            var candles = new ShipItem[5];
            for (int i = 0; i < candles.Length; i++)
            {
                yield return SuppliesKit.Spawn(s, Candle);
                candles[i] = SuppliesKit.Spawned;
            }
            var a = first.GetComponent<CrateInventory>();
            var b = second.GetComponent<CrateInventory>();
            s.Mgr.CrateOwners.Assign(SuppliesKit.IdOf(second), ShipRole.Quartermaster);
            try
            {
                var got = candles.Select(c => TaskKit.Internal("IslandScavengeService", "ClaimCrate", c) as CrateInventory).ToList();
                s.Note("claims", string.Join(", ", got.Select(c => c == a ? "first" : c == b ? "second" : c ? "other" : "none").ToArray()));
                s.Check(got[0] == b, "between two boxes of six, the quartermaster's");
                s.Check(got.Count(c => c == a) == 2 && got.Count(c => c == b) == 2, "two more in each box of eight, and no further");
            }
            finally
            {
                TaskKit.Internal("IslandScavengeService", "ClearClaims");
            }
        }
    }

    [Scenario("supplies.window", "goldrock_dhow_crewed", Tags = "supplies,quick", Dirties = true)]
    public sealed class QuartermasterWindowScenario : Scenario
    {
        private const int WaterBarrel = 10, RumBarrel = 11, HookCrate = 104, OilBottle = 132, Oakum = 166;

        public override string Description => "The Quartermaster window's supplies follow what is aboard: barrels by kind and fill, oil, oakum, hooks in an opened crate but not in a sealed one, and the quartermaster's crates.";
        public override float TimeoutSec => 120f;

        private static object Take() => H.CallStatic("SailwindVirtualCrew.SuppliesSurvey", "Take");
        private static float Num(object survey, string path) => System.Convert.ToSingle(H.Get(survey, path));

        public override IEnumerator Run(ScenarioContext s)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var before = Take();
            s.Note("surveyMs", timer.Elapsed.TotalMilliseconds);

            yield return SuppliesKit.Spawn(s, WaterBarrel);
            SuppliesKit.Spawned.health = 30f;
            yield return SuppliesKit.Spawn(s, RumBarrel);
            SuppliesKit.Spawned.health = 15f;
            yield return SuppliesKit.Spawn(s, OilBottle);
            yield return SuppliesKit.Spawn(s, Oakum);
            yield return SuppliesKit.Spawn(s, HookCrate);
            var crate = SuppliesKit.Spawned;
            int packed = (int)crate.amount;

            var after = Take();
            s.Check(Num(after, "Water.Count") - Num(before, "Water.Count") == 1f && Mathf.Abs(Num(after, "Water.Held") - Num(before, "Water.Held") - 30f) < 0.1f, "a half-full water barrel more");
            s.Check(Mathf.Abs(Num(after, "WaterDays") - Num(before, "WaterDays") - 3.125f) < 0.01f, "three and an eighth days more water");
            s.Check(Num(after, "Alcohol.Count") - Num(before, "Alcohol.Count") == 1f && Mathf.Abs(Num(after, "Alcohol.Held") - Num(before, "Alcohol.Held") - 15f) < 0.1f, "a quarter-full rum barrel more");
            s.Check(Num(after, "Oil.Count") - Num(before, "Oil.Count") == 1f, "an oil bottle more");
            s.Check(Num(after, "Oakum.Count") - Num(before, "Oakum.Count") == 1f, "an oakum more");
            s.Check(Num(after, "Hooks") == Num(before, "Hooks"), "hooks in a sealed crate aren't counted");

            yield return SuppliesKit.Unseal(s, crate);
            s.Mgr.CrateOwners.Assign(SuppliesKit.IdOf(crate), ShipRole.Quartermaster);
            after = Take();
            s.Check(Num(after, "Hooks") - Num(before, "Hooks") == packed, packed + " hooks once it is opened");
            s.Check(Num(after, "QuartermasterCrates") - Num(before, "QuartermasterCrates") == 1f, "the quartermaster's crate is counted");
            s.Check(Num(after, "Slots") - Num(before, "Slots") == 12f && Num(after, "FreeSlots") - Num(before, "FreeSlots") == 12f - packed, "with its free slots");

            timer.Restart();
            for (int i = 0; i < 10; i++)
                Take();
            s.Note("warmSurveyMs", timer.Elapsed.TotalMilliseconds / 10.0);

            s.Step("window");
            var window = Object.FindObjectOfType<QuartermasterWindow>();
            s.Require(window, "the Quartermaster window exists");
            // The update checker's window opens over everything at the start of a game.
            if (BepInEx.Bootstrap.Chainloader.PluginInfos.Values.FirstOrDefault(i => i.Metadata.Name.Contains("Update")) is BepInEx.PluginInfo checker && checker.Instance)
                checker.Instance.enabled = false;
            H.Set("SailwindVirtualCrew.WindowLayoutUtility._modLayerVisible", true);
            foreach (var other in Object.FindObjectsOfType<SailwindVirtualCrew.UI.KitWindow>())
                H.Set(other, "showWindow", other == window);
            window.SetPosition(20f, 10f, 0f);
            yield return s.Seconds(1f);
            yield return s.Screenshot("quartermaster_window", new { ui = true });
            H.Set(window, "showWindow", false);
            H.Set("SailwindVirtualCrew.WindowLayoutUtility._modLayerVisible", false);
        }
    }

    [Scenario("supplies.water_barrels", "goldrock_dhow_crewed", Tags = "maintenance,supplies,quick", Dirties = true)]
    public sealed class WaterBarrelKindScenario : Scenario
    {
        private const int WaterBarrel = 10, RumBarrel = 11;
        private const float Water = 1f;

        public override string Description => "Free water goes into water barrels only: an empty water barrel and a part-used one are filled, an empty rum barrel and one with some water in it are left alone.";
        public override float TimeoutSec => 90f;

        public override IEnumerator Run(ScenarioContext s)
        {
            // One at a time: barrels spawned on the same spot push each other about, even overboard.
            yield return Refill(s, WaterBarrel, 0f, 60f, "an empty water barrel is filled");
            yield return Refill(s, WaterBarrel, 20f, 60f, "a part-used water barrel is filled");
            yield return Refill(s, RumBarrel, 0f, 0f, "an empty rum barrel stays empty");
            yield return Refill(s, RumBarrel, 20f, 20f, "a rum barrel with water in it gets no more");
        }

        private static IEnumerator Refill(ScenarioContext s, int kind, float before, float after, string what)
        {
            yield return SuppliesKit.Spawn(s, kind);
            var barrel = (ShipItemBottle)SuppliesKit.Spawned;
            barrel.health = before;
            barrel.amount = before > 0f ? Water : 0f;
            s.Mgr.FillAllWaterBarrelsOnActiveVessel();
            s.Check(barrel.health == after && barrel.amount == (after > 0f ? Water : 0f), what + " (" + barrel.health + " units)");
            barrel.DestroyItem();
            yield return s.Seconds(0.5f);
        }
    }
}
