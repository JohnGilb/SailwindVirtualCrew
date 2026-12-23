using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// What a crewman may say on stopping to look something over (Lines/barks.txt, bark.browse): a section by the
    /// kind of thing it is, else the general one, whose lines go by what it is worth.
    /// </summary>
    public static class BrowseBarks
    {
        /// <summary>The fallback for a kind with no lines of its own. Its lines go by <c>price_band</c>.</summary>
        public const string General = "bark.browse";

        public const string Art = "art", Model = "model", Tool = "tool", Furniture = "furniture";

        /// <summary>
        /// A stock sight's class, else one by the game's shop category (TransactionCategory by name); null when
        /// neither says anything worth remarking on.
        /// </summary>
        public static string ClassOf(DowntimeSightKind kind, string category)
        {
            switch (kind)
            {
                case DowntimeSightKind.Painting: return Art;
                case DowntimeSightKind.ModelShip: return Model;
                case DowntimeSightKind.Instrument: return Tool;
            }
            switch (category)
            {
                case "toolsAndSupplies": return Tool;
                case "furniture": return Furniture;
                default: return null;
            }
        }

        /// <summary>The sections to try, in order: bark.browse.art, then bark.browse.</summary>
        public static IEnumerable<string> Sections(string itemClass)
        {
            if (!string.IsNullOrEmpty(itemClass)) yield return General + "." + itemClass;
            yield return General;
        }

        /// <summary>The price_band of an item by its base price: cheap, fair, dear or fortune; null when it has none.</summary>
        public static string PriceBand(int value) =>
            value <= 0 ? null : value < 500 ? "cheap" : value < 5000 ? "fair" : value < 50000 ? "dear" : "fortune";
    }
}
