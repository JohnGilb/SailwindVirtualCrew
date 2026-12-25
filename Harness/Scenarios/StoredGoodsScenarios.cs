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

    /// <summary>Loads forty oblong crates from the dock in one go, and compares where each was stowed with where it settled.</summary>
    public abstract class LayerLoadScenario : Scenario
    {
        protected const int Crates = 40;

        public override float TimeoutSec => 1000f;

        protected sealed class Stowed
        {
            public ShipItem Item;
            public Vector3 At, Across;
            public Quaternion Turned;
            public bool OnCargo;
            public float Moved, Tilted;
            public float Height => Across.y * 2f;
            public float Bottom => At.y - Across.y;
        }

        protected readonly List<Stowed> Load = new List<Stowed>();
        protected float Shortest;

        private static bool RestsOn(Stowed upper, Stowed lower) =>
            Mathf.Abs(upper.At.x - lower.At.x) < upper.Across.x + lower.Across.x - 0.05f
            && Mathf.Abs(upper.At.z - lower.At.z) < upper.Across.z + lower.Across.z - 0.05f
            && upper.Bottom > lower.Bottom + 0.15f;

        protected IEnumerator LoadBatch(ScenarioContext s, bool stand)
        {
            Load.Clear();
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 4);
            PortDude dude = TaskKit.NearestPortDude(GameState.currentBoat.position, out _);
            s.Require(dude != null, "a port trader near the boat");

            // The smallest clearly oblong crate, so that it can stand in the dhow's hold.
            var sizeOf = AccessTools.Method(AccessTools.TypeByName("SailwindVirtualCrew.CargoPackingSolver"), "TryGetPrefabSize");
            var directory = PrefabsDirectory.instance.directory;
            int prefab = -1;
            Vector3 size = Vector3.zero, middle = Vector3.zero;
            float longest = float.MaxValue;
            for (int i = 0; i < directory.Length; i++)
            {
                var candidate = directory[i] ? directory[i].GetComponent<ShipItem>() : null;
                if (!candidate || !candidate.big || !candidate.GetComponent<Good>())
                    continue;
                var args = new object[] { candidate, null, null, null };
                if (!(bool)sizeOf.Invoke(null, args) || (bool)args[3])
                    continue;
                var v = (Vector3)args[1];
                float max = Mathf.Max(v.x, v.y, v.z), min = Mathf.Min(v.x, v.y, v.z);
                if (min < 0.2f || max < min * 1.3f || max >= longest)
                    continue;
                prefab = i; size = v; longest = max; Shortest = min;
            }
            s.Require(prefab >= 0, "an oblong crate among the goods");
            // The crate's origin isn't its middle.
            var boundsOf = new object[] { directory[prefab].GetComponent<ShipItem>(), null };
            if ((bool)AccessTools.Method(AccessTools.TypeByName("SailwindVirtualCrew.CargoPackingSolver"), "TryGetPrefabBounds").Invoke(null, boundsOf))
                middle = ((Bounds)boundsOf[1]).center;
            s.Note("crate", directory[prefab].name + " " + size.ToString("F2"));

            s.Step("crates on the dock");
            var items = new List<ShipItem>();
            for (int i = 0; i < Crates; i++)
            {
                Vector3 spot = dude.transform.position + dude.transform.rotation * new Vector3(1f + 1.2f * (i % 4), 1.2f + 0.8f * (i / 16), 2.5f + 1.2f * (i / 4 % 4));
                if (i > 0 && i % 16 == 0)
                    yield return s.Seconds(1.5f); // Let one layer on the dock settle before the next is put on it.
                yield return s.Cmd("spawnItem", new { item = prefab.ToString(), position = spot });
                var item = TaskKit.FindSpawned(prefab, spot, 1f);
                s.Require(item != null, "crate " + i + " spawned");
                item.GetComponent<Good>().RegisterAsMissionless();
                items.Add(item);
            }
            yield return s.Seconds(2f);

            s.Step("loaded in one go");
            s.Mgr.Settings.Supercargo.StandFirstLayer = stand;
            foreach (var item in items)
                s.Require((bool)TaskKit.Internal("CargoLoadService", "TryToggleLoad", item), "TryToggleLoad queued a crate");
            var loads = s.Mgr.HaulLoadTasks.Where(r => items.Contains(r.Item)).ToList();
            var boat = GameState.currentBoat;
            int mostFrozen = 0;
            yield return s.WaitUntil(() =>
            {
                // Stowed crates are frozen where they're put until the last one is in, so each is seen just as it was stowed.
                int frozen = Convert.ToInt32(H.Get("SailwindVirtualCrew.FrozenCargo.Count"));
                mostFrozen = Mathf.Max(mostFrozen, frozen);
                foreach (var r in loads)
                {
                    var item = r.Item;
                    if (r.Status != CrewTaskStatus.Finished || !item || item.currentActualBoat != boat || Load.Any(o => o.Item == item))
                        continue;
                    var turned = Quaternion.Inverse(boat.rotation) * item.transform.rotation;
                    Vector3 x = turned * Vector3.right * size.x, y = turned * Vector3.up * size.y, z = turned * Vector3.forward * size.z;
                    Load.Add(new Stowed
                    {
                        Item = item,
                        At = boat.InverseTransformPoint(item.transform.position) + turned * middle,
                        Turned = turned,
                        Across = new Vector3(Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x), Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
                            Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z)) * 0.5f
                    });
                }
                return frozen == 0 && loads.All(r => r.Status == CrewTaskStatus.Finished);
            }, 800f, "everything loaded and released", 3f);
            s.Note("mostFrozen", mostFrozen);
            s.Check(Load.Count == Crates, "every crate is aboard (" + Load.Count + ")");
            s.Check(mostFrozen >= Crates - 1, "they were held until the last was in (" + mostFrozen + ")");

            s.Step("released");
            yield return s.Seconds(6f);
            int n = 0;
            foreach (var o in Load)
            {
                o.OnCargo = Load.Any(other => other != o && RestsOn(o, other));
                var now = Quaternion.Inverse(boat.rotation) * o.Item.transform.rotation;
                o.Moved = Vector3.Distance(boat.InverseTransformPoint(o.Item.transform.position) + now * middle, o.At);
                o.Tilted = Quaternion.Angle(now, o.Turned);
                s.Note("crate" + n++, (o.OnCargo ? "on cargo " : "on the floor ") + o.Height.ToString("F2") + " m tall at " + o.At.ToString("F2")
                    + ", moved " + o.Moved.ToString("F2") + " m, turned " + o.Tilted.ToString("F0") + " deg");
            }
            s.Note("standing", Load.Count(Stands));
            s.Note("onCargo", Load.Count(o => o.OnCargo));
            s.Note("turnedOver10", Load.Count(o => o.Tilted > 10f));
            s.Note("turnedOver45", Load.Count(o => o.Tilted > 45f));
            s.Note("standingTurnedOver10", Load.Count(o => Stands(o) && o.Tilted > 10f));
            s.Mgr.Settings.Supercargo.StandFirstLayer = false;
        }

        protected bool Stands(Stowed o) => !o.OnCargo && o.Height > Shortest + 0.05f;
    }

    [Scenario("cargo.first_layer_on_end", "goldrock_dhow_moored", Tags = "cargo", Dirties = true)]
    public sealed class FirstLayerOnEndScenario : LayerLoadScenario
    {
        public override string Description => "Stand first layer on end: forty oblong crates are loaded in one go. Many stand on the floor, and few topple once they're all released to physics (those in the curve of the bow lean).";

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return LoadBatch(s, true);
            int standing = Load.Count(Stands);
            s.Check(standing >= 15, "many stand on the floor (" + standing + ")");
            int toppled = Load.Count(o => o.Tilted > 45f);
            s.Check(toppled <= 4, "few topple (" + toppled + ")");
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
