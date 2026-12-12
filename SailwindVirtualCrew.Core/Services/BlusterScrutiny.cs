using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// A first officer seeing through a crewman's bluster (the gap between what they advertise and the truth) by
    /// sharing a watch with them. One whole game day counts when both kept the same day or night watch from the
    /// start of the day to its end, stayed aboard and off shore leave all day, and the officer was available (aboard,
    /// awake, not exhausted) at some point while sharing it. Ad-hoc crew make no progress; an officer never checks
    /// themselves but may check the other officer.
    ///
    /// Each level of removal (1, 2, 3 bluster) has its own progress, kept for good: an officer works on every level
    /// up to their cap at their rate, so a strong officer's work carries on from a weak one's, and the reverse. A
    /// level is removed when its progress is full; only the highest removed level counts, and it never goes back.
    /// Removal applies to every stat at once (each stat's bluster, up or down, shrinks by that much).
    ///
    /// Effective Wisdom (shore leave refreshment, a panic) counts: 1-2 nothing, 3 removes 1, 4 removes 2, 5 or more
    /// removes 3; up to 5 a level takes 21 days, at 6 it takes 14, at 7 or more 3.
    /// </summary>
    public static class BlusterScrutiny
    {
        /// <summary>The most bluster that can be removed (an advertised stat is at most 3 above the truth).</summary>
        public const int MaxRemoval = 3;

        /// <summary>Progress a level needs: a common multiple of 21, 14 and 3 days, so every rate is a whole number per day.</summary>
        public const int ProgressNeeded = 42;

        /// <summary>How much bluster an officer of this Wisdom can remove: 0 below 3, then Wisdom - 2, at most 3.</summary>
        public static int RemovalCap(int wisdom) => wisdom < 3 ? 0 : Math.Min(MaxRemoval, wisdom - 2);

        /// <summary>Days of shared watch an officer of this Wisdom needs for a level: 21, 14 at Wisdom 6, 3 at 7.</summary>
        public static int DaysNeeded(int wisdom) => wisdom >= 7 ? 3 : wisdom >= 6 ? 14 : 21;

        /// <summary>Progress one shared day adds to each level the officer can reach (0 when they can reach none).</summary>
        public static int ProgressPerDay(int wisdom) => RemovalCap(wisdom) == 0 ? 0 : ProgressNeeded / DaysNeeded(wisdom);

        /// <summary>
        /// What the crew can tell of a stat once <paramref name="removed"/> bluster is gone: the advertised value moved
        /// toward the truth by up to that much (an under-claim is caught too); the truth itself once all is removed.
        /// </summary>
        public static int Estimate(int advertised, int trueValue, int removed)
        {
            if (removed >= MaxRemoval)
                return trueValue;
            if (removed <= 0)
                return advertised;
            int bluster = advertised - trueValue;
            if (bluster > 0)
                return advertised - Math.Min(bluster, removed);
            if (bluster < 0)
                return advertised + Math.Min(-bluster, removed);
            return advertised;
        }

        /// <summary>
        /// <paramref name="days"/> shared days with an officer of <paramref name="wisdom"/>: progress on every level up
        /// to their cap. True if more bluster was removed.
        /// </summary>
        public static bool Credit(Crewman target, int wisdom, int days = 1)
        {
            if (target == null || days <= 0)
                return false;
            int step = ProgressPerDay(wisdom);
            int cap = RemovalCap(wisdom);
            for (int level = 1; level <= cap; level++)
                target.SetScrutinyProgress(level, target.ScrutinyProgress(level) + step * days);
            return target.UpdateBlusterRemoved();
        }

        /// <summary>
        /// Once a second: anyone off the active vessel or ashore has spoiled their day, and every available first
        /// officer on a watch is noted against each crewman aboard on the same watch (with the best Wisdom seen).
        /// </summary>
        public static void Observe(CrewRoster roster, Func<Crewman, bool> isAshore)
        {
            if (roster == null)
                return;
            isAshore = isAshore ?? (_ => false);
            foreach (var c in roster.All)
                if (!roster.IsAboard(c) || isAshore(c))
                    c.WatchDay.Spoil();

            var officers = roster.Members.Where(o => o.Role == ShipRole.ChiefOfficer && o.Shift != CrewShift.AdHoc
                                                     && roster.IsAvailable(o) && !isAshore(o)).ToList();
            if (officers.Count == 0)
                return;
            foreach (var c in roster.Members)
            {
                if (c.Shift == CrewShift.AdHoc || isAshore(c))
                    continue;
                foreach (var o in officers)
                    if (o != c && o.Shift == c.Shift)
                        c.WatchDay.SawOfficer(o.Id, o.Wisdom);
            }
        }

        /// <summary>
        /// A game day ended: everyone aboard who kept their watch all day gets a day's progress from the best officer
        /// who kept the same watch all day and was seen on it; then everyone starts the new day on their current
        /// watch. Returns the crew whose removed bluster went up.
        /// </summary>
        public static List<Crewman> EndDay(CrewRoster roster)
        {
            var removedMore = new List<Crewman>();
            if (roster == null)
                return removedMore;

            var credits = new List<KeyValuePair<Crewman, int>>();
            foreach (var c in roster.Members)
            {
                if (!KeptWatchAllDay(c))
                    continue;
                int best = 0;
                foreach (var seen in c.WatchDay.Officers)
                {
                    var o = roster.Members.FirstOrDefault(m => m.Id == seen.Key);
                    if (o == null || o == c || o.Role != ShipRole.ChiefOfficer || o.Shift != c.Shift || !KeptWatchAllDay(o))
                        continue;
                    best = Math.Max(best, seen.Value);
                }
                if (best > 0)
                    credits.Add(new KeyValuePair<Crewman, int>(c, best));
            }

            // Credited after every check, so an officer being checked in turn is judged on the day as it was.
            foreach (var credit in credits)
                if (Credit(credit.Key, credit.Value))
                    removedMore.Add(credit.Key);

            foreach (var c in roster.All)
                c.WatchDay.Begin(c.Shift);
            return removedMore;
        }

        /// <summary>
        /// Developer mode's view of a crewman's scrutiny: what is removed, each level's progress, and the day under way,
        /// e.g. "Bluster removed: 1/3   L1 42/42 (100%)   L2 20/42 (48%)   L3 20/42 (48%)\nToday: Day watch, best officer
        /// Wis 5". Two lines.
        /// </summary>
        public static string ProgressText(Crewman c)
        {
            if (c == null)
                return "";
            var levels = new List<string>();
            for (int level = 1; level <= MaxRemoval; level++)
            {
                int p = c.ScrutinyProgress(level);
                levels.Add("L" + level + " " + p + "/" + ProgressNeeded + " (" + (p * 100 / ProgressNeeded) + "%)");
            }
            var day = c.WatchDay;
            string today;
            if (day.Spoiled)
                today = "spoiled (off the vessel or ashore)";
            else if (day.StartShift == CrewShift.AdHoc || c.Shift != day.StartShift)
                today = "not counting (began on " + day.StartShift.DisplayName() + ", now " + c.Shift.DisplayName() + ")";
            else
                today = day.StartShift.DisplayName() + " watch, "
                        + (day.Officers.Count == 0 ? "no officer seen yet" : "best officer Wis " + day.Officers.Values.Max());
            return "Bluster removed: " + c.BlusterRemoved + "/" + MaxRemoval + "   " + string.Join("   ", levels.ToArray())
                   + "\nToday: " + today;
        }

        private static bool KeptWatchAllDay(Crewman c) =>
            c.Shift != CrewShift.AdHoc && c.Shift == c.WatchDay.StartShift && !c.WatchDay.Spoiled;
    }

    /// <summary>One crewman's current game day, for <see cref="BlusterScrutiny"/>: the watch they began it on, whether
    /// they left the vessel or went ashore, and the first officers seen sharing their watch (best Wisdom by id).</summary>
    public sealed class WatchDayRecord
    {
        public CrewShift StartShift { get; private set; }
        public bool Spoiled { get; private set; }
        public Dictionary<string, int> Officers { get; } = new Dictionary<string, int>();

        public WatchDayRecord(CrewShift startShift) { StartShift = startShift; }

        public void Begin(CrewShift shift)
        {
            StartShift = shift;
            Spoiled = false;
            Officers.Clear();
        }

        public void Spoil() => Spoiled = true;

        public void SawOfficer(string officerId, int wisdom)
        {
            if (string.IsNullOrEmpty(officerId))
                return;
            if (!Officers.TryGetValue(officerId, out int seen) || wisdom > seen)
                Officers[officerId] = wisdom;
        }

        /// <summary>Restores a saved day.</summary>
        public void Restore(CrewShift startShift, bool spoiled, IDictionary<string, int> officers)
        {
            Begin(startShift);
            Spoiled = spoiled;
            if (officers != null)
                foreach (var pair in officers)
                    SawOfficer(pair.Key, pair.Value);
        }
    }
}
