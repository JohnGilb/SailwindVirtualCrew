using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// How much each sail would take of each other sail's wind at full hoist, for the sail planner
    /// (docs/HeelLimitedTrim.md). Reproduces the game's SailShadowCol: from every vertex of a sail's shadow mesh, a ray
    /// up the true wind for 18 m against the shadow layer; the first sail hit occludes the vertex by a weight that rises
    /// from 0 at 18 m to 1 at 2.7 m. The game then multiplies by the shadowing sail's hoist, so the occlusion here is per
    /// unit hoist: Occlusion[j, i] is the share of sail i's vertices sail j shadows, weighted. Done in one frame (a few
    /// hundred raycasts); the game spreads its own over frames.
    /// </summary>
    internal static class SailShadowMap
    {
        private const float MaxDistance = 18f;
        private const int ShadowLayerMask = 1 << 24;

        private static readonly AccessTools.FieldRef<Sail, SailShadowCol> ShadowColRef = AccessTools.FieldRefAccess<Sail, SailShadowCol>("shadowCol");

        internal static SailShadowCol ShadowCol(Sail sail) => sail != null ? ShadowColRef(sail) : null;

        /// <summary>Occlusion[j, i] for these sails (null entries are skipped), and how many sails had a shadow mesh.</summary>
        internal static double[,] Build(IList<Sail> sails, out int measured)
        {
            var occ = new double[sails.Count, sails.Count];
            measured = 0;
            foreach (int done in Fill(sails, occ))
                measured = done;
            return occ;
        }

        /// <summary>The same a sail at a time, for a caller that spreads it over frames: how many were measured so far.</summary>
        internal static IEnumerable<int> Fill(IList<Sail> sails, double[,] occ)
        {
            int n = sails.Count, measured = 0;
            var index = new Dictionary<Sail, int>();
            for (int i = 0; i < n; i++)
                if (sails[i] != null) index[sails[i]] = i;

            for (int i = 0; i < n; i++)
            {
                Vector3 up = -Wind.currentWind;
                if (up.sqrMagnitude < 1e-4f || !sails[i])
                    continue;
                up.Normalize();
                var col = ShadowCol(sails[i]);
                var mf = col != null ? col.GetComponent<MeshFilter>() : null;
                var mesh = mf != null ? mf.sharedMesh : null;
                if (mesh == null) continue;
                Vector3[] vertices = mesh.vertices;
                if (vertices.Length == 0) continue;
                measured++;
                var tf = col.transform;
                foreach (var v in vertices)
                {
                    var from = tf.TransformPoint(v);
                    if (!Physics.Raycast(from, up, out var hit, MaxDistance, ShadowLayerMask, QueryTriggerInteraction.Collide))
                        continue;
                    var other = hit.collider.GetComponent<SailShadowCol>();
                    var shadower = other != null ? other.GetSail() : null;
                    if (shadower == null || shadower == sails[i] || !index.TryGetValue(shadower, out int j))
                        continue;
                    occ[j, i] += Mathf.InverseLerp(MaxDistance, MaxDistance * 0.15f, hit.distance);
                }
                for (int j = 0; j < n; j++)
                    occ[j, i] /= vertices.Length;
                yield return measured;
            }
        }
    }
}
