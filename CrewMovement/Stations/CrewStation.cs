using UnityEngine;

namespace SailwindVirtualCrew
{
    internal sealed class CrewStation
    {
        internal string Id { get; set; }
        internal string StableKey { get; set; }
        internal string TypeName { get; set; }
        internal string TransformPath { get; set; }
        internal Vector3 RequestedLocalStand { get; set; }
        internal Vector3 ProjectedLocalStand { get; set; }
        internal Quaternion LocalRotation { get; set; }
        internal bool Projected { get; set; }
        internal bool HasCustomLocation { get; set; }
        internal Component Control { get; set; }

        // A mod's station (Crew API, step D): what its provider gave. Null/empty for the built-in ones.
        internal string ModId { get; set; }
        internal string RoleHint { get; set; }
        internal Transform Anchor { get; set; }
        internal Vector3[] StandOffsets { get; set; }
        internal Vector3 FaceTowardLocal { get; set; }
        /// <summary>A mod station's named team places (null: places are numbered stand offsets).</summary>
        internal string[] PlaceNames { get; set; }
        internal bool[] PlaceOptional { get; set; }
        /// <summary>Anchor-local face point per place; null: <see cref="FaceTowardLocal"/> for all.</summary>
        internal Vector3[] PlaceFaces { get; set; }
        /// <summary>Where the anchor was (boat-local) when the stand point was projected: it is projected again once it moves.</summary>
        internal Vector3 AnchorLocalAtProject { get; set; }
        internal bool HadAnchor { get; set; }
    }
}
