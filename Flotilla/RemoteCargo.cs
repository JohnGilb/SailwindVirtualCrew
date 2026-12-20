using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Loading and selling cargo on another of the Captain's ships, by her own Supercargo and deckhands (docs/Flotilla.md, Her
    /// cargo). What may be loaded or sold, where it is stowed and what it fetches are all worked out as for the flagship, with
    /// <see cref="CrewBoatContextResolver.For"/> naming her. Only the carrying differs: no deck is mapped for her crew to walk,
    /// so a piece goes over in one go, at the pace her deckhands would keep. Dockhands (<see cref="Dockhands"/>), where the Captain
    /// has them hired, only quicken that pace: nobody is called from the port's people. They are paid for their part of the pieces.
    /// </summary>
    internal static class RemoteCargo
    {
        private const string Phase = "FlotillaCargo";
        private const float CheckSeconds = 1f;
        // A reserved spot that no longer works when its piece is brought is planned again this many times.
        private const int MostTries = 3;

        private sealed class Work
        {
            internal string Key;
            internal CrewBoatContext Boat;
            internal bool Loading;
            /// <summary>What is still to be carried, in order; null while the order is being worked out.</summary>
            internal List<ShipItem> Left;
            internal CargoLoadService.StowingOrder Order;
            internal readonly HashSet<ShipItem> Planned = new HashSet<ShipItem>();
            internal readonly Dictionary<ShipItem, int> Tries = new Dictionary<ShipItem, int>();
            internal readonly FrozenCargo.Batch Stowed = new FrozenCargo.Batch();
            internal int Total, Done, NoRoom, Currency;
            internal long Received;
            internal bool ToldPlan;
            /// <summary>Hired for what is being carried now, and what of a piece they have carried without pay yet.</summary>
            internal int Dockhands;
            internal float Share;
            internal bool ToldHired, ToldCannotPay;
            internal float Next, NextCheck;
        }

        private static readonly Dictionary<string, Work> Works = new Dictionary<string, Work>();

        // Cargo her crew were still to load when the Captain boarded: ordered anew once the old marks are gone (the next frame).
        private static List<ShipItem> _toLoad;
        private static int _toLoadFrame;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        // ------------------------------------------------------------------ orders

        /// <summary>She has a Supercargo of her own, who can be told to load and sell.</summary>
        internal static Crewman SupercargoOf(string key) => FlotillaShips.PostedTo(key).FirstOrDefault(c => c.Role == ShipRole.Supercargo);

        /// <summary>What is being done with her cargo, in words; null: nothing.</summary>
        internal static string Doing(string key) =>
            Works.TryGetValue(key, out var work) ? RemoteCargoRules.Progress(work.Loading, work.Done, work.Left == null ? 0 : work.Total, work.Dockhands) : null;

        /// <summary>Whether she is loading (true) or selling (false); null: neither.</summary>
        internal static bool? Loading(string key) => Works.TryGetValue(key, out var work) ? work.Loading : (bool?)null;

        /// <summary>Has the Captain's cargo on the dock by her brought aboard.</summary>
        internal static bool Load(string key, out string reason)
        {
            var boat = Ready(key, loading: true, out reason);
            if (boat == null)
                return false;
            List<ShipItem> cargo;
            using (CrewBoatContextResolver.For(boat))
                cargo = CargoLoadService.FindLoadableDockCargo();
            if (cargo.Count == 0)
            {
                Speak(key, "bark.cargo.no_dock_cargo", null, "there is no cargo of yours on the dock");
                return true;
            }
            foreach (var item in cargo)
                CargoLoadService.AttachLoadStamp(item);
            Works[key] = new Work { Key = key, Boat = boat, Loading = true, Order = new CargoLoadService.StowingOrder(cargo), Total = cargo.Count };
            Speak(key, "bark.cargo.load_plan", new LineContext().Set("count", cargo.Count), "loading " + Pieces(cargo.Count));
            CrewDebugLog.Info(Phase, Name(key) + " loads " + Pieces(cargo.Count) + ".");
            return true;
        }

        /// <summary>Has everything aboard her sold that isn't kept.</summary>
        internal static bool SellAll(string key, out string reason)
        {
            var boat = Ready(key, loading: false, out reason);
            if (boat == null)
                return false;
            List<ShipItem> cargo;
            using (CrewBoatContextResolver.For(boat))
                cargo = SupercargoTradeService.ChooseShare(null, 100);
            return Sell(key, cargo, out reason) > 0 || reason == null;
        }

        /// <summary>Has these pieces aboard her sold, in this order. Returns how many.</summary>
        internal static int Sell(string key, List<ShipItem> cargo, out string reason)
        {
            var boat = Ready(key, loading: false, out reason);
            if (boat == null)
                return 0;
            if (cargo.Count == 0)
            {
                Speak(key, "bark.cargo.nothing_to_sell", null, "there is nothing to sell");
                return 0;
            }
            foreach (var item in cargo)
                SupercargoTradeService.AttachSellStamp(item);
            Works[key] = new Work { Key = key, Boat = boat, Left = cargo.ToList(), Total = cargo.Count, Currency = GameState.currentCurrency };
            var ctx = new LineContext().Set("cargo", cargo.Select(SupercargoTradeService.KindOf).Distinct().Count() == 1 ? SupercargoTradeService.KindOf(cargo[0]) : "cargo");
            Speak(key, "bark.cargo.sell_order", ctx, "selling " + Pieces(cargo.Count));
            using (CrewBoatContextResolver.For(boat))
                Begin(Works[key], cargo[0]);
            CrewDebugLog.Info(Phase, Name(key) + " sells " + Pieces(cargo.Count) + ".");
            return cargo.Count;
        }

        /// <summary>The Captain has thought better of it: what is done stays done.</summary>
        internal static bool Stop(string key, out string reason)
        {
            reason = null;
            if (!Works.TryGetValue(key, out var work))
            {
                reason = Name(key) + " isn't working cargo.";
                return false;
            }
            Finish(work, "the Captain said to stop");
            return true;
        }

        // The ship, when her crew could begin now; else null and why not.
        private static CrewBoatContext Ready(string key, bool loading, out string reason)
        {
            if (Works.TryGetValue(key, out var now))
            {
                reason = Name(key) + " is busy " + (now.Loading ? "loading" : "selling") + " cargo.";
                return null;
            }
            var top = FlotillaShips.Find(key);
            var boat = top && top.gameObject.activeInHierarchy && key != Manager.CurrentVesselKey ? CrewBoatContextResolver.ResolveFor(top) : null;
            reason = boat == null ? Name(key) + " can't be reached." : Obstacle(key, boat, loading);
            return reason == null ? boat : null;
        }

        /// <summary>Why her cargo can't be worked as things are, for the Captain; null: it can.</summary>
        private static string Obstacle(string key, CrewBoatContext boat, bool loading)
        {
            string name = Name(key);
            if (!FlotillaService.InSight(key))
                return name + " is out of sight.";
            if (FlotillaService.DistanceTo(boat.TopBoat) > RemoteCargoRules.WorkedWithin)
                return name + " is too far off to see to her cargo.";
            if (SupercargoOf(key) == null)
                return name + " has no Supercargo.";
            var captain = FlotillaService.CaptainOf(key);
            if (captain != null && captain.Docking)
                return name + " is still coming in or going out.";
            using (CrewBoatContextResolver.For(boat))
            {
                if (!CrewRoleAvailability.Has(ShipRole.Deckhand))
                    return name + " has no Deckhand to carry cargo.";
                if (!ShoreRoute.IsBoatHeld())
                    return name + " is neither moored nor at anchor.";
                if (!loading)
                    return !SupercargoTradeService.TryFindNearestPortDude(out _) ? "There is no trader near " + name + "."
                        : SupercargoTradeService.GetBulkSellBlockReason() is string why ? name + ": " + why + "." : null;
                var area = CargoAreaPainter.GetActiveArea();
                return area == null || area.RunCount == 0 ? name + " has no cargo area marked. Go aboard and paint one." : null;
            }
        }

        // ------------------------------------------------------------------ the work

        internal static void Tick()
        {
            if (Works.Count == 0 && _toLoad == null || !GameState.playing || GameState.currentlyLoading || GameState.recovering || Manager == null)
                return;
            if (_toLoad != null && Time.frameCount > _toLoadFrame)
            {
                CargoLoadService.StartLoading(_toLoad, announce: false);
                _toLoad = null;
            }
            foreach (var work in Works.Values.ToList())
            {
                work.Stowed.Hold();
                if (work.Key == Manager.CurrentVesselKey)
                {
                    HandOver(work);
                    continue;
                }
                if (Manager.IsHaulSellSuspendedForSave)
                    continue;
                if (Time.time >= work.NextCheck)
                {
                    work.NextCheck = Time.time + CheckSeconds;
                    string why = work.Boat.TopBoat && work.Boat.WorldBoat && work.Boat.WalkCol && work.Boat.TopBoat.gameObject.activeInHierarchy
                        ? Obstacle(work.Key, work.Boat, work.Loading) : Name(work.Key) + " can't be reached.";
                    if (why != null)
                    {
                        Finish(work, why);
                        continue;
                    }
                }
                using (CrewBoatContextResolver.For(work.Boat))
                {
                    if (work.Loading)
                        StepLoading(work);
                    else
                        StepSelling(work);
                }
            }
        }

        private static void StepLoading(Work work)
        {
            if (work.Left == null)
            {
                if (!work.Order.Measure())
                    return;
                // A LOAD mark taken off again by the Captain: that piece stays.
                work.Left = work.Order.Sorted().Where(i => CargoLoadService.IsMarkedForLoad(i) && CargoLoadService.CanQueueLoad(i, out _)).ToList();
                work.Total = work.Left.Count;
                foreach (var item in work.Left)
                    Plan(work, item);
            }

            for (int i = work.Left.Count - 1; i >= 0; i--)
            {
                var item = work.Left[i];
                if (item && !item.held && !item.currentActualBoat && CargoLoadService.IsMarkedForLoad(item))
                    continue;
                Drop(work, item);
                work.Total--;
            }
            if (!work.ToldPlan && work.Left.All(work.Planned.Contains))
            {
                work.ToldPlan = true;
                int fit = work.Total - work.NoRoom;
                if (work.Total > 0)
                    Speak(work.Key, "bark.cargo.load_result", new LineContext().Set("count", fit).Set("total", work.Total).Set("no_room", work.NoRoom),
                        work.NoRoom == 0 ? "all of it fits" : "room for " + fit + " of " + work.Total);
            }
            if (work.Left.Count == 0)
            {
                Finish(work, null);
                return;
            }
            if (Time.time < work.Next)
                return;

            var next = work.Left.FirstOrDefault(i => CargoLoadPlanner.TryGetReservation(i, out _));
            if (next == null)
            {
                // The plans may have been dropped (the planner starts afresh now and then).
                foreach (var item in work.Left.Where(i => !CargoLoadPlanner.IsPlanning(i)).ToList())
                    Plan(work, item);
                return;
            }
            CargoLoadPlanner.TryGetReservation(next, out var spot);
            if (!CargoLoadPlanner.Confirm(spot, out _))
            {
                work.Tries.TryGetValue(next, out int tries);
                work.Tries[next] = tries + 1;
                if (tries < MostTries)
                    Plan(work, next);
                else
                    NoRoom(work, next);
                return;
            }
            PriceOf(work, next, out int price, out int currency);
            Stow(work, next, spot);
            work.Left.Remove(next);
            work.Done++;
            Carried(work, price, currency);
            Begin(work, work.Left.FirstOrDefault());
        }

        private static void Plan(Work work, ShipItem item) =>
            CargoLoadPlanner.Request(item, reserve: true, onDone: (solve, spot) =>
            {
                if (!Works.TryGetValue(work.Key, out var now) || now != work || !work.Left.Contains(item))
                {
                    CargoLoadPlanner.Release(item);
                    return;
                }
                work.Planned.Add(item);
                if (spot == null)
                    NoRoom(work, item);
            }, ship: work.Boat);

        private static void NoRoom(Work work, ShipItem item)
        {
            Drop(work, item);
            work.NoRoom++;
        }

        private static void Drop(Work work, ShipItem item)
        {
            work.Left.Remove(item);
            Unmark(work, item);
        }

        private static void Unmark(Work work, ShipItem item)
        {
            if (!item)
                return;
            if (work.Loading)
            {
                CargoLoadPlanner.Cancel(item);
                CargoLoadService.RemoveLoadStamp(item);
            }
            else
                SupercargoTradeService.RemoveSellStamp(item);
        }

        // As a deckhand sets it down (HaulLoadTask.Place).
        private static void Stow(Work work, ShipItem item, CargoLoadPlanner.Reservation spot)
        {
            var boat = work.Boat.WorldBoat;
            var cargo = new CarriedCargo(item);
            cargo.Suspend();
            CarriedCargo.ClearMissionOutline(item);
            Vector3 at = boat.TransformPoint(spot.Position);
            Quaternion facing = boat.rotation * spot.Rotation;
            cargo.MoveTo(at, facing);
            if (!CarriedCargo.EnterBoat(item, boat))
                CrewDebugLog.Debug(Phase, "Could not put '" + item.name + "' aboard " + work.Key + " directly; leaving it to the embark trigger.");
            cargo.MoveTo(at, facing);
            if (spot.Slot != null && PalletSlots.Snap(item, spot.Slot))
            {
                cargo.Restore();
                work.Stowed.NoteSnapped();
            }
            else
            {
                // What it is to rest on may not have come yet.
                cargo.Restore(frozen: true);
                work.Stowed.Add(item, cargo);
            }
            CargoLoadPlanner.Release(item);
            CargoLoadService.RemoveLoadStamp(item);
            CrewDebugLog.Debug(Phase, "Stowed '" + item.name + "' aboard " + work.Key + " (" + spot.PoseLabel + ") at " + spot.Position + ".");
        }

        private static void StepSelling(Work work)
        {
            if (Time.time < work.Next)
                return;
            while (work.Left.Count > 0)
            {
                var item = work.Left[0];
                work.Left.RemoveAt(0);
                // Taken in hand, marked KEEP, or its SELL mark taken off again: that piece stays.
                if (!item || !SupercargoTradeService.IsMarkedForHaulSell(item) || SupercargoTradeService.IsMarkedKeep(item)
                    || !SupercargoTradeService.TryGetSellContext(item, out var dude, out int good))
                {
                    Unmark(work, item);
                    continue;
                }
                PriceOf(work, item, out int price, out int currency);
                var cargo = new CarriedCargo(item);
                cargo.Suspend();
                if (SupercargoTradeService.SellCargoAtPort(item, dude.GetPort().GetComponent<IslandMarket>(), good, SupercargoOf(work.Key)))
                {
                    work.Done++;
                    work.Received += SupercargoTradeService.LastReceived;
                    Carried(work, price, currency);
                    Begin(work, work.Left.FirstOrDefault());
                    return;
                }
                cargo.Restore();
                Unmark(work, item);
            }
            Finish(work, null);
        }

        // ------------------------------------------------------------------ who carries it

        // The next piece is taken up: how many are at it, and so how long it takes. Called for her.
        private static void Begin(Work work, ShipItem next)
        {
            int deckhands = FlotillaShips.PostedTo(work.Key).Count(c => c.Role == ShipRole.Deckhand);
            work.Dockhands = next ? Hired(work, next, RemoteCargoRules.Dockhands(deckhands, work.Left.Count)) : 0;
            work.Share += RemoteCargoRules.DockhandShare(deckhands, work.Dockhands);
            work.Next = Time.time + RemoteCargoRules.SecondsPerPiece(deckhands + work.Dockhands);
            if (work.Dockhands == 0 || work.ToldHired)
                return;
            work.ToldHired = true;
            Speak(work.Key, "bark.cargo.dockhands", new LineContext().Set("count", work.Dockhands),
                "hired " + work.Dockhands + (work.Dockhands == 1 ? " dockhand" : " dockhands") + " to help with the cargo");
        }

        // As many as wanted, or none: not allowed, no trader's port here, or no coin.
        private static int Hired(Work work, ShipItem next, int wanted)
        {
            if (wanted == 0 || !Manager.Settings.Supercargo.HireDockhands || !PriceOf(work, next, out int price, out int currency))
                return 0;
            // A sale pays for its own carrying; a load has to be paid for from the purse.
            if (!work.Loading || Dockhands.CanPay(price, currency))
                return wanted;
            if (!work.ToldCannotPay)
                Speak(work.Key, "bark.cargo.dockhands_cannot_pay", null, "not enough money for dockhands");
            work.ToldCannotPay = true;
            return 0;
        }

        private static bool PriceOf(Work work, ShipItem item, out int price, out int currency)
        {
            price = currency = 0;
            var supercargo = SupercargoOf(work.Key);
            return supercargo != null && Dockhands.TryGetPrice(item, supercargo.Charisma, out price, out currency);
        }

        // A piece is over: once the dockhands' part comes to a whole one, it was theirs.
        private static void Carried(Work work, int price, int currency)
        {
            if (work.Share < 0.999f)
                return;
            work.Share -= 1f;
            Dockhands.Pay(price, currency);
        }

        // ------------------------------------------------------------------ the end of it

        // <paramref name="why"/>: what stopped it; null: it is done.
        private static void Finish(Work work, string why)
        {
            End(work);
            if (work.Loading)
            {
                if (why != null)
                    FlotillaService.Tell(work.Key, "stopped loading with " + work.Done + " of " + work.Total + " aboard" + Because(work, why));
                else if (work.Done > 0)
                    Speak(work.Key, "bark.cargo.loaded", new LineContext().Set("count", work.Done), Pieces(work.Done) + " loaded");
            }
            else
                FlotillaService.Tell(work.Key, RemoteCargoRules.SoldReport(work.Done, work.Total, work.Received, SuppliesService.CoinWord(work.Currency))
                    + (why == null ? "" : Because(work, why)));
            CrewDebugLog.Info(Phase, Name(work.Key) + (work.Loading ? " loaded " : " sold ") + work.Done + " of " + work.Total
                + (work.NoRoom > 0 ? ", no room for " + work.NoRoom : "") + (why == null ? "." : "; stopped: " + why));
        }

        // "Brigador is too far off." after "Brigador: stopped loading ...".
        private static string Because(Work work, string why) => ": " + why.Replace(Name(work.Key) + " ", "she ").TrimEnd('.');

        private static void End(Work work)
        {
            Works.Remove(work.Key);
            if (work.Left != null)
                foreach (var item in work.Left)
                    Unmark(work, item);
            else if (work.Order != null)
                foreach (var item in work.Order.Sorted())
                    Unmark(work, item);
            work.Stowed.Release();
        }

        // The Captain has come aboard: her crew are the Captain's now, and carry the rest themselves.
        private static void HandOver(Work work)
        {
            var left = work.Left ?? work.Order.Sorted();
            left = left.Where(i => i && (work.Loading ? CargoLoadService.IsMarkedForLoad(i) : SupercargoTradeService.IsMarkedForHaulSell(i))).ToList();
            End(work);
            if (work.Loading)
            {
                _toLoad = left;
                _toLoadFrame = Time.frameCount;
            }
            else
                foreach (var item in left)
                    SupercargoTradeService.TryQueueSellAtPort(item);
            CrewDebugLog.Info(Phase, "Boarded with " + Pieces(left.Count) + " left to " + (work.Loading ? "load" : "sell") + ": her crew go on with it.");
        }

        /// <summary>The mod stops: cargo in place is handed to physics and the marks go.</summary>
        internal static void StopAll()
        {
            foreach (var work in Works.Values.ToList())
                End(work);
        }

        /// <summary>A game was loaded: the cargo is gone, or fresh.</summary>
        internal static void Clear()
        {
            Works.Clear();
            _toLoad = null;
        }

        // ------------------------------------------------------------------ words

        private static string Name(string key) => Manager.Vessels.DisplayName(key);

        private static string Pieces(int count) => count == 1 ? "1 piece" : count + " pieces";

        // Her Supercargo says it when the Captain is near enough to hear; else the banner names the ship.
        private static void Speak(string key, string line, LineContext ctx, string banner) =>
            CrewAnnounce.Say(SupercargoOf(key), line, ctx, Name(key) + ": " + banner + ".");
    }
}
