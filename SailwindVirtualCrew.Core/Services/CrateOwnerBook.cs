using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Which crew role each opened crate is in the care of (docs/SuppliesRefresh.md): the quartermaster stows supplies
    /// in crates of theirs. Kept by the crate's save instance id, whatever ship it is on. A crate with no entry is
    /// nobody's (null).
    /// </summary>
    public sealed class CrateOwnerBook
    {
        /// <summary>The owners a crate can be given, in the order the key goes through them (null: nobody).</summary>
        public static readonly IReadOnlyList<ShipRole?> Assignable = new ShipRole?[] { null, ShipRole.Quartermaster };

        private readonly Dictionary<int, ShipRole> _owners = new Dictionary<int, ShipRole>();

        public ShipRole? OwnerOf(int crateId) =>
            _owners.TryGetValue(crateId, out var role) ? role : (ShipRole?)null;

        public void Assign(int crateId, ShipRole? owner)
        {
            if (crateId <= 0)
                return;
            if (owner.HasValue)
                _owners[crateId] = owner.Value;
            else
                _owners.Remove(crateId);
        }

        /// <summary>The crate is gone for good (sold or destroyed).</summary>
        public void Forget(int crateId) => _owners.Remove(crateId);

        /// <summary>The owner after <paramref name="current"/>; nobody after the last, or after one not on the list.</summary>
        public static ShipRole? Next(ShipRole? current)
        {
            for (int i = 0; i < Assignable.Count - 1; i++)
                if (Assignable[i] == current)
                    return Assignable[i + 1];
            return null;
        }

        public static string NameOf(ShipRole? owner) => owner.HasValue ? owner.Value.ToString() : "Nobody";

        /// <summary>Crate instance id to role name, for the save.</summary>
        public Dictionary<int, string> Snapshot() => _owners.ToDictionary(kv => kv.Key, kv => kv.Value.ToString());

        /// <summary>Replaces every entry. Null (an older save) leaves none; a role this build doesn't know is nobody.</summary>
        public void Restore(Dictionary<int, string> saved)
        {
            _owners.Clear();
            if (saved == null)
                return;
            foreach (var kv in saved)
                if (kv.Key > 0 && Enum.TryParse(kv.Value, out ShipRole role) && Enum.IsDefined(typeof(ShipRole), role))
                    _owners[kv.Key] = role;
        }
    }
}
