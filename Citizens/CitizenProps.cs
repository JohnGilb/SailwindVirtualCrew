using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Things citizens carry: the meshes of a game item copied under a plain object. No item script, no collider, no
    /// physics, so nothing the game (or the player, or the crew) could take for cargo.
    /// </summary>
    internal static class CitizenProps
    {
        /// <summary>Crates and casks one person can carry, by size (across the arms, up, away from the body).</summary>
        private static readonly Vector3 LargestCrate = new Vector3(1.15f, 0.65f, 0.75f);
        private const float SmallestCrate = 0.28f;

        /// <summary>A copy of the prefab's meshes, upright under <paramref name="parent"/>; null when it has none. Bounds are in the copy's space.</summary>
        internal static Transform Copy(GameObject prefab, Transform parent, string label, out Bounds bounds)
        {
            bounds = new Bounds();
            var pieces = prefab ? Pieces(prefab) : null;
            if (pieces == null || pieces.Count == 0)
                return null;
            var root = new GameObject("VC_CitizenItem_" + label).transform;
            root.SetParent(parent, false);
            // Prefabs lie as they were last placed; the item's own up is what counts.
            Matrix4x4 toItem = Matrix4x4.TRS(prefab.transform.position, prefab.transform.rotation, Vector3.one).inverse;
            bool first = true;
            foreach (var r in pieces)
            {
                var mesh = r.GetComponent<MeshFilter>().sharedMesh;
                Matrix4x4 m = toItem * r.transform.localToWorldMatrix;
                var piece = new GameObject("VC_CitizenItemPiece");
                piece.transform.SetParent(root, false);
                piece.transform.localPosition = m.GetColumn(3);
                piece.transform.localRotation = m.rotation;
                piece.transform.localScale = m.lossyScale;
                piece.AddComponent<MeshFilter>().sharedMesh = mesh;
                piece.AddComponent<MeshRenderer>().sharedMaterials = r.sharedMaterials;
                var b = TransformBounds(m, mesh.bounds);
                if (first) bounds = b; else bounds.Encapsulate(b);
                first = false;
            }
            return root;
        }

        private static List<MeshRenderer> Pieces(GameObject prefab) =>
            prefab.GetComponentsInChildren<MeshRenderer>(true)
                .Where(r => r.enabled && r.gameObject.activeSelf && r.GetComponent<MeshFilter>() && r.GetComponent<MeshFilter>().sharedMesh
                    && r.name.IndexOf("liquid", System.StringComparison.OrdinalIgnoreCase) < 0)
                .ToList();

        private static Bounds TransformBounds(Matrix4x4 m, Bounds b)
        {
            var result = new Bounds(m.MultiplyPoint3x4(b.center), Vector3.zero);
            for (int i = 0; i < 8; i++)
                result.Encapsulate(m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents,
                    new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
            return result;
        }

        /// <summary>The game's cargo a person can carry, one prefab per mesh.</summary>
        internal static List<GameObject> CratePrefabs()
        {
            var found = new List<GameObject>();
            var seen = new HashSet<Mesh>();
            var directory = PrefabsDirectory.instance != null ? PrefabsDirectory.instance.directory : null;
            if (directory == null)
                return found;
            foreach (var prefab in directory)
            {
                if (!prefab || !prefab.GetComponent<Good>())
                    continue;
                var pieces = Pieces(prefab);
                if (pieces.Count != 1)
                    continue;
                var filter = pieces[0].GetComponent<MeshFilter>();
                Vector3 size = Vector3.Scale(filter.sharedMesh.bounds.size, pieces[0].transform.lossyScale);
                if (size.x <= LargestCrate.x && size.y <= LargestCrate.y && size.z <= LargestCrate.z
                    && Mathf.Min(size.x, Mathf.Min(size.y, size.z)) >= SmallestCrate && seen.Add(filter.sharedMesh))
                    found.Add(prefab);
            }
            return found;
        }
    }
}
