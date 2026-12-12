using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew
{
    /// <summary>What part of a sail an order sets (docs/SailOrderDimensions.md).</summary>
    public enum SailDimensionKind
    {
        /// <summary>A rope's length: a halyard/reef, a sheet, an anchor rode. Keyed by the rope.</summary>
        Rope,
        /// <summary>Breathing Lateens yard pitch (worked at the reef winch). Keyed by the sail.</summary>
        Pitch,
        /// <summary>Breathing Lateens sheet ease (worked at the sheet winch). Keyed by the sail.</summary>
        Ease,
        /// <summary>Breathing Lateens yard dip across the mast. Keyed by the sail.</summary>
        Dip,
    }

    /// <summary>
    /// One setting of one sail, compared by value: the key for "one unfinished order per dimension". Ropes rather
    /// than winches, so two winches on one rope are one dimension (as the old busy check had it).
    /// </summary>
    public struct SailDimension : IEquatable<SailDimension>
    {
        public readonly object Owner;
        public readonly SailDimensionKind Kind;

        private SailDimension(object owner, SailDimensionKind kind)
        {
            Owner = owner;
            Kind = kind;
        }

        public bool Equals(SailDimension other) => ReferenceEquals(Owner, other.Owner) && Kind == other.Kind;
        public override bool Equals(object obj) => obj is SailDimension d && Equals(d);
        public override int GetHashCode() =>
            (Owner == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Owner)) * 31 + (int)Kind;
        public override string ToString() => Kind + ":" + (Owner is UnityEngine.Object o && o ? o.name : "?");

        /// <summary>The rope a winch works; none for a missing winch or rope.</summary>
        public static IEnumerable<object> Of(GPButtonRopeWinch winch)
        {
            if (winch && winch.rope)
                yield return new SailDimension(winch.rope, SailDimensionKind.Rope);
        }

        /// <summary>The ropes of these winches.</summary>
        public static IEnumerable<object> Of(IEnumerable<GPButtonRopeWinch> winches) =>
            winches == null ? Enumerable.Empty<object>() : winches.SelectMany(Of).Distinct();

        /// <summary>A Breathing Lateens setting of a sail (pitch, ease or dip); none without a real sail.</summary>
        public static IEnumerable<object> Of(ICommonSailActions sail, SailDimensionKind kind)
        {
            var real = sail?.getRealSail();
            if (real)
                yield return new SailDimension(real, kind);
        }
    }
}
