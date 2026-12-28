using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>What kinds of cargo an item is, for the parts of the cargo area that don't take them all (CargoArea.Zones).</summary>
    internal static class CargoKindOf
    {
        private const string Guid = "DogEggz.EconomyOverhaul";
        private static bool _looked;
        private static Func<int, bool> _waterProof;
        private static Func<bool> _waterOn;

        /// <summary>Economy Overhaul is there and its water damage is on: some goods want keeping dry.</summary>
        internal static bool WaterMatters
        {
            get
            {
                Look();
                if (_waterProof == null)
                    return false;
                try { return _waterOn == null || _waterOn(); }
                catch (Exception e) { GiveUp(e); return false; }
            }
        }

        internal static CargoKinds Of(ShipItem item)
        {
            var good = item ? item.GetComponent<Good>() : null;
            if (!item)
                return CargoKinds.None;
            if (!good)
                return CargoKinds.Loose;

            var kinds = CargoKinds.None;
            var prefab = item.GetComponent<SaveablePrefab>();
            if (DensityOf(item, good, prefab) >= HeavyLine)
                kinds |= CargoKinds.Heavy;

            if (prefab && WaterMatters)
                try
                {
                    if (!_waterProof(PrefabsDirectory.ItemToGoodIndex(prefab.prefabIndex)))
                        kinds |= CargoKinds.WaterSensitive;
                }
                catch (Exception e) { GiveUp(e); }
            return kinds;
        }

        // ---------------------------------------------------------------- heavy

        // By prefab index: a crate weighs in as it is when full, so it is heavy or not whatever is left in it, as the list says.
        private static readonly Dictionary<int, float> Densities = new Dictionary<int, float>();
        private static List<CargoDensity> _goods;
        private static string _lineFor;
        private static float _line;

        /// <summary>The game's types of goods, densest first; empty before the game has them.</summary>
        internal static List<CargoDensity> Goods
        {
            get
            {
                if (_goods == null)
                    ReadGoods();
                return _goods ?? new List<CargoDensity>();
            }
        }

        /// <summary>Weighs the goods again: mods may add some after we first looked.</summary>
        internal static void ReadGoods()
        {
            var directory = PrefabsDirectory.instance ? PrefabsDirectory.instance.directory : null;
            if (directory == null)
                return;
            Densities.Clear();
            var goods = new List<CargoDensity>();
            foreach (var go in directory)
            {
                var item = go ? go.GetComponent<ShipItem>() : null;
                var good = item ? item.GetComponent<Good>() : null;
                var prefab = good ? good.GetComponent<SaveablePrefab>() : null;
                if (!prefab || !TryWeigh(item, good, out float density))
                    continue;
                Densities[prefab.prefabIndex] = density;
                goods.Add(new CargoDensity(item.name, density));
            }
            _goods = HeavyCargo.Sorted(goods);
            _lineFor = null;
        }

        /// <summary>Pounds per cubic metre from which goods are heavy.</summary>
        internal static float HeavyLine
        {
            get
            {
                string startsAt = Plugin.HeavyStartsAt != null ? Plugin.HeavyStartsAt.Value : HeavyCargo.DefaultStartsAt;
                if (_goods == null)
                    ReadGoods();
                if (_goods == null)
                    return HeavyCargo.FallbackDensity;
                if (_lineFor != startsAt)
                {
                    _lineFor = startsAt;
                    _line = HeavyCargo.Line(_goods, startsAt);
                }
                return _line;
            }
        }

        private static float DensityOf(ShipItem item, Good good, SaveablePrefab prefab)
        {
            if (_goods == null)
                ReadGoods();
            if (prefab && Densities.TryGetValue(prefab.prefabIndex, out float density))
                return density;
            return TryWeigh(item, good, out density) ? density : 0f;
        }

        private static bool TryWeigh(ShipItem item, Good good, out float density)
        {
            density = 0f;
            if (!CargoPackingSolver.TryGetPrefabSize(item, out Vector3 size, out _, out bool round))
                return false;
            density = good.GetCargoWeight() / (size.x * size.y * size.z * (round ? Mathf.PI / 4f : 1f));
            return true;
        }

        private static void Look()
        {
            if (_looked)
                return;
            _looked = true;
            if (!Chainloader.PluginInfos.ContainsKey(Guid))
                return;
            const BindingFlags any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                var proof = AccessTools.TypeByName("EconomyOverhaul.CargoCondition")?.GetMethod("WaterProof", any, null, new[] { typeof(int) }, null);
                if (proof != null)
                    _waterProof = (Func<int, bool>)Delegate.CreateDelegate(typeof(Func<int, bool>), proof);
                var on = AccessTools.TypeByName("EconomyOverhaul.Settings")?.GetProperty("WaterEnabled", any)?.GetGetMethod(true);
                if (on != null)
                    _waterOn = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), on);
            }
            catch (Exception e)
            {
                GiveUp(e);
                return;
            }
            if (_waterProof == null)
                CrewDebugLog.Warn("CargoLoad", "Economy Overhaul's list of waterproof goods has changed; no part of the cargo area can be kept from water-sensitive cargo.");
        }

        private static void GiveUp(Exception e)
        {
            _waterProof = null;
            CrewDebugLog.Warn("CargoLoad", "Couldn't ask Economy Overhaul which goods are waterproof: " + e.Message);
        }
    }
}
