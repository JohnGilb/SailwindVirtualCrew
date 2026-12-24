using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Keeps the report buffers of recent play sessions on disk, so a problem can be reported after the game has been
    /// closed (a player told about the Report Issue button on Discord, after the fact). One zip per session in
    /// <c>VirtualCrewReports/Sessions</c>, named by when the game started:
    ///  - session.json: start, end (or last checkpoint), versions, the vessels sailed;
    ///  - crew-log.txt, vessel.jsonl, ship.jsonl: the log, vessel record and ship motion buffers;
    ///  - flotilla/: the records of the Captain's other ships, and their last passages in and out of port;
    ///  - blueprints/*.json.gz: the vessel blueprints kept this session (<see cref="ReportBuffers.Blueprints"/>);
    ///  - logs/Player.log, logs/LogOutput.log: the game's and BepInEx's logs, which the next launch overwrites.
    /// Written in full when the game quits, and as a checkpoint (on a worker thread) when the game saves, so a session
    /// that crashed still leaves what it had at its last save. Text is scrubbed of the user's profile folder.
    /// </summary>
    internal static class SessionArchive
    {
        internal const string FolderName = "Sessions";
        private const string Prefix = "session-";
        private const float CheckpointIntervalSeconds = 120f;

        private static readonly object Lock = new object();
        private static Thread _worker;
        private static float _lastCheckpoint = float.MinValue;

        /// <summary>When this game process started; the same across hot reloads.</summary>
        internal static readonly DateTime StartedLocal = ProcessStart();

        internal static string Id => StartedLocal.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        internal static string Folder => Path.Combine(CrewReport.Folder, FolderName);
        internal static string CurrentPath => Path.Combine(Folder, Prefix + Id + ".zip");
        private static int Kept => Plugin.ReportSessionsKept != null ? Mathf.Clamp(Plugin.ReportSessionsKept.Value, 0, 10) : 3;

        internal sealed class Info
        {
            public string Path;
            public DateTime Start;
            public DateTime End;
            public bool Ended;
            public string Mod;
            public List<string> Vessels = new List<string>();

            /// <summary>"Tue 3 Dec, 14:02 – 16:40" (local), with a note when the game didn't close normally.</summary>
            public string Label
            {
                get
                {
                    string end = End.Date == Start.Date ? End.ToString("HH:mm") : End.ToString("ddd d MMM, HH:mm");
                    string text = Start.ToString("ddd d MMM, HH:mm") + " – " + end;
                    if (!Ended)
                        text += " (didn't close normally)";
                    return text;
                }
            }
        }

        private sealed class Contents
        {
            public string Path;
            public string Profile;
            public string SessionJson;
            public List<string> LogLines;
            public List<string> VesselLines;
            public List<string> ShipLines;
            public List<string> SleepLines;
            public List<KeyValuePair<string, List<string>>> Flotilla;
            public string Passages;
            public List<BlueprintRing.Entry> Blueprints;
            public string PlayerLog;
            public string BepInExLog;
        }

        /// <summary>Writes this session's zip on a worker thread, at most every couple of minutes. Called when the game saves.</summary>
        internal static void Checkpoint()
        {
            if (Kept <= 0 || Time.realtimeSinceStartup - _lastCheckpoint < CheckpointIntervalSeconds)
                return;
            lock (Lock)
                if (_worker != null && _worker.IsAlive)
                    return;
            _lastCheckpoint = Time.realtimeSinceStartup;
            var contents = Capture(ended: false);
            if (contents == null)
                return;
            var worker = new Thread(() => Write(contents)) { IsBackground = true, Name = "VirtualCrew session archive" };
            lock (Lock)
                _worker = worker;
            worker.Start();
        }

        /// <summary>
        /// Writes this session's zip now. <paramref name="final"/>: the game is quitting (waits for a checkpoint in
        /// progress first, and marks the session ended).
        /// </summary>
        internal static void Flush(bool final)
        {
            try
            {
                if (Kept <= 0)
                    return;
                Thread running;
                lock (Lock)
                    running = _worker;
                if (running != null && running.IsAlive)
                    running.Join(TimeSpan.FromSeconds(10));
                var contents = Capture(ended: final);
                if (contents != null)
                    Write(contents);
            }
            catch (Exception e)
            {
                CrewDebugLog.Error("Report", "Could not archive the session: " + e);
            }
        }

        /// <summary>The kept sessions other than this one, newest first.</summary>
        internal static List<Info> Earlier(int max)
        {
            var list = new List<Info>();
            try
            {
                if (!Directory.Exists(Folder))
                    return list;
                string current = System.IO.Path.GetFileName(CurrentPath);
                foreach (string path in Directory.GetFiles(Folder, Prefix + "*.zip").OrderByDescending(p => System.IO.Path.GetFileName(p), StringComparer.Ordinal))
                {
                    if (string.Equals(System.IO.Path.GetFileName(path), current, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var info = Read(path);
                    if (info != null)
                        list.Add(info);
                    if (list.Count >= max)
                        break;
                }
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("Report", "Could not list earlier sessions: " + e.Message);
            }
            return list;
        }

        internal static Info Read(string path)
        {
            try
            {
                using (var zip = new ZipArchive(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), ZipArchiveMode.Read))
                {
                    var entry = zip.GetEntry("session.json");
                    if (entry == null)
                        return null;
                    string json;
                    using (var reader = new StreamReader(entry.Open()))
                        json = reader.ReadToEnd();
                    var tree = Core.Json.JsonData.Parse(json) as Dictionary<string, object>;
                    if (tree == null)
                        return null;
                    var info = new Info
                    {
                        Path = path,
                        Start = ParseLocal(tree, "start"),
                        End = ParseLocal(tree, "end"),
                        Ended = tree.TryGetValue("ended", out object ended) && ended is bool b && b,
                        Mod = tree.TryGetValue("mod", out object mod) ? mod as string : null,
                    };
                    if (tree.TryGetValue("vessels", out object vessels) && vessels is List<object> items)
                        foreach (var item in items.OfType<Dictionary<string, object>>())
                            if (item.TryGetValue("name", out object name) && name is string s && !info.Vessels.Contains(s))
                                info.Vessels.Add(s);
                    return info;
                }
            }
            catch
            {
                return null;
            }
        }

        // ---------- gathering (main thread) ----------

        private static Contents Capture(bool ended)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var blueprints = ReportBuffers.Blueprints.Snapshot();
                var vessels = blueprints.Select(b => DiagJson.Object()
                    .Str("name", b.VesselName).Str("key", b.VesselKey).Str("hash", b.Hash).Str("reason", b.Reason)
                    .Str("first", Local(b.FirstLocal)).Str("last", Local(b.LastLocal)).Int("seen", b.Seen).ToString()).ToArray();
                string sessionJson = DiagJson.Object()
                    .Int("v", 1).Str("start", Local(StartedLocal)).Str("end", Local(DateTime.Now)).Bool("ended", ended)
                    .Str("mod", Plugin.PLUGIN_VERSION).Int("generation", Plugin.Generation).Str("game", Application.version)
                    .Str("unity", Application.unityVersion)
                    .Raw("vessels", "[" + string.Join(",", vessels) + "]")
                    .Raw("plugins", "[" + string.Join(",", BepInEx.Bootstrap.Chainloader.PluginInfos.Values
                        .Select(i => DiagJson.Object().Str("name", i.Metadata.Name).Str("guid", i.Metadata.GUID)
                            .Str("ver", i.Metadata.Version.ToString()).ToString()).ToArray()) + "]")
                    .ToString();

                return new Contents
                {
                    Path = CurrentPath,
                    Profile = CrewReport.SafeUserProfile(),
                    SessionJson = sessionJson,
                    LogLines = ReportBuffers.Log.Snapshot(),
                    VesselLines = ReportBuffers.Vessel.Snapshot(),
                    ShipLines = ReportBuffers.Ship.Snapshot(),
                    SleepLines = ReportBuffers.Sleep.Snapshot(),
                    Flotilla = RemoteLog.Files(),
                    Passages = RemoteLog.PassagesText(),
                    Blueprints = blueprints,
                    PlayerLog = Application.consoleLogPath,
                    BepInExLog = Path.Combine(BepInEx.Paths.BepInExRootPath, "LogOutput.log"),
                };
            }
            catch (Exception e)
            {
                CrewDebugLog.Error("Report", "Could not gather the session archive: " + e);
                return null;
            }
        }

        private static string Local(DateTime t) => t.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

        private static DateTime ParseLocal(Dictionary<string, object> tree, string key)
        {
            return tree.TryGetValue(key, out object value) && value is string s
                   && DateTime.TryParseExact(s, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                ? t
                : DateTime.MinValue;
        }

        // ---------- writing (any thread; no Unity calls) ----------

        private static void Write(Contents contents)
        {
            string temp = contents.Path + ".tmp";
            try
            {
                using (var file = File.Create(temp))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
                {
                    CrewReport.AddText(zip, "session.json", contents.SessionJson);
                    CrewReport.AddLines(zip, "crew-log.txt", contents.LogLines, contents.Profile);
                    CrewReport.AddLines(zip, "vessel.jsonl", contents.VesselLines, contents.Profile);
                    CrewReport.AddLines(zip, "ship.jsonl", contents.ShipLines, contents.Profile);
                    if (contents.SleepLines.Count > 0)
                        CrewReport.AddLines(zip, "sleep.jsonl", contents.SleepLines, contents.Profile);
                    foreach (var ship in contents.Flotilla)
                        CrewReport.AddLines(zip, ship.Key, ship.Value, contents.Profile);
                    if (contents.Passages != null)
                        CrewReport.AddText(zip, "flotilla/passages.txt", CrewReport.Scrub(contents.Passages, contents.Profile));
                    // Already gzipped: stored as they are, so quitting stays quick.
                    foreach (var bp in contents.Blueprints)
                    {
                        if (bp.Gzip == null)
                            continue;
                        var entry = zip.CreateEntry("blueprints/" + bp.FileName + ".gz", CompressionLevel.NoCompression);
                        using (var stream = entry.Open())
                            stream.Write(bp.Gzip, 0, bp.Gzip.Length);
                    }
                    AddLog(zip, "logs/Player.log", contents.PlayerLog, contents.Profile);
                    AddLog(zip, "logs/LogOutput.log", contents.BepInExLog, contents.Profile);
                }
                if (File.Exists(contents.Path))
                    File.Delete(contents.Path);
                File.Move(temp, contents.Path);
                Prune(contents.Path);
            }
            catch (Exception e)
            {
                CrewDebugLog.Error("Report", "Could not write the session archive: " + e);
                try { File.Delete(temp); } catch { }
            }
        }

        private static void AddLog(ZipArchive zip, string name, string path, string profile)
        {
            string text = CrewReport.ReadTail(path);
            if (text == null)
                return;
            var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
            using (var writer = new StreamWriter(entry.Open(), new System.Text.UTF8Encoding(false)))
                writer.Write(CrewReport.Scrub(text, profile));
        }

        // This session plus the newest Kept earlier ones.
        private static void Prune(string current)
        {
            var earlier = Directory.GetFiles(Path.GetDirectoryName(current), Prefix + "*.zip")
                .Where(p => !string.Equals(Path.GetFileName(p), Path.GetFileName(current), StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => Path.GetFileName(p), StringComparer.Ordinal)
                .ToList();
            foreach (string old in earlier.Skip(Kept))
                try { File.Delete(old); } catch { }
        }

        private static DateTime ProcessStart()
        {
            try
            {
                return System.Diagnostics.Process.GetCurrentProcess().StartTime;
            }
            catch
            {
                return DateTime.Now;
            }
        }
    }
}
