using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The facts a line can test and the values its tokens fill from: the situation (<c>sail</c>, <c>side</c>,
    /// <c>island</c>, <c>hours_at_sea</c>…) plus the speaker (<c>name</c>, <c>role</c>, <c>sex</c>, stats). Keys
    /// ignore case; numbers are stored in invariant culture so <c>cha&gt;=4</c> compares numerically.
    /// </summary>
    public sealed class LineContext
    {
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public LineContext Set(string key, string value) { _values[key] = value; return this; }
        public LineContext Set(string key, double value) { _values[key] = value.ToString(CultureInfo.InvariantCulture); return this; }
        public LineContext Set(string key, bool value) { _values[key] = value ? "true" : "false"; return this; }

        public string Get(string key) => key != null && _values.TryGetValue(key, out var v) ? v : null;
        public bool Has(string key) => !string.IsNullOrEmpty(Get(key));

        /// <summary>Copies every value of <paramref name="other"/> over this one's (in place); returns this.</summary>
        public LineContext Merge(LineContext other)
        {
            if (other != null)
                foreach (var kv in other._values)
                    _values[kv.Key] = kv.Value;
            return this;
        }

        public LineContext Clone()
        {
            var c = new LineContext { Speaker = Speaker };
            foreach (var kv in _values) c._values[kv.Key] = kv.Value;
            return c;
        }

        /// <summary>
        /// Facts true of the whole crew wherever they speak (the wages owed, <c>unpaid</c>; docs/CrewPay.md), set by the
        /// running mod and added by <see cref="WithSpeaker"/> under anything the situation says itself. Keep it cheap: it
        /// runs for every speaker considered.
        /// </summary>
        public static Func<LineContext> Ambient { get; set; }

        /// <summary>Who speaks (set by <see cref="WithSpeaker"/>): the picker reads and records their one-off lines.</summary>
        public Crewman Speaker { get; private set; }

        /// <summary>
        /// The situation plus the <see cref="Ambient"/> facts and the speaker's own: name, role (lowercase registry id),
        /// sex, true base stats (str dex con int wis cha) and whether they are exhausted.
        /// </summary>
        public LineContext WithSpeaker(Crewman c, bool female)
        {
            var ctx = Clone();
            var ambient = Ambient?.Invoke();
            if (ambient != null)
                foreach (var kv in ambient._values)
                    if (!ctx._values.ContainsKey(kv.Key))
                        ctx._values[kv.Key] = kv.Value;
            if (c == null) return ctx;
            ctx.Speaker = c;
            ctx.Set("name", c.Name)
               .Set("role", (c.RoleId ?? c.Role.ToString()).ToLowerInvariant())
               .Set("sex", female ? "female" : "male")
               .Set("str", c.BaseStrength).Set("dex", c.BaseDexterity).Set("con", c.BaseConstitution)
               .Set("int", c.BaseIntelligence).Set("wis", c.BaseWisdom).Set("cha", c.BaseCharisma)
               .Set("exhausted", c.IsExhausted);
            string legend = LegendKey(c.Id);
            if (legend != null) ctx.Set("legend", legend);
            return ctx;
        }

        /// <summary>
        /// The section-name part for a legendary crewman ("legendary-rodrigo-de-triana" → "rodrigo_de_triana"), whose
        /// own <c>[legend.&lt;that&gt;.&lt;key&gt;]</c> lines win over <c>[&lt;key&gt;]</c>; null for anyone else.
        /// </summary>
        public static string LegendKey(string crewId)
        {
            const string prefix = "legendary-";
            if (crewId == null || !crewId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !LegendaryCrewCatalog.IsLegendaryId(crewId))
                return null;
            return crewId.Substring(prefix.Length).Replace('-', '_').ToLowerInvariant();
        }
    }

    /// <summary>A chosen line, tokens filled: one string per bubble (the first part, then each "+" continuation).</summary>
    public sealed class PickedLine
    {
        public LineEntry Entry { get; }
        public IReadOnlyList<string> Parts { get; }

        public PickedLine(LineEntry entry, IReadOnlyList<string> parts) { Entry = entry; Parts = parts; }

        public string Text => string.Join(" ", Parts);
    }

    /// <summary>
    /// Chooses what a sailor says for a section: lines whose conditions hold and whose every token fills, preferring
    /// ones not said within the section's @cooldown (game hours), then a weighted draw. Remembers what was said
    /// per line, so it lives as long as the loaded library.
    /// </summary>
    public sealed class LinePicker
    {
        private readonly Func<LineLibrary> _library;
        private readonly IRandom _random;
        private readonly IGameClock _clock;
        private readonly Dictionary<LineEntry, double> _lastSaid = new Dictionary<LineEntry, double>();

        /// <summary>Cooldown for sections without @cooldown, in game hours.</summary>
        public double DefaultCooldownHours = 1.0;

        /// <param name="library">The current library (a function, so a reload swaps it without a new picker).</param>
        public LinePicker(Func<LineLibrary> library, IRandom random, IGameClock clock)
        {
            _library = library ?? throw new ArgumentNullException(nameof(library));
            _random = random ?? new SystemRandom();
            _clock = clock;
        }

        public LinePicker(LineLibrary library, IRandom random, IGameClock clock) : this(() => library, random, clock) { }

        /// <summary>Forget what was said (after a lines reload, the entries are new anyway).</summary>
        public void Reset() => _lastSaid.Clear();

        /// <summary>
        /// A line for <paramref name="key"/> in this context, or null when the section is missing or nothing fits.
        /// Doesn't apply @chance; the caller decides whether the situation produces speech at all.
        /// </summary>
        public PickedLine Pick(string key, LineContext ctx, ICollection<LineEntry> exclude = null)
        {
            // A legendary crewman's own lines for this section come first, when one fits.
            string legend = ctx?.Get("legend");
            if (legend != null && key != null && !key.StartsWith("legend.", StringComparison.Ordinal))
            {
                var own = Pick("legend." + legend + "." + key, ctx, exclude);
                if (own != null)
                    return own;
            }

            var library = _library();
            var section = library?.Section(key);
            if (section == null)
                return null;
            ctx = ctx ?? new LineContext();
            // (first): the speaker hasn't yet said this section's one-off line; such a line then wins, once.
            var speaker = ctx.Speaker;
            if (speaker != null && !ctx.Has("first"))
                ctx = ctx.Clone().Set("first", !speaker.SaidFirsts.Contains(key));

            string title = null;   // one for the whole line
            double now = _clock?.GameHours ?? 0;
            double cooldown = section.CooldownHours(DefaultCooldownHours);
            var fresh = new List<KeyValuePair<LineEntry, string[]>>();
            var stale = new List<KeyValuePair<LineEntry, string[]>>();
            var firsts = new List<KeyValuePair<LineEntry, string[]>>();
            foreach (var line in section.Lines)
            {
                if (line.Weight <= 0 || exclude != null && exclude.Contains(line))
                    continue;
                if (!Holds(line.Conditions, ctx))
                    continue;
                var parts = new string[line.Parts.Count];
                bool filled = true;
                for (int i = 0; i < parts.Length && filled; i++)
                    filled = (parts[i] = Fill(Address(line.Parts[i], library.Titles, FormalOnly(key, ctx), _random, ref title), ctx)) != null;
                if (!filled)
                    continue;
                bool recent = _lastSaid.TryGetValue(line, out double said) && now - said < cooldown;
                var entry = new KeyValuePair<LineEntry, string[]>(line, parts);
                if (IsFirstLine(line)) firsts.Add(entry);
                (recent ? stale : fresh).Add(entry);
            }

            var pool = firsts.Count > 0 ? firsts : fresh.Count > 0 ? fresh : stale;
            double total = 0;
            foreach (var p in pool) total += p.Key.Weight;
            if (total <= 0)
                return null;

            double r = _random.NextDouble() * total;
            foreach (var p in pool)
            {
                r -= p.Key.Weight;
                if (r < 0 || ReferenceEquals(p.Key, pool[pool.Count - 1].Key))
                {
                    _lastSaid[p.Key] = now;
                    if (speaker != null && IsFirstLine(p.Key))
                        speaker.SaidFirsts.Add(key);
                    return new PickedLine(p.Key, p.Value);
                }
            }
            return null;
        }

        /// <summary>A title for the player, as the crew say it, for words that aren't in the lines files.</summary>
        public string Title() => (_library()?.Titles ?? new PlayerTitles()).Pick(_random, formal: false);

        // Only the crew are familiar with the player: not citizens (no speaker) nor recruits still for hire.
        private static bool FormalOnly(string key, LineContext ctx) =>
            ctx.Speaker == null || ("." + key).IndexOf(".recruit.", StringComparison.OrdinalIgnoreCase) >= 0;

        // Before the tokens fill, so a ship or an island with "Captain" in its name keeps it.
        private static string Address(string text, PlayerTitles titles, bool formal, IRandom random, ref string title)
        {
            if (!PlayerTitles.IsIn(text))
                return text;
            title = title ?? titles.Pick(random, formal);
            return PlayerTitles.Address(text, title);
        }

        // A line marked "(first)": only for a speaker who hasn't said it yet.
        private static bool IsFirstLine(LineEntry line)
        {
            foreach (var c in line.Conditions)
                if (string.Equals(c.Key, "first", StringComparison.OrdinalIgnoreCase) && c.Op == LineOp.Truthy && !c.Negate)
                    return true;
            return false;
        }

        /// <summary>
        /// A line for <paramref name="key"/> chosen by <paramref name="seed"/> instead of at random, with no cooldown:
        /// the same seed and context always give the same line (a recruit's pitch is the same every visit). Null when
        /// the section is missing or nothing fits.
        /// </summary>
        public static PickedLine PickSeeded(LineLibrary library, string key, LineContext ctx, uint seed)
        {
            var section = library?.Section(key);
            if (section == null)
                return null;
            ctx = ctx ?? new LineContext();
            var pool = new List<KeyValuePair<LineEntry, string[]>>();
            double total = 0;
            string title = null;
            // Its own draw, so the line chosen doesn't hang on the titles.
            var titleRandom = new XorShift32(seed ^ 0x5C1BBE2Fu);
            foreach (var line in section.Lines)
            {
                if (line.Weight <= 0 || !Holds(line.Conditions, ctx))
                    continue;
                var parts = new string[line.Parts.Count];
                bool filled = true;
                for (int i = 0; i < parts.Length && filled; i++)
                    filled = (parts[i] = Fill(Address(line.Parts[i], library.Titles, FormalOnly(key, ctx), titleRandom, ref title), ctx)) != null;
                if (!filled)
                    continue;
                pool.Add(new KeyValuePair<LineEntry, string[]>(line, parts));
                total += line.Weight;
            }
            if (total <= 0)
                return null;
            double r = new XorShift32(seed).NextDouble() * total;
            foreach (var p in pool)
            {
                r -= p.Key.Weight;
                if (r < 0)
                    return new PickedLine(p.Key, p.Value);
            }
            var last = pool[pool.Count - 1];
            return new PickedLine(last.Key, last.Value);
        }

        public static bool Holds(IEnumerable<LineCondition> conditions, LineContext ctx)
        {
            foreach (var c in conditions)
                if (!Holds(c, ctx))
                    return false;
            return true;
        }

        public static bool Holds(LineCondition c, LineContext ctx)
        {
            string have = ctx.Get(c.Key);
            bool result;
            if (c.Op == LineOp.Truthy)
                result = IsTruthy(have);
            else if (TryNumber(c.Value, out double want))
                result = TryNumber(have, out double got) && Compare(got.CompareTo(want), c.Op);
            else if (c.Op == LineOp.Equal || c.Op == LineOp.NotEqual)
                result = string.Equals(have ?? "", c.Value, StringComparison.OrdinalIgnoreCase) == (c.Op == LineOp.Equal);
            else
                result = false;   // ordering needs numbers
            return c.Negate ? !result : result;
        }

        private static bool Compare(int cmp, LineOp op)
        {
            switch (op)
            {
                case LineOp.Equal:    return cmp == 0;
                case LineOp.NotEqual: return cmp != 0;
                case LineOp.AtLeast:  return cmp >= 0;
                case LineOp.AtMost:   return cmp <= 0;
                case LineOp.Greater:  return cmp > 0;
                case LineOp.Less:     return cmp < 0;
                default:              return false;
            }
        }

        private static bool IsTruthy(string v) =>
            !string.IsNullOrEmpty(v) && v != "0" && !v.Equals("false", StringComparison.OrdinalIgnoreCase);

        private static bool TryNumber(string s, out double v) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        /// <summary>
        /// Fills the tokens of one part; null when a token has no value and no fallback (the line is then skipped,
        /// so a player never sees "{sail}"). The first letter is capitalised, and a token that opens a later sentence.
        /// </summary>
        public static string Fill(string text, LineContext ctx)
        {
            if (text.IndexOf('{') < 0)
                return Capitalize(text);
            var sb = new StringBuilder(text.Length + 16);
            int at = 0;
            foreach (var t in LineLibrary.Tokens(text))
            {
                sb.Append(text, at, t.Start - at);
                string v = ctx.Get(t.Name);
                if (string.IsNullOrEmpty(v)) v = t.Fallback;
                if (v == null) return null;
                sb.Append(OpensSentence(sb) ? Capitalize(v) : v);
                at = t.Start + t.Length;
            }
            sb.Append(text, at, text.Length - at);
            return Capitalize(sb.ToString().Trim());
        }

        // After ". ", "? " or "! ", not after an ellipsis: that carries on.
        private static bool OpensSentence(StringBuilder sb)
        {
            int i = sb.Length - 1;
            if (i < 1 || sb[i] != ' ') return false;
            char end = sb[i - 1];
            return end == '?' || end == '!' || end == '.' && (i < 2 || sb[i - 2] != '.');
        }

        private static string Capitalize(string s) =>
            string.IsNullOrEmpty(s) || !char.IsLower(s[0]) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
    }
}
