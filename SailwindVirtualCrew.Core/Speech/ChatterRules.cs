using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Which lines-file section a job's bark comes from, for the decisions that need more than the task's type
    /// (docs/CrewLinesCatalogue.md, section 4). Pure, so the rules are unit-tested.
    /// </summary>
    public static class BarkKeys
    {
        /// <summary>The lines of a mod's own for the navigator taking a sight with its instrument; the dots in an id are written _.</summary>
        public static string TakeSight(string instrumentId) => "bark.nav.take." + instrumentId.Replace('.', '_');

        /// <summary>The navigator talks through a sight with an instrument, ours or a mod's, as it begins ("bark.nav.narrate.vc_quadrant").</summary>
        public static string Narrate(string instrumentId) => "bark.nav.narrate." + instrumentId.Replace('.', '_');

        /// <summary>The same halfway through a long one.</summary>
        public static string NarrateReading(string instrumentId) => Narrate(instrumentId) + ".reading";

        /// <summary>The sections to try in turn for a speaker as clever as this: the simplest and the sharpest have their own.</summary>
        public static string[] ByWits(string key, int intelligence) =>
            intelligence <= 1 ? new[] { key + ".int1", key } : intelligence >= 7 ? new[] { key + ".int7", key } : new[] { key };

        /// <summary>
        /// The section for winch work. <paramref name="hasSail"/> false is the anchor. Rope lengths run 0..1, longer
        /// meaning paid out: a halyard (and the anchor) going longer is raising the sail (dropping the anchor); a
        /// sheet going shorter is hauling in. The command's own words win when they say which.
        /// </summary>
        public static string SailWork(bool hasSail, string commandName, float startLength, float targetLength)
        {
            string name = (commandName ?? "").ToLowerInvariant();
            bool longer = targetLength > startLength;

            if (!hasSail)
            {
                if (Has(name, "raise", "weigh", "up")) return "bark.anchor.raise";
                if (Has(name, "drop", "lower", "down", "let go")) return "bark.anchor.drop";
                return longer ? "bark.anchor.drop" : "bark.anchor.raise";
            }

            if (name.Contains("halyard"))
            {
                if (Has(name, "reef", "lower", "strike", "down", "furl")) return "bark.sail.reef";
                if (Has(name, "raise", "hoist", "set", "up")) return "bark.sail.raise";
                return longer ? "bark.sail.raise" : "bark.sail.reef";
            }

            // Sheets (simple, square, port, starboard, standing orders).
            if (Has(name, "ease", "out", "let fly")) return "bark.sail.ease";
            if (Has(name, "haul", "in", "trim", "tighten")) return "bark.sail.haul";
            return longer ? "bark.sail.ease" : "bark.sail.haul";
        }

        // Whole words only, so "in" doesn't match "rain" or "main".
        private static bool Has(string text, params string[] words)
        {
            foreach (var w in words)
            {
                int i = 0;
                while ((i = text.IndexOf(w, i, StringComparison.Ordinal)) >= 0)
                {
                    bool startOk = i == 0 || !char.IsLetter(text[i - 1]);
                    int end = i + w.Length;
                    bool endOk = end >= text.Length || !char.IsLetter(text[end]);
                    if (startOk && endOk) return true;
                    i = end;
                }
            }
            return false;
        }

        /// <summary>
        /// A game object's name as something a sailor would say: no "(Clone)" or "(3)", underscores as spaces,
        /// trimmed. Null for nothing usable, so <c>{token|fallback}</c> applies.
        /// </summary>
        public static string SpokenName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string s = name.Replace("(Clone)", "").Replace('_', ' ');
            // Drop a trailing "(n)" Unity adds to duplicates.
            int open = s.LastIndexOf('(');
            if (open >= 0 && s.EndsWith(")"))
            {
                bool digits = open + 1 < s.Length - 1;
                for (int i = open + 1; i < s.Length - 1; i++)
                    if (!char.IsDigit(s[i])) digits = false;
                if (digits) s = s.Substring(0, open);
            }
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            s = s.Trim();
            return s.Length == 0 ? null : s;
        }
    }

    /// <summary>
    /// Whether a crewman may start speaking now: the director's basic rules for job barks (docs/CrewLinesCatalogue.md,
    /// section 15). Real time throughout, from a supplied clock, so tests drive it directly.
    /// <list type="bullet">
    /// <item>A sailor who spoke less than <see cref="SpeakerGapSeconds"/> ago waits.</item>
    /// <item>At most <see cref="MaxSpeakers"/> are mid-line at once.</item>
    /// <item>A bark family (e.g. auto-trim) said less than its cooldown ago is skipped, by anyone.</item>
    /// <item>The chance: the section's @chance × chattiness × the speaker's charisma.</item>
    /// </list>
    /// </summary>
    public sealed class ChatterGate
    {
        private readonly Func<double> _now;
        private readonly Dictionary<string, double> _speakerLast = new Dictionary<string, double>();
        private readonly Dictionary<string, double> _speakingUntil = new Dictionary<string, double>();
        private readonly Dictionary<string, double> _familyLast = new Dictionary<string, double>();

        public double SpeakerGapSeconds = 8;
        public int MaxSpeakers = 2;
        public double Chattiness = 1;

        public ChatterGate(Func<double> realtimeSeconds) { _now = realtimeSeconds ?? throw new ArgumentNullException(nameof(realtimeSeconds)); }

        /// <summary>How many are mid-line now.</summary>
        public int Speaking
        {
            get
            {
                double now = _now();
                int n = 0;
                foreach (var until in _speakingUntil.Values)
                    if (until > now) n++;
                return n;
            }
        }

        public bool IsSpeaking(string crewId) => crewId != null && _speakingUntil.TryGetValue(crewId, out double until) && until > _now();

        /// <summary>Why <paramref name="crewId"/> can't speak now (for logs and tests), or null when they can.</summary>
        public string Blocked(string crewId, string family = null, double familyCooldownSeconds = 0)
        {
            double now = _now();
            if (crewId != null && _speakerLast.TryGetValue(crewId, out double last) && now - last < SpeakerGapSeconds)
                return "spoke " + (now - last).ToString("F1") + " s ago";
            if (Speaking >= MaxSpeakers && !IsSpeaking(crewId))
                return Speaking + " already speaking";
            if (family != null && familyCooldownSeconds > 0 && _familyLast.TryGetValue(family, out double f) && now - f < familyCooldownSeconds)
                return family + " said " + (now - f).ToString("F0") + " s ago";
            return null;
        }

        /// <summary>Seconds until nothing <paramref name="crewId"/> said holds them back; 0 for now.</summary>
        public double ReadyIn(string crewId)
        {
            double now = _now(), at = now;
            if (crewId != null && _speakerLast.TryGetValue(crewId, out double last)) at = Math.Max(at, last + SpeakerGapSeconds);
            if (crewId != null && _speakingUntil.TryGetValue(crewId, out double until)) at = Math.Max(at, until);
            return at - now;
        }

        /// <summary>The chance a situation produces speech: section chance × chattiness × charisma (1–5 → 0.7–1.1).</summary>
        public double Chance(double sectionChance, int charisma) => ChanceFor(sectionChance, charisma, Chattiness);

        /// <summary>Section chance × chattiness × charisma (1–5 → 0.7–1.1), clamped to 0..1.</summary>
        public static double ChanceFor(double sectionChance, int charisma, double chattiness)
        {
            double cha = 0.6 + 0.1 * Math.Max(1, Math.Min(charisma, 6));
            double p = sectionChance * chattiness * cha;
            return p < 0 ? 0 : p > 1 ? 1 : p;
        }

        /// <summary>Records that <paramref name="crewId"/> started a line lasting <paramref name="seconds"/>.</summary>
        public void Spoke(string crewId, double seconds, string family = null)
        {
            double now = _now();
            if (crewId != null)
            {
                _speakerLast[crewId] = now;
                _speakingUntil[crewId] = now + Math.Max(0, seconds);
            }
            if (family != null)
                _familyLast[family] = now;
        }

        public void Reset()
        {
            _speakerLast.Clear();
            _speakingUntil.Clear();
            _familyLast.Clear();
        }
    }
}
