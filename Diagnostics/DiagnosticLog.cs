using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;

namespace SailwindVirtualCrew
{
    // Line-oriented writer for the diagnostic session log. Lines are queued from the main thread
    // and written by a background thread, so the game loop never waits on disk.
    //
    // Recording (the recorder producing lines) and writing the file are separate: while recording, every line
    // goes to the report buffer (ReportBuffers.Vessel), and to the file only while it is being written.
    internal static class DiagnosticLog
    {
        internal const string BaseName = "VirtualCrew";
        private const int FlushIntervalMs = 1000;

        private static readonly object _lock = new object();
        private static readonly Queue<string> _queue = new Queue<string>();
        private static Thread _thread;
        private static AutoResetEvent _signal;
        private static volatile bool _running;
        private static volatile bool _recording;

        private static StreamWriter _writer;
        private static long _bytesInFile;
        private static long _maxBytes;
        private static int _maxFiles;
        private static string _header;

        /// <summary>True while the recorder is producing lines (for the report buffer, the file, or both).</summary>
        internal static bool IsRecording => _recording;

        /// <summary>True while lines are also written to VirtualCrew.log.</summary>
        internal static bool IsWritingFile => _running;

        internal static void BeginRecording() => _recording = true;
        internal static void EndRecording() => _recording = false;
        internal static string Directory { get; private set; }
        internal static string LogPath { get; private set; }
        private static string _lastError;

        internal static void Start(int maxFileSizeMb, int maxFiles)
        {
            if (_running)
                return;

            try
            {
                Directory = ResolveDirectory();
                LogPath = Path.Combine(Directory, BaseName + ".log");
                _maxBytes = Math.Max(1, maxFileSizeMb) * 1024L * 1024L;
                _maxFiles = Mathf.Clamp(maxFiles, 1, 9);
                _lastError = null;

                // Keep the previous session's log as VirtualCrew.1.log.
                RotateFiles();
                OpenWriter();

                _signal = new AutoResetEvent(false);
                _running = true;
                _thread = new Thread(WriterLoop) { IsBackground = true, Name = "VirtualCrew diagnostic log" };
                _thread.Start();
                CrewDebugLog.Info("Diagnostics", "Recording diagnostic log to " + LogPath);
            }
            catch (Exception ex)
            {
                CrewDebugLog.Error("Diagnostics", "Could not start diagnostic log: " + ex);
                CloseWriter();
                _running = false;
            }
        }

        internal static void Stop()
        {
            if (!_running)
                return;

            _running = false;
            _signal?.Set();
            _thread?.Join(2000);
            _thread = null;
            DrainQueue();
            CloseWriter();
            _signal?.Close();
            _signal = null;
            CrewDebugLog.Info("Diagnostics", "Stopped diagnostic log.");
        }

        // The header is repeated at the top of every rotated file so each file replays on its own.
        internal static void SetHeader(string headerLine)
        {
            lock (_lock)
                _header = headerLine;
        }

        internal static void Write(string line)
        {
            if (!_recording || line == null)
                return;

            bool isHeader;
            lock (_lock)
            {
                isHeader = ReferenceEquals(line, _header);
                if (_running)
                    _queue.Enqueue(line);
            }
            ReportBuffers.Vessel.Add(line, isHeader);
        }

        private static string ResolveDirectory()
        {
            string consoleLog = Application.consoleLogPath;
            if (!string.IsNullOrEmpty(consoleLog))
            {
                string dir = Path.GetDirectoryName(consoleLog);
                if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir))
                    return dir;
            }

            return Application.persistentDataPath;
        }

        private static void WriterLoop()
        {
            while (_running)
            {
                _signal.WaitOne(FlushIntervalMs);
                try
                {
                    DrainQueue();
                }
                catch (Exception ex)
                {
                    // Tried again every second, so the same trouble is only said once.
                    if (ex.Message != _lastError)
                        CrewDebugLog.Error("Diagnostics", "Could not write the diagnostic log: " + ex);
                    _lastError = ex.Message;
                }
            }
        }

        private static void DrainQueue()
        {
            List<string> batch = null;
            lock (_lock)
            {
                if (_queue.Count == 0)
                    return;
                batch = new List<string>(_queue);
                _queue.Clear();
            }

            if (_writer == null)
                return;

            foreach (string line in batch)
            {
                long size = Encoding.UTF8.GetByteCount(line) + 1;
                if (_bytesInFile > 0 && _bytesInFile + size > _maxBytes)
                {
                    CloseWriter();
                    RotateFiles();
                    OpenWriter();
                }

                WriteLine(line, size);
            }

            _writer.Flush();
        }

        private static void WriteLine(string line, long size)
        {
            _writer.Write(line);
            _writer.Write('\n');
            Interlocked.Add(ref _bytesInFile, size);
        }

        private static void OpenWriter()
        {
            _writer = new StreamWriter(new FileStream(LogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite),
                new UTF8Encoding(false));
            Interlocked.Exchange(ref _bytesInFile, 0);

            string header;
            lock (_lock)
                header = _header;
            if (header != null)
                WriteLine(header, Encoding.UTF8.GetByteCount(header) + 1);
        }

        private static void CloseWriter()
        {
            try
            {
                _writer?.Flush();
                _writer?.Dispose();
            }
            catch (Exception ex)
            {
                CrewDebugLog.Error("Diagnostics", "Could not close the diagnostic log: " + ex);
            }
            _writer = null;
        }

        // VirtualCrew.log -> VirtualCrew.1.log -> ... -> VirtualCrew.{maxFiles-1}.log (oldest dropped).
        private static void RotateFiles()
        {
            if (!File.Exists(LogPath))
                return;

            string Numbered(int n) => Path.Combine(Directory, BaseName + "." + n + ".log");

            if (_maxFiles <= 1)
            {
                File.Delete(LogPath);
                return;
            }

            string oldest = Numbered(_maxFiles - 1);
            if (File.Exists(oldest))
                File.Delete(oldest);
            for (int n = _maxFiles - 2; n >= 1; n--)
            {
                if (File.Exists(Numbered(n)))
                    File.Move(Numbered(n), Numbered(n + 1));
            }
            File.Move(LogPath, Numbered(1));
        }
    }
}
