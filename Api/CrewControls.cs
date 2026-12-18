using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// Control holds from the game's side (docs/CrewApi.md, Control holds): keys for the game's sails, and what the
    /// crew's own work holds. Take and release holds with <see cref="VirtualCrewApi.Controls"/>.
    /// </summary>
    public static class CrewControls
    {
        /// <summary>
        /// The key for one of the crew's boat's sails, from the game's sail component (a <c>Sail</c>, or anything on
        /// its GameObject). Null when it isn't one of the crew's boat's sails.
        /// </summary>
        public static ControlKey? SailKey(Component sail)
        {
            if (!sail)
                return null;
            var real = sail as Sail ?? sail.GetComponent<Sail>();
            string id = IdOf(real);
            return id != null ? ControlKey.Sail(id) : (ControlKey?)null;
        }

        /// <summary>The keys of every sail on the crew's boat (for a mod that holds some of them).</summary>
        /// <remarks>Cost: moderate, a walk over every sail and a new list. Keep the result until the boat changes.</remarks>
        public static IReadOnlyList<ControlKey> SailKeys() =>
            VirtualCrewManager.Instance?.AllSails?.Select(s => s.getDefaultIdentifier()).Where(id => !string.IsNullOrEmpty(id))
                .Distinct().Select(ControlKey.Sail).ToList()
            ?? (IReadOnlyList<ControlKey>)Array.Empty<ControlKey>();

        // ------------------------------------------------------------------ the crew's side

        private static ControlBoard Board => CrewRuntime.Current?.Core.Controls;

        /// <summary>The hold that stops <paramref name="source"/> working <paramref name="key"/>, or null.</summary>
        internal static ControlHoldInfo BlockerFor(ControlKey key, CommandSource source) => Board?.BlockerFor(key, source);

        /// <summary>"the helm is held by dw.boarding (alongside)", for logs and refusals.</summary>
        internal static string Describe(ControlHoldInfo hold) =>
            hold == null ? null : hold.Key + " is held by " + hold.HolderId + (hold.Reason != null ? " (" + hold.Reason + ")" : "");

        /// <summary>The controls a task works, read off its sail dimensions: each sail's ropes and settings, and the anchor rode.</summary>
        internal static IEnumerable<ControlKey> ControlsOf(CrewTask task)
        {
            var keys = new HashSet<ControlKey>();
            foreach (var dim in task.Dimensions)
            {
                if (!(dim is SailDimension d))
                    continue;
                if (d.Owner is RopeControllerAnchor)
                    keys.Add(ControlKey.Anchor);
                else if (d.Owner is Sail sail)
                    AddSail(keys, sail);
                else if (d.Owner is RopeController rope)
                    AddSail(keys, SailOfRope(rope));
            }
            return keys;
        }

        private static void AddSail(HashSet<ControlKey> keys, Sail sail)
        {
            string id = IdOf(sail);
            if (id != null)
                keys.Add(ControlKey.Sail(id));
        }

        private static string IdOf(Sail real)
        {
            if (!real)
                return null;
            var sails = VirtualCrewManager.Instance?.AllSails;
            if (sails == null)
                return null;
            for (int i = 0; i < sails.Count; i++)
                if (sails[i] != null && sails[i].getRealSail() == real)
                    return sails[i].getDefaultIdentifier();
            return null;
        }

        // A rope's sail, found once (by reflection on the game's rope controllers).
        private static readonly Dictionary<int, Sail> RopeSails = new Dictionary<int, Sail>();

        private static Sail SailOfRope(RopeController rope)
        {
            int id = rope.GetInstanceID();
            if (RopeSails.TryGetValue(id, out var sail) && (sail || sail is null))
                return sail;
            if (RopeSails.Count > 512)
                RopeSails.Clear();
            sail = VesselScanner.SailOfRope(rope);
            RopeSails[id] = sail;
            return sail;
        }
    }
}
