using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The ship's crew and the rules about them (architecture step 6): who is available for work, the freshest of a
    /// role, the first officer's limits and stat effect, watches (which needs a first officer) and when off-watch crew
    /// should turn in, stamina drain, and drawing recruits' names. Posts, tasks and beds are the caller's.
    /// </summary>
    public sealed class CrewRoster
    {
        public const int MaxFirstOfficers = 2;
        /// <summary>Off watch below this share of their energy, crew turn in.</summary>
        public const float OffShiftSleepStaminaRatio = 0.8f;
        /// <summary>A sleeping navigator is woken for a reading from this share of their energy.</summary>
        public const float NavigatorWakeStaminaRatio = 0.33f;

        public static readonly string[] NamePool =
        {
            "Tobias", "Margot", "Fletcher", "Isolde", "Crispin", "Rowena",
            "Aldric", "Sybil", "Oswin", "Heloise", "Gareth", "Mira",
            "Leofric", "Petra", "Hadwin", "Cecily", "Wulfric", "Aveline",
            "Godwin", "Elspeth", "Thurstan", "Mathilda", "Eadric", "Beatrix"
        };

        // The female names among the pool and the starting crew. A crewman with one gets a female body by default
        // (the player can change it in the appearance editor).
        private static readonly HashSet<string> FemaleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Margot", "Isolde", "Rowena", "Sybil", "Heloise", "Mira",
            "Petra", "Cecily", "Aveline", "Elspeth", "Mathilda", "Beatrix",
            "Margit"
        };

        private readonly Random _rng;

        public CrewRoster(Random rng)
        {
            _rng = rng ?? throw new ArgumentNullException(nameof(rng));
        }

        /// <summary>
        /// Everyone on the payroll, in hiring order, whichever vessel they serve on. Pay, saving, hiring limits and
        /// the roster's own lists read this; add and remove crew through <see cref="Add"/> and <see cref="Remove"/>.
        /// </summary>
        public List<Crewman> All { get; } = new List<Crewman>();

        /// <summary>
        /// The crew aboard the active vessel, in hiring order: <see cref="All"/> less those the player stood down for
        /// it (Ship Management). Live: the manager's <c>Crew</c>, which every crew system works from, so crew left off
        /// a vessel are frozen while it is active. Rebuilt by <see cref="RefreshAboard"/>.
        /// </summary>
        public List<Crewman> Members { get; } = new List<Crewman>();

        private Func<Crewman, bool> _isAboard;

        /// <summary>Sets which crew serve on the active vessel (null: everyone) and rebuilds <see cref="Members"/>.</summary>
        public List<Crewman> SetAboardFilter(Func<Crewman, bool> isAboard)
        {
            _isAboard = isAboard;
            return RefreshAboard();
        }

        public bool IsAboard(Crewman crewman) => crewman != null && Members.Contains(crewman);

        /// <summary>
        /// Rebuilds <see cref="Members"/> from <see cref="All"/> and the filter. Returns the crew who were aboard and
        /// no longer are (the caller releases their tasks and posts).
        /// </summary>
        public List<Crewman> RefreshAboard()
        {
            AdoptAdded();
            var left = new List<Crewman>();
            var aboard = All.Where(c => c != null && (_isAboard == null || _isAboard(c))).ToList();
            if (aboard.SequenceEqual(Members))
                return left; // unchanged: the list is left alone, so anyone walking it is undisturbed
            foreach (var c in Members)
                if (!aboard.Contains(c))
                    left.Add(c);
            Members.Clear();
            Members.AddRange(aboard);
            return left;
        }

        private readonly List<Crewman> _adopted = new List<Crewman>();

        // Another mod put someone straight into Members (Economy Overhaul's trade office hires this way): without a place
        // on the roster they would go unpaid and unsaved, and be gone at the next refresh.
        private void AdoptAdded()
        {
            for (int i = 0; i < Members.Count; i++)
                if (Members[i] != null && !All.Contains(Members[i]))
                {
                    All.Add(Members[i]);
                    _adopted.Add(Members[i]);
                }
        }

        /// <summary>
        /// Puts on the roster anyone another mod added straight to <see cref="Members"/>, and returns those taken on since
        /// the last call: the caller brings them aboard as it does its own hires.
        /// </summary>
        public List<Crewman> TakeAdopted()
        {
            AdoptAdded();
            if (_adopted.Count == 0)
                return _adopted;
            var taken = _adopted.ToList();
            _adopted.Clear();
            return taken;
        }

        /// <summary>Joins the roster (and comes aboard unless the filter leaves them off the active vessel).</summary>
        public void Add(Crewman crewman)
        {
            if (crewman == null || All.Contains(crewman))
                return;
            All.Add(crewman);
            RefreshAboard();
        }

        /// <summary>Leaves the roster (and the vessel).</summary>
        public bool Remove(Crewman crewman)
        {
            bool removed = All.Remove(crewman);
            Members.Remove(crewman);
            return removed;
        }

        public void Clear()
        {
            All.Clear();
            Members.Clear();
            _adopted.Clear();
        }

        // ------------------------------------------------------------------ availability

        /// <summary>Aboard, not exhausted and not resting.</summary>
        public bool IsAvailable(Crewman crewman) =>
            crewman != null && Members.Contains(crewman) && !crewman.IsExhausted && !(crewman.CurrentTask?.IsRest ?? false);

        /// <summary>Available and free of tasks.</summary>
        public bool IsAssignable(Crewman crewman) => IsAvailable(crewman) && !crewman.IsOccupied;

        /// <summary>The assignable crewman of the role with the most energy left (by share), optionally filtered.</summary>
        public Crewman Freshest(ShipRole role, Func<Crewman, bool> also = null) =>
            Members.Where(c => c.Role == role && IsAssignable(c) && (also == null || also(c)))
                .OrderByDescending(c => (float)c.CurrentStamina / c.MaxStamina)
                .FirstOrDefault();

        // ------------------------------------------------------------------ first officers

        private Func<Crewman, string> _postedTo;
        private Func<string> _flagship;

        /// <summary>
        /// Crew can be posted to one of the Captain's ships (docs/Flotilla.md). <paramref name="postedTo"/> gives a
        /// crewman's ship (null: with the Captain, serving on whichever is active), <paramref name="flagship"/> the active one.
        /// </summary>
        public void SetPostings(Func<Crewman, string> postedTo, Func<string> flagship)
        {
            _postedTo = postedTo;
            _flagship = flagship;
        }

        /// <summary>With the Captain, or posted to the active vessel: not away on another ship.</summary>
        public bool IsWithFlagship(Crewman crewman)
        {
            string ship = crewman == null ? null : _postedTo?.Invoke(crewman);
            return ship == null || ship == _flagship?.Invoke();
        }

        /// <summary>Everyone on the roster but those away on another ship. They share in what the Captain sells.</summary>
        public IEnumerable<Crewman> WithFlagship => All.Where(IsWithFlagship);

        // Over everyone with the flagship, aboard or not: the watches an officer keeps are not wiped when they are left
        // off a vessel (crew off the active vessel are frozen as they were). One posted to another ship keeps her watches.
        public bool HasFirstOfficer => FirstOfficerCount > 0;
        public int FirstOfficerCount => All.Count(c => c.Role == ShipRole.ChiefOfficer && IsWithFlagship(c));

        /// <summary>Whether this crewman may join the flagship as far as her numbers go (no more than two first officers).</summary>
        public bool CanJoin(ShipRole role, out string reason) => CanJoin(role, null, out reason);

        /// <summary>The same for any of the Captain's ships (null: the flagship).</summary>
        public bool CanJoin(ShipRole role, string ship, out string reason)
        {
            reason = null;
            if (role != ShipRole.ChiefOfficer)
                return true;
            bool flagship = ship == null || ship == _flagship?.Invoke();
            int officers = flagship ? FirstOfficerCount
                : All.Count(c => c.Role == ShipRole.ChiefOfficer && _postedTo?.Invoke(c) == ship);
            if (officers >= MaxFirstOfficers)
                reason = flagship ? "No more than two First Officers may be aboard." : "No more than two First Officers may serve on one ship.";
            return reason == null;
        }

        /// <summary>Available first officers lend (or cost) the rest of the crew their charisma above 3; the weakest one counts.</summary>
        public int FirstOfficerStatModifier(Crewman target)
        {
            if (target == null || target.Role == ShipRole.ChiefOfficer || !Members.Contains(target))
                return 0;
            // Asked for with every stat: no lists made for it.
            int? weakest = null;
            foreach (var c in Members)
                if (c.Role == ShipRole.ChiefOfficer && IsAvailable(c) && !(weakest <= c.BaseCharisma - 3))
                    weakest = c.BaseCharisma - 3;
            return weakest ?? 0;
        }

        // ------------------------------------------------------------------ watches

        public bool CanSetShift(CrewShift shift) => shift == CrewShift.AdHoc || HasFirstOfficer;

        /// <summary>Puts a crewman on a watch; day and night watches need a first officer aboard.</summary>
        public bool SetShift(Crewman crewman, CrewShift shift)
        {
            if (crewman == null || !CanSetShift(shift))
                return false;
            crewman.SetShift(shift);
            if (shift == CrewShift.AdHoc)
                crewman.SetShiftSleepPending(false);
            return true;
        }

        /// <summary>Without a first officer nobody with the flagship keeps a watch. Crew posted to other ships keep theirs.</summary>
        public void ResetShiftsToAdHoc()
        {
            foreach (var crewman in All.Where(IsWithFlagship))
            {
                crewman.SetShift(CrewShift.AdHoc);
                crewman.SetShiftSleepPending(false);
            }
        }

        public static CrewShift ActiveShift(float localHour) =>
            WatchClock.ShiftAt(localHour) == WatchShift.Day ? CrewShift.Day : CrewShift.Night;

        public static bool IsOffShift(Crewman crewman, float localHour) =>
            crewman != null && crewman.Shift != CrewShift.AdHoc && crewman.Shift != ActiveShift(localHour);

        public static bool ShouldOffShiftSleep(Crewman crewman) =>
            crewman != null && crewman.CurrentStamina < crewman.MaxStamina * OffShiftSleepStaminaRatio;

        /// <summary>
        /// Who navigates, chosen afresh whenever asked:
        /// <list type="number">
        /// <item>a lone navigator navigates;</item>
        /// <item>among several, if any have a shift, only those on watch now count (ad-hoc ones are always on watch),
        /// awake or not; if none is on watch, all count;</item>
        /// <item>of those, the awake ones if any, and of them the one claiming the most Intelligence as things stand
        /// (<see cref="Crewman.ClaimedIntelligence"/>: exhaustion and the like count);</item>
        /// <item>a tie keeps <paramref name="current"/>, else the first hired.</item>
        /// </list>
        /// </summary>
        public Crewman ChooseNavigator(float localHour, Crewman current = null)
        {
            var all = Members.Where(c => c.Role == ShipRole.Navigator).ToList();
            if (all.Count <= 1)
                return all.FirstOrDefault();

            var pool = all;
            if (all.Any(c => c.Shift != CrewShift.AdHoc))
            {
                var onWatch = all.Where(c => !IsOffShift(c, localHour)).ToList();
                if (onWatch.Count > 0)
                    pool = onWatch;
            }
            if (pool.Count == 1)
                return pool[0];

            var awake = pool.Where(IsAwake).ToList();
            if (awake.Count > 0)
                pool = awake;
            int best = pool.Max(c => c.ClaimedIntelligence);
            var top = pool.Where(c => c.ClaimedIntelligence == best).ToList();
            return current != null && top.Contains(current) ? current : top[0];
        }

        /// <summary>Not resting (asleep in a bed counts as resting; exhausted but up does not).</summary>
        public static bool IsAwake(Crewman crewman) => crewman != null && !(crewman.CurrentTask?.IsRest ?? false);

        public static bool IsRestedForWatch(Crewman navigator) =>
            navigator != null && !navigator.AdrenalineCrash && navigator.CurrentStamina >= navigator.MaxStamina * NavigatorWakeStaminaRatio;

        /// <summary>
        /// Once a second: off-watch crew who are tired are marked to turn in, anyone fully rested stops waiting to,
        /// and the crew still marked and free are returned, to be sent to bed.
        /// </summary>
        public List<Crewman> UpdateShiftSleep(float localHour)
        {
            foreach (var crewman in Members)
            {
                if (!IsOffShift(crewman, localHour))
                    continue;
                if (crewman.CurrentStamina >= crewman.MaxStamina)
                {
                    crewman.SetShiftSleepPending(false);
                    continue;
                }
                if (!crewman.ShiftSleepPending && ShouldOffShiftSleep(crewman))
                    crewman.SetShiftSleepPending(true);
            }

            var toBed = new List<Crewman>();
            foreach (var crewman in Members)
            {
                if (!crewman.ShiftSleepPending)
                    continue;
                if (crewman.CurrentStamina >= crewman.MaxStamina)
                {
                    crewman.SetShiftSleepPending(false);
                    continue;
                }
                if (!crewman.IsOccupied)
                    toBed.Add(crewman);
            }
            return toBed;
        }

        /// <summary>
        /// A watch ends: of its crew, those tired enough are marked to turn in (and returned if free), the rest are
        /// no longer waiting to.
        /// </summary>
        public List<Crewman> EndWatch(CrewShift shift, Action<Crewman> standDown)
        {
            var toBed = new List<Crewman>();
            foreach (var crewman in Members.Where(c => c.Shift == shift).ToList())
            {
                standDown?.Invoke(crewman);
                if (!ShouldOffShiftSleep(crewman))
                {
                    crewman.SetShiftSleepPending(false);
                    continue;
                }
                crewman.SetShiftSleepPending(true);
                if (!crewman.IsOccupied)
                    toBed.Add(crewman);
            }
            return toBed;
        }

        // ------------------------------------------------------------------ stamina

        /// <summary>Game minutes passed: everyone not resting tires by that many (twice as fast at work with the option on).</summary>
        public void Drain(float gameMinutes, bool workingDrainsDouble)
        {
            if (gameMinutes <= 0f)
                return;
            foreach (var c in Members)
            {
                if (c.CurrentTask?.PausesStaminaDrain ?? false)
                    continue;
                c.DrainStamina(workingDrainsDouble && c.IsOccupied ? gameMinutes * 2f : gameMinutes);
            }
        }

        // ------------------------------------------------------------------ recruits

        /// <summary>Matches any word of the name, so a renamed "FO Mathilda" still counts.</summary>
        public static bool IsFemaleName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            foreach (var word in name.Split(' ', '-', '\''))
                if (FemaleNames.Contains(word.Trim()))
                    return true;
            return false;
        }

        public Crewman NewRecruit(ShipRole role) => new Crewman(NamePool[_rng.Next(NamePool.Length)], role, _rng);

        /// <summary>A recruit whose role is drawn by <paramref name="pickRole"/> (from the role registry's hire weights).</summary>
        public Crewman NewRecruit(Func<Func<int, int>, ShipRole> pickRole)
        {
            string name = NamePool[_rng.Next(NamePool.Length)];
            var role = pickRole(_rng.Next);
            return new Crewman(name, role, _rng);
        }
    }
}
