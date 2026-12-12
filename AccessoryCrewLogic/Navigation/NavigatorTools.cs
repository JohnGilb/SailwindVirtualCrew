using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Which navigation tools are aboard (rescanned every 30 real minutes) and the current weather (polled every
    /// 30 s). Belongs to the navigator, not to a window: moved out of NavigatorWindow (architecture step 2), and
    /// ticked by CrewRuntime whether or not any window exists.
    /// </summary>
    internal sealed class NavigatorTools
    {
        internal static NavigatorTools Instance => CrewRuntime.Current?.NavigatorTools;

        private static readonly string[] ToolItemNames =
        {
            "chronocompass",
            "chronometer",
            "compass",
            "quadrant",
            "sun compass",
            "chip log",
        };

        private const float WeatherPollInterval = 30f;
        private const float ToolScanIntervalSeconds = 30f * 60f;

        internal bool HasChronocompass { get; private set; }
        internal bool HasChronometer { get; private set; }
        internal bool HasCompass { get; private set; }
        internal bool HasQuadrant { get; private set; }
        internal bool HasSunCompass { get; private set; }
        internal bool HasChipLog { get; private set; }
        internal WeatherState CurrentWeather { get; private set; } = WeatherState.Clear;

        private float _weatherPollTimer;
        private float _lastToolScanRealTime = float.MinValue;

        internal void Tick()
        {
            _weatherPollTimer -= Time.deltaTime;
            if (_weatherPollTimer <= 0f)
            {
                CurrentWeather = WeatherUtils.GetWeatherState();
                _weatherPollTimer = WeatherPollInterval;
            }

            if (Time.realtimeSinceStartup - _lastToolScanRealTime >= ToolScanIntervalSeconds)
                ScanForTools();
        }

        internal void ScanForTools()
        {
            bool[] found = LocatorUtils.FindItemsOnCurrentVessel(ToolItemNames);
            HasChronocompass = found[0];
            HasChronometer = found[1];
            HasCompass = found[2];
            HasQuadrant = found[3];
            HasSunCompass = found[4];
            HasChipLog = found[5];
            _lastToolScanRealTime = Time.realtimeSinceStartup;
        }

        internal NavigatorToolScanSaveData GetSaveData()
        {
            return new NavigatorToolScanSaveData
            {
                hasChronocompass = HasChronocompass,
                hasChronometer = HasChronometer,
                hasCompass = HasCompass,
                hasQuadrant = HasQuadrant,
                hasSunCompass = HasSunCompass,
                hasChipLog = HasChipLog
            };
        }

        internal void RestoreSaveData(NavigatorToolScanSaveData data)
        {
            if (data == null)
                return;

            HasChronocompass = data.hasChronocompass;
            HasChronometer = data.hasChronometer;
            HasCompass = data.hasCompass;
            HasQuadrant = data.hasQuadrant;
            HasSunCompass = data.hasSunCompass;
            HasChipLog = data.hasChipLog;
            _lastToolScanRealTime = Time.realtimeSinceStartup;
        }
    }
}
