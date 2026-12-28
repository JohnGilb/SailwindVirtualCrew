using System;
using System.Collections;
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
    /// Economy Overhaul's wood pallets (optional mod). A pallet nailed down aboard holds crates and packages in fixed
    /// slots: the player's crates snap into them, and stay put. Cargo planned for the hold goes into the free slots of
    /// the pallets in the painted area first; only what they can't take is packed by <see cref="CargoPackingSolver"/>.
    ///
    /// The mod decides what fits where (its WoodPallets class, by reflection); this only picks among its slots. A pallet
    /// takes one size of crate at a time, so one already begun is filled before another is started.
    /// </summary>
    internal static class PalletSlots
    {
        private const string Guid = "DogEggz.EconomyOverhaul";
        private const string Phase = "Pallets";
        // The mod's own tolerance for a crate being in a slot.
        private const float SlotMatch = 0.02f;
        // A crate may touch what's around the pallet this much: slots are snug, and the crates overhang a little.
        private const float OverlapTolerance = 0.05f;
        // Pallets within this much of each other along the ship count as equally far along it.
        private const float BandLength = 0.5f;
        private const BindingFlags Statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>One place on one pallet.</summary>
        internal sealed class Slot
        {
            public ShipItem Pallet;
            // The mod's PalletLoad: the size of crate this is a slot for.
            public object Load;
            public int Index;
        }

        private sealed class Candidate
        {
            public ShipItem Pallet;
            public bool Half;
            public HashSet<int> Taken;
            public int Level;
            public int Band;
            public float Height;
            public float Ceiling;
        }

        private static bool looked, ready;
        private static HashSet<ShipItem> live;
        private static Func<ShipItem, bool> isHalf, holds, snapped, onPallet;
        private static Func<ShipItem, Pose, Pose> world;
        private static Action<ShipItem, Pose> place;
        private static Action<List<ShipItem>, ShipItem> remember;
        private static MethodInfo loadOf, slotPose, loaded, loadSlots;
        private static FieldInfo loadedCrate, loadedLoad, loadedSlot, snappedCrates;
        private static Type palletMark;

        /// <summary>The mod is installed and its pallets are understood.</summary>
        internal static bool Available
        {
            get
            {
                if (!looked)
                {
                    looked = true;
                    Look();
                }
                return ready;
            }
        }

        private static void Look()
        {
            if (!Chainloader.PluginInfos.ContainsKey(Guid))
                return;

            try
            {
                var pallets = AccessTools.TypeByName("EconomyOverhaul.WoodPallets");
                var rules = AccessTools.TypeByName("EconomyOverhaul.Rules");
                var load = rules?.GetNestedType("PalletLoad", BindingFlags.Public | BindingFlags.NonPublic);
                palletMark = AccessTools.TypeByName("EconomyOverhaul.PalletMark");
                if (pallets == null || load == null || palletMark == null)
                {
                    CrewDebugLog.Info(Phase, "Economy Overhaul has no pallets to load onto.");
                    return;
                }

                live = (HashSet<ShipItem>)pallets.GetField("Live", Statics).GetValue(null);
                isHalf = Bind<Func<ShipItem, bool>>(pallets, "IsHalf", typeof(ShipItem));
                holds = Bind<Func<ShipItem, bool>>(pallets, "Holds", typeof(ShipItem));
                snapped = Bind<Func<ShipItem, bool>>(pallets, "Snapped", typeof(ShipItem));
                onPallet = Bind<Func<ShipItem, bool>>(pallets, "OnPallet", typeof(ShipItem));
                world = Bind<Func<ShipItem, Pose, Pose>>(pallets, "World", typeof(ShipItem), typeof(Pose));
                place = Bind<Action<ShipItem, Pose>>(pallets, "Place", typeof(ShipItem), typeof(Pose));
                remember = Bind<Action<List<ShipItem>, ShipItem>>(pallets, "Remember", typeof(List<ShipItem>), typeof(ShipItem));
                loadOf = Find(pallets, "LoadOf", typeof(ShipItem));
                slotPose = Find(pallets, "SlotPose", typeof(ShipItem), load, typeof(int), typeof(bool));
                loaded = Find(pallets, "Loaded", typeof(ShipItem), typeof(bool), typeof(float));
                loadSlots = Find(rules, "LoadSlots", load, typeof(bool));
                snappedCrates = AccessTools.Field(palletMark, "SnappedCrates");
                var entry = loaded.ReturnType.GetGenericArguments()[0];
                loadedCrate = entry.GetField("Item1");
                loadedLoad = entry.GetField("Item2");
                loadedSlot = entry.GetField("Item3");
                ready = live != null && snappedCrates != null && loadedCrate != null && loadedLoad != null && loadedSlot != null;
                if (ready)
                    CrewDebugLog.Info(Phase, "Economy Overhaul pallets found: cargo goes on nailed-down pallets first.");
                else
                    CrewDebugLog.Warn(Phase, "Economy Overhaul's pallets have changed; cargo is loaded around them.");
            }
            catch (Exception ex)
            {
                CrewDebugLog.Warn(Phase, "Economy Overhaul's pallets have changed; cargo is loaded around them: " + ex.Message);
            }
        }

        private static MethodInfo Find(Type type, string name, params Type[] arguments)
        {
            return type.GetMethod(name, Statics, null, arguments, null) ?? throw new MissingMethodException(type.Name, name);
        }

        private static T Bind<T>(Type type, string name, params Type[] arguments) where T : Delegate
        {
            return (T)Delegate.CreateDelegate(typeof(T), Find(type, name, arguments));
        }

        // Something the mod did not expect: leave its pallets alone for the rest of the session rather than fail each time.
        private static void GiveUp(Exception ex)
        {
            ready = false;
            CrewDebugLog.Error(Phase, "Using Economy Overhaul's pallets failed; cargo is loaded around them from now on: " + (ex.InnerException ?? ex));
        }

        /// <summary>The best free slot for the item on a pallet nailed down in the painted area, if there is one.</summary>
        internal static bool TryFind(ShipItem item, out CargoPackingSolver.Placement placement, out Slot slot)
        {
            placement = default(CargoPackingSolver.Placement);
            slot = null;
            if (!item || !Available || live.Count == 0)
                return false;

            try
            {
                var context = CrewBoatContextResolver.Resolve();
                var area = CargoAreaPainter.GetActiveArea();
                object load = loadOf.Invoke(null, new object[] { item });
                if (context == null || area == null || area.RunCount == 0 || Convert.ToInt32(load) == 0)
                    return false;

                Vector3 fillAxis = CargoPackingSolver.ResolveFillAxis(context);
                var kinds = CargoPackingSolver.RestrictedKinds(item, area);
                var candidates = new List<Candidate>();
                foreach (var pallet in live)
                    if (TryConsider(pallet, item, load, context, area, kinds, fillAxis, out var candidate))
                        candidates.Add(candidate);

                // Finish a pallet before starting another; then as the packing goes: the lowest level first, from the
                // end of the ship loading starts at, from the bottom up.
                foreach (var candidate in candidates
                    .OrderByDescending(c => c.Taken.Count > 0)
                    .ThenBy(c => c.Level).ThenByDescending(c => c.Band).ThenBy(c => c.Height))
                {
                    int count = SlotCount(load, candidate.Half);
                    for (int i = 0; i < count; i++)
                    {
                        if (candidate.Taken.Contains(i))
                            continue;

                        var found = new Slot { Pallet = candidate.Pallet, Load = load, Index = i };
                        Pose pose = LocalPose(item, found, context.WorldBoat);
                        if (!IsClear(item, found, pose, out float topY, out string detail) || topY > candidate.Ceiling + SlotMatch)
                        {
                            CrewDebugLog.Debug(Phase, "Slot " + i + " of '" + candidate.Pallet.name + "' won't take '" + item.name + "': " + (detail ?? "too tall for the painted area"));
                            continue;
                        }

                        slot = found;
                        placement = new CargoPackingSolver.Placement
                        {
                            PoseLabel = "pallet slot " + i + " (" + load + ")",
                            Position = pose.position,
                            Rotation = pose.rotation,
                            Level = candidate.Level
                        };
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                GiveUp(ex);
            }
            return false;
        }

        private static bool TryConsider(ShipItem pallet, ShipItem item, object load, CrewBoatContext context, CargoArea area,
            Core.CargoKinds kinds, Vector3 fillAxis, out Candidate candidate)
        {
            candidate = null;
            if (!IsUsable(pallet, context.WorldBoat))
                return false;

            // In the painted area: the pallet stands in the painted space at its middle.
            Vector3 position = context.WorldBoat.InverseTransformPoint(pallet.transform.position);
            int ix = CargoArea.ToIndex(position.x), iz = CargoArea.ToIndex(position.z);
            if (!area.TryGetColumn(ix, iz, out var runs))
                return false;
            int at = runs.FindIndex(r => r.FloorY < position.y + 0.3f && r.CeilingY > position.y + 0.1f);
            if (at < 0 || !area.Takes(ix, iz, runs[at].FloorY, kinds))
                return false;

            bool half = isHalf(pallet);
            int count = SlotCount(load, half);
            if (count == 0 || !TryGetTaken(pallet, item, load, out var taken) || taken.Count >= count)
                return false;

            candidate = new Candidate
            {
                Pallet = pallet,
                Half = half,
                Taken = taken,
                Level = area.GetLevel(ix, iz, runs[at].FloorY),
                Band = Mathf.RoundToInt(Vector3.Dot(position, fillAxis) / BandLength),
                Height = position.y,
                Ceiling = area.EffectiveCeiling(runs[at])
            };
            return true;
        }

        // The mod can be set to let loose pallets hold crates; a deckhand only trusts one that is nailed down, right way up.
        private static bool IsUsable(ShipItem pallet, Transform worldBoat)
        {
            return pallet && pallet.nailed && pallet.currentActualBoat == worldBoat && holds(pallet)
                && Vector3.Dot(pallet.transform.up, worldBoat.up) > 0.95f;
        }

        private static int SlotCount(object load, bool half) => ((Vector3[])loadSlots.Invoke(null, new[] { load, half })).Length;

        // Which slots are filled, or promised to an item on its way; false when the pallet is in use for another size.
        private static bool TryGetTaken(ShipItem pallet, ShipItem item, object load, out HashSet<int> taken)
        {
            taken = new HashSet<int>();
            foreach (object entry in LoadedOn(pallet))
            {
                if (!load.Equals(loadedLoad.GetValue(entry)))
                    return false;
                taken.Add((int)loadedSlot.GetValue(entry));
            }

            foreach (var reservation in CargoLoadPlanner.Reservations)
            {
                if (reservation.Item == item || reservation.Slot == null || reservation.Slot.Pallet != pallet)
                    continue;
                if (!load.Equals(reservation.Slot.Load))
                    return false;
                taken.Add(reservation.Slot.Index);
            }
            return true;
        }

        private static IEnumerable LoadedOn(ShipItem pallet) => (IEnumerable)loaded.Invoke(null, new object[] { pallet, false, SlotMatch });

        private static Pose WorldPose(ShipItem item, Slot slot)
        {
            return world(slot.Pallet, (Pose)slotPose.Invoke(null, new[] { item, slot.Load, slot.Index, isHalf(slot.Pallet) }));
        }

        private static Pose LocalPose(ShipItem item, Slot slot, Transform worldBoat)
        {
            Pose pose = WorldPose(item, slot);
            return new Pose(worldBoat.InverseTransformPoint(pose.position), Quaternion.Inverse(worldBoat.rotation) * pose.rotation);
        }

        // Nothing but the pallet and its other crates (which its slots keep apart) where the item would be.
        private static bool IsClear(ShipItem item, Slot slot, Pose pose, out float topY, out string detail)
        {
            var own = new HashSet<ItemRigidbody> { slot.Pallet.GetItemRigidbody() };
            foreach (object entry in LoadedOn(slot.Pallet))
                own.Add(((ShipItem)loadedCrate.GetValue(entry)).GetItemRigidbody());
            var promised = new HashSet<Collider>(CargoLoadPlanner.Reservations
                .Where(r => r.Slot != null && r.Slot.Pallet == slot.Pallet)
                .SelectMany(r => r.Colliders));
            return CargoPackingSolver.IsClearAt(item, pose.position, pose.rotation, OverlapTolerance,
                collider => promised.Contains(collider) || own.Contains(collider.GetComponentInParent<ItemRigidbody>()),
                out topY, out detail);
        }

        /// <summary>Whether a reserved slot can still take its item, now.</summary>
        internal static bool Confirm(CargoLoadPlanner.Reservation reservation, out string detail)
        {
            var slot = reservation.Slot;
            detail = "the pallet can't be used any more";
            var context = CrewBoatContextResolver.Resolve();
            if (!Available || context == null || !IsUsable(slot.Pallet, context.WorldBoat))
                return false;

            try
            {
                Pose pose = LocalPose(reservation.Item, slot, context.WorldBoat);
                if (Vector3.Distance(pose.position, reservation.Position) > OverlapTolerance || Quaternion.Angle(pose.rotation, reservation.Rotation) > 2f)
                {
                    detail = "the pallet was moved";
                    return false;
                }
                if (!TryGetTaken(slot.Pallet, reservation.Item, slot.Load, out var taken) || taken.Contains(slot.Index))
                {
                    detail = "the slot was taken";
                    return false;
                }
                return IsClear(reservation.Item, slot, pose, out _, out detail);
            }
            catch (Exception ex)
            {
                GiveUp(ex);
                return false;
            }
        }

        /// <summary>Snaps an item just set down at its slot into it, as the mod does when the player puts it there.</summary>
        internal static bool Snap(ShipItem item, Slot slot)
        {
            var body = item ? item.GetItemRigidbody() : null;
            if (!body || !slot.Pallet || !Available)
                return false;

            try
            {
                if (!holds(slot.Pallet))
                    return false;
                // Attached, the game leaves it exactly where it is, whatever the ship does.
                body.attached = true;
                place(item, WorldPose(item, slot));
                var mark = slot.Pallet.GetComponent(palletMark);
                if (mark)
                    remember((List<ShipItem>)snappedCrates.GetValue(mark), item);
                return true;
            }
            catch (Exception ex)
            {
                body.attached = false;
                GiveUp(ex);
                return false;
            }
        }

        /// <summary>Before a crewman lifts an item: frees it if it sits in a slot (picked up by the player, the mod does it).</summary>
        internal static bool LetGo(ShipItem item)
        {
            var body = item ? item.GetItemRigidbody() : null;
            if (!body || !body.attached || !Available || !snapped(item))
                return false;
            body.attached = false;
            return true;
        }

        /// <summary>An item taken from a slot was put down again: holds it if that was back in a slot.</summary>
        internal static void HoldAgain(ShipItem item)
        {
            var body = item ? item.GetItemRigidbody() : null;
            if (body && Available && onPallet(item))
                body.attached = true;
        }
    }
}
