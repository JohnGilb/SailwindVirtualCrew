using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Cargo that deckhands have stowed while loading is still under way. The planner may put an item on top of a spot
    /// that's only reserved, and deliveries don't always land in plan order, so an item can be set down before the one
    /// meant to hold it up. Stowed items are therefore frozen where they're put: solid (they block, and hold up, what
    /// comes after), but out of the physics simulation, so an early one hangs in place instead of falling. When loading
    /// is finished (no load requests left), everything is released to physics at once, and anything still hanging
    /// settles onto what is now beneath it. An item the player picks up is released at once.
    ///
    /// While frozen, nothing keeps the visible item on its physics body (the game's ItemRigidbody, which normally does,
    /// is paused), so each frozen item is pinned at the boat-local pose it was stowed at: anything that moves it (a crew
    /// body letting go of it a frame late) is undone.
    /// </summary>
    internal static class FrozenCargo
    {
        private sealed class Entry
        {
            public ShipItem Item;
            public CarriedCargo Cargo;
            // Where it was stowed, relative to the boat it's parented to.
            public Transform Parent;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
        }

        /// <summary>What is being stowed aboard one ship.</summary>
        internal sealed class Batch
        {
            private readonly List<Entry> _frozen = new List<Entry>();

            // Stowed since loading began but held by a pallet instead (see PalletSlots): only counted, for the report.
            private int _snapped;

            internal int Count => _frozen.Count;
            internal bool IsEmpty => _frozen.Count == 0 && _snapped == 0;

            /// <summary>A stowed item is held by its pallet's slot, and needs no freezing.</summary>
            internal void NoteSnapped() => _snapped++;

            internal void Add(ShipItem item, CarriedCargo cargo)
            {
                if (item && cargo != null && cargo.IsFrozen)
                    _frozen.Add(new Entry
                    {
                        Item = item,
                        Cargo = cargo,
                        Parent = item.transform.parent,
                        LocalPosition = item.transform.localPosition,
                        LocalRotation = item.transform.localRotation
                    });
            }

            /// <summary>Every frame: releases items the player picks up, and keeps the others where they were stowed.</summary>
            internal void Hold()
            {
                for (int i = _frozen.Count - 1; i >= 0; i--)
                {
                    var entry = _frozen[i];
                    if (!entry.Item)
                    {
                        _frozen.RemoveAt(i);
                        continue;
                    }

                    if (entry.Item.held)
                    {
                        entry.Cargo.Unfreeze();
                        _frozen.RemoveAt(i);
                        continue;
                    }

                    var transform = entry.Item.transform;
                    if (transform.parent == entry.Parent
                        && (transform.localPosition != entry.LocalPosition || transform.localRotation != entry.LocalRotation))
                    {
                        transform.localPosition = entry.LocalPosition;
                        transform.localRotation = entry.LocalRotation;
                    }
                }
            }

            /// <summary>Hands everything to physics. Returns how many items were stowed, those on pallets too.</summary>
            internal int Release()
            {
                int count = _snapped;
                foreach (var entry in _frozen)
                {
                    if (!entry.Item)
                        continue;
                    entry.Cargo.Unfreeze();
                    count++;
                }
                Clear();
                if (count > 0)
                    CrewDebugLog.Debug("CargoLoad", "Loading finished: released " + count + " stowed item" + (count == 1 ? "" : "s") + " to physics (or pallets).");
                return count;
            }

            internal void Clear()
            {
                _frozen.Clear();
                _snapped = 0;
            }
        }

        // Aboard the ship the Captain is with.
        private static readonly Batch Here = new Batch();

        internal static int Count => Here.Count;

        /// <summary>A stowed item is held by its pallet's slot, and needs no freezing.</summary>
        internal static void NoteSnapped() => Here.NoteSnapped();

        internal static void Add(ShipItem item, CarriedCargo cargo) => Here.Add(item, cargo);

        /// <summary>Every frame: releases items the player picks up, and everything once loading is done.</summary>
        internal static void Tick()
        {
            if (Here.IsEmpty)
                return;

            Here.Hold();
            if (!IsLoadingUnderway())
                ReleaseAll();
        }

        private static bool IsLoadingUnderway()
        {
            var manager = VirtualCrewManager.Instance;
            return CargoLoadService.IsLoadingAll
                || (manager != null && manager.HaulLoadTasks.Any());
        }

        internal static void ReleaseAll()
        {
            int count = Here.Release();
            if (count > 0)
                CargoLoadService.Announce("bark.cargo.loaded", new LineContext().Set("count", count), "Cargo loading finished");
        }

        /// <summary>Forgets frozen items without touching them (a save was loaded; they're gone or fresh).</summary>
        internal static void Clear() => Here.Clear();
    }
}
