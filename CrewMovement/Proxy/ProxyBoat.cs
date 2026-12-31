using System.Collections.Generic;
using UnityEngine;

namespace SailwindVirtualCrew
{
    internal sealed class ProxyBoat
    {
        internal GameObject Root { get; private set; }
        internal Bounds Bounds { get; private set; }
        internal int SourceColliderCount { get; private set; }
        internal int CopiedColliderCount { get; private set; }
        internal int SkippedColliderCount { get; private set; }

        /// <summary>The boat's own walk colliders, and those of its hatches and trapdoors, which move and are not copied.</summary>
        internal Transform WalkCol { get; }
        internal IReadOnlyList<Collider> MovingHatches { get; }

        internal ProxyBoat(GameObject root, Bounds bounds, int sourceColliderCount, int copiedColliderCount, int skippedColliderCount,
            Transform walkCol, List<Collider> movingHatches)
        {
            WalkCol = walkCol;
            MovingHatches = movingHatches;
            Root = root;
            Bounds = bounds;
            SourceColliderCount = sourceColliderCount;
            CopiedColliderCount = copiedColliderCount;
            SkippedColliderCount = skippedColliderCount;
        }

        internal bool IsValid => Root != null;
    }
}
