using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Other mods' instruments (<see cref="NavigationInstrument"/>) behind the core's <see cref="Instrument"/>s: their
    /// items, and every call into the mod, guarded. One that throws is out of use until the next load.
    /// </summary>
    internal static class ModInstruments
    {
        private const float AskEverySeconds = 1f;

        private sealed class Entry
        {
            internal NavigationInstrument Mod;
            internal InstrumentItem[] Needs;
            // From the last search for tools, for the window: one place for each of Needs, null where it wasn't found.
            internal ShipItem[] Seen;
            internal float AskedAt = float.MinValue;
            internal string WhyNot;
        }

        private static readonly HookList<NavigationInstrument> Hooks = new HookList<NavigationInstrument>(ApiHost.ReportFailure);
        private static readonly Dictionary<Instrument, Entry> Entries = new Dictionary<Instrument, Entry>();

        /// <summary>One was registered, or a game loaded, since the last search: until it is searched for, it has no button.</summary>
        internal static bool Unsearched { get; private set; }

        internal static void Register(NavigationInstrument mod)
        {
            if (mod == null) throw new ArgumentNullException(nameof(mod));
            if (Hooks.IsLive(mod)) throw new ArgumentException("'" + mod.Id + "' is already registered", nameof(mod));
            string id = mod.Id, name = mod.DisplayName;
            string problem = HookList<NavigationInstrument>.CheckId(id);
            if (problem != null) throw new ArgumentException(problem, nameof(mod));
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("give it a display name", nameof(mod));
            var needs = mod.Items?.ToArray();
            if (needs == null || needs.Length == 0 || needs.Contains(null)) throw new ArgumentException("say which items it needs (Items)", nameof(mod));
            int dial = mod.DialMinutes;
            if (dial < 1 || dial > 60) throw new ArgumentException("DialMinutes is 1 to 60", nameof(mod));
            var added = Instruments.Add(id, name, needs[0].Name, mod.FromLocalHour, mod.UntilLocalHour, mod.NeedsSky,
                (float)Math.Max(0, mod.SpentFor.Value), mod.OrderedAt, mod.Supersedes, dial);
            Hooks.Add(id, mod);
            Entries[added] = new Entry { Mod = mod, Needs = needs, Seen = new ShipItem[needs.Length] };
            Unsearched = true;
        }

        internal static bool Unregister(NavigationInstrument mod)
        {
            var instrument = Entries.FirstOrDefault(e => ReferenceEquals(e.Value.Mod, mod)).Key;
            if (mod == null || instrument == null)
                return false;
            Entries.Remove(instrument);
            Instruments.Remove(instrument);
            return Hooks.Remove(mod);
        }

        internal static void NewGame()
        {
            Hooks.Reset();
            Unsearched = Entries.Count > 0;
        }

        private static bool TryGet(Instrument instrument, out Entry entry) =>
            Entries.TryGetValue(instrument, out entry) && Hooks.IsLive(entry.Mod);

        // ------------------------------------------------------------------ items

        /// <summary>Goes through what a search for tools found; the ids of those with everything they need.</summary>
        internal static List<string> Search(IReadOnlyList<ShipItem> aboard)
        {
            Unsearched = false;
            var complete = new List<string>();
            foreach (var pair in Entries.ToList())
            {
                pair.Value.Seen = Find(pair.Value, aboard);
                pair.Value.AskedAt = float.MinValue;
                if (Hooks.IsLive(pair.Value.Mod) && pair.Value.Seen.All(i => i))
                    complete.Add(pair.Key.Id);
            }
            return complete;
        }

        private static ShipItem[] Find(Entry entry, IReadOnlyList<ShipItem> aboard)
        {
            var found = new ShipItem[entry.Needs.Length];
            for (int n = 0; n < found.Length; n++)
                foreach (var item in aboard)
                    if (!found.Contains(item) && Hooks.Ask(entry.Mod, _ => entry.Needs[n].Matches(item), false))
                    {
                        found[n] = item;
                        break;
                    }
            return found;
        }

        /// <summary>Its first item was there at the last search, so the window has a button for it.</summary>
        internal static bool FirstItemSeen(Instrument instrument) => TryGet(instrument, out var entry) && entry.Seen[0];

        /// <summary>What it needs, searched for now. False, with what is missing, when something isn't there.</summary>
        internal static bool TryFindItems(Instrument instrument, out IReadOnlyList<ShipItem> items, out string missing)
        {
            items = null;
            missing = instrument.Label.ToLowerInvariant();
            if (!TryGet(instrument, out var entry))
                return false;
            var found = Find(entry, LocatorUtils.ItemsOnCurrentVessel());
            int gap = Array.FindIndex(found, i => !i);
            if (gap >= 0)
                missing = entry.Needs[gap].Name;
            items = found;
            return gap < 0 && Hooks.IsLive(entry.Mod);
        }

        // ------------------------------------------------------------------ asking the mod

        /// <summary>The mod's last word on using it with these items: null for yes, else why not.</summary>
        internal static string WhyNot(Instrument instrument, IReadOnlyList<ShipItem> items)
        {
            if (!TryGet(instrument, out var entry))
                return instrument.Label + " isn't working.";
            return Hooks.Ask(entry.Mod, m => m.CanUse(new InstrumentContext(items), out string why) ? null
                : string.IsNullOrEmpty(why) ? instrument.Label + " can't be used now." : why, instrument.Label + " isn't working.");
        }

        /// <summary>As <see cref="WhyNot"/>, with the items of the last search, asked once a second at most: for the window.</summary>
        internal static string WhyNotNow(Instrument instrument)
        {
            if (!TryGet(instrument, out var entry))
                return instrument.Label + " isn't working.";
            if (!entry.Seen.All(i => i))
                return "Can't find " + entry.Needs[Array.FindIndex(entry.Seen, i => !i)].Name + " nearby!";
            float now = Time.realtimeSinceStartup;
            if (now - entry.AskedAt >= AskEverySeconds)
            {
                entry.AskedAt = now;
                entry.WhyNot = WhyNot(instrument, entry.Seen);
            }
            return entry.WhyNot;
        }

        /// <summary>Begins using it: the mod is asked for its sights as they are taken.</summary>
        internal static SightTurn Begin(Instrument instrument, SightSession session)
        {
            var mod = Entries[instrument].Mod;
            return new SightTurn(() => mod.Take(session), ex => Hooks.Fail(mod, ex),
                problem => CrewDebugLog.WarnKeyed("Api", "sights:" + instrument.Id, instrument.Id + " " + problem + "."));
        }

        /// <summary>
        /// A measurement's function as it is now, guarded: it gives no number once the mod's code has thrown, and then the
        /// instrument is left out.
        /// </summary>
        internal static Func<double, double, double> AtThisTime(Instrument instrument, Measurement measurement)
        {
            var mod = Entries.TryGetValue(instrument, out var entry) ? entry.Mod : null;
            var time = GameHours.Now;
            bool broken = false;
            return (latitude, longitude) =>
            {
                if (broken) return double.NaN;
                try
                {
                    return measurement.At(latitude, longitude, time);
                }
                catch (Exception ex)
                {
                    broken = true;
                    if (mod != null) Hooks.Fail(mod, ex);
                    return double.NaN;
                }
            };
        }

        /// <summary>
        /// What a measurement truly reads aboard: at the ship's place, or where a navigator who is lost thinks that is. False
        /// when it throws or gives no number, which leaves the instrument out.
        /// </summary>
        internal static bool TryRead(Instrument instrument, Measurement measurement, Func<double, double, double> at,
            double latitude, double longitude, double lostNorth, double lostEast, out double read)
        {
            read = double.NaN;
            if (!TryGet(instrument, out var entry))
                return false;
            try
            {
                read = measurement.Reads != null ? measurement.Reads() : at(latitude, longitude);
            }
            catch (Exception ex)
            {
                Hooks.Fail(entry.Mod, ex);
                return false;
            }
            if (lostNorth != 0 || lostEast != 0)
                read += at(latitude + lostNorth, longitude + lostEast) - at(latitude, longitude);
            if (!double.IsNaN(read) && !double.IsInfinity(read))
                return true;
            if (Hooks.IsLive(entry.Mod))
                Hooks.Fail(entry.Mod, new InvalidOperationException("the measurement '" + measurement.Name + "' gave no number"));
            return false;
        }

        /// <summary>Seconds one sight takes this navigator.</summary>
        internal static float SightSeconds(Instrument instrument, Crewman navigator)
        {
            if (!TryGet(instrument, out var entry))
                return 0f;
            string problem = null;
            double seconds = Hooks.Ask(entry.Mod, m => StatCurves.Scale(m.SightSpeed, CrewQueryService.StatsOf(navigator), m.SightTime, out problem).Value, 0.0);
            if (problem != null)
                CrewDebugLog.WarnKeyed("Api", "sightspeed:" + instrument.Id, instrument.Id + ": " + problem + ".");
            return double.IsNaN(seconds) ? 0f : (float)Math.Max(0, seconds);
        }
    }
}
