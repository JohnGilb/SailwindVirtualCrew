using System;
using System.Runtime.Serialization;

namespace SailwindVirtualCrew.Core
{
    /// <summary>What one of the Captain's other ships has been told to do (docs/Flotilla.md, Orders). Old saves store the numbers.</summary>
    public enum FlotillaOrderKind
    {
        None = 0,
        HoldHeading = 1,
        Stop = 2,
        /// <summary>Keep station astern of the flagship.</summary>
        Follow = 3,
    }

    /// <summary>A ship's order, as saved with her record.</summary>
    [Serializable]
    public class FlotillaOrderSaveData
    {
        public FlotillaOrderKind kind;
        /// <summary>The compass heading ordered (Hold heading).</summary>
        public float heading;
        /// <summary>When her time is up, in game hours since day 0; 0: no limit.</summary>
        public double endsAtHours;
        /// <summary>She has finished the order before this one, and lies to for the next.</summary>
        public bool finished;
        /// <summary>Her place in the line astern of the flagship, from 1 (Follow).</summary>
        [OptionalField] public int place;
    }

    /// <summary>How long an order lasts. The limit is the failsafe against a ship running away.</summary>
    public static class FlotillaOrderRules
    {
        public const int DefaultDays = 30, MinDays = 1, MaxDays = 90;

        public static int ClampDays(int days) => Math.Max(MinDays, Math.Min(MaxDays, days));

        public static FlotillaOrderSaveData HoldHeading(float compass, int days, double nowHours) => new FlotillaOrderSaveData
        {
            kind = FlotillaOrderKind.HoldHeading, heading = RemoteCourse.Compass(compass), endsAtHours = nowHours + ClampDays(days) * 24.0,
        };

        public static FlotillaOrderSaveData Stop(int days, double nowHours) => new FlotillaOrderSaveData
        {
            kind = FlotillaOrderKind.Stop, endsAtHours = nowHours + ClampDays(days) * 24.0,
        };

        /// <summary>Follow has no limit: she is in the Captain's sight.</summary>
        public static FlotillaOrderSaveData Follow(int place) => new FlotillaOrderSaveData { kind = FlotillaOrderKind.Follow, place = Math.Max(1, place) };

        /// <summary>She needs her crew and her sails for it.</summary>
        public static bool UnderWay(FlotillaOrderKind kind) => kind == FlotillaOrderKind.HoldHeading || kind == FlotillaOrderKind.Follow;

        /// <summary>Her time is up: she lies to for as long as it takes.</summary>
        public static FlotillaOrderSaveData Waiting() => new FlotillaOrderSaveData { kind = FlotillaOrderKind.Stop, finished = true };

        public static bool Expired(FlotillaOrderSaveData order, double nowHours) =>
            order != null && order.endsAtHours > 0 && nowHours >= order.endsAtHours;

        /// <summary>Whole days left, counting the one under way; null: no limit.</summary>
        public static int? DaysLeft(FlotillaOrderSaveData order, double nowHours) =>
            order == null || order.endsAtHours <= 0 ? (int?)null : Math.Max(0, (int)Math.Ceiling((order.endsAtHours - nowHours) / 24.0 - 1e-6));
    }
}
