using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>The core's clock, from the game: Sun.globalTime and Unity's real time.</summary>
    internal sealed class UnityGameClock : IGameClock
    {
        public double GameHours => Sun.sun != null ? Sun.sun.globalTime : 0.0;
        public double RealSeconds => Time.realtimeSinceStartup;
    }
}
