using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A crewman who could take part in a reaction: free to talk (aboard, awake, not mid-line).</summary>
    public sealed class ReactionCandidate
    {
        public Crewman Crew;
        public bool Female;
        /// <summary>Facts about this crewman for this event only (their own payout from a sale), or null.</summary>
        public LineContext Facts;

        public ReactionCandidate(Crewman crew, bool female, LineContext facts = null) { Crew = crew; Female = female; Facts = facts; }

        internal LineContext For(LineContext situation) => situation.WithSpeaker(Crew, Female).Merge(Facts);
    }

    /// <summary>One turn of a reaction: who says what, after how long a pause once the previous turn has ended.</summary>
    public sealed class ReactionTurn
    {
        public Crewman Crew;
        public string Key;
        public PickedLine Line;
        /// <summary>Seconds of quiet after the previous turn finishes (the opener's is 0).</summary>
        public double Pause;

        public override string ToString() => Crew?.Name + " [" + Key + "] " + Line?.Text;
    }

    /// <summary>
    /// How the crew react to something that happened on the ship (docs/CrewLinesCatalogue.md): one crewman opens with
    /// a line from <c>[react.X]</c> (the <c>@speaker</c> role, or a given crewman), then up to <c>@max</c> others may
    /// answer from <c>[react.X.reply]</c>, each rolling <c>@chance</c> (scaled by chattiness and their charisma), after
    /// a <c>@delay</c> pause. Nobody speaks twice and no reply repeats another. Either section may be missing: an
    /// event with only replies is a murmur from the crew, one with only an opener is a single call.
    /// Pure planning; the plugin plays the turns.
    /// </summary>
    public sealed class ChatterDirector
    {
        public const double DefaultOpenerChance = 1.0;
        public const double DefaultReplyChance = 0.5;
        public const int DefaultMaxReplies = 2;
        public const double DefaultMinDelay = 1.0, DefaultMaxDelay = 3.0;

        private readonly Func<LineLibrary> _lines;
        private readonly LinePicker _picker;
        private readonly IRandom _random;

        public double Chattiness = 1;
        /// <summary>Skip every chance roll (the lines review setting).</summary>
        public bool Force;

        public ChatterDirector(Func<LineLibrary> lines, LinePicker picker, IRandom random)
        {
            _lines = lines ?? throw new ArgumentNullException(nameof(lines));
            _picker = picker ?? throw new ArgumentNullException(nameof(picker));
            _random = random ?? new SystemRandom();
        }

        /// <summary>
        /// The turns for <paramref name="eventKey"/> (e.g. "react.land_sighted"). <paramref name="opener"/>, when given,
        /// says the opening line whatever <c>@speaker</c> says (a new hire's greeting); otherwise the first free crewman
        /// in a <c>@speaker</c> role does. <paramref name="exclude"/> never speaks (the crewman who was fired).
        /// </summary>
        public List<ReactionTurn> Plan(string eventKey, IReadOnlyList<ReactionCandidate> crew, LineContext situation,
            Crewman opener = null, ICollection<string> exclude = null)
        {
            var turns = new List<ReactionTurn>();
            var lib = _lines();
            if (lib == null || crew == null)
                return turns;
            situation = situation ?? new LineContext();
            var spoken = new HashSet<string>();
            if (exclude != null)
                foreach (var id in exclude) if (id != null) spoken.Add(id);

            var openSection = lib.Section(eventKey);
            if (openSection != null)
            {
                ReactionCandidate who = null;
                if (opener != null)
                {
                    foreach (var c in crew)
                        if (c.Crew == opener) who = c;
                }
                else
                    who = FirstFor(openSection.Speaker, crew, spoken);

                if (who != null && Roll(openSection.Chance(DefaultOpenerChance), who.Crew.BaseCharisma, scaleByCharisma: false))
                {
                    var line = _picker.Pick(eventKey, who.For(situation));
                    if (line != null)
                    {
                        turns.Add(new ReactionTurn { Crew = who.Crew, Key = eventKey, Line = line, Pause = 0 });
                        spoken.Add(who.Crew.Id);
                    }
                }
            }

            string replyKey = eventKey + ".reply";
            var replySection = lib.Section(replyKey);
            if (replySection == null)
                return turns;

            int max = replySection.Max(DefaultMaxReplies);
            double chance = replySection.Chance(DefaultReplyChance);
            if (!replySection.TryDelay(out double minDelay, out double maxDelay))
            {
                minDelay = DefaultMinDelay;
                maxDelay = DefaultMaxDelay;
            }

            var taken = new HashSet<LineEntry>();
            foreach (var t in turns) taken.Add(t.Line.Entry);
            int replies = 0;
            foreach (var c in Shuffled(crew))
            {
                if (replies >= max) break;
                if (c.Crew == null || spoken.Contains(c.Crew.Id)) continue;
                if (!Roll(chance, c.Crew.BaseCharisma, scaleByCharisma: true)) continue;
                var line = _picker.Pick(replyKey, c.For(situation), taken);
                if (line == null) continue;
                taken.Add(line.Entry);
                spoken.Add(c.Crew.Id);
                turns.Add(new ReactionTurn
                {
                    Crew = c.Crew,
                    Key = replyKey,
                    Line = line,
                    Pause = minDelay + _random.NextDouble() * (maxDelay - minDelay),
                });
                replies++;
            }
            return turns;
        }

        // "@speaker lookout", "@speaker supercargo, chiefofficer, any": the first role with a free crewman wins.
        private static ReactionCandidate FirstFor(string speaker, IReadOnlyList<ReactionCandidate> crew, HashSet<string> spoken)
        {
            var roles = string.IsNullOrEmpty(speaker) ? new[] { "any" } : speaker.Split(',');
            foreach (var raw in roles)
            {
                string role = raw.Trim().ToLowerInvariant();
                foreach (var c in crew)
                {
                    if (c.Crew == null || spoken.Contains(c.Crew.Id)) continue;
                    if (role == "any" || string.Equals((c.Crew.RoleId ?? "").ToLowerInvariant(), role, StringComparison.Ordinal))
                        return c;
                }
            }
            return null;
        }

        private bool Roll(double sectionChance, int charisma, bool scaleByCharisma)
        {
            if (Force) return true;
            double p = scaleByCharisma ? ChatterGate.ChanceFor(sectionChance, charisma, Chattiness) : Math.Min(1, sectionChance * Chattiness);
            return _random.NextDouble() < p;
        }

        private List<ReactionCandidate> Shuffled(IReadOnlyList<ReactionCandidate> crew)
        {
            var list = new List<ReactionCandidate>(crew);
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = _random.Next(0, i + 1);
                var t = list[i]; list[i] = list[j]; list[j] = t;
            }
            return list;
        }
    }
}
