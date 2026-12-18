using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>How much a kind of sighting matters, which sets its default <see cref="SightingPolicy"/>.</summary>
    public enum SightingImportance
    {
        /// <summary>Called out (a bottle, a shoal of fish).</summary>
        Routine,
        /// <summary>Called out with the bell, which wakes the Captain (a wreck, a squall line).</summary>
        Notable,
        /// <summary>Called with the bell and yelled, as collision warnings are, held until the Captain can hear it (a pirate closing).</summary>
        Alarm,
    }

    /// <summary>What the lookout does about a kind of sighting: the player's choice, per kind, in the Lookout's policies.</summary>
    public enum SightingPolicy
    {
        /// <summary>Not called; still in the lookout's list, the report and <c>InSight()</c>, and still raises events.</summary>
        Ignore = 0,
        Call = 1,
        /// <summary>Called, and the bell rung.</summary>
        Bell = 2,
    }

    public static class SightingPolicies
    {
        /// <summary>The policy a kind starts with until the player chooses.</summary>
        public static SightingPolicy DefaultFor(SightingImportance importance) =>
            importance == SightingImportance.Routine ? SightingPolicy.Call : SightingPolicy.Bell;
    }

    /// <summary>One thing the lookout has in sight, as a read-only snapshot.</summary>
    public sealed class SightingInfo
    {
        public SightingInfo(string kind, string key, string thing, bool identified, double bearing, double distance, bool canBeMarked)
        {
            Kind = kind;
            Key = key;
            Thing = thing;
            Identified = identified;
            Bearing = bearing;
            Distance = distance;
            CanBeMarked = canBeMarked;
        }

        /// <summary>"dw.pirate"; the built-in kinds are "vc.land" and "vc.ship".</summary>
        public string Kind { get; }
        /// <summary>The source's own key for it (a ship's or island's id for the built-in kinds).</summary>
        public string Key { get; }
        /// <summary>What the lookout calls it now: "a sail", then "a pirate brig" once made out.</summary>
        public string Thing { get; }
        public bool Identified { get; }
        /// <summary>Compass bearing from the crew's boat, degrees clockwise from north.</summary>
        public double Bearing { get; }
        /// <summary>Metres from the crew's boat.</summary>
        public double Distance { get; }
        public bool CanBeMarked { get; }

        public override string ToString() => Kind + " " + Key + ": " + Thing + " at " + Math.Round(Bearing) + "°, " + Math.Round(Distance) + " m";
    }

    /// <summary>The lookout sighted something, made it out, or lost sight of it. <see cref="How"/>: sighted, identified, lost.</summary>
    public sealed class CrewSightingChanged : CrewApiEvent
    {
        public CrewSightingChanged(string kind, string key, string thing, bool identified, double bearing, double distance, string how)
        {
            Kind = kind;
            Key = key;
            Thing = thing;
            Identified = identified;
            Bearing = bearing;
            Distance = distance;
            How = how;
        }

        public string Kind { get; }
        public string Key { get; }
        public string Thing { get; }
        public bool Identified { get; }
        public double Bearing { get; }
        public double Distance { get; }
        public string How { get; }
    }
}

namespace SailwindVirtualCrew.Core
{
    /// <summary>One candidate from a sighting source, as a sweep of the lookout finds it.</summary>
    public sealed class SightingFix
    {
        /// <summary>Unique across sources ("dw.pirate|brig7").</summary>
        public string Key;
        public double Distance;
        /// <summary>How far off the lookout could see it (<see cref="ShipSightings.VisibleRange"/>).</summary>
        public double Range;
        /// <summary>How far off it is made out; at or below <see cref="Range"/>.</summary>
        public double IdentifyRange;
        /// <summary>Land stands between it and the lookout.</summary>
        public bool Hidden;
        /// <summary>The source says the lookout can't miss it: seen and made out at once, whatever the range.</summary>
        public bool Instant;
    }

    public enum SightingNewsKind { Sighted, Identified, Lost }

    public struct SightingNews
    {
        public string Key;
        public SightingNewsKind Kind;
        /// <summary>For <see cref="SightingNewsKind.Sighted"/>: already made out when first seen.</summary>
        public bool Identified;

        public override string ToString() => Kind + " " + Key + (Kind == SightingNewsKind.Sighted && Identified ? " (made out)" : "");
    }

    /// <summary>
    /// What the lookout knows of the things mods ask it to watch for (docs/CrewApi.md, Lookout: sighting sources), from
    /// one sweep to the next: in sight (with the ships' margin before it is lost), made out, and what is news. Pure; the
    /// plugin measures the ranges.
    /// </summary>
    public sealed class SightingContacts
    {
        private sealed class Contact
        {
            public bool InSight, Identified;
        }

        private readonly Dictionary<string, Contact> _contacts = new Dictionary<string, Contact>();

        public bool InSight(string key) => _contacts.TryGetValue(key, out var c) && c.InSight;
        public bool Identified(string key) => _contacts.TryGetValue(key, out var c) && c.InSight && c.Identified;
        public IEnumerable<string> Keys => _contacts.Where(kv => kv.Value.InSight).Select(kv => kv.Key);

        public void Clear() => _contacts.Clear();

        /// <summary>Forgets one thing without calling it lost (its source went away).</summary>
        public void Remove(string key) => _contacts.Remove(key);

        /// <summary>
        /// A sweep. Returns what is news, nearest first: sighted, made out, lost (a thing no longer given counts as lost).
        /// <paramref name="quiet"/>: the watch has just begun, so what is in sight is known without being news.
        /// </summary>
        public List<SightingNews> Update(IEnumerable<SightingFix> fixes, bool quiet)
        {
            var news = new List<SightingNews>();
            var given = new HashSet<string>();
            foreach (var f in fixes.Where(f => f != null && f.Key != null).OrderBy(f => f.Distance))
            {
                if (!given.Add(f.Key))
                    continue;
                _contacts.TryGetValue(f.Key, out var c);
                bool was = c != null && c.InSight;
                bool wasMadeOut = was && c.Identified;
                bool now = f.Instant || !f.Hidden && f.Distance <= f.Range * (was ? ShipContacts.LoseFactor : 1);
                bool madeOut = now && (f.Instant || wasMadeOut || f.Distance <= Math.Min(f.IdentifyRange, f.Range));
                if (!now)
                {
                    if (was)
                    {
                        _contacts.Remove(f.Key);
                        if (!quiet) news.Add(new SightingNews { Key = f.Key, Kind = SightingNewsKind.Lost });
                    }
                    continue;
                }
                if (c == null)
                    _contacts[f.Key] = c = new Contact();
                c.InSight = true;
                c.Identified = madeOut;
                if (quiet)
                    continue;
                if (!was)
                    news.Add(new SightingNews { Key = f.Key, Kind = SightingNewsKind.Sighted, Identified = madeOut });
                else if (madeOut && !wasMadeOut)
                    news.Add(new SightingNews { Key = f.Key, Kind = SightingNewsKind.Identified });
            }
            foreach (var key in _contacts.Keys.Where(k => !given.Contains(k)).ToList())
            {
                bool was = _contacts[key].InSight;
                _contacts.Remove(key);
                if (was && !quiet)
                    news.Add(new SightingNews { Key = key, Kind = SightingNewsKind.Lost });
            }
            return news;
        }
    }
}
