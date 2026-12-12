using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// What the mod knows about a crew role: its stable id (what the save stores), the name shown to the player, the
    /// two stats advertised when hiring, the profit share it earns, and how often port pools offer it. Built-in roles
    /// are registered by the plugin; after 1.0 other mods register theirs through the public API.
    /// </summary>
    public sealed class RoleDefinition
    {
        /// <summary>Stable id, saved with every crewman: the built-in roles use their names ("Deckhand").</summary>
        public string Id;
        public string DisplayName;
        /// <summary>The two stats shown when hiring, as their short codes (S, D, Co, I, W, Ch).</summary>
        public string[] PrimaryStats = { "S", "D" };
        /// <summary>Share of cargo profit, in percent.</summary>
        public int ProfitSharePercent = 1;
        /// <summary>Relative chance of being offered in an ordinary port's pool, and in a hub's.</summary>
        public int HireWeight;
        public int HubHireWeight;
        /// <summary>The mod that registered it; null for the built-in roles.</summary>
        public string OwnerModId;
        /// <summary>True for a role a save names but nothing has registered (its mod is not loaded).</summary>
        public bool IsUnknown;
    }

    /// <summary>
    /// The registered crew roles (architecture step 7). Crew whose role is not registered (a save from a game with
    /// another mod) are kept: <see cref="Get"/> answers with an "unknown role" definition, so they are shown, paid
    /// the base share, offered no duties, and saved again with their id.
    /// </summary>
    public sealed class RoleRegistry
    {
        private readonly List<RoleDefinition> _roles = new List<RoleDefinition>();
        private readonly Dictionary<string, RoleDefinition> _byId = new Dictionary<string, RoleDefinition>(StringComparer.Ordinal);

        public IReadOnlyList<RoleDefinition> All => _roles;

        public void Register(RoleDefinition role)
        {
            if (role == null) throw new ArgumentNullException(nameof(role));
            if (string.IsNullOrEmpty(role.Id)) throw new ArgumentException("a role needs an id", nameof(role));
            if (_byId.ContainsKey(role.Id)) throw new InvalidOperationException("role '" + role.Id + "' is already registered");
            if (string.IsNullOrEmpty(role.DisplayName)) role.DisplayName = role.Id;
            _roles.Add(role);
            _byId[role.Id] = role;
        }

        public bool IsKnown(string id) => id != null && _byId.ContainsKey(id);

        public bool TryGet(string id, out RoleDefinition role)
        {
            role = null;
            return id != null && _byId.TryGetValue(id, out role);
        }

        /// <summary>The role with this id, or an unknown-role stand-in that keeps the id.</summary>
        public RoleDefinition Get(string id)
        {
            if (TryGet(id, out var role))
                return role;
            return new RoleDefinition
            {
                Id = id ?? "",
                DisplayName = "Unknown role (" + (id ?? "none") + ")",
                PrimaryStats = new[] { "S", "D" },
                ProfitSharePercent = 1,
                IsUnknown = true,
            };
        }

        /// <summary>
        /// A role for a new port recruit, weighted by <see cref="RoleDefinition.HireWeight"/> (or the hub weight).
        /// <paramref name="nextInt"/> returns a number in [0, n) for a given n, as System.Random.Next does.
        /// </summary>
        public RoleDefinition PickForHire(bool hub, Func<int, int> nextInt)
        {
            var offered = _roles.Where(r => (hub ? r.HubHireWeight : r.HireWeight) > 0).ToList();
            if (offered.Count == 0)
                throw new InvalidOperationException("no role can be hired");
            int total = offered.Sum(r => hub ? r.HubHireWeight : r.HireWeight);
            int roll = nextInt(total);
            int cumulative = 0;
            foreach (var role in offered)
            {
                cumulative += hub ? role.HubHireWeight : role.HireWeight;
                if (roll < cumulative)
                    return role;
            }
            return offered[offered.Count - 1];
        }
    }
}
