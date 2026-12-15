using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The height of the waves as drawn, through Crest's own sampler (OceanHeight.GetHeight, as the game's oars and
    /// splashes use). The old Ocean.GetWaterHeightAtLocation2 is a rough model that things visibly sank under and
    /// floated above. Crest answers a frame late, so each thing followed across the water needs a sampler of its own.
    /// All by reflection: the mod doesn't reference Crest.
    /// </summary>
    internal sealed class WaveSampler
    {
        private const string Phase = "Water";
        private static Type _helperType;
        private static MethodInfo _getHeight;
        private static PropertyInfo _oceanInstance, _seaLevel;
        private static bool _looked;

        private object _helper;
        private float _last;
        private bool _hasLast;

        private static void Look()
        {
            if (_looked)
                return;
            _looked = true;
            try
            {
                _helperType = AccessTools.TypeByName("Crest.SampleHeightHelper");
                var oceanHeight = AccessTools.TypeByName("OceanHeight");
                if (_helperType != null && oceanHeight != null)
                    _getHeight = oceanHeight.GetMethod("GetHeight", BindingFlags.Public | BindingFlags.Static,
                        null, new[] { _helperType, typeof(Vector3), typeof(float) }, null);
                var ocean = AccessTools.TypeByName("Crest.OceanRenderer");
                _oceanInstance = ocean?.GetProperty("Instance", AccessTools.all);
                _seaLevel = ocean?.GetProperty("SeaLevel", AccessTools.all);
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Crest unavailable: " + e.Message);
            }
        }

        /// <summary>The water's height here now; the last good answer while Crest has none.</summary>
        internal float Height(Vector3 position)
        {
            Look();
            if (_getHeight != null)
            {
                try
                {
                    if (_helper == null)
                        _helper = Activator.CreateInstance(_helperType);
                    // 0 means no answer yet (OceanHeight.GetHeight's fallback): keep the last good height.
                    float h = (float)_getHeight.Invoke(null, new object[] { _helper, position, 0.2f });
                    if (h != 0f)
                        _last = h;
                    else if (_hasLast)
                        return _last;
                    _hasLast = true;
                    return h;
                }
                catch (Exception e)
                {
                    CrewDebugLog.Warn(Phase, "Crest height sample failed: " + e.Message);
                    _getHeight = null;
                }
            }
            try
            {
                if (Ocean.Singleton != null)
                    return Ocean.Singleton.GetWaterHeightAtLocation2(position.x, position.z);
            }
            catch (Exception)
            {
                // No old ocean either: the sea's level.
            }
            return TryGetSeaLevel(out float level) ? level : 0f;
        }

        /// <summary>The ocean's resting height (Crest's OceanRenderer.SeaLevel).</summary>
        internal static bool TryGetSeaLevel(out float seaLevel)
        {
            seaLevel = 0f;
            Look();
            try
            {
                var ocean = _oceanInstance?.GetValue(null, null);
                if (ocean == null || _seaLevel == null)
                    return false;
                seaLevel = (float)_seaLevel.GetValue(ocean, null);
                return true;
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Crest sea level unavailable: " + e.Message);
                _seaLevel = null;
                return false;
            }
        }
    }
}
