using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx.Logging;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The mod's log, written through the plugin's BepInEx log source so players can filter it by level.
    ///
    /// Levels:
    ///  - <see cref="Error"/>: something broke and a feature is not working.
    ///  - <see cref="Warn"/>: something is wrong that the player or a modder may need to know about.
    ///  - <see cref="Info"/>: rare, one-off events (diagnostics started, a report written). Not per crew action.
    ///  - <see cref="Debug"/>: everything else: crew movement, chatter, task progress, debug tool output.
    ///
    /// Debug lines are dropped unless the [Logging] Verbose setting is on (then they are written at Info, so they
    /// reach LogOutput.log without turning on Debug for every mod) or the validation harness is running.
    ///
    /// Warnings and errors are limited per call site: a few in a burst, then one a minute with a count of the
    /// lines held back. Held-back lines still go out at Debug.
    ///
    /// Every line, at every level and whatever the settings, is also kept in <see cref="ReportBuffers.Log"/> for
    /// the Report Issue button.
    /// </summary>
    internal static class CrewDebugLog
    {
        private const int BurstSize = 3;
        private const double RefillSeconds = 60.0;

        private static ManualLogSource _source;
        private static readonly object _lock = new object();
        private static readonly Dictionary<string, Limiter> _limiters = new Dictionary<string, Limiter>();

        private sealed class Limiter
        {
            public double Tokens = BurstSize;
            public DateTime LastRefill = DateTime.UtcNow;
            public int Suppressed;
        }

        /// <summary>Called by the plugin in Awake so the mod logs under its own name.</summary>
        internal static void Initialize(ManualLogSource source)
        {
            _source = source;
        }

        /// <summary>True when Debug lines are written to the log (the Verbose setting).</summary>
        internal static bool Verbose => Plugin.VerboseLogging != null && Plugin.VerboseLogging.Value;

        /// <summary>
        /// The validation harness (game launched with -vcHarness) captures Debug lines from BepInEx's listeners,
        /// so they are always sent there, at Debug level.
        /// </summary>
        private static readonly bool HarnessActive =
            Array.IndexOf(Environment.GetCommandLineArgs(), "-vcHarness") >= 0;

        // Debug lines skip BepInEx entirely unless asked for: BepInEx copies every level, Debug included, to
        // standard output and so into Player.log, whatever its LogLevels settings say.
        internal static void Debug(string phase, string message)
        {
            Buffer("D", phase, message);
            if (Verbose)
                Write(LogLevel.Info, phase, message);
            else if (HarnessActive)
                Write(LogLevel.Debug, phase, message);
        }

        internal static void Info(string phase, string message)
        {
            Buffer("I", phase, message);
            Write(LogLevel.Info, phase, message);
        }

        internal static void Warn(string phase, string message,
            [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
        {
            Limited(LogLevel.Warning, phase, message, file, line);
        }

        /// <summary>A warning limited by its own key instead of by call site, for a call site that relays many kinds of warning.</summary>
        internal static void WarnKeyed(string phase, string key, string message)
        {
            Limited(LogLevel.Warning, phase, message, key, 0);
        }

        internal static void Error(string phase, string message,
            [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
        {
            Limited(LogLevel.Error, phase, message, file, line);
        }

        private static void Limited(LogLevel level, string phase, string message, string file, int line)
        {
            // The report buffer keeps every warning and error, including the ones held back from the log.
            Buffer(level == LogLevel.Error ? "E" : "W", phase, message);

            int suppressed;
            if (!Allow(file + ":" + line, out suppressed))
            {
                if (Verbose)
                    Write(LogLevel.Info, phase, "(held back) " + message);
                else if (HarnessActive)
                    Write(LogLevel.Debug, phase, "(held back) " + message);
                return;
            }

            if (suppressed > 0)
                message += " (" + suppressed + " similar held back)";
            Write(level, phase, message);
        }

        private static bool Allow(string key, out int suppressed)
        {
            lock (_lock)
            {
                if (!_limiters.TryGetValue(key, out Limiter limiter))
                {
                    limiter = new Limiter();
                    _limiters[key] = limiter;
                }

                DateTime now = DateTime.UtcNow;
                limiter.Tokens = Math.Min(BurstSize, limiter.Tokens + (now - limiter.LastRefill).TotalSeconds / RefillSeconds);
                limiter.LastRefill = now;

                if (limiter.Tokens < 1.0)
                {
                    limiter.Suppressed++;
                    suppressed = 0;
                    return false;
                }

                limiter.Tokens -= 1.0;
                suppressed = limiter.Suppressed;
                limiter.Suppressed = 0;
                return true;
            }
        }

        /// <summary>
        /// Drops a line into the report buffer only, without logging it (the report's own markers).
        /// </summary>
        internal static void BufferOnly(string phase, string message)
        {
            Buffer("I", phase, message);
        }

        // Every line goes to the report buffer (ReportBuffers.Log), stamped with the local time so it lines up with
        // Player.log and the vessel buffer's records.
        private static void Buffer(string level, string phase, string message)
        {
            if (phase == "Flotilla")
                RemoteLog.Logged(message);
            if (ReportBuffers.Log.Capacity <= 0)
                return;
            ReportBuffers.Log.Add(DateTime.Now.ToString("HH:mm:ss.fff") + " " + level + " [" + phase + "] " + message);
        }

        private static void Write(LogLevel level, string phase, string message)
        {
            string text = "[" + phase + "] " + message;
            if (_source != null)
                _source.Log(level, text);
            else
                Console.WriteLine("[VirtualCrew][" + level + "] " + text);
        }
    }
}
