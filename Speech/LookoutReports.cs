using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The lookout on watch answering the Captain's look, in tiers (like <see cref="NavigatorReports"/>): when the look
    /// focus fires they name the most immediate thing in sight (look.lookout.named / unfamiliar / unsure / none); if
    /// the Captain keeps looking and more than one landmass is in sight, they offer a full report (look.lookout.more);
    /// kept looking at (or right-clicked, for "yes"), they give it, one landmass to a line (look.lookout.report). What
    /// is in sight is the lookout's island memory, taken once when the talk begins so the tiers agree.
    /// </summary>
    internal static class LookoutReports
    {
        private const string Phase = "Chatter";
        /// <summary>Seconds of quiet after a line before the next tier, while still looked at.</summary>
        private const float TierGap = 1.5f;
        /// <summary>After offering the full report: the Captain's pause, kept looking at, reads as "yes".</summary>
        private const float AnswerGap = 2.5f;

        private static string _crewId;
        private static int _tier;
        private static float _quietSince = -1f;
        private static bool _hurry;
        private static List<LookoutSighting> _sightings = new List<LookoutSighting>();

        internal static bool Active => _crewId != null;

        /// <summary>The Captain hailed the lookout mid-report: the next tier follows as soon as they're quiet.</summary>
        internal static void Hurry() => _hurry = _crewId != null;

        /// <summary>This lookout is reporting to the Captain (looked at, mid-report).</summary>
        internal static bool IsTalkingTo(Crewman c) => c != null && _crewId == c.Id;

        /// <summary>Whether <paramref name="c"/> is the lookout on watch, who answers with what's in sight.</summary>
        internal static bool Reports(Crewman c) => c != null && VirtualCrewManager.Instance?.Lookout == c;

        /// <summary>The look focus fired on <paramref name="c"/>, the lookout on watch: the first answer.</summary>
        internal static string Begin(Crewman c)
        {
            _crewId = c.Id;
            _tier = 1;
            _quietSince = -1f;
            _hurry = false;
            _sightings = Sightings();
            return SayFirst(c, _sightings);
        }

        /// <summary>Each frame with whoever is looked at now: further tiers while the same lookout stays in view.</summary>
        internal static void Tick(Crewman lookedAt)
        {
            if (_crewId == null)
                return;
            if (lookedAt == null || lookedAt.Id != _crewId)
            {
                Reset();
                return;
            }
            if (!ChatterSystem.CanTalk(lookedAt))
            {
                _quietSince = -1f; // still speaking
                return;
            }
            if (_quietSince < 0f)
                _quietSince = PlayClock.Now;
            float gap = _tier == 2 ? AnswerGap : TierGap;
            if (PlayClock.Now - _quietSince < gap && !_hurry)
                return;
            _quietSince = -1f;
            _hurry = false;
            _tier++;
            int others = LookoutSightings.Others(_sightings);
            if (_tier == 2 && others > 0)
                SayMore(lookedAt, others);
            else if (_tier == 3)
                SayReport(lookedAt, _sightings);
            else
                Reset();
        }

        /// <summary>
        /// Ordered from the command wheel: the full report (tier 3) straight away, with no first answer or offer.
        /// With nothing in sight, the first answer says so instead. Yelled down to the Captain: heard and shown
        /// wherever the Captain is and whichever way they look.
        /// </summary>
        internal static string GiveFullReport(Crewman c)
        {
            Reset();
            var sightings = Sightings();
            return sightings.Count > 0 ? SayReport(c, sightings, loud: true) : SayFirst(c, sightings, loud: true);
        }

        internal static void Reset()
        {
            _crewId = null;
            _tier = 0;
            _quietSince = -1f;
            _hurry = false;
            _sightings = new List<LookoutSighting>();
        }

        // ------------------------------------------------------------------ what's in sight

        /// <summary>Every landmass the lookout has some certainty in, in report order.</summary>
        internal static List<LookoutSighting> Sightings()
        {
            var mgr = VirtualCrewManager.Instance;
            var list = new List<LookoutSighting>();
            if (mgr == null)
                return list;
            foreach (var kv in mgr.LookoutMemory.CertaintySnapshot())
            {
                if (kv.Value <= 0f || !RoleWatch.TryLocate(kv.Key, out double bearing, out double distance))
                    continue;
                bool identified = kv.Value >= LookoutMemory.IdentifiedCertainty;
                // The watch only names the nearest landmass it reports; asked, the lookout takes a proper look at
                // each (the same spyglass rule), remembering the names of those close enough to make out.
                if (identified && !mgr.LookoutMemory.TryGetName(kv.Key, out _))
                    mgr.TryGetLookoutSightedIsland(kv.Key, out _);
                string name = null;
                if (identified && RoleWatch.Visited(kv.Key) && mgr.LookoutMemory.TryGetName(kv.Key, out string known))
                    name = known;
                list.Add(new LookoutSighting { Key = kv.Key, Name = name, Identified = identified, Bearing = bearing, Distance = distance });
            }
            return LookoutSightings.Ordered(list);
        }

        // ------------------------------------------------------------------ the answers

        internal static string SayFirst(Crewman c, IReadOnlyList<LookoutSighting> ordered, bool loud = false)
        {
            var ctx = CrewChats.Situation();
            if (ordered.Count > 0)
                Describe(ctx, ordered[0]);
            return Say(c, LookoutSightings.FirstKey(ordered), ctx, loud);
        }

        internal static string SayMore(Crewman c, int others) =>
            Say(c, "look.lookout.more", CrewChats.Situation().Set("count", others));

        internal static string SayReport(Crewman c, IReadOnlyList<LookoutSighting> ordered, bool loud = false)
        {
            var rows = new List<string>();
            foreach (var row in LookoutSightings.Rows(ordered))
            {
                // Unfamiliar landmasses share one row: "Unknown lands to the west, southwest and north."
                var ctx = Describe(CrewChats.Situation(), row.Sighting)
                    .Set("count", row.Bearings.Count)
                    .Set("bearings", LookoutSightings.JoinWords(row.Bearings.Select(b => CompassWords.Point16(b))));
                var line = CrewSpeech.Picker.Pick(row.Key, ctx.WithSpeaker(c, CrewSpeech.IsFemale(c)));
                if (line != null)
                    rows.Add(line.Text);
            }
            if (rows.Count == 0)
                return "no report lines";
            return Say(c, "look.lookout.report", CrewChats.Situation().Set("report", string.Join("\n", rows.ToArray())), loud);
        }

        private static LineContext Describe(LineContext ctx, LookoutSighting s)
        {
            ctx.Set("bearing16", CompassWords.Point16(s.Bearing)).Set("bearing8", CompassWords.Point8(s.Bearing));
            if (s.Named) ctx.Set("island", s.Name);
            return ctx;
        }

        private static string Say(Crewman c, string key, LineContext ctx, bool loud = false)
        {
            string result = ChatterSystem.TrySay(c, key, ctx, 1.0, null, 0, force: true, loud: loud);
            CrewDebugLog.Debug(Phase, key + " " + c.Name + ": " + result);
            return result;
        }

        // ------------------------------------------------------------------ harness

        /// <summary>Harness: what the lookout would report now, one sighting per line ("kind name bearing distance").</summary>
        internal static string Describe()
        {
            var rows = new List<string>();
            foreach (var s in Sightings())
                rows.Add(s.Kind + " " + (s.Name ?? "-") + " " + CompassWords.Point16(s.Bearing) + " " + Mathf.RoundToInt((float)s.Distance) + "m");
            return rows.Count == 0 ? "nothing in sight" : string.Join("\n", rows.ToArray());
        }
    }
}
