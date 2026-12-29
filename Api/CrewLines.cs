using System;
using System.Collections.Generic;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// Facts for the crew's lines (the guide, Lines for the crew). A mod that knows something the crew could talk about (the
    /// heat, the news from port) gives it a key, and lines may then test it, "(mymod_heat=hot)", and say it, "{mymod_heat}":
    /// your own in a VirtualCrewLines folder, and the player's.
    /// </summary>
    public static class CrewLines
    {
        private static readonly Dictionary<string, Func<string>> Facts = new Dictionary<string, Func<string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Adds a fact, or replaces it. It is there whenever the crew talk about things in general: idle muttering, conversations,
        /// what they answer when looked at or asked.
        /// </summary>
        /// <param name="key">Letters and "_" only, starting with your mod's name: "mymod_heat". Our own keys are refused.</param>
        /// <param name="value">What it is now, or null when there is nothing to say: a line that tests it is then left out.</param>
        /// <remarks>
        /// <paramref name="value"/> is asked at most once a second while someone might speak, and as each sight with a mod's instrument begins. If it throws, the fact is dropped.
        /// Add facts from your Awake: lines read before the fact was known are read again, which takes a moment.
        /// </remarks>
        /// <exception cref="ArgumentException">The key isn't of that form, or is one of ours.</exception>
        public static void AddFact(string key, Func<string> value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            if (!LineLibrary.IsFactKey(key))
                throw new ArgumentException("A fact's key is letters and \"_\", starting with your mod's name: \"mymod_heat\", not \"" + key + "\".", nameof(key));
            if (new LineLibrary().KnownConditions.Contains(key))
                throw new ArgumentException("\"" + key + "\" is a fact of Virtual Crew's own.", nameof(key));
            bool known = Facts.ContainsKey(key);
            Facts[key] = value;
            if (!known)
                CrewSpeech.FactsChanged();
        }

        /// <summary>Takes a fact away; false when there was none.</summary>
        public static bool RemoveFact(string key) => key != null && Facts.Remove(key);

        internal static IEnumerable<string> Keys => Facts.Keys;

        internal static void AddTo(LineContext ctx)
        {
            if (Facts.Count == 0)
                return;
            List<string> failed = null;
            foreach (var fact in Facts)
                try
                {
                    string value = fact.Value();
                    if (!string.IsNullOrEmpty(value))
                        ctx.Set(fact.Key, value);
                }
                catch (Exception e)
                {
                    (failed ?? (failed = new List<string>())).Add(fact.Key);
                    CrewDebugLog.Warn("CrewApi", "The fact \"" + fact.Key + "\" threw and is dropped: " + e);
                }
            if (failed != null)
                foreach (string key in failed)
                    Facts.Remove(key);
        }
    }
}
