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
            else if (ModInstruments.Unsearched && GameState.playing && CrewBoatContextResolver.GetActiveWorldBoat())
            {
                // A save says which were aboard, but not the items, which a mod is asked about. Ours keep to their search.
                var items = LocatorUtils.ItemsOnCurrentVessel();
                _aboard.ExceptWith(Instruments.All.Where(i => !i.IsOurs).Select(i => i.Id));
                _aboard.UnionWith(ModInstruments.Search(items));
            }
        }

        internal void ScanForTools()
        {
            var items = LocatorUtils.ItemsOnCurrentVessel();
            var names = new HashSet<string>(items.Select(i => i.name));
            _aboard.Clear();
            _aboard.UnionWith(Instruments.All.Where(i => i.IsOurs && names.Contains(i.ItemName)).Select(i => i.Id));
            _aboard.UnionWith(ModInstruments.Search(items));
            HasCompass = names.Contains(CompassItemName);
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
