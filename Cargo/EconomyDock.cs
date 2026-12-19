using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Economy Overhaul (optional mod) sets out what its trade book sells in tidy blocks on the port's warehouse ground.
    /// Goods the Supercargo buys are set out the same way, by its CargoPlacement class (by reflection). What it finds no
    /// room for goes where <see cref="DockSpot"/> says, as without the mod.
    /// </summary>
    internal static class EconomyDock
    {
        private const string Guid = "DogEggz.EconomyOverhaul";

        /// <summary>The most crates of a kind its trade book sets out at once.</summary>
        internal const int BlockSize = 20;

        private delegate bool PlaceGoods(IslandMarket market, List<Good> goods, out int found);

        private static bool _looked;
        private static PlaceGoods _place;

        internal static bool Available
        {
            get
            {
                if (!_looked)
                {
                    _looked = true;
                    Look();
                }
                return _place != null;
            }
        }

        private static void Look()
        {
            if (!Chainloader.PluginInfos.ContainsKey(Guid))
                return;
            try
            {
                var method = AccessTools.TypeByName("EconomyOverhaul.CargoPlacement")?.GetMethod("Place",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null,
                    new[] { typeof(IslandMarket), typeof(List<Good>), typeof(int).MakeByRefType() }, null);
                if (method != null)
                    _place = (PlaceGoods)Delegate.CreateDelegate(typeof(PlaceGoods), method);
            }
            catch (Exception e)
            {
                CrewDebugLog.Debug(TradeDesk.Phase, "Economy Overhaul's cargo placement: " + e.Message);
            }
            if (_place != null)
                CrewDebugLog.Info(TradeDesk.Phase, "Economy Overhaul found: bought goods are set out as its trade book does.");
            else
                CrewDebugLog.Warn(TradeDesk.Phase, "Economy Overhaul's cargo placement has changed; bought goods are set down our own way.");
        }

        /// <summary>Where a crate is made, as the mod does it: in the same frame it is set out.</summary>
        internal static Vector3 Start(IslandMarket market) => market.transform.position + Vector3.up;

        /// <summary>Sets out crates of one kind, made this frame at <see cref="Start"/>. Never throws: they are paid for.</summary>
        internal static void SetOut(IslandMarket market, List<ShipItem> crates)
        {
            if (crates.Count == 0)
                return;
            Vector3 start = Start(market);
            List<ShipItem> Left() => crates.Where(c => c && (c.transform.position - start).sqrMagnitude < 1e-6f).ToList();
            try
            {
                // All of them or, on most ground, none: then as many as it said there is room for.
                if (!_place(market, Goods(crates), out int found) && found > 0 && Left().Count == crates.Count)
                    _place(market, Goods(crates.Take(found)), out _);
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(TradeDesk.Phase, "Economy Overhaul couldn't set out the goods: " + e.Message);
            }

            var left = Left();
            CrewDebugLog.Debug(TradeDesk.Phase, "Economy Overhaul set out " + (crates.Count - left.Count) + " of " + crates.Count + ".");
            if (left.Count == 0)
                return;
            // Out of the way, so that they aren't taken for ground or for cargo already there.
            foreach (var crate in left)
                crate.transform.position = start + Vector3.up * 200f;
            foreach (var crate in left)
            {
                Physics.SyncTransforms();
                var prefab = PrefabsDirectory.instance.GetGood(PrefabsDirectory.ItemToGoodIndex(crate.GetComponent<SaveablePrefab>().prefabIndex));
                crate.transform.SetPositionAndRotation(DockSpot.Find(market.transform, prefab), market.transform.rotation);
            }
            Physics.SyncTransforms();
        }

        private static List<Good> Goods(IEnumerable<ShipItem> crates) => crates.Select(c => c.GetComponent<Good>()).ToList();
    }
}
