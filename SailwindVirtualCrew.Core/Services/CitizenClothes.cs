using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>Which third of a citizen a piece belongs to; each third can come from another person.</summary>
    public enum CitizenPiece { Unknown, Head, Top, Legs }

    /// <summary>
    /// Tells by its name where a character's mesh is worn: the game's own ("Chr_Torso_Male_08") and those Cape Mercy
    /// adds ("Chr_CapeMercy_Inuit_SleeveR").
    /// </summary>
    public static class CitizenClothes
    {
        private static readonly string[] Heads = { "_Head", "Eyebrow", "FacialHair", "_Hair", "Ear_", "Helmet" };
        // A hood that is down hangs on the coat, so it is looked for before the hood.
        private static readonly string[] Tops =
            { "Torso", "Arm", "Hand", "Shoulder", "Elbow", "Back", "Chest", "Coat", "Sleeve", "Mitten", "HoodDown" };
        private static readonly string[] Legs = { "Hips", "Leg", "Knee", "Trousers", "Boot" };

        public static CitizenPiece Of(string name)
        {
            if (Any(name, Heads)) return CitizenPiece.Head;
            if (Any(name, Tops)) return CitizenPiece.Top;
            if (Any(name, Legs)) return CitizenPiece.Legs;
            return Has(name, "Hood") ? CitizenPiece.Head : CitizenPiece.Unknown;
        }

        /// <summary>The piece a top can't do without.</summary>
        public static bool IsTorso(string name) => Has(name, "Torso") || Has(name, "Coat");

        /// <summary>The piece legs can't do without; pouches and belts are "HipsAttachment".</summary>
        public static bool IsHips(string name) => Has(name, "Trousers") || Has(name, "Hips") && !Has(name, "Attachment");

        private static bool Any(string name, string[] pieces)
        {
            foreach (string piece in pieces)
                if (Has(name, piece)) return true;
            return false;
        }

        private static bool Has(string name, string piece) => name != null && name.IndexOf(piece, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
