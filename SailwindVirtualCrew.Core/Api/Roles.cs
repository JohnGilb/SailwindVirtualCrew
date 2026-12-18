using System;
using System.Collections.Generic;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// Crew roles. Register yours from <see cref="VirtualCrewApi.Ready"/>, before a save loads, so saved crew in your
    /// role resolve. Without your mod, crew in your role are kept, shown as an unknown role, paid the base share,
    /// given no duties, and saved again with your role's id.
    /// </summary>
    public interface ICrewRoles
    {
        /// <summary>
        /// Registers a role. Its <see cref="RoleDefinition.Id"/> is saved with every crewman: give it your mod's
        /// prefix ("dw.gunner"), and never change it. <see cref="RoleDefinition.OwnerModId"/> is required.
        /// Throws if the id is taken or malformed.
        /// </summary>
        void Register(RoleDefinition role);

        /// <summary>Every registered role, built-in ones included.</summary>
        IReadOnlyList<RoleDefinition> All { get; }

        bool IsKnown(string roleId);
    }

    /// <summary>A port whose crew pool is being drawn, as a role's <see cref="RoleDefinition.HireFilter"/> sees it.</summary>
    [PublicApi]
    public sealed class PortInfo
    {
        /// <summary>The port's name as the game gives it ("Gold Rock City").</summary>
        public string Name { get; }
        /// <summary>A hub: a large port with a bigger pool.</summary>
        public bool IsHub { get; }

        public PortInfo(string name, bool isHub)
        {
            Name = name;
            IsHub = isHub;
        }

        public override string ToString() => (Name ?? "(unknown port)") + (IsHub ? " (hub)" : "");
    }

    internal sealed class CrewRolesApi : ICrewRoles
    {
        private readonly RoleRegistry _registry;

        internal CrewRolesApi(RoleRegistry registry) { _registry = registry; }

        public IReadOnlyList<RoleDefinition> All => _registry.All;

        public bool IsKnown(string roleId) => _registry.IsKnown(roleId);

        public void Register(RoleDefinition role)
        {
            if (role == null) throw new ArgumentNullException(nameof(role));
            if (string.IsNullOrEmpty(role.OwnerModId))
                throw new ArgumentException("a mod's role needs its OwnerModId (your BepInEx GUID)", nameof(role));
            if (string.IsNullOrEmpty(role.Id) || role.Id.IndexOf('.') <= 0 || role.Id.EndsWith(".", StringComparison.Ordinal))
                throw new ArgumentException("a mod's role id needs your mod's prefix, e.g. \"dw.gunner\"", nameof(role));
            if (role.IsUnknown)
                throw new ArgumentException("IsUnknown is for roles nothing registered", nameof(role));
            _registry.Register(role);
        }
    }
}
