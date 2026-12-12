using UnityEngine;

namespace SailwindVirtualCrew.UI
{
    /// <summary>
    /// The windows' look (architecture step 10): Sailwind's fonts and the day and night palettes Deck Orders
    /// introduced, shared by every kit window. <see cref="Version"/> changes when the fonts arrive or day turns to
    /// night, so windows recolour only then.
    /// </summary>
    internal static class KitTheme
    {
        private static Font _buttonFont;
        private static Font _labelFont;
        private static bool _dark;
        private static int _checkedFrame = -1;

        public static int Version { get; private set; }

        /// <summary>Once a frame: picks up the game's fonts when they load and the day/night switch.</summary>
        public static void Poll()
        {
            if (_checkedFrame == Time.frameCount)
                return;
            _checkedFrame = Time.frameCount;
            var buttonFont = SailwindGuiStyle.ButtonFont ?? Fallback;
            var labelFont = SailwindGuiStyle.LabelFont ?? buttonFont;
            bool dark = SailwindGuiStyle.IsDarkMode;
            if (buttonFont == _buttonFont && labelFont == _labelFont && dark == _dark && Version != 0)
                return;
            _buttonFont = buttonFont;
            _labelFont = labelFont;
            _dark = dark;
            Version++;
        }

        public static Font ButtonFont { get { Poll(); return _buttonFont; } }
        public static Font LabelFont { get { Poll(); return _labelFont ?? _buttonFont; } }
        public static bool Dark { get { Poll(); return _dark; } }

        // Until the game's fonts are found (SailwindGuiStyle looks once a second), Unity's built-in one.
        private static Font _fallback;
        private static Font Fallback => _fallback ? _fallback : (_fallback = Resources.GetBuiltinResource<Font>("Arial.ttf"));

        public static Color Window => Dark ? new Color(38f / 255f, 32f / 255f, 27f / 255f, 0.74f) : new Color(0.18f, 0.17f, 0.15f, 0.56f);
        public static Color Header => Dark ? new Color(0.18f, 0.16f, 0.14f, 0.88f) : new Color(0.58f, 0.55f, 0.50f, 0.86f);
        public static Color ResizeHandle => Dark ? new Color(0.30f, 0.24f, 0.19f, 0.92f) : new Color(116f / 255f, 92f / 255f, 73f / 255f, 0.92f);
        public static Color Button => Dark ? new Color(78f / 255f, 60f / 255f, 47f / 255f, 1f) : new Color(230f / 255f, 187f / 255f, 156f / 255f, 1f);
        public static Color ButtonHover => Dark ? new Color(98f / 255f, 76f / 255f, 59f / 255f, 1f) : new Color(244f / 255f, 204f / 255f, 173f / 255f, 1f);
        public static Color ButtonDisabled => Dark ? new Color(0.16f, 0.14f, 0.12f, 0.72f) : new Color(0.45f, 0.42f, 0.38f, 0.72f);
        public static Color ButtonSelected => new Color(0f, 0.72f, 0.62f, 1f);
        public static Color LabelBand => Dark ? new Color(55f / 255f, 42f / 255f, 35f / 255f, 0.92f) : new Color(153f / 255f, 103f / 255f, 93f / 255f, 0.92f);
        public static Color Field => Dark ? new Color(46f / 255f, 38f / 255f, 32f / 255f, 1f) : new Color(242f / 255f, 218f / 255f, 190f / 255f, 1f);
        public static Color Text => Dark ? new Color(0.82f, 0.75f, 0.65f, 1f) : Color.black;
        /// <summary>Plain text straight on the window background (not on a button or band).</summary>
        public static Color BodyText => Dark ? new Color(0.86f, 0.80f, 0.70f, 1f) : new Color(0.97f, 0.94f, 0.88f, 1f);
        public static Color BarBack => Dark ? new Color(0.12f, 0.10f, 0.09f, 0.9f) : new Color(0.25f, 0.22f, 0.20f, 0.8f);
        public static Color BarFill => new Color(0.30f, 0.55f, 0.85f, 1f);
    }
}
