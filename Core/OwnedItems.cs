using System.Collections.Generic;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the Captain owns, from the list the game keeps for saving. Searching the scene for a kind of item takes over
    /// 2 ms, however few there are, since Unity goes through every script in the world; this takes a fiftieth of that. Goods
    /// in shops are not in the list.
    /// </summary>
    internal static class OwnedItems
    {
        /// <summary>Those with a <typeparamref name="T"/>, switched on as a scene search would have them; a new list.</summary>
        internal static List<T> Of<T>() where T : Component
        {
            var found = new List<T>();
            var known = SaveLoadManager.instance ? SaveLoadManager.instance.GetCurrentPrefabs() : null;
            if (known == null)
                return found;
            for (int i = 0; i < known.Count; i++)
            {
                var item = known[i];
                if (item && item.gameObject.activeInHierarchy && item.TryGetOwn(out T part))
                    found.Add(part);
            }
            return found;
        }

        private const float PortReach = 1500f;
        private const float GoodsSeconds = 5f;
        private static readonly List<ShipItem> Goods = new List<ShipItem>();
        private static float _goodsAt = float.MinValue;

        /// <summary>The same, and what lies for sale while the ship is by a port, for those who may borrow it.</summary>
        internal static List<T> AndForSale<T>() where T : ShipItem
        {
            var found = Of<T>();
            if (!ByAPort())
                return found;
            float age = Time.unscaledTime - _goodsAt;
            if (age < 0f || age >= GoodsSeconds)
            {
                _goodsAt = Time.unscaledTime;
                Goods.Clear();
                foreach (var item in Object.FindObjectsOfType<ShipItem>())
                    if (!item.sold)
                        Goods.Add(item);
            }
            var known = new HashSet<T>(found);
            foreach (var item in Goods)
                if (item && item.gameObject.activeInHierarchy && item is T good && known.Add(good))
                    found.Add(good);
            return found;
        }

        private static bool ByAPort()
        {
            var ship = CrewBoatContextResolver.GetActiveTopBoat() ?? CrewBoatContextResolver.GetActiveWorldBoat();
            if (!ship || Port.ports == null)
                return false;
            foreach (var port in Port.ports)
                if (port && (port.transform.position - ship.position).sqrMagnitude < PortReach * PortReach)
                    return true;
            return false;
        }

        private static bool TryGetOwn<T>(this Component item, out T part) where T : Component => part = item.GetComponent<T>();
    }
}
