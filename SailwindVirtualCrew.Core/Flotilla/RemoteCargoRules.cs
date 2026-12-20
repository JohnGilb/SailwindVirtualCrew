using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>Loading and selling by the crew of another of the Captain's ships (docs/Flotilla.md, Her cargo).</summary>
    public static class RemoteCargoRules
    {
        /// <summary>Further off than this (metres) her cargo isn't worked: the game puts away what is aboard a ship at 1 km.</summary>
        public const float WorkedWithin = 800f;

        /// <summary>One deckhand takes this long over a piece, there and back (game seconds); several share the work.</summary>
        public const float SecondsPerHand = 12f, LeastSeconds = 1f;

        public static float SecondsPerPiece(int hands) => Math.Max(LeastSeconds, SecondsPerHand / Math.Max(1, hands));

        /// <summary>No port has more people to spare than this.</summary>
        public const int MostDockhands = 6;

        /// <summary>How many dockhands are worth hiring: one for each piece left that no deckhand of hers is free to take.</summary>
        public static int Dockhands(int deckhands, int piecesLeft) => Math.Max(0, Math.Min(MostDockhands, piecesLeft - Math.Max(1, deckhands)));

        /// <summary>The part of the pieces that dockhands carry, and are paid for.</summary>
        public static float DockhandShare(int deckhands, int dockhands) => dockhands <= 0 ? 0f : dockhands / (float)(Math.Max(1, deckhands) + dockhands);

        /// <summary>How the work stands, for the Flotilla window.</summary>
        public static string Progress(bool loading, int done, int total, int dockhands = 0) =>
            total == 0 ? (loading ? "looking over the dock" : "looking over the cargo")
            : (loading ? "loading cargo, " : "selling cargo, ") + done + " of " + total + (loading ? " aboard" : " sold")
                + (dockhands == 0 ? "" : dockhands == 1 ? ", with a dockhand" : ", with " + dockhands + " dockhands");

        /// <summary>What she tells the Captain when the selling is over.</summary>
        public static string SoldReport(int sold, int total, long coins, string coin) =>
            sold == 0 ? "sold nothing"
            : "sold " + (sold < total ? sold + " of " + total + " pieces" : sold == 1 ? "1 piece" : sold + " pieces") + " for " + coins.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " " + coin;
    }
}
