using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The things other mods ask the lookout to watch for (docs/CrewApi.md, Lookout: sighting sources), swept every two
    /// seconds while a lookout is posted, as <see cref="LookoutShips"/> sweeps ships: the same visibility model, land in
    /// the way, and a settling time when a watch begins. Each kind's policy (the Lookout's policies) says whether it is
    /// called, with the bell or not; every change is published as <see cref="SightingChanged"/> whatever the policy.
    /// </summary>
    internal sealed class ModSightings
    {
        internal static ModSightings Instance => CrewRuntime.Current?.ModSightings;

        private const string Phase = "Sightings";
        private const float SweepSeconds = 2f;
        private const float SettleSeconds = 10f;
        private const float WatchGapSeconds = 10f;
        /// <summary>Real seconds between bells for mods' sightings; a land bell or ship bell is its own.</summary>
        private const float BellSpacingSeconds = 60f;
        internal const int TerrainMask = 1 << 14;
        private const float DefaultIdentifyFraction = 0.4f;

        private sealed class Seen
        {
            internal ISightingSource Source;
            internal SightingCandidate Candidate;
            internal Vector3 Position;
        }

        private readonly SightingContacts _contacts = new SightingContacts();
        // The last sweep's candidates, by "kind|key".
        private Dictionary<string, Seen> _seen = new Dictionary<string, Seen>();
        // Sources that threw: off until the next load.
        private readonly HashSet<string> _failed = new HashSet<string>();
        private float _nextSweep, _quietUntil, _lastBell = float.NegativeInfinity;
        private float _lastWatched = float.NegativeInfinity;

        /// <summary>The sightings in sight at the last sweep, nearest first.</summary>
        internal IReadOnlyList<SightingInfo> InSight { get; private set; } = new List<SightingInfo>();

        internal void Reset()
        {
            _contacts.Clear();
            _seen = new Dictionary<string, Seen>();
            _failed.Clear();
            InSight = new List<SightingInfo>();
            _nextSweep = 0f;
            _lastWatched = float.NegativeInfinity;
        }

        /// <summary>A source was unregistered: what it gave is dropped without being called lost.</summary>
        internal void Forget(string kind)
        {
            foreach (var key in _seen.Keys.Where(k => k.StartsWith(kind + "|", StringComparison.Ordinal)).ToList())
            {
                _seen.Remove(key);
                _contacts.Remove(key);
            }
            InSight = InSight.Where(s => s.Kind != kind).ToList();
        }

        /// <summary>The posted lookout as a sweep sees them; null with nobody posted or no boat.</summary>
        internal static LookoutObserver Observer()
        {
            var lookout = VirtualCrewManager.Instance?.Lookout;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (lookout == null || !boat || !GameState.playing || GameState.currentlyLoading)
                return null;
            float zoom = VirtualCrewManager.Instance.GetLookoutSpyglassZoom();
            return new LookoutObserver(lookout.Name, LookoutReport.GetObservationEyePosition(lookout), DockingSurvey.SeaNow(),
                LookoutVisibility.GetEffectiveVisibilityThreshold(lookout, zoom), boat);
        }

        internal void Tick()
        {
            if (Time.time < _nextSweep)
                return;
            _nextSweep = Time.time + SweepSeconds;
            if (!GameState.playing || GameState.currentlyLoading)
            {
                Reset();
                return;
            }
            if (CrewLookout.Sources.Count == 0 && _seen.Count == 0)
                return;
            var observer = Observer();
            if (observer == null)
            {
                InSight = new List<SightingInfo>();
                return;
            }
            if (Time.unscaledTime - _lastWatched > WatchGapSeconds)
            {
                _contacts.Clear();
                _quietUntil = Time.time + SettleSeconds;
            }
            _lastWatched = Time.unscaledTime;
            Sweep(observer);
        }

        private void Sweep(LookoutObserver observer)
        {
            var seen = new Dictionary<string, Seen>();
            var fixes = new List<SightingFix>();
            var into = new List<SightingCandidate>();
            foreach (var source in CrewLookout.Sources.ToList())
            {
                string kind = source.Kind;
                if (_failed.Contains(kind))
                    continue;
                into.Clear();
                try
                {
                    source.Sweep(observer, into);
                }
                catch (Exception ex)
                {
                    _failed.Add(kind);
                    ApiHost.ReportFailure("sighting source " + kind, ex);
                    continue;
                }
                foreach (var c in into)
                {
                    if (string.IsNullOrEmpty(c.Key))
                        continue;
                    string key = kind + "|" + c.Key;
                    if (seen.ContainsKey(key))
                        continue;
                    seen[key] = new Seen { Source = source, Candidate = c, Position = c.WorldPosition };
                    fixes.Add(Fix(observer, key, c));
                }
            }

            bool quiet = Time.time < _quietUntil;
            var madeBefore = new HashSet<string>(_contacts.Keys.Where(_contacts.Identified));
            var news = _contacts.Update(fixes, quiet);
            var before = _seen;
            _seen = seen;
            InSight = _contacts.Keys.Where(seen.ContainsKey).Select(k => Info(k, seen[k], observer.Boat))
                .OrderBy(s => s.Distance).ToList();
            foreach (var n in news)
            {
                // What was lost is described as last seen: this sweep's candidate if it was still given, else the last.
                if (!seen.TryGetValue(n.Key, out var s))
                    before.TryGetValue(n.Key, out s);
                bool made = n.Kind == SightingNewsKind.Identified || n.Kind == SightingNewsKind.Sighted && n.Identified
                    || n.Kind == SightingNewsKind.Lost && madeBefore.Contains(n.Key);
                Report(n, s, made, observer.Boat);
            }
        }

        private static SightingFix Fix(LookoutObserver observer, string key, SightingCandidate c)
        {
            Vector3 to = c.WorldPosition - observer.EyePosition;
            to.y = 0f;
            float range = observer.RangeFor(c.HeightAboveSea);
            if (!c.SeenInstantly)
                range *= observer.ClearAirTo(c.WorldPosition, c.HeightAboveSea);
            float fraction = c.IdentifyFraction > 0f ? Mathf.Clamp01(c.IdentifyFraction) : DefaultIdentifyFraction;
            var fix = new SightingFix
            {
                Key = key,
                Distance = to.magnitude,
                Range = range,
                IdentifyRange = range * fraction,
                Instant = c.SeenInstantly,
            };
            // Land in the way is only looked for when it would matter.
            fix.Hidden = !c.SeenInstantly && fix.Distance <= range * ShipContacts.LoseFactor && observer.BehindLand(c.WorldPosition, c.HeightAboveSea);
            return fix;
        }

        private SightingInfo Info(string key, Seen s, Transform boat)
        {
            bool made = _contacts.Identified(key);
            Bearings(s.Position, boat, out double bearing, out double distance);
            return new SightingInfo(s.Source.Kind, s.Candidate.Key, Thing(s.Candidate, made), made, bearing, distance, s.Candidate.CanBeMarked);
        }

        private static string Thing(SightingCandidate c, bool made) =>
            made ? (c.Identified ?? c.Unidentified ?? "something") : (c.Unidentified ?? "something");

        private static void Bearings(Vector3 at, Transform boat, out double bearing, out double distance)
        {
            Vector3 to = at - (boat ? boat.position : at);
            to.y = 0f;
            bearing = ShipWatch.Bearing(to);
            distance = to.magnitude;
        }

        // ------------------------------------------------------------------ news

        private void Report(SightingNews news, Seen s, bool made, Transform boat)
        {
            if (s == null)
                return;
            var c = s.Candidate;
            string kind = s.Source.Kind;
            string thing = Thing(c, made);
            Bearings(s.Position, boat, out double bearing, out double distance);
            string how = news.Kind == SightingNewsKind.Sighted ? "sighted" : news.Kind == SightingNewsKind.Identified ? "identified" : "lost";

            var mgr = VirtualCrewManager.Instance;
            var importance = SafeImportance(s.Source);
            var policy = mgr?.Settings.Lookout.SightingPolicy(kind, importance) ?? SightingPolicies.DefaultFor(importance);
            CrewDebugLog.Info(Phase, kind + " " + how + ": " + thing + " " + CompassWords.Point16(bearing) + " "
                + Mathf.RoundToInt((float)distance) + " m (" + policy + (c.SeenInstantly ? ", seen instantly" : "") + ").");
            CrewRuntime.Current?.Core.Events.Publish(new SightingChanged
            {
                SightingKind = kind, Key = c.Key, Thing = thing, Identified = made, Bearing = bearing, Distance = distance, How = how,
            });

            if (policy == SightingPolicy.Ignore)
                return;
            bool bell = policy == SightingPolicy.Bell && news.Kind == SightingNewsKind.Sighted
                && (importance == SightingImportance.Alarm || !MooringLocator.IsCurrentBoatMooredFast())
                && Time.realtimeSinceStartup - _lastBell >= BellSpacingSeconds;
            if (bell)
            {
                _lastBell = Time.realtimeSinceStartup;
                CrewNavigationCoordinator.Instance?.RingLookoutShipBell();
            }

            string section = Section(kind, news.Kind == SightingNewsKind.Sighted ? null : how);
            var ctx = new LineContext().Set("thing", thing).Set("bearing16", CompassWords.Point16(bearing))
                .Set("bearing8", CompassWords.Point8(bearing)).Set("distance", Mathf.RoundToInt((float)distance));
            if (c.Tokens != null)
                foreach (var kv in c.Tokens)
                    if (!string.IsNullOrEmpty(kv.Key)) ctx.Set(kv.Key, kv.Value);

            // Alarms, and anything the bell rang for, are yelled and wait for the Captain to hear them; others are said
            // if the lookout may talk now.
            if (importance == SightingImportance.Alarm || bell)
                CrewReactions.QueueAlarm(() => Say(section, ctx, loud: true), label: "sighting " + kind);
            else
                Say(section, ctx, loud: false);
        }

        private static string Say(string section, LineContext ctx, bool loud)
        {
            var lookout = VirtualCrewManager.Instance?.Lookout;
            if (lookout == null) return "no lookout";
            string said = ChatterSystem.TrySay(lookout, section, ctx, 1, loud ? null : "lookout.sight", loud ? 0 : 20, force: loud, loud: loud);
            CrewDebugLog.Debug(Phase, section + ": " + said);
            return said;
        }

        /// <summary>The kind's own section when there is one ("bark.lookout.sight.dw.pirate.lost"), else ours.</summary>
        internal static string Section(string kind, string suffix)
        {
            string tail = suffix == null ? "" : "." + suffix;
            string own = "bark.lookout.sight." + kind + tail;
            return CrewSpeech.Lines?.Section(own) != null ? own : "bark.lookout.sight" + tail;
        }

        internal static SightingImportance SafeImportance(ISightingSource source)
        {
            try { return source.DefaultImportance; }
            catch { return SightingImportance.Routine; }
        }

        // ------------------------------------------------------------------ harness

        /// <summary>Harness: what is in sight from the sources, one to a line.</summary>
        internal static string Describe() =>
            string.Join("\n", (Instance?.InSight ?? new List<SightingInfo>()).Select(s => s.ToString()).ToArray());

        internal static void ResetForHarness() => Instance?.Reset();
    }
}
