using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// What a port's people charge to carry the ship's cargo (the Supercargo's "Hire dockhands"): the porters' price for
    /// the item, haggled up or down by the Supercargo's charisma.
    /// </summary>
    public static class DockhandRules
    {
        /// <summary>From this charisma they do it for a single coin.</summary>
        public const int CharismaForOneCoin = 7;

        /// <summary>The share of the porters' price asked for at this charisma.</summary>
        public static double PriceFactor(int charisma)
        {
            switch (Math.Max(1, charisma))
            {
                case 1: return 1.5;
                case 2: return 1.25;
                case 3: return 1.0;
                case 4: return 0.75;
                case 5: return 0.5;
                default: return 0.25;
            }
        }

        /// <summary>Coins for one item the porters would move for <paramref name="porterPrice"/>; never less than one.</summary>
        public static int Price(int porterPrice, int charisma) =>
            charisma >= CharismaForOneCoin
                ? 1
                : Math.Max(1, (int)Math.Round(porterPrice * PriceFactor(charisma), MidpointRounding.AwayFromZero));

        /// <summary>The price as the Supercargo's window puts it.</summary>
        public static string Describe(int charisma)
        {
            if (charisma >= CharismaForOneCoin)
                return "1 coin an item";
            int percent = (int)Math.Round((PriceFactor(charisma) - 1.0) * 100.0);
            return percent == 0 ? "the porters' price" : Math.Abs(percent) + "% " + (percent > 0 ? "over" : "under") + " the porters' price";
        }
    }
}
