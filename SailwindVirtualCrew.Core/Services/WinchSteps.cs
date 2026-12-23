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

        /// <summary>Input per 1% of rope still to go: full power until close, then easing off.</summary>
        public const float InputPerPercent = 2.5f;
        /// <summary>The slowest a deckhand turns a winch: the least the game allows when hauling against the wind.</summary>
        public const float MinInput = 9.44f;

        /// <summary>
        /// Input toward the target, easing off near it but never to a crawl. Positive hauls in, negative lets out.
        /// <paramref name="error"/> is the rope's length less its target. Overshoots unless passed through <see cref="Land"/>.
        /// </summary>
        public static float Power(float error, float maxPower)
        {
            if (error == 0f)
                return 0f;
            float size = Math.Max(InputPerPercent * Math.Abs(error) * 100f, MinInput);
            return Math.Sign(error) * Math.Min(size, maxPower);
        }

        /// <summary>
        /// The input held to what brings the rope exactly to its target in one step of this many seconds, and to nothing
        /// if it would turn the winch away from the target.
        /// </summary>
        public static float Land(float input, float error, float stepSeconds, float rotationSpeed, float gearRatio)
        {
            if (error == 0f || input * error <= 0f)
                return 0f;
            float turnPerInput = Math.Abs(TurnDegrees(1f, stepSeconds, rotationSpeed));
            if (turnPerInput <= 0f)
                return input;
            float landing = Math.Abs(error * 360f * gearRatio) / turnPerInput;
            return Math.Sign(input) * Math.Min(Math.Abs(input), landing);
        }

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
