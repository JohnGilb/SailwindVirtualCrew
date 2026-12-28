using System;
using System.Collections.Generic;
using System.IO;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Json;
using UnityEngine;

namespace SailwindVirtualCrew.UI
{
    /// <summary>
    /// Where the windows are, how big, and which are open: one layout for every save, kept in a file beside the saves
    /// and written a moment after it changes, whether or not the game is saved. With UI.WindowLayoutPerSave on, each save has its own
    /// instead (every save holds one either way, so the setting can be changed at any time).
    /// </summary>
    internal static class WindowLayoutStore
    {
        /// <summary>The file's contents.</summary>
        public sealed class Layout
        {
            public Dictionary<string, float[]> positions = new Dictionary<string, float[]>();
            public Dictionary<string, bool> open = new Dictionary<string, bool>();
        }

        private const float LookSeconds = 2f;

        private static string _written; // the file as it stands; null: there is none
        private static string _seen;
        private static bool _started;
        private static float _nextLook;

        private static string FilePath => Path.Combine(Application.persistentDataPath, "SailwindVirtualCrew.windows.json");
        private static bool PerSave => Plugin.WindowLayoutPerSave != null && Plugin.WindowLayoutPerSave.Value;

        /// <summary>The windows exist: put them as they were left.</summary>
        internal static void Start()
        {
            _started = false;
            _written = _seen = null;
            try
            {
                if (File.Exists(FilePath))
                {
                    _written = _seen = File.ReadAllText(FilePath);
                    var layout = JsonData.Deserialize<Layout>(_written);
                    if (layout != null && !PerSave)
                        Apply(WindowKeys.Current(layout.positions), WindowKeys.Current(layout.open));
                }
            }
            catch (Exception e)
            {
                _written = _seen = null;
                CrewDebugLog.Warn("WindowLayout", "Could not read the window layout, so the windows start as in the save: " + e.Message);
            }
            _started = true;
        }

        /// <summary>
        /// A save has loaded, with its own layout. It counts when layouts are per save, and once for a player who has no file yet.
        /// </summary>
        internal static void OnSaveLoaded(Dictionary<string, float[]> positions, Dictionary<string, bool> open)
        {
            if (PerSave || _written == null)
                Apply(positions, open);
        }

        internal static void Tick()
        {
            if (!_started || PerSave || !GameState.playing || Time.unscaledTime < _nextLook)
                return;
            _nextLook = Time.unscaledTime + LookSeconds;
            string now = JsonData.Serialize(Read(), indented: true);
            // Once it has settled: not at every step of a drag.
            if (now == _seen)
                Write(now);
            _seen = now;
        }

        /// <summary>The game or the mod is stopping: what changed in the last moments too.</summary>
        internal static void Flush()
        {
            // With no file and no game played, the windows are only where they start.
            if (_started && !PerSave && (_written != null || GameState.playing) && HasWindows)
                Write(JsonData.Serialize(Read(), indented: true));
        }

        private static bool HasWindows => CrewRuntime.Current != null && CrewRuntime.Current.HasWindows;

        private static void Write(string layout)
        {
            if (layout == _written || !HasWindows)
                return;
            _written = layout; // tried once for each change, whether or not the folder can be written to
            try
            {
                File.WriteAllText(FilePath, layout);
            }
            catch (Exception e)
            {
                CrewDebugLog.WarnKeyed("WindowLayout", "write", "Could not save the window layout: " + e.Message);
            }
        }

        internal static Layout Read()
        {
            var layout = new Layout();
            foreach (var w in CrewRuntime.Current.WindowPositions)
            {
                layout.positions[w.WindowKey] = w.GetPosition();
                if (w is Component component && WindowVisibilityUtility.TryGetVisible(component, out var visible))
                    layout.open[w.WindowKey] = visible;
            }
            return layout;
        }

        private static void Apply(Dictionary<string, float[]> positions, Dictionary<string, bool> open)
        {
            foreach (var w in CrewRuntime.Current.WindowPositions)
            {
                if (positions != null && positions.TryGetValue(w.WindowKey, out var pos) && pos != null && pos.Length >= 2)
                    w.SetPosition(pos[0], pos[1], pos.Length >= 3 ? pos[2] : 0f, pos.Length >= 4 ? pos[3] : 0f);
                if (open != null && open.TryGetValue(w.WindowKey, out var visible) && w is Component component)
                    WindowVisibilityUtility.TrySetVisible(component, visible);
            }
        }
    }
}
