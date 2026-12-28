using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>The opened crates aboard and whose care they are in (<see cref="CrateOwnerBook"/>).</summary>
    internal static class CrateOwners
    {
        private static CrateOwnerBook Book => VirtualCrewManager.Instance?.CrateOwners;

        /// <summary>Whether the Captain is asked whose a crate is: only a quartermaster stows by it, awake or not.</summary>
        internal static bool Offered
        {
            get
            {
                var crew = VirtualCrewManager.Instance?.Crew;
                if (crew != null)
                    foreach (var c in crew)
                        if (c.Role == ShipRole.Quartermaster)
                            return true;
                return false;
            }
        }

        /// <summary>An opened crate of the Captain's, aboard, not contract cargo.</summary>
        internal static bool CanAssign(ShipItem item)
        {
            if (Book == null || !(item is ShipItemCrate) || !item.sold || item.amount > 0f || IdOf(item) <= 0
                || !item.GetComponent<CrateInventory>())
                return false;
            var good = item.GetComponent<Good>();
            if (good && good.GetMissionIndex() > -1)
                return false;
            return VirtualCrewManager.IsItemOnActiveVessel(item);
        }

        internal static ShipRole? OwnerOf(ShipItem crate) => crate ? Book?.OwnerOf(IdOf(crate)) : null;

        internal static bool IsOwnedBy(CrateInventory crate, ShipRole role) =>
            crate && OwnerOf(crate.GetComponent<ShipItem>()) == role;

        /// <summary>Gives the crate to the next owner. False if it can't have one.</summary>
        internal static bool TryAssignNext(ShipItem crate)
        {
            if (!CanAssign(crate))
                return false;
            var owner = CrateOwnerBook.Next(OwnerOf(crate));
            Book.Assign(IdOf(crate), owner);
            CrewDebugLog.Debug("Supplies", "Crate " + IdOf(crate) + " assigned to " + CrateOwnerBook.NameOf(owner) + ".");
            return true;
        }

        /// <summary>The key line's text: whose it is, and whose the key would make it.</summary>
        internal static string Prompt(ShipItem crate)
        {
            var owner = OwnerOf(crate);
            return "(Current: " + CrateOwnerBook.NameOf(owner) + ") Assign to " + CrateOwnerBook.NameOf(CrateOwnerBook.Next(owner));
        }

        internal static void Forget(int crateId) => Book?.Forget(crateId);

        private static int IdOf(ShipItem item)
        {
            var saveable = item.GetComponent<SaveablePrefab>();
            return saveable ? saveable.instanceId : 0;
        }
    }
}
