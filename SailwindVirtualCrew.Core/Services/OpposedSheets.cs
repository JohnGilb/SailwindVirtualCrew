namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The two sheets of a square sail or a jib hold the sail from opposite sides. Once they meet, with no play left
    /// between them, the game lets neither be hauled until the other is eased. On a square that is when the two
    /// lengths add up to 1.
    /// </summary>
    public static class OpposedSheets
    {
        /// <summary>
        /// Degrees the limits may cross and still count as met: the ropes stop within a winch target's tolerance of
        /// such lengths, and sheets already hauled taut sit a hair past meeting.
        /// </summary>
        public const float SlopDegrees = 0.5f;

        /// <summary>
        /// Whether the crew can bring the sheets to <paramref name="target"/>. <paramref name="playDegrees"/> is the
        /// sail's play between the sheets there, negative when they cross. Easing is always possible.
        /// </summary>
        public static bool Reachable(float[] current, float[] target, float playDegrees)
        {
            if (playDegrees >= -SlopDegrees)
                return true;
            for (int i = 0; i < target.Length; i++)
                if (target[i] < current[i] - 1e-4f)
                    return false;
            return true;
        }
    }
}
