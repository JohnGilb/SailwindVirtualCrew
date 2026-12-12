using System;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Real time that stands still while the game is paused. The game's Escape menu pauses by holding
    /// <see cref="Time.timeScale"/> at 0, which freezes <see cref="Time.time"/> but not <see cref="Time.unscaledTime"/>;
    /// speech and crew downtime run on real time (so sleep's time acceleration doesn't rush them), and on the bare
    /// unscaled clock they carried on behind the menu. This clock advances by the unscaled frame time only while
    /// the game runs, and pauses and resumes every crew voice with the game.
    /// </summary>
    internal static class PlayClock
    {
        private static int _frame = -1;
        private static bool _started;
        private static float _now;
        private static float _dt;
        private static bool _wasPaused;

        /// <summary>The game is paused (its menu holds time still).</summary>
        internal static bool Paused => Time.timeScale == 0f;

        /// <summary>Seconds of unpaused real time; starts at <see cref="Time.unscaledTime"/>.</summary>
        internal static float Now
        {
            get { Advance(); return _now; }
        }

        /// <summary>This frame's unpaused real time: 0 while paused.</summary>
        internal static float DeltaTime
        {
            get { Advance(); return _dt; }
        }

        /// <summary>Raised when the game pauses (true) or resumes (false).</summary>
        internal static event Action<bool> PausedChanged;

        /// <summary>Brings the clock up to this frame. Called early in each frame; reading it does the same.</summary>
        internal static void Tick() => Advance();

        private static void Advance()
        {
            int frame = Time.frameCount;
            if (frame == _frame)
                return;
            _frame = frame;

            bool paused = Paused;
            if (!_started)
            {
                _started = true;
                _now = Time.unscaledTime;
                _dt = 0f;
                _wasPaused = paused;
                return;
            }

            _dt = paused ? 0f : Time.unscaledDeltaTime;
            _now += _dt;
            if (paused != _wasPaused)
            {
                _wasPaused = paused;
                try { PausedChanged?.Invoke(paused); }
                catch (Exception e) { CrewDebugLog.Warn("PlayClock", "A pause listener threw: " + e.Message); }
            }
        }

        /// <summary>Teardown (hot reload): the next generation starts its own clock.</summary>
        internal static void Shutdown()
        {
            PausedChanged = null;
            _started = false;
            _frame = -1;
        }
    }
}
