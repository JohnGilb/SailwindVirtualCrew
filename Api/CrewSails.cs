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
        /// it alone; of several mods, the first with a name is heard. It is only what the crew and our windows show, and never saved.
        /// Dispose the result to end it.
        /// </summary>
        /// <param name="id">Your mod's id, a dot and a name: "mymod.sails".</param>
        /// <param name="name">What to call a sail now, or null: one line without tags, of which 40 characters are shown. It is given the object with the game's <c>Sail</c> on it.</param>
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
            return Time.unscaledTime < asked.At + 1f ? asked.Name : Ask(sail, asked);
        }

        // Apart from the above, which is called a lot: the lambda would cost memory there even when nothing is asked.
        private static string Ask(Sail sail, Asked asked)
        {
            asked.At = Time.unscaledTime;
            string name = Names.Through<string>(null, (ask, found) => found ?? ModText.Name(ask(sail.gameObject)));
            if (name != asked.Name) // the rest of the log may only have the new one
                CrewDebugLog.Info("CrewApi", "The sail " + sail.sailName + " on " + (sail.transform.parent ? sail.transform.parent.name : "no mast")
                    + (name == null ? " has no name from a mod any more" : " is called \"" + name + "\" by a mod"));
            return asked.Name = name;
        }

        internal static void NewGame() => Names.Reset();
    }
}
