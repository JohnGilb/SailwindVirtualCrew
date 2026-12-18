using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The rules for mods' stations (docs/CrewApi.md, Stations), apart from Unity: which keys are acceptable and what
    /// happens to duplicates. The plugin feeds it each provider's specs on every scan and keeps what it accepts.
    /// </summary>
    public sealed class StationCatalog
    {
        /// <summary>Why a key is refused, or null when it is fine: "&lt;modId&gt;." then at least one character.</summary>
        public static string CheckKey(string modId, string key)
        {
            if (string.IsNullOrEmpty(modId))
                return "the provider has no ModId";
            if (string.IsNullOrEmpty(key))
                return "a station has no Key";
            if (!key.StartsWith(modId + ".", StringComparison.Ordinal) || key.Length <= modId.Length + 1)
                return "station key '" + key + "' must start with '" + modId + ".'";
            if (key.IndexOf('|') >= 0)
                return "station key '" + key + "' contains '|' (reserved for built-in stations)";
            return null;
        }

        /// <summary>The stations' type name in the station list: never one of the built-in types (helm, rope, bilge).</summary>
        public static string TypeNameFor(string modId) => "mod:" + modId;

        private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _reported = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>A problem found during the scan; each distinct message is raised once per catalog.</summary>
        public event Action<string, string> Problem;

        /// <summary>Starts a new scan: every key is free again.</summary>
        public void BeginScan() => _keys.Clear();

        /// <summary>
        /// Whether <paramref name="key"/> from <paramref name="modId"/> joins the station list: a good key, not taken
        /// earlier in this scan (the first provider to give a key keeps it).
        /// </summary>
        public bool Accept(string modId, string key)
        {
            string problem = CheckKey(modId, key);
            if (problem == null && !_keys.Add(key))
                problem = "station key '" + key + "' is given twice; the first is kept";
            if (problem == null)
                return true;
            if (_reported.Add(modId + ": " + problem))
                Problem?.Invoke(modId, problem);
            return false;
        }
    }
}
