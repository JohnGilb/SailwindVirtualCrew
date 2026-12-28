using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The quartermaster's "Pack Loose Food" order (their window): each single piece of food lying about the ship is
    /// carried to a crate in the quartermaster's care. A <see cref="GalleyTask"/> for each piece, so that lanterns and
    /// leaks come in between, each with its crate slot claimed (<see cref="IslandScavengeService"/>) from the start.
    /// </summary>
    internal static class LooseFood
    {
        private const string Kind = "pack";

        private static readonly AccessTools.FieldRef<FoodState, DryingRackCol> DryingRack =
            AccessTools.FieldRefAccess<FoodState, DryingRackCol>("dryingCol");

        /// <summary>
        /// A single piece of our food just lying aboard. Not what was put where it is for a reason (hung up, nailed down, on a
        /// stove or drying rack, in a pocket), nor bundles, food too big for a crate, or rotten food (the steward's to throw out).
        /// </summary>
        internal static bool IsLoose(ShipItemFood food)
        {
            if (!GalleyInventory.IsFree(food) || food.health <= 0f || food.big || food.nailed || GalleyInventory.IsInCrate(food))
                return false;
            var body = food.GetItemRigidbody();
            if (!body || body.attached || body.GetCurrentInventorySlot() != null || StoredGoods.IsHanging(food))
                return false;
            var cookable = food.GetComponent<CookableFood>();
            var state = food.GetComponent<FoodState>();
            return !(cookable && cookable.isInTrigger())
                && !(state && DryingRack(state))
                && !VirtualCrewManager.IsRotten(food)
                && StoredGoods.Count(food) == 1
                && Api.CrewStores.MayUse(food, Api.StoreUse.Eat)
                && GalleyInventory.IsAboard(food);
        }

        /// <summary>Loose, and no one's work already (being served, cooked, sold or packed).</summary>
        internal static bool CanPack(ShipItemFood food) =>
            IsLoose(food) && !SoupSetup.Claimed(food) && !VirtualCrewManager.Instance.HasPendingHaulSellRequest(food);

        /// <summary>Pieces still to be packed.</summary>
        internal static int Packing => Tasks().Count();

        /// <summary>Sends the quartermaster for all the loose food there is room for. Null, or why there is nothing to do.</summary>
        internal static string Pack(CommandSource source)
        {
            var loose = OwnedItems.Of<ShipItemFood>().Where(CanPack).ToList();
            if (loose.Count == 0)
                return "there is no loose food aboard";
            var crates = IslandScavengeService.QuartermasterCrates();
            if (crates.Count == 0)
                return "no crate aboard is the quartermaster's";

            int packed = loose.Count(food => Queue(food, crates, source));
            int left = loose.Count - packed;
            CrewAnnounce.SayByRole("bark.qm.pack_food",
                new LineContext().Set("count", packed).Set("total", loose.Count).Set("no_room", left),
                left == 0 ? "Packing " + packed + " piece" + (packed == 1 ? "" : "s") + " of loose food"
                    : "Packing " + packed + " of " + loose.Count + " pieces of loose food; no room for " + left,
                ShipRole.Quartermaster);
            return packed > 0 ? null : "the quartermaster's crates are full";
        }

        /// <summary>The game is saving: food in hand goes back where it lay, to be fetched again after.</summary>
        internal static void SuspendForSave()
        {
            foreach (var task in Tasks().Where(t => t.Carried).ToList())
            {
                var food = task.Carried as ShipItemFood;
                var source = task.Issuer;
                task.Board?.Cancel(task, "the game is saving");
                if (food)
                    Queue(food, IslandScavengeService.QuartermasterCrates(), source);
            }
        }

        private static IEnumerable<GalleyTask> Tasks() =>
            VirtualCrewManager.Instance?.Tasks?.OfType<GalleyTask>().Where(t => t.Kind == Kind && t.Status != CrewTaskStatus.Finished)
            ?? Enumerable.Empty<GalleyTask>();

        private static bool Queue(ShipItemFood food, List<CrateInventory> crates, CommandSource source)
        {
            var crate = IslandScavengeService.ClaimCrate(food, crates);
            if (!crate)
                return false;
            string name = FoodPortion.FoodName(food);
            var steps = new GalleyStep[] { new PickUpStep(food, name, () => IsLoose(food)), new StowInCrateStep(food, crate) };
            VirtualCrewManager.Instance.Tasks.Submit(new GalleyTask("Pack " + name, 0, steps, null, new object[] { food }, Kind)
            {
                Role = ShipRole.Quartermaster,
                Dish = name,
                Ended = () => IslandScavengeService.ReleaseCrate(food),
            }, source);
            return true;
        }
    }

    /// <summary>Walk to a crate with food in hand and put it in; to another of the quartermaster's if that one was filled or taken.</summary>
    internal sealed class StowInCrateStep : GalleyStep
    {
        private readonly ShipItem _food;
        private CrateInventory _crate;

        internal StowInCrateStep(ShipItem food, CrateInventory crate)
        {
            _food = food;
            _crate = crate;
        }

        internal override string Status => "stowing it in a crate";

        internal override bool Begin(GalleyTask t)
        {
            if (!StillTakes())
            {
                IslandScavengeService.ReleaseCrate(_food);
                _crate = IslandScavengeService.ClaimCrate(_food, IslandScavengeService.QuartermasterCrates());
                if (!_crate)
                    return Refuse("there is no room left in the quartermaster's crates");
            }
            return t.WalkTo(_crate.transform.position, "crate") || Refuse("could not walk to the crate");
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            if (!t.Carried)
                return Fail("nothing in hand");
            if (!t.Arrived())
                return GalleyStepResult.Running;
            if (!StillTakes())
                return Begin(t) ? GalleyStepResult.Running : GalleyStepResult.Failed;
            IslandScavengeService.InsertIntoCrate(_crate, t.Release());
            return GalleyStepResult.Done;
        }

        private bool StillTakes() =>
            IslandScavengeService.CrateStillTakes(_crate, _food) && CrateOwners.IsOwnedBy(_crate, ShipRole.Quartermaster);
    }
}
