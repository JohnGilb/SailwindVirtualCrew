using SailwindVirtualCrew.Core;
using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the crewman needs from the running mod: role definitions and the two effects other crew have on their
    /// stats (a panic's boost, the first officer's modifier). Set by the runtime; without one, roles come from an
    /// empty registry and nothing modifies stats.
    /// </summary>
    public interface ICrewmanRules
    {
        RoleDefinition Role(string roleId);
        bool IsPanicBoosted(Crewman crewman);
        int StatModifier(Crewman crewman);
        /// <summary>Added to every stat, Constitution too, while wages are owed (0 or less; <see cref="PayArrears.StatPenalty"/>).</summary>
        int PayPenalty(Crewman crewman);
    }

    /// <summary>
    /// One crewman (architecture step 6: model in the core): identity, role, stats true and advertised, stamina and
    /// shift. Kept in the <c>SailwindVirtualCrew</c> namespace with <see cref="ShipRole"/> and <see cref="CrewShift"/>,
    /// whose names pre-JSON saves carry.
    /// </summary>
    public class Crewman : ICrewMember
    {
        private sealed class NoRules : ICrewmanRules
        {
            private readonly RoleRegistry _roles = new RoleRegistry();
            public RoleDefinition Role(string roleId) => _roles.Get(roleId);
            public bool IsPanicBoosted(Crewman crewman) => false;
            public int StatModifier(Crewman crewman) => 0;
            public int PayPenalty(Crewman crewman) => 0;
        }

        private static readonly ICrewmanRules NoRulesInstance = new NoRules();
        private static ICrewmanRules _rules;

        /// <summary>The running mod's rules (set by the runtime, cleared at teardown).</summary>
        public static ICrewmanRules Rules
        {
            get => _rules ?? NoRulesInstance;
            set => _rules = value;
        }

        public string   Id         { get; private set; }
        // The registry id of the role (step 7): the built-in role's name, or a role from another mod (ShipRole.Other),
        // kept as saved even when that mod is not loaded.
        private string _roleId;
        public string   RoleId     => _roleId ?? Role.ToString();
        public RoleDefinition RoleInfo => Rules.Role(RoleId);
        public void SetRoleId(string roleId) => _roleId = string.IsNullOrEmpty(roleId) || roleId == Role.ToString() ? null : roleId;
        public string   Name       { get; private set; }
        public ShipRole Role       { get; }
        public CrewShift Shift     { get; private set; } = CrewShift.AdHoc;
        public int      ModelIndex { get; private set; }

        // True stat backing fields — always hold the real value regardless of exhaustion.
        private readonly int _strength;
        private readonly int _dexterity;
        private readonly int _constitution;
        private readonly int _intelligence;
        private readonly int _wisdom;
        private readonly int _charisma;

        public int BaseStrength     => _strength;
        public int BaseDexterity    => _dexterity;
        public int BaseConstitution => _constitution;
        public int BaseIntelligence => _intelligence;
        public int BaseWisdom       => _wisdom;
        public int BaseCharisma     => _charisma;

        // Panic (All Hands on Deck) raises every stat to at least this baseline while active.
        public const int PanicStatBaseline = 5;

        /// <summary>No combination of increases (panic, First Officer, shore leave) takes a stat above this.</summary>
        public const int StatIncreaseCap = 7;

        // True stats — return 1 when exhausted (except Constitution, which is never impaired).
        public int Strength     => EffectiveStat(_strength);
        public int Dexterity    => EffectiveStat(_dexterity);
        public int Constitution => CapIncrease(_constitution,
            (IsPanicBoosted ? Math.Max(_constitution, PanicStatBaseline) : _constitution) + RefreshBonus + Rules.PayPenalty(this));
        public int Intelligence => EffectiveStat(_intelligence);
        public int Wisdom       => EffectiveStat(_wisdom);
        public int Charisma     => EffectiveStat(_charisma);

        /// <summary>
        /// The Intelligence this crewman claims (advertised) as it stands now: their claim, less any bluster a First
        /// Officer has seen through (<see cref="EstimatedStat"/>), with the same temporary effects the true stat takes
        /// (1 when exhausted, the panic baseline, the First Officer's modifier, unpaid wages).
        /// </summary>
        public int ClaimedIntelligence => EffectiveStat(EstimatedStat("I"));

        // Advertised stats — shown in UI (offset -1..+3 from true, minimum 1)
        public int AdvStrength     { get; }
        public int AdvDexterity    { get; }
        public int AdvConstitution { get; }
        public int AdvIntelligence { get; }
        public int AdvWisdom       { get; }
        public int AdvCharisma     { get; }

        // The crewman's look in the Sailwind Player Model mod's own format (PlayerAppearance.Serialize). Chosen
        // the first time their body is built and saved from then on; null until then.
        public string Appearance { get; private set; }

        // How they sound when they speak (Animalese, docs/AnimaleseIntegration.md). Rolled from their id and sex the
        // first time it is needed (VoiceRoll.Ensure) and saved from then on; null until then.
        public VoiceProfile Voice { get; private set; }

        // Sections whose one-off "(first)" line this crewman has said (their first storm, first voyage), so the special
        // line wins only once. Saved.
        public HashSet<string> SaidFirsts { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The board task this crewman is on (work, sleep, a post); set by the task board's roster (step 5).</summary>
        public CrewTask CurrentTask { get; set; }
        public bool IsOccupied => CurrentTask != null;

        // The task board's view of this crewman (architecture step 4).
        // The role's id: a built-in role's name ("Deckhand"), or a mod's role id ("dw.gunner") for ShipRole.Other.
        string ICrewMember.Role => RoleId;
        public bool ShiftSleepPending { get; private set; }

        // ── Stamina ─────────────────────────────────────────────────────────
        // MaxStamina in minutes; baseline 960 min (16 h) at Constitution 3.
        // Uses the true Constitution so a panic boost doesn't change the energy pool.
        public int   MaxStamina     => 960 + (_constitution - 3) * 120;
        public float CurrentStamina { get; private set; }
        // An adrenaline crash keeps crew exhausted regardless of energy until they're fully rested.
        public bool  IsExhausted    => CurrentStamina <= 0f || AdrenalineCrash;

        public void DrainStamina(float amount)
        {
            CurrentStamina = Math.Max(0f, CurrentStamina - amount);
        }

        public void RestoreStamina(float amount)
        {
            CurrentStamina = Math.Min(MaxStamina, CurrentStamina + amount);
            if (CurrentStamina >= MaxStamina)
                AdrenalineCrash = false;
        }

        public void SetStaminaToMax()
        {
            CurrentStamina = MaxStamina;
            AdrenalineCrash = false;
        }

        public void SetStaminaToZero()
        {
            CurrentStamina = 0f;
        }

        // Set when a panic ends. Only cleared by reaching full energy.
        public bool AdrenalineCrash { get; set; }

        public string FatigueTag
        {
            get
            {
                if (AdrenalineCrash)          return "Adrenaline Crash";
                if (IsExhausted)              return "Exhausted";
                if (CurrentStamina <= 120f)   return "Tired";
                if (CurrentStamina <= 360f)   return "Flagging";
                if (CurrentStamina <= 600f)   return "Well";
                return "Fresh";
            }
        }

        public Crewman(string name, ShipRole role, Random rng)
        {
            Id           = Guid.NewGuid().ToString("N");
            Name         = name;
            Role         = role;
            ModelIndex   = rng.Next(64);
            _strength    = rng.Next(1, 6);
            _dexterity   = rng.Next(1, 6);
            _constitution = rng.Next(1, 6);
            _intelligence = rng.Next(1, 6);
            _wisdom      = rng.Next(1, 6);
            _charisma    = rng.Next(1, 6);

            AdvStrength     = Advertise(_strength,     rng);
            AdvDexterity    = Advertise(_dexterity,    rng);
            AdvConstitution = Advertise(_constitution, rng);
            AdvIntelligence = Advertise(_intelligence, rng);
            AdvWisdom       = Advertise(_wisdom,       rng);
            AdvCharisma     = Advertise(_charisma,     rng);

            CurrentStamina = MaxStamina;
            WatchDay = new WatchDayRecord(Shift);
        }

        // Used for save/load restoration. Pass currentStamina < 0 to default to MaxStamina
        // (handles old saves that predate the stamina system).
        public Crewman(string name, ShipRole role,
            int strength, int dexterity, int constitution, int intelligence, int wisdom, int charisma,
            int advStrength, int advDexterity, int advConstitution, int advIntelligence, int advWisdom, int advCharisma,
            float currentStamina = -1f,
            string id = null,
            int modelIndex = -1,
            CrewShift shift = CrewShift.AdHoc,
            bool adrenalineCrash = false)
        {
            Id           = string.IsNullOrEmpty(id) ? Guid.NewGuid().ToString("N") : id;
            Name         = name;
            Role         = role;
            Shift        = shift;
            ModelIndex   = modelIndex >= 0 ? modelIndex : 0;
            _strength    = strength;
            _dexterity   = dexterity;
            _constitution = constitution;
            _intelligence = intelligence;
            _wisdom      = wisdom;
            _charisma    = charisma;
            AdvStrength     = advStrength;
            AdvDexterity    = advDexterity;
            AdvConstitution = advConstitution;
            AdvIntelligence = advIntelligence;
            AdvWisdom       = advWisdom;
            AdvCharisma     = advCharisma;

            CurrentStamina = currentStamina >= 0f ? currentStamina : MaxStamina;
            AdrenalineCrash = adrenalineCrash;
            WatchDay = new WatchDayRecord(shift);
        }

        /// <summary>
        /// The same crewman with none of <paramref name="codes"/> truly below <paramref name="least"/>. What they claim goes up with
        /// it, so that they bluster no less, and no more, than they would have.
        /// </summary>
        public Crewman WithLeast(int least, IEnumerable<string> codes)
        {
            var raised = new HashSet<string>(codes);
            int Up(string code, int stat) => raised.Contains(code) ? Math.Max(0, least - stat) : 0;
            int s = Up("S", _strength), d = Up("D", _dexterity), co = Up("Co", _constitution), i = Up("I", _intelligence), w = Up("W", _wisdom), ch = Up("Ch", _charisma);
            var better = new Crewman(Name, Role, _strength + s, _dexterity + d, _constitution + co, _intelligence + i, _wisdom + w, _charisma + ch,
                AdvStrength + s, AdvDexterity + d, AdvConstitution + co, AdvIntelligence + i, AdvWisdom + w, AdvCharisma + ch, -1f, Id, ModelIndex, Shift);
            better.SetRoleId(_roleId);
            return better;
        }

        private static int Advertise(int trueStat, Random rng) =>
            Math.Max(1, trueStat + rng.Next(-1, 4));

        private bool IsPanicBoosted => Rules.IsPanicBoosted(this);

        private int EffectiveStat(int baseValue)
        {
            if (IsExhausted) return 1;
            int raised = IsPanicBoosted ? Math.Max(baseValue, PanicStatBaseline) : baseValue;
            return CapIncrease(baseValue, raised + Rules.StatModifier(this) + RefreshBonus + Rules.PayPenalty(this));
        }

        /// <summary>
        /// A stat after every effect on it: increases stop at <see cref="StatIncreaseCap"/> (a stat already above it
        /// unaided keeps its own value), penalties still lower it, and nothing goes below 1.
        /// </summary>
        public static int CapIncrease(int baseValue, int value) =>
            Math.Max(1, Math.Min(value, Math.Max(baseValue, StatIncreaseCap)));

        // ── Downtime ────────────────────────────────────────────────────────
        /// <summary>
        /// How far idle downtime may take them from their rest location, in metres; <see cref="DowntimeRules.NoLimit"/>
        /// (the default) for anywhere aboard. Set by the player in the Crew Roster (docs/DowntimeApi.md).
        /// </summary>
        public float WanderRadius { get; private set; } = DowntimeRules.NoLimit;

        public void SetWanderRadius(float metres) => WanderRadius = DowntimeRules.Normalize(metres);

        // ── Shore leave refreshment ─────────────────────────────────────────
        /// <summary>Added to every stat after a long enough shore leave (0 when none); see <see cref="ShoreLeaveRules"/>.</summary>
        public int RefreshBonus { get; private set; }
        /// <summary>The game day (with fraction) the refreshment runs out; meaningless while <see cref="RefreshBonus"/> is 0.</summary>
        public double RefreshUntilDay { get; private set; }

        public void SetRefreshment(int bonus, double untilDay)
        {
            RefreshBonus = Math.Max(0, bonus);
            RefreshUntilDay = RefreshBonus > 0 ? untilDay : 0;
        }

        /// <summary>Drops the refreshment once <paramref name="nowDay"/> reaches its end; true if it just ran out.</summary>
        public bool ExpireRefreshment(double nowDay)
        {
            if (RefreshBonus <= 0 || nowDay < RefreshUntilDay)
                return false;
            SetRefreshment(0, 0);
            return true;
        }

        // The two role-specific stats from the role registry: advertised in the UI, true ones in developer mode.
        // True values use the backing fields so exhaustion doesn't distort them.
        public string AdvertisedStatLine() => StatLine(advertised: true);
        public string TrueStatLine() => StatLine(advertised: false);

        private string StatLine(bool advertised)
        {
            var stats = RoleInfo.PrimaryStats ?? new[] { "S", "D" };
            return string.Join("    ", Array.ConvertAll(stats, code =>
                StatLabel(code) + ": " + (advertised ? AdvertisedStatText(code) : StatByCode(code, false).ToString())));
        }

        // Display labels for stat codes; an unknown code (e.g. from another mod's role) shows as itself.
        private static string StatLabel(string code)
        {
            switch (code)
            {
                case "S":  return "Str";
                case "D":  return "Dex";
                case "Co": return "Con";
                case "I":  return "Int";
                case "W":  return "Wis";
                case "Ch": return "Cha";
                default:   return code;
            }
        }

        /// <summary>The advertised value of a stat by its code (S, D, Co, I, W, Ch), or 0 for an unknown code.</summary>
        public int AdvertisedStat(string code) => StatByCode(code, advertised: true);

        private int StatByCode(string code, bool advertised)
        {
            switch (code)
            {
                case "S":  return advertised ? AdvStrength : _strength;
                case "D":  return advertised ? AdvDexterity : _dexterity;
                case "Co": return advertised ? AdvConstitution : _constitution;
                case "I":  return advertised ? AdvIntelligence : _intelligence;
                case "W":  return advertised ? AdvWisdom : _wisdom;
                case "Ch": return advertised ? AdvCharisma : _charisma;
                default:   return 0;
            }
        }

        // ── Bluster seen through by a First Officer (BlusterScrutiny) ───────
        /// <summary>How much bluster a First Officer has removed from every stat (0-3); it never goes down. Saved.</summary>
        public int BlusterRemoved { get; private set; }

        private readonly int[] _scrutinyProgress = new int[BlusterScrutiny.MaxRemoval];

        /// <summary>The current game day as scrutiny sees it (watch kept, ashore, officers on watch). Saved.</summary>
        public WatchDayRecord WatchDay { get; }

        /// <summary>Progress toward removing <paramref name="level"/> bluster (1-3), out of <see cref="BlusterScrutiny.ProgressNeeded"/>.</summary>
        public int ScrutinyProgress(int level) =>
            level >= 1 && level <= _scrutinyProgress.Length ? _scrutinyProgress[level - 1] : 0;

        public void SetScrutinyProgress(int level, int progress)
        {
            if (level >= 1 && level <= _scrutinyProgress.Length)
                _scrutinyProgress[level - 1] = Math.Max(0, Math.Min(BlusterScrutiny.ProgressNeeded, progress));
        }

        /// <summary>Raises <see cref="BlusterRemoved"/> to the highest level whose progress is full; true if it rose.</summary>
        public bool UpdateBlusterRemoved()
        {
            int removed = BlusterRemoved;
            for (int level = _scrutinyProgress.Length; level > removed; level--)
                if (ScrutinyProgress(level) >= BlusterScrutiny.ProgressNeeded)
                {
                    BlusterRemoved = level;
                    return true;
                }
            return false;
        }

        /// <summary>Restores saved scrutiny: the removed bluster (kept even if the progress says less) and each level's progress.</summary>
        public void RestoreScrutiny(int removed, IList<int> progress)
        {
            for (int level = 1; level <= _scrutinyProgress.Length; level++)
                SetScrutinyProgress(level, progress != null && level <= progress.Count ? progress[level - 1] : 0);
            BlusterRemoved = Math.Max(0, Math.Min(BlusterScrutiny.MaxRemoval, removed));
            UpdateBlusterRemoved();
        }

        /// <summary>A stat as the crew now believe it: the advertised value less the bluster removed (see <see cref="BlusterScrutiny.Estimate"/>).</summary>
        public int EstimatedStat(string code) =>
            BlusterScrutiny.Estimate(StatByCode(code, advertised: true), StatByCode(code, advertised: false), BlusterRemoved);

        /// <summary>
        /// A stat as the windows show it: the advertised value, then, once any bluster is removed, what is now known
        /// ("5 (Est: 4)"), or the truth once all of it is ("5 (True: 2)").
        /// </summary>
        public string AdvertisedStatText(string code)
        {
            int advertised = StatByCode(code, advertised: true);
            if (BlusterRemoved <= 0)
                return advertised.ToString();
            string label = BlusterRemoved >= BlusterScrutiny.MaxRemoval ? "True" : "Est";
            return advertised + " (" + label + ": " + EstimatedStat(code) + ")";
        }

        public void Rename(string newName) { Name = newName; }
        public void SetAppearance(string appearance) { Appearance = string.IsNullOrEmpty(appearance) ? null : appearance; }
        public void SetVoice(VoiceProfile voice) { Voice = voice?.Normalize(); }
        public void SetShift(CrewShift shift) { Shift = shift; }
        public void SetShiftSleepPending(bool pending) { ShiftSleepPending = pending; }
    }
}
