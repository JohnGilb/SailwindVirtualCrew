using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>The core's clock, from the game: the day and Sun.globalTime, Unity's scaled and real time, and the play clock.</summary>
    internal sealed class UnityGameClock : IGameClock
    {
        // Sun.globalTime wraps at 24 and the game counts the day apart, so the day keeps the clock increasing.
        public double GameHours => Sun.sun != null ? GameState.day * 24.0 + Sun.sun.globalTime : 0.0;
        public double RealSeconds => Time.realtimeSinceStartup;
        public double WorldSeconds => Time.time;
        public double PlaySeconds => PlayClock.Now;
    }
}
