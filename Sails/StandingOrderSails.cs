using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>The ship's sails as the standing orders see them.</summary>
    public static class StandingOrderSails
    {
        public static StandingOrderSail Of(ICommonSailActions sail) =>
            new StandingOrderSail(sail.getDefaultIdentifier(), sail is SimpleSail ? StandingOrderSail.OneSheet
                : sail is DualSheetSail dual ? Kind(dual.getSubtype())
                : null);

        /// <summary>Sails with the same sheets take the same orders: two sheets of one rig.</summary>
        public static string Kind(DualSheetSail.DualSheetSailSubtype subtype) => "dual:" + subtype;
    }
}
