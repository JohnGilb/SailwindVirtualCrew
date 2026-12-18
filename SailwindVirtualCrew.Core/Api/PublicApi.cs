using System;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// Marks a type outside the <c>SailwindVirtualCrew.Api</c> namespace as part of the public, versioned contract
    /// for other mods (docs/CrewApi.md), e.g. <c>CrewTask</c>, which built-in tasks and mods' tasks share. Every
    /// public member of a marked type is in the contract unless it carries <see cref="NotPublicApiAttribute"/>.
    /// The public-surface test (Tests/ApiSurfaceTests) fails when the contract changes without a version bump.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Enum | AttributeTargets.Delegate, Inherited = false)]
    public sealed class PublicApiAttribute : Attribute
    {
    }

    /// <summary>
    /// A public member that other mods must not use: public only because VC's own plugin needs it across a hot
    /// reload (which breaks InternalsVisibleTo). Left out of the contract and free to change.
    /// </summary>
    [AttributeUsage(AttributeTargets.All, Inherited = false)]
    public sealed class NotPublicApiAttribute : Attribute
    {
    }
}
