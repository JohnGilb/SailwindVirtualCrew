using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>An island marked on a chart the Captain has: by its scene index, as the chart letters it.</summary>
    public sealed class PrintedIsland
    {
        public int Index;
        public string Name;
        /// <summary>The world map names it against its own grid: the position is exact. Else it is good to <see cref="PrintedCharts.ZoneDegrees"/>.</summary>
        public bool Exact;
    }

    /// <summary>
    /// What the game's own charts say of where islands lie, read off their art (game 1.0.7). Only the world map has a
    /// graticule: it gives the islands it names exactly. The regional maps have none, so they say something only beside a
    /// world map to lay them on, and only roughly. The maps of Fire Fish Lagoon (119), which the world map doesn't show,
    /// Saffron Island (139) and Mirage Mountain (165) are deliberately left out.
    /// </summary>
    public static class PrintedCharts
    {
        public const int WorldMap = 115, AlAnkhMap = 116, EmeraldMap = 117, AestrinMap = 118;
        /// <summary>How far (degrees) an island may lie from its mark on a regional map.</summary>
        public const double ZoneDegrees = 0.1;

        private static readonly Dictionary<int, string> World = new Dictionary<int, string>
        {
            { 15, "Fort Aestrin" }, { 17, "Mount Malefic" }, { 18, "Happy Bay" }, { 12, "New Port" }, { 9, "Dragon Cliffs" },
            { 1, "Gold Rock City" }, { 20, "Oasis" },
        };

        private static readonly Dictionary<int, Dictionary<int, string>> Regional = new Dictionary<int, Dictionary<int, string>>
        {
            { AlAnkhMap, new Dictionary<int, string>
            {
                { 1, "Gold Rock City" }, { 2, "Al'Nilem" }, { 3, "Neverdin" }, { 4, "Albacore Town" }, { 5, "Isle of Clear Mind" },
                { 6, "Lion's Fang" }, { 7, "Alchemist's Island" }, { 8, "Al'Ankh Academy" }, { 40, "Old Ankh Town" },
            } },
            { EmeraldMap, new Dictionary<int, string>
            {
                { 9, "Dragon Cliffs" }, { 10, "Sanctuary" }, { 11, "Crab Beach" }, { 12, "New Port" }, { 13, "Sage Hills" },
                { 22, "Serpent Isle" }, { 37, "Dead Cove" }, { 38, "Turtle Island" }, { 39, "Pondering Peak" },
            } },
            { AestrinMap, new Dictionary<int, string>
            {
                { 15, "Fort Aestrin" }, { 16, "Sunspire" }, { 17, "Mount Malefic" }, { 19, "Eastwind" }, { 21, "Siren Song" },
                { 23, "Oracle" }, { 33, "Firefly Grotto" }, { 34, "Aestra Abbey" }, { 35, "Fey Valley" },
            } },
        };

        /// <summary>The islands these charts (by prefab index) place. None without a world map.</summary>
        public static List<PrintedIsland> Places(ICollection<int> charts)
        {
            var result = new List<PrintedIsland>();
            if (!charts.Contains(WorldMap)) return result;
            foreach (var kv in World)
                result.Add(new PrintedIsland { Index = kv.Key, Name = kv.Value, Exact = true });
            foreach (var map in Regional)
                if (charts.Contains(map.Key))
                    foreach (var kv in map.Value)
                        if (!World.ContainsKey(kv.Key))
                            result.Add(new PrintedIsland { Index = kv.Key, Name = kv.Value });
            return result;
        }
    }
}
