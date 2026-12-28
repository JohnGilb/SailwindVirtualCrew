using System;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// Beta (<see cref="BetaVersion"/>). Put this on a bed, a hammock or a downtime item that moves on its own, or can't always be used: a crewman
    /// resting in it moves with <see cref="Follow"/>, and you can see that someone is in it. On the object itself or a parent
    /// of its bed; on a prefab it carries over into every copy. Without it the crew take a bed as fixed to the boat.
    ///
    /// How they lie is worked out once, as they get in, and kept in Follow's own space, so nothing is asked of your mod
    /// while they rest: move the transform as you already do.
    /// </summary>
    /// <remarks>Cost: a few transforms a frame for each body in sight, nothing for the rest.</remarks>
    [BetaApi("rest")]
    public sealed class CrewRestFrame : MonoBehaviour
    {
        /// <summary>
        /// This area of the API is in beta: it may change in any minor version, and this goes up with every change. Compare
        /// it with the value you built against, and call it from a class of your own inside try/catch.
        /// </summary>
        public static readonly int BetaVersion = 1;

        /// <summary>
        /// The part that swings: a crewman resting here moves and turns with it. Null: this object. A bed's sleep position
        /// should be a child of it, or move as it does.
        /// </summary>
        public Transform Follow;

        /// <summary>Follow's own axis that points up when it hangs still. An empty child without rotation keeps this simple.</summary>
        public Vector3 Up = Vector3.up;

        /// <summary>
        /// Whether the crew may rest here now. False for a hammock that is rolled up: it doesn't count as a bed or a place
        /// then, and whoever is in it gets up within a second or so.
        /// </summary>
        public bool Usable = true;

        [NonSerialized] private readonly List<string> _occupants = new List<string>();

        /// <summary>One of the crew is in it: lying down, or seated. The player isn't counted (see GameState.inBed).</summary>
        public bool Occupied => _occupants.Count > 0;

        /// <summary>The ids of the crew in it (CrewMemberInfo.Id).</summary>
        public IReadOnlyList<string> Occupants => _occupants;

        /// <summary>Someone got in or out. Reading <see cref="Occupied"/> in your Update is as good.</summary>
        public event Action<CrewRestFrame> OccupantsChanged;

        internal Transform Moving => Follow ? Follow : transform;

        internal static CrewRestFrame Of(Component item) => item ? item.GetComponentInParent<CrewRestFrame>() : null;

        /// <summary>False only for an item whose frame says it can't be used now.</summary>
        internal static bool Allows(Component item)
        {
            var frame = Of(item);
            return !frame || frame.Usable;
        }

        internal void Enter(string crewId)
        {
            if (string.IsNullOrEmpty(crewId) || _occupants.Contains(crewId))
                return;
            _occupants.Add(crewId);
            Tell();
        }

        internal void Leave(string crewId)
        {
            if (_occupants.Remove(crewId))
                Tell();
        }

        private void Tell()
        {
            var handlers = OccupantsChanged;
            if (handlers == null)
                return;
            foreach (Action<CrewRestFrame> handler in handlers.GetInvocationList())
                try { handler(this); }
                catch (Exception e) { CrewDebugLog.Warn("CrewApi", (handler.Method.DeclaringType?.Assembly.GetName().Name ?? "a mod") + ": its OccupantsChanged handler threw: " + e); }
        }
    }
}
