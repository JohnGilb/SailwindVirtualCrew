using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Sailwind's own UI fonts and whether it is night (the windows' dark palette). The IMGUI skin this used to
    /// rewrite every frame went with the IMGUI windows (architecture step 10); the kit's colours are in KitTheme.
    /// </summary>
    internal static class SailwindGuiStyle
    {
        private const float NightStartHour = 18f;
        private const float NightEndHour = 6f;
        private const float FontSearchIntervalSeconds = 1f;

        private static Font _immortalFont;
        private static Font _architectsFont;
        private static float _nextFontSearch;

        internal static bool IsDarkMode =>
            Sun.sun != null && (Sun.sun.localTime >= NightStartHour || Sun.sun.localTime < NightEndHour);

        internal static Font ButtonFont { get { EnsureFonts(); return _architectsFont; } }
        internal static Font LabelFont { get { EnsureFonts(); return _immortalFont; } }

        // The game's fonts load with its UI; until both are found, look again at most once a second.
        private static void EnsureFonts()
        {
            if ((_immortalFont && _architectsFont) || Time.unscaledTime < _nextFontSearch)
                return;
            _nextFontSearch = Time.unscaledTime + FontSearchIntervalSeconds;
            foreach (Font font in Resources.FindObjectsOfTypeAll<Font>())
            {
                if (!_immortalFont && font.name == "IMMORTAL")
                    _immortalFont = font;
                else if (!_architectsFont && font.name == "ArchitectsDaughter")
                    _architectsFont = font;
            }
        }
    }
}
