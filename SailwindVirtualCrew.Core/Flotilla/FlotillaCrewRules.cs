using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    public enum ShipSize { Small, Medium, Large }

    /// <summary>
    /// What crew a ship needs to sail on her own and to answer the Captain's orders (docs/Flotilla.md, Crew). Small and
    /// medium ships answer only by day unless they carry more; a large ship's crew is enough for both watches.
    /// </summary>
    public static class FlotillaCrewRules
    {
        /// <summary>How near another of the Captain's ships must be to be ordered, or to take on crew (metres).</summary>
        public const float ReachMetres = 2000f;

        // A hull known by name; anything else goes by the size in her name, then by her mass.
        private static readonly Dictionary<string, ShipSize> Sizes = new Dictionary<string, ShipSize>(StringComparer.OrdinalIgnoreCase)
        {
            { "dhow", ShipSize.Small },
            { "cog", ShipSize.Small },
            { "kakam", ShipSize.Small },
            { "sanbuq", ShipSize.Medium },
            { "brig", ShipSize.Medium },
            { "junk", ShipSize.Medium },
            { "baghlah", ShipSize.Large },
            { "jong", ShipSize.Large },
            { "clipper", ShipSize.Large },
            { "dinghy cutter", ShipSize.Small },
        };

        // Between the stock hulls' own masses (kg).
        private const float MediumFromMass = 3500f, LargeFromMass = 10000f;

        /// <param name="objectName">Her scene object's name ("BOAT medi small (40)").</param>
        /// <param name="mass">Her own mass in kg, for a hull whose name says nothing; 0: unknown.</param>
        public static ShipSize SizeOf(string objectName, float mass = 0f)
        {
            string type = VesselNames.Spoken(objectName);
            if (Sizes.TryGetValue(type, out var size))
                return size;
            foreach (string word in type.Split(' '))
                if (Enum.TryParse(word, true, out ShipSize named) && Enum.IsDefined(typeof(ShipSize), named) && !char.IsDigit(word[0]))
                    return named;
            return mass >= LargeFromMass ? ShipSize.Large : mass >= MediumFromMass ? ShipSize.Medium : ShipSize.Small;
        }

        /// <summary>The fewest of each role she needs to sail and answer orders by day, or at night too.</summary>
        public static IReadOnlyList<KeyValuePair<ShipRole, int>> Needs(ShipSize size, bool night = false)
        {
            switch (size)
            {
                case ShipSize.Small:
                    return List(pilots: night ? 2 : 1, navigators: 1, lookouts: 0, officers: 0, quartermasters: 0, deckhands: night ? 2 : 1);
                case ShipSize.Medium:
                    return List(pilots: night ? 2 : 1, navigators: 1, lookouts: 1, officers: 1, quartermasters: 1, deckhands: night ? 6 : 3);
                default:
                    return List(pilots: 2, navigators: 1, lookouts: 2, officers: 2, quartermasters: 1, deckhands: 8);
            }
        }

        private static List<KeyValuePair<ShipRole, int>> List(int pilots, int navigators, int lookouts, int officers, int quartermasters, int deckhands) =>
            new[]
            {
                new KeyValuePair<ShipRole, int>(ShipRole.Pilot, pilots),
                new KeyValuePair<ShipRole, int>(ShipRole.Navigator, navigators),
                new KeyValuePair<ShipRole, int>(ShipRole.ChiefOfficer, officers),
                new KeyValuePair<ShipRole, int>(ShipRole.Lookout, lookouts),
                new KeyValuePair<ShipRole, int>(ShipRole.Quartermaster, quartermasters),
                new KeyValuePair<ShipRole, int>(ShipRole.Deckhand, deckhands),
            }.Where(n => n.Value > 0).ToList();

        /// <summary>The roles she is short of and by how many; empty: crewed.</summary>
        public static List<KeyValuePair<ShipRole, int>> Missing(ShipSize size, IEnumerable<ShipRole> crew, bool night = false)
        {
            var aboard = (crew ?? Enumerable.Empty<ShipRole>()).ToList();
            return Needs(size, night)
                .Select(n => new KeyValuePair<ShipRole, int>(n.Key, n.Value - aboard.Count(r => r == n.Key)))
                .Where(n => n.Value > 0)
                .ToList();
        }

        /// <summary>Whether she takes an order at this hour; if not, <paramref name="reason"/> is for the Captain.</summary>
        public static bool Answers(ShipSize size, IEnumerable<ShipRole> crew, float localHour, string shipName, out string reason)
        {
            reason = null;
            var aboard = (crew ?? Enumerable.Empty<ShipRole>()).ToList();
            var missing = Missing(size, aboard);
            if (missing.Count > 0)
                reason = shipName + " needs " + Describe(missing) + ".";
            else if (CrewRoster.ActiveShift(localHour) == CrewShift.Night && Missing(size, aboard, night: true).Count > 0)
                reason = "Nobody is on watch aboard " + shipName + " until six.";
            return reason == null;
        }

        private static readonly string[] Numbers = { "no", "a", "two", "three", "four", "five", "six", "seven", "eight" };

        /// <summary>"a pilot, a navigator and two deckhands".</summary>
        public static string Describe(IEnumerable<KeyValuePair<ShipRole, int>> roles)
        {
            var parts = roles.Select(r =>
                (r.Value < Numbers.Length ? Numbers[r.Value] : r.Value.ToString()) + " " + RoleName(r.Key) + (r.Value == 1 ? "" : "s")).ToList();
            if (parts.Count == 0)
                return "nobody";
            return parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1).ToArray()) + " and " + parts[parts.Count - 1];
        }

        private static string RoleName(ShipRole role) => role == ShipRole.ChiefOfficer ? "First Officer" : role.ToString().ToLowerInvariant();

        /// <summary>Of the spare hands, those who would fill what she is short of (in hiring order, no more than needed).</summary>
        public static List<Crewman> Fill(ShipSize size, IEnumerable<Crewman> posted, IEnumerable<Crewman> spare)
        {
            var hands = spare.Where(c => c != null).ToList();
            return Missing(size, posted.Select(c => c.Role))
                .SelectMany(n => hands.Where(c => c.Role == n.Key).Take(n.Value))
                .ToList();
        }
    }
}
