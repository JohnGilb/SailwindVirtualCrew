using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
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

        /// <summary>The game's compass takes no readings, but gives the lookout's bearings.</summary>
        private const string CompassItemName = "compass";

        private const float WeatherPollInterval = 30f;
        private const float ToolScanIntervalSeconds = 30f * 60f;

        // Ids of the instruments found aboard.
        private readonly HashSet<string> _aboard = new HashSet<string>();

        internal bool Has(Instrument instrument) => _aboard.Contains(instrument.Id);
        internal bool HasCompass { get; private set; }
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
            var instruments = Instruments.All;
            bool[] found = LocatorUtils.FindItemsOnCurrentVessel(instruments.Select(i => i.ItemName).Concat(new[] { CompassItemName }).ToArray());
            _aboard.Clear();
            for (int i = 0; i < instruments.Count; i++)
                if (found[i])
                    _aboard.Add(instruments[i].Id);
            HasCompass = found[instruments.Count];
            _lastToolScanRealTime = Time.realtimeSinceStartup;
        }

        internal NavigatorToolScanSaveData GetSaveData()
        {
            return new NavigatorToolScanSaveData
            {
                instrumentsAboard = _aboard.OrderBy(id => id, StringComparer.Ordinal).ToList(),
                // As builds from before the list read it.
                hasChronocompass = Has(Instruments.Chronocompass),
                hasChronometer = Has(Instruments.Chronometer),
                hasCompass = HasCompass,
                hasQuadrant = Has(Instruments.Quadrant),
                hasSunCompass = Has(Instruments.SunCompass),
                hasChipLog = Has(Instruments.ChipLog)
            };
        }

        internal void RestoreSaveData(NavigatorToolScanSaveData data)
        {
            if (data == null)
                return;

            _aboard.Clear();
            _aboard.UnionWith(data.InstrumentIds());
            HasCompass = data.hasCompass;
            _lastToolScanRealTime = Time.realtimeSinceStartup;
        }
    }
}
