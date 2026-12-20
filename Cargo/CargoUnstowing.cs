using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Where cargo is stowed, in the terms the packing solver stows it by (its level, its layer, how near the end the
    /// stowing starts from), so that it can be taken out again in reverse (<see cref="CargoSelling"/>).
    /// </summary>
    internal static class CargoUnstowing
    {
        internal static Dictionary<ShipItem, StowedPlace> Places(IList<ShipItem> cargo)
        {
            var places = new Dictionary<ShipItem, StowedPlace>();
            var context = CrewBoatContextResolver.Resolve();
            if (context == null)
                return cargo.ToDictionary(i => i, i => default(StowedPlace));

            var boxes = new Dictionary<ShipItem, Bounds>();
            var sides = new Dictionary<ShipItem, float>();
            foreach (var item in cargo)
            {
                if (!CargoPackingSolver.TryGetStowedBounds(item, context.WalkCol, out Bounds box, out float side))
                    box = new Bounds(context.WorldBoat.InverseTransformPoint(item.transform.position), Vector3.zero);
                boxes[item] = box;
                sides[item] = side;
            }

            var area = CargoAreaPainter.GetActiveArea();
            bool painted = area != null && area.RunCount > 0;
            // With nothing painted there are no levels to go by: cargo on deck just counts as many layers up.
            float lowest = boxes.Count > 0 ? boxes.Values.Min(b => b.min.y) : 0f;
            Vector3 start = CargoPackingSolver.ResolveFillAxis(context);
            foreach (var item in cargo)
            {
                var box = boxes[item];
                int level = painted ? area.LevelOfCargo(box.center, box.min.y) : 0;
                places[item] = new StowedPlace
                {
                    Level = level,
                    // In its shortest side, however it is turned: anything on top of its like is then always a layer up.
                    Layer = CargoStowLayers.Layer(box.min.y - (painted ? area.GetLevelFloor(level) : lowest), sides[item]),
                    TowardsStart = Vector3.Dot(box.center, start),
                };
            }
            return places;
        }
    }
}
