using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// A short exchange between two idle crewmen (docs/CrewLinesCatalogue.md section 13): <c>A</c> opens with a line
    /// from a <c>[chat.&lt;topic&gt;]</c> section, then they take turns answering from <c>[chat.&lt;topic&gt;.reply]</c>.
    /// Line ids keep it coherent: a line ending <c>#weather_1</c> is answered by reply lines with
    /// <c>(answers=weather_1)</c>, which may carry their own id to be answered in turn. The first answer may fall back
    /// to a reply line with no <c>answers</c> condition (a general "Aye."); after that the exchange continues only
    /// along ids, and ends at a line without one or when nothing answers it. Each speaker's <c>{target}</c> is the
    /// other. Pure planning; the plugin plays the turns.
    /// </summary>
    public sealed class CrewConversation
    {
        public const string Prefix = "chat.";
        public const string ReplySuffix = ".reply";
        public const int DefaultMaxTurns = 4;
        public const double DefaultMinDelay = 0.6, DefaultMaxDelay = 1.8;

        private readonly Func<LineLibrary> _lines;
        private readonly LinePicker _picker;
        private readonly IRandom _random;

        public CrewConversation(Func<LineLibrary> lines, LinePicker picker, IRandom random)
        {
            _lines = lines ?? throw new ArgumentNullException(nameof(lines));
            _picker = picker ?? throw new ArgumentNullException(nameof(picker));
            _random = random ?? new SystemRandom();
        }

        /// <summary>The topics in the library: every <c>chat.*</c> section that isn't a reply section, in key order.</summary>
        public static List<string> Topics(LineLibrary lib)
        {
            var topics = new List<string>();
            if (lib == null)
                return topics;
            foreach (var key in lib.Keys)
                if (key.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && !key.EndsWith(ReplySuffix, StringComparison.OrdinalIgnoreCase))
                    topics.Add(key);
            topics.Sort(StringComparer.OrdinalIgnoreCase);
            return topics;
        }

        /// <summary>
        /// The turns of a conversation <paramref name="a"/> opens with <paramref name="b"/>: on <paramref name="topic"/>
        /// (a <c>chat.*</c> key), or on a random topic with a line that fits <paramref name="a"/>. Empty when nothing fits.
        /// </summary>
        public List<ReactionTurn> Plan(ReactionCandidate a, ReactionCandidate b, LineContext situation, string topic = null,
            int maxTurns = DefaultMaxTurns)
        {
            var turns = new List<ReactionTurn>();
            var lib = _lines();
            if (lib == null || a?.Crew == null || b?.Crew == null || maxTurns <= 0)
                return turns;
            situation = situation ?? new LineContext();

            PickedLine opening = null;
            var topics = topic != null ? new List<string> { topic } : Shuffled(Topics(lib));
            foreach (var t in topics)
            {
                opening = _picker.Pick(t, Facts(a, b, situation));
                if (opening != null)
                {
                    topic = t;
                    break;
                }
            }
            if (opening == null)
                return turns;
            turns.Add(new ReactionTurn { Crew = a.Crew, Key = topic, Line = opening, Pause = 0 });

            string replyKey = topic + ReplySuffix;
            var section = lib.Section(replyKey);
            if (section == null)
                return turns;
            if (!section.TryDelay(out double minDelay, out double maxDelay))
            {
                minDelay = DefaultMinDelay;
                maxDelay = DefaultMaxDelay;
            }

            // Reply lines tied to a line (answers=...) and general ones.
            var general = new List<LineEntry>();
            var answering = new List<LineEntry>();
            foreach (var line in section.Lines)
                (Answers(line) ? answering : general).Add(line);

            var taken = new HashSet<LineEntry> { opening.Entry };
            var previous = opening;
            while (turns.Count < maxTurns)
            {
                bool bTurn = turns.Count % 2 == 1;
                var speaker = bTurn ? b : a;
                var other = bTurn ? a : b;
                var ctx = Facts(speaker, other, situation);
                PickedLine line = null;
                if (previous.Entry.Id != null)
                {
                    ctx.Set("answers", previous.Entry.Id);
                    line = _picker.Pick(replyKey, ctx, Union(taken, general));
                }
                if (line == null && turns.Count == 1)
                    line = _picker.Pick(replyKey, ctx, Union(taken, answering));
                if (line == null)
                    break;
                taken.Add(line.Entry);
                turns.Add(new ReactionTurn
                {
                    Crew = speaker.Crew,
                    Key = replyKey,
                    Line = line,
                    Pause = minDelay + _random.NextDouble() * (maxDelay - minDelay),
                });
                previous = line;
            }
            return turns;
        }

        // The speaker's facts, the situation's, and who they're talking to.
        private static LineContext Facts(ReactionCandidate speaker, ReactionCandidate other, LineContext situation)
        {
            var ctx = speaker.For(situation)
                .Set("target", other.Crew.Name)
                .Set("target_role", (other.Crew.RoleId ?? other.Crew.Role.ToString()).ToLowerInvariant());
            string doing = other.Facts?.Get("activity");
            return doing != null ? ctx.Set("target_activity", doing) : ctx;
        }

        private static bool Answers(LineEntry line)
        {
            foreach (var c in line.Conditions)
                if (string.Equals(c.Key, "answers", StringComparison.OrdinalIgnoreCase) && !c.Negate)
                    return true;
            return false;
        }

        private static HashSet<LineEntry> Union(HashSet<LineEntry> a, List<LineEntry> b)
        {
            var set = new HashSet<LineEntry>(a);
            foreach (var x in b) set.Add(x);
            return set;
        }

        private List<string> Shuffled(List<string> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = _random.Next(0, i + 1);
                var t = list[i]; list[i] = list[j]; list[j] = t;
            }
            return list;
        }
    }

    /// <summary>
    /// The player looking at a crewman long enough to ask how they are (<c>look.status</c>): the same crewman under
    /// the gaze for <see cref="FocusSeconds"/>, through glances away shorter than <see cref="GraceSeconds"/>. Fires
    /// once per gaze, and not again for the same crewman within <see cref="CooldownSeconds"/>. Times are real seconds.
    /// </summary>
    public sealed class LookFocus
    {
        public double FocusSeconds = 2.0;
        public double GraceSeconds = 0.3;
        public double CooldownSeconds = 90.0;

        private readonly Dictionary<string, double> _fired = new Dictionary<string, double>();
        private string _target;
        private double _since, _lastSeen;
        private bool _done;

        /// <summary>Who has been looked at, and for how long (s), as of the last update; null when nobody.</summary>
        public string Target => _target;
        public double HeldFor(double now) => _target == null ? 0 : now - _since;

        /// <summary>
        /// The crewman under the gaze now (<paramref name="lookedAt"/>, or null). Returns their id on the update the
        /// gaze has lasted long enough, else null.
        /// </summary>
        public string Update(string lookedAt, double now)
        {
            if (lookedAt == null)
            {
                if (_target != null && now - _lastSeen > GraceSeconds)
                    _target = null;
                return null;
            }
            if (lookedAt != _target)
            {
                _target = lookedAt;
                _since = now;
                _done = false;
            }
            _lastSeen = now;
            if (_done || now - _since < FocusSeconds)
                return null;
            _done = true;
            if (_fired.TryGetValue(lookedAt, out double last) && now - last < CooldownSeconds)
                return null;
            _fired[lookedAt] = now;
            return lookedAt;
        }

        /// <summary>
        /// The Captain hails <paramref name="crewId"/> (right-click while looking at them): the gaze counts as held,
        /// skipping the focus wait and the cooldown. Returns their id, to answer now.
        /// </summary>
        public string Hail(string crewId, double now)
        {
            _target = crewId;
            _since = now - FocusSeconds;
            _lastSeen = now;
            _done = true;
            _fired[crewId] = now;
            return crewId;
        }

        public void Reset()
        {
            _fired.Clear();
            _target = null;
            _done = false;
        }

        /// <summary>
        /// The most pressing thing about a crewman, for <c>(status=...)</c>: <c>exhausted</c>, then <c>tired</c>, then
        /// <c>working</c> (they have a task), else <c>idle</c>.
        /// </summary>
        public static string Status(bool exhausted, bool tired, bool working) =>
            exhausted ? "exhausted" : tired ? "tired" : working ? "working" : "idle";

        /// <summary>How rested a crewman is, for <c>(fatigue=...)</c>: <c>exhausted</c>, <c>tired</c> or <c>rested</c>.</summary>
        public static string Fatigue(bool exhausted, bool tired) => exhausted ? "exhausted" : tired ? "tired" : "rested";
    }
}
