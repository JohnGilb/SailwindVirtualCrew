using System;
using System.Collections.Generic;
using BepInEx.Logging;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Captures every BepInEx log event (plugin loggers, Unity's Debug.Log via BepInEx's Unity source,
    /// and Console output such as Virtual Crew's CrewDebugLog) into a sequence-numbered ring buffer, so
    /// callers can ask for "everything since seq N".
    /// </summary>
    internal sealed class LogCapture : ILogListener
    {
        internal struct Entry
        {
            public long Seq;
            public double Realtime;
            public int Frame;
            public LogLevel Level;
            public string Source;
            public string Text;
        }

        private const int Capacity = 20000;
        private readonly Entry[] _ring = new Entry[Capacity];
        private readonly object _lock = new object();
        private long _nextSeq = 1;
        private readonly DateTime _start = DateTime.UtcNow;

        // Written from the main thread every frame; read from any thread. Only used for display.
        internal static volatile int CurrentFrame;

        public long NextSeq { get { lock (_lock) return _nextSeq; } }

        public void LogEvent(object sender, LogEventArgs e)
        {
            var entry = new Entry
            {
                Realtime = (DateTime.UtcNow - _start).TotalSeconds,
                Frame = CurrentFrame,
                Level = e.Level,
                Source = e.Source != null ? e.Source.SourceName : "?",
                Text = e.Data != null ? e.Data.ToString() : "",
            };
            lock (_lock)
            {
                entry.Seq = _nextSeq++;
                _ring[entry.Seq % Capacity] = entry;
            }
        }

        public List<Entry> Read(long since, string contains, LogLevel maxSeverity, int max, out long next, out bool truncated)
        {
            var result = new List<Entry>();
            lock (_lock)
            {
                long oldest = Math.Max(1, _nextSeq - Capacity);
                truncated = since > 0 ? since < oldest : oldest > 1;
                long seq = Math.Max(since, oldest);
                for (; seq < _nextSeq && result.Count < max; seq++)
                {
                    Entry e = _ring[seq % Capacity];
                    if (!Passes(e.Level, maxSeverity)) continue;
                    if (!string.IsNullOrEmpty(contains)
                        && e.Text.IndexOf(contains, StringComparison.OrdinalIgnoreCase) < 0
                        && e.Source.IndexOf(contains, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    result.Add(e);
                }
                next = seq;
            }
            return result;
        }

        // BepInEx LogLevel is a flags enum where lower values are more severe (Fatal=1 ... Debug=32).
        private static bool Passes(LogLevel level, LogLevel maxSeverity)
        {
            return level == LogLevel.None || (int)level <= (int)maxSeverity;
        }

        public static LogLevel ParseLevel(string s)
        {
            switch ((s ?? "debug").ToLowerInvariant())
            {
                case "fatal": return LogLevel.Fatal;
                case "error": return LogLevel.Error;
                case "warning":
                case "warn": return LogLevel.Warning;
                case "message": return LogLevel.Message;
                case "info": return LogLevel.Info;
                default: return LogLevel.Debug;
            }
        }

        public void Dispose() { }
    }
}
