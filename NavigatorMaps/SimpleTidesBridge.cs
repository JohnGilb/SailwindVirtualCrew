using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Simple Tides' tables, by reflection (docs/NavigatorMaps.md 12.5). A region's tide runs between fixed limits
    /// (offset - magnitude to offset) and some islands are set a fixed way up or down, so the tides at an island follow
    /// from its region and index alone: a survey taken before the mod was installed, or before its tables were changed,
    /// is charted at the tides there are now.
    /// </summary>
    internal static class SimpleTidesBridge
    {
        private const string Phase = "NavigatorMaps";
        private const BindingFlags Statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static bool _looked;
        private static Type _tides, _tables;

        // Plugins are all loaded before a game is: looked for once.
        private static Type Tides
        {
            get
            {
                if (!_looked)
                {
                    _looked = true;
                    _tides = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("SimpleTides.Tides", false)).FirstOrDefault(t => t != null);
                    _tables = _tides?.Assembly.GetType("SimpleTides.Dictionaries", false);
                }
                return _tides;
            }
        }

        internal static bool Installed => Tides != null;

        /// <summary>The sea level heights are measured from: the sea with no tide on it.</summary>
        internal static float DefaultSeaLevel()
        {
            try
            {
                if (Installed)
                    return Convert.ToSingle(Tides.GetField("defaultSeaLevel", Statics)?.GetValue(null) ?? 0f);
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Couldn't read Simple Tides' sea level: " + e.Message);
            }
            // Without the mod the sea never leaves the level the mod would call its default.
            try
            {
                var refs = RefsDirectory.instance;
                var ocean = refs != null ? AccessTools.Field(typeof(RefsDirectory), "oceanRenderer")?.GetValue(refs) as Component : null;
                return ocean ? ocean.transform.position.y : 0f;
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "No ocean height: " + e.Message);
                return 0f;
            }
        }

        /// <summary>The tide limits of a region by its object name ("Region Medi"); false when the mod lists none.</summary>
        internal static bool TryRegion(string region, out float magnitude, out float offset)
        {
            magnitude = offset = 0f;
            if (!Installed || string.IsNullOrEmpty(region))
                return false;
            try
            {
                if (!(_tables?.GetField("regionalDefaults", Statics)?.GetValue(null) is IDictionary regions) || !regions.Contains(region))
                    return false;
                object values = regions[region];
                var type = values.GetType();
                magnitude = Convert.ToSingle(type.GetField("magnitude")?.GetValue(values) ?? 0f);
                offset = Convert.ToSingle(type.GetField("offset")?.GetValue(values) ?? 0f);
                return true;
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Couldn't read Simple Tides' regions: " + e.Message);
                return false;
            }
        }

        /// <summary>How far the mod sets an island down (negative: up), as its SetHeight patch does; 0 without the mod.</summary>
        internal static float IslandOffset(int islandIndex)
        {
            if (!Installed)
                return 0f;
            try
            {
                return _tables?.GetField("islandOffsets", Statics)?.GetValue(null) is IDictionary offsets && offsets.Contains(islandIndex)
                    ? Convert.ToSingle(offsets[islandIndex]) : 0f;
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Couldn't read Simple Tides' island offsets: " + e.Message);
                return 0f;
            }
        }

        /// <summary>
        /// What the tide is doing where the player is now, from the figures the mod moves the sea by (its GetTide); false
        /// without the mod, or when they can't be read.
        /// </summary>
        internal static bool TryNow(out TideState state)
        {
            state = TideState.None;
            if (!Installed || Sun.sun == null || Moon.instance == null)
                return false;
            try
            {
                double time = Sun.sun.localTime / Figure("periodPI");
                double cycles = Figure("phaseMult");
                // With solar tides off the mod leaves the total unscaled.
                double sun = Figure("solarComp") < 1f ? Figure("solarInfluence") : 0.0;
                state = TideRules.State(time - Moon.instance.currentPhase * cycles * Math.PI, time + cycles / 2.0 * Math.PI, sun, Figure("magnitude"));
                return true;
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Couldn't read Simple Tides' tide: " + e.Message);
                return false;
            }
        }

        /// <summary>The tide to come in a region with these limits; null without the mod, or when it can't be read.</summary>
        internal static TideForecast Forecast(DepthChartTides tides)
        {
            if (!tides.On || !Installed || Sun.sun == null || Moon.instance == null)
                return null;
            try
            {
                double period = Figure("periodPI"), cycles = Figure("phaseMult");
                // The moon goes round in 28 days.
                double moon = cycles * Math.PI;
                return new TideForecast
                {
                    LunarAngle = Sun.sun.localTime / period - Moon.instance.currentPhase * moon,
                    LunarRate = 1 / period - moon / (24 * 28),
                    SolarAngle = Sun.sun.localTime / period + moon / 2,
                    SolarRate = 1 / period,
                    SolarInfluence = Figure("solarComp") < 1f ? Figure("solarInfluence") : 0.0,
                    Magnitude = tides.Magnitude,
                    Offset = tides.Offset,
                };
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Couldn't read Simple Tides' tide: " + e.Message);
                return null;
            }
        }

        private static float Figure(string name)
        {
            var field = Tides.GetField(name, Statics);
            if (field == null)
                throw new MissingFieldException("SimpleTides.Tides", name);
            return Convert.ToSingle(field.GetValue(null));
        }

        /// <summary>The tides a survey's charts are drawn at now.</summary>
        internal static DepthChartTides For(IslandSurveyMeta meta)
        {
            bool known = TryRegion(meta.region, out float magnitude, out float offset);
            return DepthChartRules.TidesNow(meta, Installed, known, magnitude, offset, IslandOffset(meta.island));
        }
    }
}
