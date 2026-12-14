using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>What a port's people call each other. None is in the crew's name pool, so a hail is never taken for a crewman's.</summary>
    public static class CitizenNames
    {
        private static readonly string[] Men =
        {
            "Anselm", "Bertram", "Corvin", "Dunstan", "Edric", "Faris", "Garrick", "Hamo", "Idris", "Jory",
            "Kasim", "Lucan", "Milo", "Nils", "Osric", "Piers", "Rafe", "Samir", "Tavish", "Yusuf",
        };

        private static readonly string[] Women =
        {
            "Agnes", "Bryony", "Clemence", "Dilara", "Edith", "Farah", "Gisela", "Hester", "Ines", "Johanna",
            "Katrin", "Leila", "Maud", "Nadia", "Orla", "Philippa", "Rosalind", "Safiya", "Tamsin", "Yvette",
        };

        public static IReadOnlyList<string> For(bool female) => female ? Women : Men;
    }
}
