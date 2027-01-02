using System;
using System.Runtime.CompilerServices;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Api
{
    /// <summary>The ship's sails, for other mods (the guide, Names for sails).</summary>
    public static class CrewSails
    {
        /// <summary>
        /// Names sails where the player hasn't named them in Virtual Crew. Given a sail, return what to call it, or null to leave
        /// it alone; of several mods, the first with a name is heard. It is only what the crew and our windows show: groups, orders
        /// and saves go on knowing the sail by its mast's object name, so that one should stay the same. Dispose the result to end it.
        /// </summary>
        /// <param name="id">Your mod's id, a dot and a name: "mymod.sails".</param>
        /// <param name="name">What to call a sail now, or null. It is given the object with the game's <c>Sail</c> on it.</param>
        /// <remarks>Asked about a sail at most once a second, while something shows its name.</remarks>
        public static IDisposable AddNames(string id, Func<GameObject, string> name) => Names.Add(id, name);

        private sealed class Asked
        {
            internal string Name;
            internal float At = float.NegativeInfinity;
        }

        private static readonly HookList<Func<GameObject, string>> Names = new HookList<Func<GameObject, string>>(ApiHost.ReportFailure);
        private static readonly ConditionalWeakTable<Sail, Asked> Known = new ConditionalWeakTable<Sail, Asked>();

        /// <summary>A mod's name for it, or null.</summary>
        internal static string NameOf(Sail sail)
        {
            if (Names.Count == 0 || !sail)
                return null;
            Asked asked = Known.GetOrCreateValue(sail);
            if (Time.unscaledTime < asked.At + 1f)
                return asked.Name;
            asked.At = Time.unscaledTime;
            string name = Names.Through<string>(null, (ask, found) => found ?? ask(sail.gameObject));
            name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            if (name != asked.Name) // the one that the rest of the log and the save may use
                CrewDebugLog.Info("CrewApi", "The sail " + sail.sailName + " on " + (sail.transform.parent ? sail.transform.parent.name : "no mast")
                    + (name == null ? " has no name from a mod any more" : " is called \"" + name + "\" by a mod"));
            return asked.Name = name;
        }

        internal static void NewGame() => Names.Reset();
    }
}
