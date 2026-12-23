using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>What a stock item is to a crewman passing the time; None for everything else.</summary>
    public enum DowntimeSightKind { None, Painting, ModelShip, Instrument }

    /// <summary>
    /// The game's own items worth stopping to look at (docs/DowntimeApi.md, Built-in sights), and where to stand for
    /// a good look: close enough for its size, not so close that it means staring straight down at it. Heights are
    /// over the deck stood on, distances across it, in metres.
    /// </summary>
    public static class DowntimeSightRules
    {
        public const float EyeHeight = 1.55f;
        /// <summary>The furthest a comfortable look goes down and up, in degrees.</summary>
        public const float MaxLookDown = 50f, MaxLookUp = 40f;
        /// <summary>A small instrument lower than this is lying about, not on show.</summary>
        public const float InstrumentMinHeight = 0.4f;
        /// <summary>The least room between the edge of the thing and the middle of the crewman.</summary>
        public const float MinGap = 0.35f;
        /// <summary>Past this it isn't being looked at any more.</summary>
        public const float MaxDistance = 2.2f;

        /// <summary>By the game's prefab index (PrefabsDirectory).</summary>
        public static DowntimeSightKind KindOf(int prefabIndex)
        {
            if (prefabIndex >= 120 && prefabIndex <= 129 || prefabIndex >= 240 && prefabIndex <= 263)
                return DowntimeSightKind.Painting;
            switch (prefabIndex)
            {
                case 137: // big junk
                case 138: // small junk
                    return DowntimeSightKind.ModelShip;
                case 83:  // chronocompasses
                case 84:
                case 85:
                case 160: // the big spyglass
                    return DowntimeSightKind.Instrument;
                default:
                    return DowntimeSightKind.None;
            }
        }

        public static string DisplayName(DowntimeSightKind kind) =>
            kind == DowntimeSightKind.Painting ? "Painting" : kind == DowntimeSightKind.ModelShip ? "Model ship" : "Fine instrument";

        public static float Appeal(DowntimeSightKind kind) =>
            kind == DowntimeSightKind.ModelShip ? 1.1f : kind == DowntimeSightKind.Painting ? 1f : 0.7f;

        /// <summary>Whether a crewman <paramref name="distance"/> away can look at something this high without craning.</summary>
        public static bool CanLookAt(DowntimeSightKind kind, float height, float distance)
        {
            if (kind == DowntimeSightKind.None || distance <= 0f || distance > MaxDistance || height < 0f)
                return false;
            if (kind == DowntimeSightKind.Instrument && height < InstrumentMinHeight)
                return false;
            double angle = Math.Atan2(height - EyeHeight, distance) * 180.0 / Math.PI;
            return angle >= -MaxLookDown && angle <= MaxLookUp;
        }

        /// <summary>
        /// The distance they'd choose: back from a painting by its size; from the rest, nearer the closer it is to eye
        /// height, measured from its edge.
        /// </summary>
        public static float IdealDistance(DowntimeSightKind kind, float height, float largestSide, float reach) =>
            kind == DowntimeSightKind.Painting
                ? 0.9f + 0.25f * largestSide
                : reach + Math.Max(0.5f, Math.Min(1.1f, 0.8f * Math.Abs(EyeHeight - height)));

        /// <summary>
        /// How far a spot is from the best one: lower is better. <paramref name="offView"/> is 0 on the side it is
        /// meant to be seen from (square to a painting, a model's broadside) and 1 a right angle from it.
        /// </summary>
        public static float Penalty(float distance, float ideal, float offView) =>
            Math.Abs(distance - ideal) + 0.5f * Math.Max(0f, Math.Min(1f, offView));
    }
}
