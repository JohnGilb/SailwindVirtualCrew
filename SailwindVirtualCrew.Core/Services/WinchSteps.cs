using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// How many steps a crewed winch takes through one frame. The game turns a winch once a frame and reads the rope's
    /// movement back from its angle, so more than half a turn counts as a turn the other way. With the Captain asleep
    /// (time at 16x) a frame is the best part of a game second, and a strong deckhand easing a sheet hauled it in.
    /// Short steps also let the power taper as the rope nears its target, as it does at normal speed.
    /// </summary>
    public static class WinchSteps
    {
        /// <summary>Game seconds one step may cover: frames no longer than this are taken whole.</summary>
        public const float MaxStepSeconds = 0.1f;
        /// <summary>The most one step may turn the winch, well short of the half turn the game misreads.</summary>
        public const float MaxStepDegrees = 120f;
        /// <summary>The strongest input a winch can be given (the game's quick release).</summary>
        public const float MaxInput = 100f;

        /// <summary>Degrees the winch turns in this time (the game's ApplyRotation).</summary>
        public static float TurnDegrees(float input, float seconds, float rotationSpeed) =>
            input * seconds * 1.4f * rotationSpeed * 0.75f;

        /// <summary>Steps for a frame of this many game seconds; at least one.</summary>
        public static int For(float frameSeconds, float rotationSpeed)
        {
            float byTime = frameSeconds / MaxStepSeconds;
            float byTurn = Math.Abs(TurnDegrees(MaxInput, frameSeconds, rotationSpeed)) / MaxStepDegrees;
            return Math.Max(1, (int)Math.Ceiling(Math.Max(byTime, byTurn)));
        }
    }
}
