namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// The built-in tasks' priorities, so a mod can place its work among them (<c>CrewPriorities.Bailing - 2</c>:
    /// just below bailing). Higher is assigned first and may preempt lower; equal never preempts. The values are
    /// read when your code runs (static fields, not constants), so they follow VC's if a built-in value moves.
    /// Any integer is allowed; these are reference points, not bands.
    /// </summary>
    public static class CrewPriorities
    {
        /// <summary>Caulking, lantern refills, the steward's company: done when nothing else is.</summary>
        public static readonly int Idle = 0;
        public static readonly int ShoreLeave = 5;
        public static readonly int SwabDecks = 10;
        /// <summary>Loading and selling cargo.</summary>
        public static readonly int HaulCargo = 20;
        /// <summary>Lighting and putting out the lanterns.</summary>
        public static readonly int Lanterns = 30;
        /// <summary>Casting off a mooring line, and hauling in a line made fast ashore.</summary>
        public static readonly int Mooring = 40;
        public static readonly int SailStorage = 50;
        public static readonly int AutoTrim = 60;
        public static readonly int Bailing = 70;
        /// <summary>Sail work the player (or a standing order) ordered.</summary>
        public static readonly int SailOrders = 90;
        /// <summary>
        /// Throwing a mooring line to the dock: taken before sail orders, but it waits for a hand to come free
        /// rather than take one off running work (<c>CrewTask.NeverPreempts</c>).
        /// </summary>
        public static readonly int ThrowLine = 95;
        /// <summary>The man-overboard rescue line.</summary>
        public static readonly int RescueLine = 110;
    }
}
