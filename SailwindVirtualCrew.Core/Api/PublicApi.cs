using System;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// Marks a type outside the <c>SailwindVirtualCrew.Api</c> namespace as part of the public, versioned contract
    /// for other mods (docs/CrewApi.md), e.g. <c>CrewTask</c>, which built-in tasks and mods' tasks share. Every
    /// public member of a marked type is in the contract unless it carries <see cref="NotPublicApiAttribute"/>.
    /// The public-surface test (Tests/ApiSurfaceTests) fails when the contract changes since the last release without a version bump.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Enum | AttributeTargets.Delegate, Inherited = false)]
    public sealed class PublicApiAttribute : Attribute
    {
    }

    /// <summary>
    /// A beta part of the API (docs/CrewApi.md, Beta areas): public and documented, but it may change or go in any
    /// minor version while we gather feedback. Each area has a static <c>BetaVersion</c> (a <c>static readonly int</c>,
    /// so a mod reads ours at run time) that goes up with every change to it. Stable types never name a beta type, so
    /// the stable contract can't be broken through one. Tests/ApiSurface.Beta.txt holds the beta surface; graduating an
    /// area means removing the attribute and bumping <see cref="VirtualCrewApi.ApiVersion"/>'s minor.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Enum | AttributeTargets.Delegate, Inherited = false)]
    public sealed class BetaApiAttribute : Attribute
    {
        /// <summary>The area: "downtime".</summary>
        public string Area { get; }

        public BetaApiAttribute(string area) { Area = area; }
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
