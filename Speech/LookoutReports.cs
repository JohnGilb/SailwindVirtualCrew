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
    /// kept looking at (or right-clicked, for "yes"), they give it, one landmass to a line (look.lookout.report). Last,
    /// with other ships in sight, the ship report (look.lookout.ships). Tiers with nothing to say are skipped. What is in
    /// sight is the lookout's island memory and <see cref="LookoutShips"/>, taken once when the talk begins so the tiers agree.
    /// </summary>
    internal static class LookoutReports
    {
        private const string Phase = "Chatter";
        /// <summary>Seconds of quiet after a line before the next tier, while still looked at.</summary>
        private const float TierGap = 1.5f;
        /// <summary>After offering the full report: the Captain's pause, kept looking at, reads as "yes".</summary>
        private const float AnswerGap = 2.5f;

        private enum Tier { Offer, Land, Ships, Things }

        private static string _crewId;
        private static readonly Queue<Tier> _toCome = new Queue<Tier>();
        private static bool _offered;
        private static float _quietSince = -1f;
        private static bool _hurry;
        private static List<LookoutSighting> _sightings = new List<LookoutSighting>();
        private static List<ShipSighting> _ships = new List<ShipSighting>();
        private static List<Api.SightingInfo> _things = new List<Api.SightingInfo>();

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
            Reset();
            _crewId = c.Id;
            _sightings = LandToReport();
            _ships = ShipsToReport();
            _things = ThingsToReport();
            if (LookoutSightings.Others(_sightings) > 0)
            {
                _toCome.Enqueue(Tier.Offer);
                _toCome.Enqueue(Tier.Land);
            }
            if (_ships.Count > 0)
                _toCome.Enqueue(Tier.Ships);
            if (_things.Count > 0)
                _toCome.Enqueue(Tier.Things);
            return SayFirst(c, _sightings, _ships.Count > 0);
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
            float gap = _offered ? AnswerGap : TierGap;
            if (PlayClock.Now - _quietSince < gap && !_hurry)
                return;
            _quietSince = -1f;
            _hurry = false;
            if (_toCome.Count == 0)
            {
                Reset();
                return;
            }
            var tier = _toCome.Dequeue();
            _offered = tier == Tier.Offer;
            if (tier == Tier.Offer)
                SayMore(lookedAt, LookoutSightings.Others(_sightings));
            else if (tier == Tier.Land)
                SayReport(lookedAt, _sightings);
            else if (tier == Tier.Ships)
                SayShips(lookedAt, _ships);
            else
                SayThings(lookedAt, _things);
        }

        /// <summary>
        /// Ordered from the command wheel: the full report, land then ships, straight away and all in one, with no first
        /// answer or offer. With nothing in sight, the first answer says so instead. Yelled down to the Captain: heard and shown
        /// wherever the Captain is and whichever way they look.
        /// </summary>
        internal static string GiveFullReport(Crewman c)
        {
            Reset();
            var sightings = LandToReport();
            var ships = ShipsToReport();
            var things = ThingsToReport();
            if (ships.Count == 0 && things.Count == 0)
                return sightings.Count > 0 ? SayReport(c, sightings, loud: true) : SayFirst(c, sightings, false, loud: true);
            var rows = sightings.Count > 0 ? LandRows(c, sightings).ToArray()
                : Row(c, LookoutSightings.FirstKey(sightings), CrewChats.Situation().Set("has_ships", ships.Count > 0 ? "yes" : "no"));
            return SayRows(c, "look.lookout.report", rows.Concat(ShipRows(c, ships)).Concat(ThingRows(c, things)), loud: true);
        }

        internal static void Reset()
        {
            _crewId = null;
            _toCome.Clear();
            _offered = false;
            _quietSince = -1f;
            _hurry = false;
            _sightings = new List<LookoutSighting>();
            _ships = new List<ShipSighting>();
            _things = new List<Api.SightingInfo>();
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

        /// <summary>Every other ship in sight, in report order.</summary>
        internal static List<ShipSighting> Ships() =>
            LookoutShips.Instance?.InSight.ToList() ?? new List<ShipSighting>();

        /// <summary>What other mods' sources have in sight, nearest first (docs/CrewApi.md, Lookout: sighting sources).</summary>
        internal static List<Api.SightingInfo> Things() =>
            ModSightings.Instance?.InSight.ToList() ?? new List<Api.SightingInfo>();

        // What the Captain wants to hear of it (LookoutSettings: ships or not, all or the nearest of each kind).
        private static LookoutSettings Policies => VirtualCrewManager.Instance.Settings.Lookout;

        // In report order, the first is the nearest one made out, or the nearest glimpse.
        private static List<LookoutSighting> LandToReport()
        {
            var land = Sightings();
            return Policies.NearestOnly ? land.Take(1).ToList() : land;
        }

        private static List<ShipSighting> ShipsToReport() =>
            Policies.LeaveShipsOut ? new List<ShipSighting>() : Policies.ForReport(Ships(), s => "", s => s.Distance);

        private static List<Api.SightingInfo> ThingsToReport() => Policies.ForReport(Things(), t => t.Kind, t => t.Distance);

        // ------------------------------------------------------------------ the answers

        internal static string SayFirst(Crewman c, IReadOnlyList<LookoutSighting> ordered, bool ships, bool loud = false)
        {
            var ctx = CrewChats.Situation().Set("has_ships", ships ? "yes" : "no");
            if (ordered.Count > 0)
                Describe(ctx, ordered[0]);
            return Say(c, LookoutSightings.FirstKey(ordered), ctx, loud);
        }

        internal static string SayMore(Crewman c, int others) =>
            Say(c, "look.lookout.more", CrewChats.Situation().Set("count", others));

        internal static string SayReport(Crewman c, IReadOnlyList<LookoutSighting> ordered, bool loud = false) =>
            SayRows(c, "look.lookout.report", LandRows(c, ordered), loud);

        internal static string SayShips(Crewman c, IReadOnlyList<ShipSighting> ordered) =>
            SayRows(c, "look.lookout.ships", ShipRows(c, ordered), false);

        internal static string SayThings(Crewman c, IReadOnlyList<Api.SightingInfo> things) =>
            SayRows(c, "look.lookout.things", ThingRows(c, things), false);

        private static IEnumerable<string> ThingRows(Crewman c, IReadOnlyList<Api.SightingInfo> things) =>
            things.SelectMany(t => Row(c, "look.lookout.thing", CrewChats.Situation().Set("thing", t.Thing)
                .Set("bearing16", CompassWords.Point16(t.Bearing)).Set("bearing8", CompassWords.Point8(t.Bearing))));

        private static string SayRows(Crewman c, string key, IEnumerable<string> lines, bool loud)
        {
            var rows = lines.ToArray();
            if (rows.Length == 0)
                return "no report lines";
            return Say(c, key, CrewChats.Situation().Set("report", string.Join("\n", rows)), loud);
        }

        // Unfamiliar landmasses share one row: "Unknown lands to the west, southwest and north."
        private static List<string> LandRows(Crewman c, IReadOnlyList<LookoutSighting> ordered) =>
            LookoutSightings.Rows(ordered).SelectMany(row => Row(c, row.Key, Describe(CrewChats.Situation(), row.Sighting)
                .Set("count", row.Bearings.Count)
                .Set("bearings", LookoutSightings.JoinWords(row.Bearings.Select(b => CompassWords.Point16(b)))))).ToList();

        private static List<string> ShipRows(Crewman c, IReadOnlyList<ShipSighting> ordered) =>
            ShipSightings.Rows(ordered).SelectMany(row =>
            {
                var ctx = CrewChats.Situation().Set("count", row.Count);
                if (row.Sighting != null) Describe(ctx, row.Sighting);
                if (row.Ships != null) ctx.Set("ships", row.Ships).Set("bearings", row.Bearings);
                return Row(c, row.Key, ctx);
            }).ToList();

        // One line of a report; none when no line fits.
        private static string[] Row(Crewman c, string key, LineContext ctx)
        {
            var line = CrewSpeech.Picker.Pick(key, ctx.WithSpeaker(c, CrewSpeech.IsFemale(c)));
            return line != null ? new[] { line.Text } : new string[0];
        }

        /// <summary>The ship's facts for a line: {ship}, {a_ship}, {bearing16}, {bearing8}, {course} and {colors}.</summary>
        internal static LineContext Describe(LineContext ctx, ShipSighting s) =>
            ctx.Set("ship", s.Ship).Set("a_ship", s.AShip).Set("course", CompassWords.Point8(s.Course))
                .Set("flagged", s.Flagged).Set("colors", s.Colors)
                .Set("bearing16", CompassWords.Point16(s.Bearing)).Set("bearing8", CompassWords.Point8(s.Bearing));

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
            string ships = LookoutShips.Describe();
            if (ships != "") rows.Add(ships);
            string things = ModSightings.Describe();
            if (things != "") rows.Add(things);
            return rows.Count == 0 ? "nothing in sight" : string.Join("\n", rows.ToArray());
        }
    }
}
