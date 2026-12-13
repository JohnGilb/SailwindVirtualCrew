using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The ground of the landmasses near an island that its own survey leaves out, read as they lie now: other islands, wherever
    /// another mod has moved them, and the shared bed of Fire Fish Lagoon, whose shoals belong to no island. Main thread.
    /// </summary>
    internal static class NeighbouringGround
    {
        private const float Cell = 5f, Floor = -50f;
        /// <summary>Metres round the survey and the ship to look over.</summary>
        private const float Margin = 400f;
        /// <summary>Large grounds are sounded every so many cells, and closely only where they come up towards this.</summary>
        private const int Coarse = 4;
        private const float LargeGround = 300f, Deep = -12f;
        private const int GroundLayer = 14;
        private static readonly FieldInfo InitialHeight = AccessTools.Field(typeof(IslandHorizon), "initialHeight");

        /// <summary>Null when nothing else is near. Heights are to the survey's datum.</summary>
        internal static IslandSurvey Read(IslandHorizon island, IslandSurvey survey, Vector2 ship, float groundLowered)
        {
            var origin = island.transform.position;
            float x0 = Mathf.Min(survey.X0, ship.x) - Margin, z0 = Mathf.Min(survey.Z0, ship.y) - Margin;
            float x1 = Mathf.Max(survey.X0 + (survey.Nx - 1) * survey.Cell, ship.x) + Margin;
            float z1 = Mathf.Max(survey.Z0 + (survey.Nz - 1) * survey.Cell, ship.y) + Margin;
            x0 = Mathf.Floor(x0 / Cell) * Cell;
            z0 = Mathf.Floor(z0 / Cell) * Cell;
            IslandSurvey around = null;
            foreach (var other in Object.FindObjectsOfType<IslandHorizon>())
            {
                if (other == island) continue;
                // Landmasses sink with distance; their ground is read as high as it stands close to.
                float sunk = InitialHeight?.GetValue(other) is float height ? height - other.transform.localPosition.y : 0f;
                float datum = sunk - SimpleTidesBridge.DefaultSeaLevel() + groundLowered;
                foreach (var ground in Grounds(other))
                {
                    var b = ground.bounds;
                    if (b.max.y + datum < Deep || b.max.x < origin.x + x0 || b.min.x > origin.x + x1 || b.max.z < origin.z + z0 || b.min.z > origin.z + z1)
                        continue;
                    if (around == null)
                    {
                        int nx = Mathf.CeilToInt((x1 - x0) / Cell) + 1, nz = Mathf.CeilToInt((z1 - z0) / Cell) + 1;
                        around = new IslandSurvey { X0 = x0, Z0 = z0, Nx = nx, Nz = nz, Heights = Enumerable.Repeat(float.NaN, nx * nz).ToArray() };
                        around.Meta.cell = Cell;
                        around.Meta.seabed_floor = Floor;
                    }
                    Sound(around, ground, origin, datum);
                }
            }
            return around;
        }

        private static IEnumerable<Collider> Grounds(IslandHorizon island) =>
            island.GetComponentsInChildren<Collider>().Where(c => c && c.enabled && !c.isTrigger
                && (c.gameObject.layer == GroundLayer || IslandSurveyCapture.IsRock(c)));

        private static void Sound(IslandSurvey s, Collider ground, Vector3 origin, float datum)
        {
            var b = ground.bounds;
            int i0 = Mathf.Max(0, Mathf.FloorToInt((b.min.x - origin.x - s.X0) / Cell)), i1 = Mathf.Min(s.Nx - 1, Mathf.CeilToInt((b.max.x - origin.x - s.X0) / Cell));
            int j0 = Mathf.Max(0, Mathf.FloorToInt((b.min.z - origin.z - s.Z0) / Cell)), j1 = Mathf.Min(s.Nz - 1, Mathf.CeilToInt((b.max.z - origin.z - s.Z0) / Cell));
            float top = b.max.y + 5f, reach = b.size.y + 10f;

            float At(int i, int j)
            {
                var ray = new Ray(new Vector3(origin.x + s.X0 + i * Cell, top, origin.z + s.Z0 + j * Cell), Vector3.down);
                return ground.Raycast(ray, out var hit, reach) ? hit.point.y + datum : Floor;
            }
            void Note(int i, int j, float h)
            {
                int k = j * s.Nx + i;
                if (h > Floor && !(s.Heights[k] >= h)) s.Heights[k] = h;
            }

            if (Mathf.Max(b.size.x, b.size.z) < LargeGround)
            {
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                        Note(i, j, At(i, j));
                return;
            }
            int across = (i1 - i0) / Coarse + 2, down = (j1 - j0) / Coarse + 2;
            var coarse = new float[across, down];
            for (int v = 0; v < down; v++)
                for (int u = 0; u < across; u++)
                    coarse[u, v] = At(i0 + u * Coarse, j0 + v * Coarse);
            for (int v = 0; v + 1 < down; v++)
                for (int u = 0; u + 1 < across; u++)
                {
                    if (Mathf.Max(coarse[u, v], coarse[u + 1, v], coarse[u, v + 1], coarse[u + 1, v + 1]) < Deep) continue;
                    for (int j = j0 + v * Coarse; j <= Mathf.Min(j1, j0 + (v + 1) * Coarse); j++)
                        for (int i = i0 + u * Coarse; i <= Mathf.Min(i1, i0 + (u + 1) * Coarse); i++)
                            if (float.IsNaN(s.Heights[j * s.Nx + i])) Note(i, j, At(i, j));
                }
        }
    }
}
