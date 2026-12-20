using System.Collections.Generic;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The game's own spring of each rudder a crew has stiffened. Shared by the flagship's autopilot and the helms of remote
    /// vessels: one can take over from the other while the rudder is still stiff, and must not take that for the game's.
    /// </summary>
    internal static class RudderSprings
    {
        private static readonly Dictionary<int, Vector2> Own = new Dictionary<int, Vector2>();

        /// <summary>Spring (x) and damper (y) as the game has them.</summary>
        internal static Vector2 Of(HingeJoint hinge)
        {
            if (hinge.spring.spring != Autopilot.StiffRudderSpring)
                return Own[hinge.GetInstanceID()] = new Vector2(hinge.spring.spring, hinge.spring.damper);
            return Own.TryGetValue(hinge.GetInstanceID(), out var own) ? own : new Vector2(50f, 10f);
        }
    }
}
