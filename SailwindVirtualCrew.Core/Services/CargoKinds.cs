using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>The kinds of cargo a part of the cargo area can be told not to take. A piece may be none of them, or several.</summary>
    [Flags]
    public enum CargoKinds
    {
        None = 0,
        /// <summary>Dense goods, from the one the player chose up (<see cref="HeavyCargo"/>).</summary>
        Heavy = 1,
        /// <summary>Goods that Economy Overhaul's water damage spoils.</summary>
        WaterSensitive = 2,
        /// <summary>Anything that isn't trade goods: food, tools, furniture.</summary>
        Loose = 4,
    }

    /// <summary>A type of trade goods and how heavy it is for its size.</summary>
    public sealed class CargoDensity
    {
        public readonly string Name;
        /// <summary>Pounds per cubic metre.</summary>
        public readonly float Density;

        public CargoDensity(string name, float density)
        {
            Name = name ?? "";
            Density = density;
        }
    }

    /// <summary>
    /// Which goods are heavy: the player names the least dense one that is (Cargo.HeavyStartsAt), and all as dense as it or
    /// denser are heavy too. By name, as every player's goods differ with their mods.
    /// </summary>
    public static class HeavyCargo
    {
        public const string DefaultStartsAt = "sculptures";

        /// <summary>
        /// The line when the good the player named isn't in the game (its mod is gone): about where sculptures are (146
        /// pounds per cubic metre in 1.0.7; copper is 280, sulfur 120).
        /// </summary>
        public const float FallbackDensity = 140f;

        /// <summary>Densest first, and by name among equals.</summary>
        public static List<CargoDensity> Sorted(IEnumerable<CargoDensity> goods) =>
            goods.OrderByDescending(g => g.Density).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>The density heavy starts at. Two goods of the same name: the lighter, so that both are heavy.</summary>
        public static float Line(IEnumerable<CargoDensity> goods, string startsAt)
        {
            string name = (startsAt ?? "").Trim();
            float line = float.MaxValue;
            foreach (var good in goods)
                if (string.Equals(good.Name, name, StringComparison.OrdinalIgnoreCase))
                    line = Math.Min(line, good.Density);
            return line < float.MaxValue ? line : FallbackDensity;
        }
    }
}
