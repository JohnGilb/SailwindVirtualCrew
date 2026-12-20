using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>Where the crew posted to another of the Captain's ships are seen aboard her (docs/Flotilla.md, Her crew aboard).</summary>
    public static class RemoteCrewRules
    {
        /// <summary>They are drawn this near the Captain, and taken away again a little further off (metres).</summary>
        public const float ShownWithin = 400f, GoneBeyond = 450f;

        /// <summary>
        /// Who of <paramref name="role"/> stands at their post now: one of the watch, else anyone with that role. Null: nobody.
        /// Her posts are kept while she is under way; made fast or at anchor everyone rests.
        /// </summary>
        public static Crewman AtPost(IEnumerable<Crewman> posted, ShipRole role, bool underWay, float localHour)
        {
            if (!underWay || posted == null)
                return null;
            var watch = CrewRoster.ActiveShift(localHour);
            return posted.Where(c => c != null && c.Role == role).OrderBy(c => c.Shift == watch ? 0 : 1).FirstOrDefault();
        }

        /// <summary>Under way: going in or out of a berth with her lines ashore still counts, and so does lying to.</summary>
        public static bool UnderWay(bool hasOrders, bool docking, bool moored, bool anchored) => hasOrders && (docking || !moored && !anchored);
    }
}
