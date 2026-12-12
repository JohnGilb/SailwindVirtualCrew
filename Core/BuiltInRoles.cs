using System;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The mod's own crew roles as registry entries (architecture step 7): display name, advertised stats, profit
    /// share and hiring weights, which used to be switch statements over <see cref="ShipRole"/>. The enum stays as
    /// the built-in roles' handle for the logic that belongs to them; a role registered by another mod is
    /// <see cref="ShipRole.Other"/> with its own <see cref="Crewman.RoleId"/>.
    /// </summary>
    internal static class BuiltInRoles
    {
        // Hire weights x8 so the 0.625% entries are integers; each column totals 800. The chef has no features yet,
        // so it is never offered: its hub share went to the lookout, its port share evenly to the 2.5% roles.
        private static RoleDefinition[] Table() => new[]
        {
            Role(ShipRole.Deckhand,      "Deckhand",      new[] { "S", "D" },  1, 580, 400),
            Role(ShipRole.Navigator,     "Navigator",     new[] { "D", "I" },  4,  40,  80),
            Role(ShipRole.Pilot,         "Pilot",         new[] { "I", "Co" }, 3,  40,  80),
            Role(ShipRole.ChiefOfficer,  "First Officer", new[] { "W", "Ch" }, 7,  25,  40),
            Role(ShipRole.Chef,          "Chef",          new[] { "D", "W" },  1,   0,   0),
            Role(ShipRole.Quartermaster, "Quartermaster", new[] { "S", "W" },  2,  25,  40),
            Role(ShipRole.Supercargo,    "Supercargo",    new[] { "I", "Ch" }, 2,  25,  40),
            Role(ShipRole.Lookout,       "Lookout",       new[] { "D", "W" },  3,  40,  80),
            Role(ShipRole.Steward,       "Steward",       new[] { "D", "W" },  1,  25,  40),
        };

        private static RoleDefinition Role(ShipRole role, string name, string[] stats, int share, int weight, int hubWeight) =>
            new RoleDefinition
            {
                Id = role.ToString(),
                DisplayName = name,
                PrimaryStats = stats,
                ProfitSharePercent = share,
                HireWeight = weight,
                HubHireWeight = hubWeight,
            };

        internal static void RegisterAll(RoleRegistry registry)
        {
            foreach (var role in Table())
                registry.Register(role);
        }

        private static RoleRegistry _fallback;

        /// <summary>The running mod's registry, or the built-in roles alone outside a runtime (unit tests, early load).</summary>
        internal static RoleRegistry Current
        {
            get
            {
                var registry = CrewRuntime.Current?.Core.Roles;
                if (registry != null)
                    return registry;
                if (_fallback == null)
                {
                    _fallback = new RoleRegistry();
                    RegisterAll(_fallback);
                }
                return _fallback;
            }
        }

        /// <summary>The built-in role an id names, or <see cref="ShipRole.Other"/> for any other id.</summary>
        internal static ShipRole ToShipRole(string id) =>
            id != null && id != nameof(ShipRole.Other) && Enum.IsDefined(typeof(ShipRole), id)
                ? (ShipRole)Enum.Parse(typeof(ShipRole), id)
                : ShipRole.Other;
    }
}
