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
        /// <summary>Sail to an island or port, and anchor there.</summary>
        GoTo = 4,
        /// <summary>The same, to her home port.</summary>
        ReturnHome = 5,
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
        /// <summary>The island she is bound for, by its key (Go to, Return home; Follow: where the flagship berths, null when that is no port).</summary>
        [OptionalField] public string placeKey;
        /// <summary>She is there, at anchor or lying off it; and whether that is as good as in port.</summary>
        [OptionalField] public bool arrived, atPort;
        /// <summary>She has been made fast there: under this order she doesn't go alongside again.</summary>
        [OptionalField] public bool docked;
        /// <summary>
        /// She came in with the Captain far away, and counts as moored there. Her hull rides at the anchorage until the Captain comes
        /// near enough for the quays to be there; then she is set down alongside, and is <see cref="docked"/>.
        /// </summary>
        [OptionalField] public bool moored;
        /// <summary>
        /// The flagship she follows berths, and so does she: on her way in until she has <see cref="arrived"/>, made fast or at anchor.
        /// Cleared when the flagship leaves.
        /// </summary>
        [OptionalField] public bool berths;
        /// <summary>What she gave up (Stop, finished), and when: out of sight she only waits so long. 0: not waiting.</summary>
        [OptionalField] public FlotillaOrderKind gaveUp;
        [OptionalField] public double waitsSinceHours;
        /// <summary>She gave it up for losing sight of the flagship, and takes it up again when she sees it.</summary>
        [OptionalField] public bool lostSight;
        /// <summary>When the tide will take her in to a berth, in game hours since day 0: she lies waiting for it. 0: she isn't.</summary>
        [OptionalField] public double docksAtHours;
        /// <summary>Why she gave it up.</summary>
        [OptionalField] public string why;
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

        /// <summary>No limit where the place is a port: she is safe there. Anywhere else her time runs on when she has arrived.</summary>
        public static FlotillaOrderSaveData GoTo(string placeKey, bool port, int days, double nowHours) => new FlotillaOrderSaveData
        {
            kind = FlotillaOrderKind.GoTo, placeKey = placeKey, endsAtHours = port ? 0 : nowHours + ClampDays(days) * 24.0,
        };

        public static FlotillaOrderSaveData ReturnHome(string homeKey) => new FlotillaOrderSaveData { kind = FlotillaOrderKind.ReturnHome, placeKey = homeKey };

        /// <summary>She needs her crew and her sails for it.</summary>
        public static bool UnderWay(FlotillaOrderSaveData order) => order != null && (order.kind == FlotillaOrderKind.HoldHeading || order.kind == FlotillaOrderKind.Follow && !(order.berths && order.arrived)
            || IsVoyage(order) && !order.arrived);

        /// <summary>She follows the flagship, which berths.</summary>
        public static bool BerthsWithFlagship(FlotillaOrderSaveData order) => order != null && order.kind == FlotillaOrderKind.Follow && order.berths;

        /// <summary>She is bound for a place.</summary>
        public static bool IsVoyage(FlotillaOrderSaveData order) =>
            order != null && (order.kind == FlotillaOrderKind.GoTo || order.kind == FlotillaOrderKind.ReturnHome);

        /// <summary>Her time is up, or she can't go on: she lies to for as long as it takes.</summary>
        /// <param name="gaveUp">The order she can't carry out; None: it is finished.</param>
        public static FlotillaOrderSaveData Waiting(double nowHours, FlotillaOrderKind gaveUp = FlotillaOrderKind.None, string why = null) => new FlotillaOrderSaveData
        {
            kind = FlotillaOrderKind.Stop, finished = true, gaveUp = gaveUp, waitsSinceHours = nowHours, why = why,
        };

        public static bool Expired(FlotillaOrderSaveData order, double nowHours) =>
            order != null && order.endsAtHours > 0 && nowHours >= order.endsAtHours;

        /// <summary>Whole days left, counting the one under way; null: no limit.</summary>
        public static int? DaysLeft(FlotillaOrderSaveData order, double nowHours) =>
            order == null || order.endsAtHours <= 0 ? (int?)null : Math.Max(0, (int)Math.Ceiling((order.endsAtHours - nowHours) / 24.0 - 1e-6));
    }
}
