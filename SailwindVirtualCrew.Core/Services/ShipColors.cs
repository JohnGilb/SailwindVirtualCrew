namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Whose colors a ship flies, by her home: "Aestrin". A port flies those of its waters (the game's local map; with
    /// Scrambled Seas on, its island groups are the same ones); a port on no local map flies its own (Chronos, Happy Bay).
    /// </summary>
    public static class ShipColors
    {
        /// <param name="localMap">The port's LocalMap (alankh, emerald, medi, lagoon, none).</param>
        /// <param name="region">The port's PortRegion (alankh, emerald, medi).</param>
        public static string Of(string localMap, string region, string portName)
        {
            switch ((localMap ?? "").ToLowerInvariant())
            {
                case "lagoon": return "Fire Fish";
                // A modded port may leave its local map at the first one, Al'Ankh, wherever it is.
                case "alankh": return Same(region, "alankh") ? "Al'Ankh" : portName;
                case "emerald": return "Emerald";
                case "medi": return "Aestrin";
                default: return portName;
            }
        }

        /// <summary>The colors of a region by the game's index; null for none (-1: an independent).</summary>
        public static string OfRegion(int region)
        {
            switch (region)
            {
                case 0: return "Al'Ankh";
                case 1: return "Emerald";
                case 2: return "Aestrin";
                default: return null;
            }
        }

        private static bool Same(string a, string b) => string.Equals(a, b, System.StringComparison.OrdinalIgnoreCase);
    }
}
