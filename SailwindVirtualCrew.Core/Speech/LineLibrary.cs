using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A problem found while reading a lines file: the line is skipped, the rest of the file still loads.</summary>
    public sealed class LineWarning
    {
        public string Source { get; }
        public int Line { get; }
        public string Message { get; }

        public LineWarning(string source, int line, string message) { Source = source; Line = line; Message = message; }

        public override string ToString() => $"{Source}:{Line}: {Message}";
    }

    public enum LineOp { Truthy, Equal, NotEqual, AtLeast, AtMost, Greater, Less }

    /// <summary>One condition in a line's brackets, e.g. <c>cha&gt;=4</c>, <c>sex=female</c> or <c>!exhausted</c>.</summary>
    public sealed class LineCondition
    {
        public bool Negate;
        public string Key;
        public LineOp Op;
        public string Value;

        public override string ToString() => (Negate ? "!" : "") + Key + OpText(Op) + (Value ?? "");

        internal static string OpText(LineOp op)
        {
            switch (op)
            {
                case LineOp.Equal:    return "=";
                case LineOp.NotEqual: return "!=";
                case LineOp.AtLeast:  return ">=";
                case LineOp.AtMost:   return "<=";
                case LineOp.Greater:  return ">";
                case LineOp.Less:     return "<";
                default:              return "";
            }
        }
    }

    /// <summary>One thing a sailor might say: conditions, a weight, and one or more parts (the "+" continuations).</summary>
    public sealed class LineEntry
    {
        public readonly List<LineCondition> Conditions = new List<LineCondition>();
        public readonly List<string> Parts = new List<string>();
        public double Weight = 1;
        /// <summary>The line's id (<c>#weather_1</c> at the end of it), which replies name in <c>(answers=weather_1)</c>; or null.</summary>
        public string Id;
        public string Source;
        public int LineNumber;

        public override string ToString() => $"{Source}:{LineNumber} {Parts[0]}";
    }

    /// <summary>A situation (<c>[bark.mooring]</c>): its options and every line that could be said.</summary>
    public sealed class LineSection
    {
        public string Key { get; }
        public readonly Dictionary<string, string> Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly List<LineEntry> Lines = new List<LineEntry>();

        public LineSection(string key) { Key = key; }

        public string Option(string name) => Options.TryGetValue(name, out var v) ? v : null;

        /// <summary>@chance as a probability (40% or 0.4); <paramref name="fallback"/> when absent or unreadable.</summary>
        public double Chance(double fallback = 1.0) => LineLibrary.ParseChance(Option("chance"), fallback);

        /// <summary>@max as a count; <paramref name="fallback"/> when absent or unreadable.</summary>
        public int Max(int fallback) =>
            int.TryParse(Option("max"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 0 ? n : fallback;

        /// <summary>@delay as a range in seconds ("1-3s", "2s", "500ms").</summary>
        public bool TryDelay(out double minSeconds, out double maxSeconds) =>
            LineLibrary.TryParseDurationRange(Option("delay"), out minSeconds, out maxSeconds);

        /// <summary>@cooldown in game hours ("6h", "30m", "1d"); <paramref name="fallback"/> when absent.</summary>
        public double CooldownHours(double fallback) =>
            LineLibrary.TryParseDurationRange(Option("cooldown"), out double s, out _) ? s / 3600.0 : fallback;

        /// <summary>@speaker, lowercased ("lookout", "any"), or null.</summary>
        public string Speaker => Option("speaker")?.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// The crew's words, read from plain-text lines files (format in docs/AnimaleseIntegration.md, "Lines files"):
    /// <c>[section]</c> headers, <c>@option value</c>, lines with optional <c>(conditions)</c>, <c>+</c> continuations,
    /// <c>{token|fallback}</c> placeholders and <c>#</c> comments. Several files merge by section in load order; a later
    /// file's <c>@replace</c> drops what earlier files gave that section. Reading never throws: every problem becomes a
    /// <see cref="LineWarning"/> and only that line is skipped.
    /// </summary>
    public sealed class LineLibrary
    {
        public static readonly string[] KnownOptions = { "speaker", "chance", "max", "delay", "cooldown", "replace" };

        /// <summary>Condition keys the lines may test. Code that supplies a new fact adds its key here.</summary>
        public readonly HashSet<string> KnownConditions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "role", "sex", "name", "str", "dex", "con", "int", "wis", "cha",
            "hours_at_sea", "port", "island", "time", "weather", "exhausted", "weight",
            "visited", "target", "cross", "closer", "reason", "profit_band", "payout_band", "deck", "heel", "wind",
            "hours_becalmed", "minutes_ashore", "days_at_sea",
            "answers", "target_role", "status", "fatigue", "job",
            // What the speaker, and in a conversation the one spoken to, is doing in downtime: an activity's id
            // ("vc.relax", "shanty.sing"); absent when they aren't in downtime.
            "activity", "target_activity",
            // Looking something over (bark.browse): what it is worth, as cheap, fair, dear or fortune.
            "price_band",
            "first", "legend",
            "level", "rising", "supply", "sealed", "days_to_go", "fuel_left", "nutrient", "hours_since_fix",
            "shift", "station", "order", "side", "count", "total", "no_room",
            // The pilot's report (Lines/chat.txt) and the First Officer's destination order (Lines/barks.txt).
            "point", "tack", "wind_band", "navigator_answers", "lookout_answers", "tied", "named", "beating", "missing",
            // Docking at the destination (fo.dock.*): trader or shipyard.
            "goal",
            // The pilot's helm balance (look.pilot.helm): weather, lee or balanced; slight or strong.
            "helm", "helm_strength",
            // The contract cargo in the supercargo's report (look.supercargo.contracts).
            "contracts",
            // The First Officer's policies (fo.policy.*.set): closeness tight, close or free; how tack or wear; formation line or
            // wedge; keep yes or no (Followers); and whether the answer changed it.
            "closeness", "response", "changed", "how", "formation", "keep",
            // The drowsy pilot poked by the Captain (bark.helm.poked): asleep, groggy or alert.
            "was",
            // The Island Log and trader boards (Lines/navigator.txt; docs/ScrambledSeasCharting.md 9).
            "has_fix", "has_board", "finished", "hint",
            // Dead reckoning (docs/DeadReckoning.md 7): a reckoned position from before the compass went.
            "has_position",
            // Shore leave (Lines/chat.txt; docs/ShoreLeave.md).
            "ashore", "refreshed",
            // A measured oblivion from the steward (steward.brew.set, steward.serve): yes or no.
            "oblivion",
            // What a crewman on leave is up to, for look.shore: going, walking, shop, tavern, seated, wander, resting, returning.
            "leave", "open",
            // The galley (docs/Galley.md): what is served (brew, soup, food, water, alcohol), and the steward's policies.
            "dish", "soup",
            // The lookout's ships (docs/LookoutShipReport.md): other ships in sight, yes or no; the Ship Bell policy's answer;
            // whether a ship flies colors the lookout knows: yes, none (an independent trader), or no (nothing to say of them).
            "has_ships", "ship_bell", "flagged",
            // The Captain's answer on what goes in the lookout's reports (lookout.policy.ships.set, .nearest.set): yes or no.
            "wanted",
            // Which sight of a turn with a mod's instrument the navigator talks through (bark.nav.narrate.<id>): 1 for the first.
            "sight",
            // The way the First Officer is drawing on a docking chart (bark.fo.docking_chart): in or out.
            "way",
            // The Lookout's policy for a mod's kind of sighting (lookout.policy.sight.set): bell, call or ignore.
            "sight_policy",
            // The Supercargo's Cargo Load Direction policy (supercargo.policy.load.set): yes when aft to fore.
            "aft_first",
            // Their Buying and Selling by the Plan policies (supercargo.policy.buy.set, .sell.set): yes when they do it without asking.
            "unasked",
            // Their Salary Reserve policy (supercargo.policy.reserve.set): days of pay left alone; 0 for no reserve.
            "reserve_days",
            // Their report of the trade cargo aboard (look.supercargo.cargo): how much of it has a price on record: all, some or none.
            "priced",
            // A port's citizens on the player (Lines/citizens.txt; docs/Citizens.md): their ship (here at the port; damage
            // and water in the hull, percent; small, medium or large), purse, standing in the region, and state.
            "ship_here", "ship_damage", "ship_water", "ship_size", "purse", "reputation", "drunk", "weary", "crew_size",
            // Crew pay (docs/CrewPay.md), on every line: paydays in a row gone short, days since the last profit share (absent
            // when there has been none), pieces of trade cargo aboard, and the crew's outlook: hopeful, uneasy or grim.
            "unpaid", "days_since_share", "trade_cargo", "pay_outlook",
        };

        /// <summary>Tokens the lines may use. Code that supplies a new token adds it here.</summary>
        public readonly HashSet<string> KnownTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "name", "role", "sail", "side", "bearing", "island", "heading", "lat", "port", "tool",
            "cargo", "food", "target", "task", "role_name", "a_role", "share",
            "points", "turn", "bearing8", "profit", "payout", "days_at_sea", "destination",
            "bearing16", "lon", "days", "days_left", "nutrient", "new_task", "fuel_left", "station", "order_name", "count", "total", "no_room",
            // The navigator's reports (Lines/navigator.txt).
            "position", "age", "direction", "distance", "speed", "northing",
            // Dead reckoning (docs/DeadReckoning.md 7): when the last true fix was taken.
            "fixage", "instrument", "measured",
            // The lookout's full report (Lines/chat.txt): its lines, one landmass each.
            "report", "bearings",
            // The supercargo's report: what was paid for the trade cargo ("340 lions and 20 crowns"), and its weight ("1,200").
            "spent", "pounds",
            // The lookout's ships: "brig", "a brig", "two dhows and a cog", where she seems to be heading, and whose colors she flies ("Aestrin").
            "ship", "a_ship", "ships", "course", "colors",
            // Mods' sightings (docs/CrewApi.md, Lookout: sighting sources): what is seen ("a sail", "a pirate brig"), and
            // the kind's name in the Lookout's policies ("Pirates").
            "thing", "kind_name",
            // Operations (docs/CrewApi.md, First officer: operations): the operation's label, and its stage now.
            "operation", "stage",
            // The pilot's report and the First Officer's destination order.
            "tack", "wind_from", "fo", "navigator", "pilot", "region",
            // The First Officer's Automatic Trim policy (Lines/barks.txt fo.policy.heel.set).
            "degrees",
            // The Island Log and trader boards.
            "sights", "day", "here", "direction2", "fixes_needed", "hint",
            // The lookout's bearings from port, given to the navigator (Lines/navigator.txt).
            "lookout",
            // Shore leave: the goods a crewman looks at in a stall (Lines/barks.txt shore.shop).
            "item", "price",
            // The galley (docs/Galley.md): the drink brewed and served, and why a brew was given up.
            "drink", "reason", "why",
            // A port's citizens: the region's coin ("lions").
            "currency",
            // A measured oblivion (steward.brew.set): the hours of sleep the drink is poured for.
            "hours",
            // Crew pay (docs/CrewPay.md): paydays in a row gone short, and days since the last profit share.
            "unpaid", "days_since_share",
        };

        private readonly Dictionary<string, LineSection> _sections = new Dictionary<string, LineSection>(StringComparer.OrdinalIgnoreCase);
        private readonly List<LineWarning> _warnings = new List<LineWarning>();
        private readonly List<string> _sources = new List<string>();

        /// <summary>What the speakers call the player, in place of "Captain" in the lines.</summary>
        public PlayerTitles Titles { get; set; } = new PlayerTitles();

        public IReadOnlyList<LineWarning> Warnings => _warnings;
        public IEnumerable<string> Keys => _sections.Keys;
        public IEnumerable<LineSection> Sections => _sections.Values;
        /// <summary>The files (or other sources) loaded, in order.</summary>
        public IReadOnlyList<string> Sources => _sources;
        public int SectionCount => _sections.Count;

        public LineSection Section(string key) => key != null && _sections.TryGetValue(key, out var s) ? s : null;

        /// <summary>A library holding one text, for tests and the mockup's editor.</summary>
        public static LineLibrary Parse(string text, string source = "lines")
        {
            var lib = new LineLibrary();
            lib.Load(text, source);
            return lib;
        }

        /// <summary>
        /// Reads every <c>*.txt</c> in <paramref name="folder"/>, in name order (ordinal, so the same on every
        /// machine). A missing folder is fine; a file that can't be read becomes a warning. Returns the files read.
        /// </summary>
        public int LoadFolder(string folder, string label = null)
        {
            if (string.IsNullOrEmpty(folder) || !System.IO.Directory.Exists(folder))
                return 0;
            var files = System.IO.Directory.GetFiles(folder, "*.txt");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                string source = label == null ? file : label + "/" + System.IO.Path.GetFileName(file);
                string text;
                try
                {
                    text = System.IO.File.ReadAllText(file, Encoding.UTF8);
                }
                catch (Exception e)
                {
                    Warn(source, 0, "can't read the file: " + e.Message);
                    continue;
                }
                Load(text, source);
            }
            return files.Length;
        }

        /// <summary>Reads one file's text into the library, merging with what is already loaded.</summary>
        public void Load(string text, string source)
        {
            source = source ?? "lines";
            _sources.Add(source);
            if (string.IsNullOrEmpty(text))
                return;
            if (text[0] == '﻿')
                text = text.Substring(1);

            LineSection section = null;
            LineEntry last = null;
            var lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                int n = i + 1;
                string ln = lines[i].Trim();
                if (ln.Length == 0 || ln[0] == '#')
                    continue;

                if (ln[0] == '[')
                {
                    string key = ln.EndsWith("]") ? ln.Substring(1, ln.Length - 2).Trim() : null;
                    if (!IsSectionKey(key))
                    {
                        Warn(source, n, "can't read section header " + ln);
                        section = null;
                        last = null;
                        continue;
                    }
                    if (!_sections.TryGetValue(key, out section))
                        _sections[key] = section = new LineSection(key);
                    last = null;
                    continue;
                }

                if (section == null)
                {
                    Warn(source, n, "text before any [section]");
                    continue;
                }

                if (ln[0] == '@')
                {
                    int sp = IndexOfSpace(ln);
                    string name = (sp < 0 ? ln.Substring(1) : ln.Substring(1, sp - 1)).ToLowerInvariant();
                    string value = sp < 0 ? "" : ln.Substring(sp + 1).Trim();
                    if (Array.IndexOf(KnownOptions, name) < 0)
                        Warn(source, n, "unknown option @" + name);
                    else if (name == "replace")
                    {
                        section.Lines.Clear();
                        last = null;
                    }
                    else
                        section.Options[name] = value;
                    continue;
                }

                if (ln[0] == '+')
                {
                    string more = ln.Substring(1).Trim();
                    if (last == null)
                        Warn(source, n, "\"+\" with no line above it in [" + section.Key + "]");
                    else if (more.Length == 0)
                        Warn(source, n, "nothing to say after \"+\"");
                    else
                    {
                        more = TakeId(more, last, source, n);
                        if (more.Length == 0)
                        {
                            Warn(source, n, "nothing to say after \"+\"");
                            continue;
                        }
                        CheckTokens(more, source, n);
                        last.Parts.Add(more);
                    }
                    continue;
                }

                var entry = new LineEntry { Source = source, LineNumber = n };
                string body = ln;
                if (ln[0] == '(')
                {
                    int close = ln.IndexOf(')');
                    if (close < 0)
                    {
                        Warn(source, n, "missing \")\"");
                        last = null;
                        continue;
                    }
                    if (!ReadConditions(ln.Substring(1, close - 1), entry, source, n))
                    {
                        last = null;
                        continue;
                    }
                    body = ln.Substring(close + 1).Trim();
                }
                body = TakeId(body, entry, source, n);
                if (body.Length == 0)
                {
                    Warn(source, n, "nothing to say after the conditions");
                    last = null;
                    continue;
                }
                CheckTokens(body, source, n);
                entry.Parts.Add(body);
                section.Lines.Add(entry);
                last = entry;
            }
        }

        private bool ReadConditions(string inside, LineEntry entry, string source, int n)
        {
            foreach (string raw in inside.Split(','))
            {
                string c = raw.Trim();
                if (c.Length == 0)
                    continue;
                var cond = ParseCondition(c);
                if (cond == null)
                {
                    Warn(source, n, "can't read condition \"" + c + "\"");
                    return false;
                }
                if (!KnownConditions.Contains(cond.Key))
                {
                    Warn(source, n, "unknown condition \"" + cond.Key + "\"");
                    return false;
                }
                if (cond.Key.Equals("weight", StringComparison.OrdinalIgnoreCase))
                {
                    if (cond.Op != LineOp.Equal || cond.Negate
                        || !double.TryParse(cond.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double w) || w < 0)
                    {
                        Warn(source, n, "weight needs a number, e.g. weight=3");
                        return false;
                    }
                    entry.Weight = w;
                    continue;
                }
                entry.Conditions.Add(cond);
            }
            return true;
        }

        // A line id at the end ("Grey sky. #weather_1"): taken off the text and kept on the entry. Only letters,
        // digits and "_", after a space, so a "#" inside the words stays words.
        private string TakeId(string text, LineEntry entry, string source, int n)
        {
            int hash = text.LastIndexOf('#');
            if (hash < 0 || hash == text.Length - 1 || (hash > 0 && !char.IsWhiteSpace(text[hash - 1])))
                return text;
            string id = text.Substring(hash + 1);
            foreach (char c in id)
                if (!(char.IsLetterOrDigit(c) || c == '_'))
                    return text;
            if (entry.Id != null && entry.Id != id)
                Warn(source, n, "a second line id #" + id + " (the line already has #" + entry.Id + ")");
            else
                entry.Id = id;
            return text.Substring(0, hash).TrimEnd();
        }

        private void CheckTokens(string text, string source, int n)
        {
            foreach (var t in Tokens(text))
                if (!KnownTokens.Contains(t.Name))
                    Warn(source, n, "unknown token {" + t.Name + "}");
                else if (t.Unclosed)
                    Warn(source, n, "missing \"}\"");
        }

        private void Warn(string source, int line, string message) => _warnings.Add(new LineWarning(source, line, message));

        private static int IndexOfSpace(string s)
        {
            for (int i = 0; i < s.Length; i++)
                if (char.IsWhiteSpace(s[i])) return i;
            return -1;
        }

        private static bool IsSectionKey(string key)
        {
            if (string.IsNullOrEmpty(key))
                return false;
            foreach (char c in key)
                if (!(char.IsLetterOrDigit(c) || c == '_' || c == '.'))
                    return false;
            return true;
        }

        /// <summary>Reads <c>key</c>, <c>!key</c> or <c>key OP value</c>; null when it can't.</summary>
        /// <summary>Whether a condition in a line can name it: letters and "_".</summary>
        public static bool IsFactKey(string key)
        {
            if (string.IsNullOrEmpty(key))
                return false;
            foreach (char c in key)
                if (!char.IsLetter(c) && c != '_')
                    return false;
            return true;
        }

        public static LineCondition ParseCondition(string s)
        {
            s = s.Trim();
            var cond = new LineCondition();
            int i = 0;
            if (i < s.Length && s[i] == '!') { cond.Negate = true; i++; }
            int keyStart = i;
            while (i < s.Length && (char.IsLetter(s[i]) || s[i] == '_')) i++;
            if (i == keyStart)
                return null;
            cond.Key = s.Substring(keyStart, i - keyStart).ToLowerInvariant();
            while (i < s.Length && s[i] == ' ') i++;
            if (i == s.Length)
            {
                cond.Op = LineOp.Truthy;
                return cond;
            }

            string rest = s.Substring(i);
            if (rest.StartsWith(">=")) { cond.Op = LineOp.AtLeast; i += 2; }
            else if (rest.StartsWith("<=")) { cond.Op = LineOp.AtMost; i += 2; }
            else if (rest.StartsWith("!=")) { cond.Op = LineOp.NotEqual; i += 2; }
            else if (rest.StartsWith("=")) { cond.Op = LineOp.Equal; i += 1; }
            else if (rest.StartsWith(">")) { cond.Op = LineOp.Greater; i += 1; }
            else if (rest.StartsWith("<")) { cond.Op = LineOp.Less; i += 1; }
            else return null;

            cond.Value = s.Substring(i).Trim();
            return cond.Value.Length == 0 ? null : cond;
        }

        public struct TokenRef
        {
            public string Name;
            public string Fallback;   // null when the token has none
            public int Start, Length;
            public bool Unclosed;
        }

        /// <summary>The <c>{token}</c> and <c>{token|fallback}</c> placeholders in a line, in order.</summary>
        public static IEnumerable<TokenRef> Tokens(string text)
        {
            int i = 0;
            while (i < text.Length)
            {
                int open = text.IndexOf('{', i);
                if (open < 0)
                    yield break;
                int close = text.IndexOf('}', open + 1);
                if (close < 0)
                {
                    yield return new TokenRef { Name = text.Substring(open + 1).Split('|')[0].Trim(), Start = open, Length = text.Length - open, Unclosed = true };
                    yield break;
                }
                string inner = text.Substring(open + 1, close - open - 1);
                int bar = inner.IndexOf('|');
                yield return new TokenRef
                {
                    Name = (bar < 0 ? inner : inner.Substring(0, bar)).Trim(),
                    Fallback = bar < 0 ? null : inner.Substring(bar + 1),
                    Start = open,
                    Length = close - open + 1,
                };
                i = close + 1;
            }
        }

        public static double ParseChance(string s, double fallback)
        {
            if (string.IsNullOrWhiteSpace(s))
                return fallback;
            s = s.Trim();
            bool percent = s.EndsWith("%");
            if (percent) s = s.Substring(0, s.Length - 1).Trim();
            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                return fallback;
            if (percent) v /= 100.0;
            return v < 0 ? 0 : v > 1 ? 1 : v;
        }

        /// <summary>
        /// Reads a duration or a range of them, in seconds: "2s", "1-3s", "500ms", "30m", "6h", "1d". A bare number is
        /// seconds; in a range the unit at the end applies to both ends.
        /// </summary>
        public static bool TryParseDurationRange(string s, out double minSeconds, out double maxSeconds)
        {
            minSeconds = maxSeconds = 0;
            if (string.IsNullOrWhiteSpace(s))
                return false;
            s = s.Trim().ToLowerInvariant();

            double unit = 1;
            string[] suffixes = { "ms", "s", "m", "h", "d" };
            double[] scales = { 0.001, 1, 60, 3600, 86400 };
            for (int k = 0; k < suffixes.Length; k++)
                if (s.EndsWith(suffixes[k]))
                {
                    unit = scales[k];
                    s = s.Substring(0, s.Length - suffixes[k].Length).Trim();
                    break;
                }

            int dash = s.IndexOf('-', 1);
            string a = dash < 0 ? s : s.Substring(0, dash).Trim();
            string b = dash < 0 ? s : s.Substring(dash + 1).Trim();
            if (!double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out double lo)
                || !double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out double hi)
                || lo < 0 || hi < 0)
                return false;
            if (hi < lo) { double t = lo; lo = hi; hi = t; }
            minSeconds = lo * unit;
            maxSeconds = hi * unit;
            return true;
        }

        /// <summary>A short report for logs: "3 files, 22 sections, 0 warnings" and each warning on its own line.</summary>
        public string Summary()
        {
            var sb = new StringBuilder();
            sb.Append(_sources.Count).Append(_sources.Count == 1 ? " file, " : " files, ")
              .Append(_sections.Count).Append(" sections, ")
              .Append(_warnings.Count).Append(_warnings.Count == 1 ? " warning" : " warnings");
            foreach (var w in _warnings)
                sb.Append('\n').Append("  ").Append(w);
            return sb.ToString();
        }
    }
}
