using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A problem report the player can send: one zip holding
    ///  - summary.txt: versions, other mods, settings that matter, the crew and the task board right now;
    ///  - crew-log.txt: the mod's recent log lines at every level (<see cref="ReportBuffers.Log"/>);
    ///  - vessel.jsonl: the recent vessel record (<see cref="ReportBuffers.Vessel"/>), which the CrewLogReplay viewer reads;
    ///  - ship.jsonl: the ship's recent motion, rudders and sails (<see cref="ReportBuffers.Ship"/>);
    ///  - sleep.jsonl: every frame and physics step of any sleep aboard (<see cref="ReportBuffers.Sleep"/>);
    ///  - flotilla/*.jsonl: the same for each of the Captain's other ships that had orders, and flotilla/passages.txt: the last
    ///    times they went alongside or put out (<see cref="RemoteLog"/>);
    ///  - trace.jsonl: every command, event and task transition the core recorded;
    ///  - vessel-blueprint.json and vessel-preview.obj: the active boat as the mod sees it (<see cref="VesselBlueprint"/>);
    ///  - blueprints/: every distinct boat blueprint kept this session (<see cref="ReportBuffers.Blueprints"/>);
    ///  - modsave.json and gamesave/: the mod's save as JSON and the game's current save;
    ///  - logs/: Player.log, Player-prev.log, BepInEx's LogOutput.log and the mod's config.
    /// Text is scrubbed of the Windows user name in paths.
    ///
    /// For a problem in an earlier session (<see cref="SessionArchive"/>), the report holds that session's archive under
    /// session/ (its buffers, blueprints and game logs) instead of this session's, plus today's summary, saves and settings.
    ///
    /// Written by the Report Issue window and the report hotkey. What needs the game is gathered on the main thread;
    /// reading the logs and compressing happen on a background thread (<see cref="BeginWrite"/>).
    /// </summary>
    internal static class CrewReport
    {
        internal const string FolderName = "VirtualCrewReports";

        // Logs copied whole up to this size; longer ones keep their end.
        private const long MaxCopiedLogBytes = 16L * 1024L * 1024L;

        private static Thread _worker;
        private static Action<string> _onDone;
        private static volatile bool _finished;
        private static string _result;

        internal static string Folder => Path.Combine(Application.persistentDataPath, FolderName);

        /// <summary>True while a report started by <see cref="BeginWrite"/> is being written.</summary>
        internal static bool Busy => _worker != null;

        /// <summary>Writes a report now and returns its path, or null (with the reason logged) when it could not.</summary>
        internal static string Write(string note = null) => Write(note, null);

        /// <summary>
        /// Writes a report now. With <paramref name="earlierSession"/> (a <see cref="SessionArchive"/> zip), the report
        /// is about that session: its archived buffers and logs instead of this session's.
        /// </summary>
        internal static string Write(string note, string earlierSession)
        {
            var contents = Capture(note, earlierSession);
            return contents == null ? null : Package(contents);
        }

        /// <summary>
        /// Gathers the report now and writes the zip on a background thread. <paramref name="done"/> is called on the
        /// main thread (from <see cref="Poll"/>) with the path, or null when it failed. False when one is already
        /// being written.
        /// </summary>
        internal static bool BeginWrite(string note, Action<string> done) => BeginWrite(note, null, done);

        internal static bool BeginWrite(string note, string earlierSession, Action<string> done)
        {
            if (Busy)
                return false;
            var contents = Capture(note, earlierSession);
            if (contents == null)
            {
                done?.Invoke(null);
                return true;
            }

            _onDone = done;
            _finished = false;
            _worker = new Thread(() =>
            {
                _result = Package(contents);
                _finished = true;
            }) { IsBackground = true, Name = "VirtualCrew report" };
            _worker.Start();
            return true;
        }

        /// <summary>Called every frame: hands a finished background report to its callback.</summary>
        internal static void Poll()
        {
            if (_worker == null || !_finished)
                return;
            _worker = null;
            var done = _onDone;
            _onDone = null;
            done?.Invoke(_result);
        }

        // ---------- gathering (main thread) ----------

        private sealed class Contents
        {
            public string Path;
            public string Scrub;
            public readonly List<KeyValuePair<string, string>> Texts = new List<KeyValuePair<string, string>>();
            public List<string> LogLines;
            public List<string> VesselLines;
            public List<string> ShipLines;
            public List<string> SleepLines;
            public List<KeyValuePair<string, List<string>>> Flotilla = new List<KeyValuePair<string, List<string>>>();
            public string GameSavePath;
            public List<BlueprintRing.Entry> Blueprints = new List<BlueprintRing.Entry>();
            public string EarlierSession;
            public readonly List<KeyValuePair<string, string>> Files = new List<KeyValuePair<string, string>>();
        }

        private static Contents Capture(string note, string earlierSession)
        {
            try
            {
                SessionArchive.Info earlier = earlierSession != null ? SessionArchive.Read(earlierSession) : null;
                if (earlierSession != null && earlier == null)
                {
                    CrewDebugLog.Error("Report", "Could not read the earlier session " + System.IO.Path.GetFileName(earlierSession) + ".");
                    return null;
                }

                // A marker in both buffers, so the moment the player reported lines up across them.
                string marker = "Report Issue" + (earlier != null ? " (earlier session " + earlier.Label + ")" : "")
                                + (string.IsNullOrEmpty(note) ? "" : ": " + note);
                DiagnosticRecorder.Mark(marker);
                if (!DiagnosticLog.IsRecording)
                    CrewDebugLog.BufferOnly("Report", marker);

                string folder = Folder;
                Directory.CreateDirectory(folder);
                var contents = new Contents
                {
                    Path = System.IO.Path.Combine(folder, "VirtualCrewReport-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip"),
                    Scrub = SafeUserProfile(),
                    GameSavePath = SafeGameSavePath(),
                    EarlierSession = earlier?.Path,
                };
                var core = CrewRuntime.Current?.Core;
                core?.Note("report: " + System.IO.Path.GetFileName(contents.Path));

                if (earlier != null)
                {
                    // That session's buffers and logs come from its archive (session/); the save and settings are today's.
                    contents.Texts.Add(Pair("summary.txt", Summary(note, null, earlier)));
                }
                else
                {
                    contents.LogLines = ReportBuffers.Log.Snapshot();
                    contents.VesselLines = ReportBuffers.Vessel.Snapshot();
                    contents.ShipLines = ReportBuffers.Ship.Snapshot();
                    contents.SleepLines = ReportBuffers.Sleep.Snapshot();
                    contents.Flotilla = RemoteLog.Files();
                    string passages = RemoteLog.PassagesText();
                    if (passages != null)
                        contents.Texts.Add(Pair("flotilla/passages.txt", passages));
                    var blueprint = VesselBlueprint.Capture();
                    if (blueprint != null)
                        BlueprintWatcher.Keep(blueprint, "report");
                    contents.Blueprints = ReportBuffers.Blueprints.Snapshot();
                    contents.Texts.Add(Pair("summary.txt", Summary(note, blueprint, null)));
                    if (blueprint != null)
                    {
                        contents.Texts.Add(Pair("vessel-blueprint.json", blueprint.Json));
                        contents.Texts.Add(Pair("vessel-preview.obj", blueprint.Obj));
                    }
                    string docking = DockingOrder.Report();
                    if (docking != null)
                        contents.Texts.Add(Pair("docking.txt", docking));
                    string departures = PutToSeaOrder.Report();
                    if (departures != null)
                        contents.Texts.Add(Pair("departure.txt", departures));
                    if (core != null)
                        contents.Texts.Add(Pair("trace.jsonl", TraceJson.Lines(core.Trace.Since(0))));

                    string playerLog = Application.consoleLogPath;
                    if (!string.IsNullOrEmpty(playerLog))
                    {
                        contents.Files.Add(Pair("logs/Player.log", playerLog));
                        contents.Files.Add(Pair("logs/Player-prev.log", System.IO.Path.Combine(System.IO.Path.GetDirectoryName(playerLog), "Player-prev.log")));
                    }
                    contents.Files.Add(Pair("logs/LogOutput.log", System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "LogOutput.log")));
                }
                contents.Texts.Add(Pair("modsave.json", SafeModSaveJson()));
                if (Plugin.Instance != null)
                    contents.Files.Add(Pair("logs/" + System.IO.Path.GetFileName(Plugin.Instance.Config.ConfigFilePath), Plugin.Instance.Config.ConfigFilePath));
                return contents;
            }
            catch (Exception e)
            {
                CrewDebugLog.Error("Report", "Could not gather a report: " + e);
                return null;
            }
        }

        private static KeyValuePair<string, string> Pair(string a, string b) => new KeyValuePair<string, string>(a, b);

        private static string SafeModSaveJson()
        {
            try
            {
                return Core.Json.JsonData.Serialize(ModSaveIO.Capture(), indented: true);
            }
            catch (Exception e)
            {
                return "{\"error\":\"" + e.Message.Replace("\"", "'") + "\"}";
            }
        }

        private static string SafeGameSavePath()
        {
            try
            {
                return SaveSlots.GetCurrentSavePath();
            }
            catch
            {
                return null;
            }
        }

        internal static string SafeUserProfile()
        {
            try
            {
                return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }
            catch
            {
                return null;
            }
        }

        private static string Summary(string note, VesselBlueprint blueprint, SessionArchive.Info earlier)
        {
            var sb = new StringBuilder();
            var plugin = Plugin.Instance;
            sb.AppendLine("Sailwind Virtual Crew report");
            sb.AppendLine("written: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " local (crew-log.txt times are local)");
            sb.AppendLine("game time: day " + GameState.day + ", " + (Sun.sun != null ? Sun.sun.globalTime.ToString("0.000") : "?")
                          + " h (vessel.jsonl \"g\" = " + (GameState.day * 24.0 + (Sun.sun != null ? Sun.sun.globalTime : 0f)).ToString("0.0000") + ")"
                          + ", realtime " + Time.realtimeSinceStartup.ToString("0.0") + " s");
            sb.AppendLine("mod: " + (plugin != null ? plugin.Info.Metadata.Version.ToString() : "?") + ", generation " + Plugin.Generation);
            sb.AppendLine("game: " + Application.version + ", Unity " + Application.unityVersion);
            if (!string.IsNullOrEmpty(note))
                sb.AppendLine("note: " + note);
            sb.AppendLine("this session: started " + SessionArchive.StartedLocal.ToString("yyyy-MM-dd HH:mm:ss") + " local");
            if (earlier != null)
            {
                sb.AppendLine();
                sb.AppendLine("REPORTED FOR AN EARLIER SESSION: " + earlier.Label + " (mod " + (earlier.Mod ?? "?") + ")");
                sb.AppendLine("  its log, vessel record, blueprints and game logs are in session/; vessels: "
                              + (earlier.Vessels.Count > 0 ? string.Join(", ", earlier.Vessels.ToArray()) : "-"));
                sb.AppendLine("  everything else below (crew, task board, saves, settings) is as of now.");
            }
            else
            {
                var kept = ReportBuffers.Blueprints.Snapshot();
                sb.AppendLine("blueprints kept this session: " + kept.Count + " (" + ReportBuffers.Blueprints.Size / 1024 + " KB of "
                              + ReportBuffers.Blueprints.Capacity / (1024 * 1024) + " MB), in blueprints/");
                foreach (var b in kept)
                    sb.AppendLine("  " + b.FirstLocal.ToString("HH:mm:ss") + (b.Seen > 1 ? "-" + b.LastLocal.ToString("HH:mm:ss") + " x" + b.Seen : "")
                                  + " " + b.Hash + " " + b.VesselName + " (" + b.Reason + ")");
            }
            sb.AppendLine("settings: verbose log " + OnOff(Plugin.VerboseLogging) + ", diagnostic log file " + OnOff(Plugin.DiagnosticLogEnabled)
                          + ", log buffer " + ReportBuffers.Log.Size / 1024 + " KB of " + ReportBuffers.Log.Capacity / (1024 * 1024) + " MB"
                          + ", vessel buffer " + ReportBuffers.Vessel.Size / 1024 + " KB of " + ReportBuffers.Vessel.Capacity / (1024 * 1024) + " MB"
                          + ", ship buffer " + ReportBuffers.Ship.Size / 1024 + " KB of " + ReportBuffers.Ship.Capacity / (1024 * 1024) + " MB"
                          + ", sleep buffer " + ReportBuffers.Sleep.Size / 1024 + " KB of " + ReportBuffers.Sleep.Capacity / (1024 * 1024) + " MB");

            sb.AppendLine();
            sb.AppendLine("plugins:");
            foreach (var info in BepInEx.Bootstrap.Chainloader.PluginInfos.Values.OrderBy(i => i.Metadata.Name))
                sb.AppendLine("  " + info.Metadata.Name + " " + info.Metadata.Version + " (" + info.Metadata.GUID + ")");

            var mgr = VirtualCrewManager.Instance;
            if (mgr != null)
            {
                sb.AppendLine();
                sb.AppendLine("vessel: " + (mgr.CurrentVesselKey ?? "none") + " (" + (mgr.Vessels.DisplayName(mgr.CurrentVesselKey) ?? "-") + ")");
                sb.AppendLine(blueprint != null ? blueprint.Summary : "vessel blueprint: none (no active vessel, or it failed: see crew-log.txt)");
                sb.AppendLine();
                sb.AppendLine("crew (" + mgr.Crew.Count + "):");
                foreach (var c in mgr.Crew)
                    sb.AppendLine("  " + c.Name + " [" + c.RoleId + ", " + c.Shift + "] stamina " + c.CurrentStamina.ToString("0") + "/" + c.MaxStamina
                                  + " task: " + (c.CurrentTask?.ToString() ?? "-"));
                var offShip = mgr.Roster.All.Where(c => !mgr.Crew.Contains(c)).ToList();
                if (offShip.Count > 0)
                    sb.AppendLine("off this vessel (" + offShip.Count + "): " + string.Join(", ", offShip.Select(c => c.Name).ToArray()));
                sb.AppendLine();
                sb.Append(SafeFlotilla());
                sb.AppendLine();
                var tasks = mgr.Tasks?.Tasks;
                sb.AppendLine("task board (" + (tasks?.Count ?? 0) + "):");
                if (tasks != null)
                    foreach (var t in tasks)
                        sb.AppendLine("  " + t + " issuer " + t.Issuer + (t.Assigned.Count > 0 ? " crew " + string.Join(", ", t.Assigned.Select(a => a.Name).ToArray()) : "")
                                      + (t.Cancelling ? " (stopping)" : ""));
            }
            if (Plugin.PatchFailures != null && Plugin.PatchFailures.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("patch failures:");
                foreach (var f in Plugin.PatchFailures)
                    sb.AppendLine("  " + f);
            }
            return sb.ToString();
        }

        // A ship half gone must not cost the rest of the report.
        private static string SafeFlotilla()
        {
            try
            {
                return RemoteLog.Summary();
            }
            catch (Exception e)
            {
                return "flotilla: could not be listed: " + e + Environment.NewLine;
            }
        }

        private static string OnOff(BepInEx.Configuration.ConfigEntry<bool> entry) => entry != null && entry.Value ? "on" : "off";

        // ---------- packaging (any thread; no Unity calls) ----------

        private static string Package(Contents contents)
        {
            try
            {
                using (var file = File.Create(contents.Path))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
                {
                    foreach (var text in contents.Texts)
                        AddText(zip, text.Key, Scrub(text.Value, contents.Scrub));
                    if (contents.LogLines != null)
                        AddLines(zip, "crew-log.txt", contents.LogLines, contents.Scrub);
                    if (contents.VesselLines != null)
                        AddLines(zip, "vessel.jsonl", contents.VesselLines, contents.Scrub);
                    if (contents.ShipLines != null)
                        AddLines(zip, "ship.jsonl", contents.ShipLines, contents.Scrub);
                    if (contents.SleepLines != null && contents.SleepLines.Count > 0)
                        AddLines(zip, "sleep.jsonl", contents.SleepLines, contents.Scrub);
                    foreach (var ship in contents.Flotilla)
                        AddLines(zip, ship.Key, ship.Value, contents.Scrub);
                    foreach (var bp in contents.Blueprints)
                        if (bp.Gzip != null)
                            AddText(zip, "blueprints/" + bp.FileName, BlueprintRing.Decompress(bp.Gzip));
                    if (contents.EarlierSession != null)
                        CopySession(zip, contents.EarlierSession);

                    if (contents.GameSavePath != null && File.Exists(contents.GameSavePath))
                    {
                        var entry = zip.CreateEntry("gamesave/" + Path.GetFileName(contents.GameSavePath));
                        // Copied through a shared read: the game may hold the file open.
                        using (var source = new FileStream(contents.GameSavePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (var target = entry.Open())
                            source.CopyTo(target);
                    }

                    foreach (var log in contents.Files)
                    {
                        string text = ReadTail(log.Value);
                        if (text != null)
                            AddText(zip, log.Key, Scrub(text, contents.Scrub));
                    }
                }
                CrewDebugLog.Info("Report", "Report written: " + Scrub(contents.Path, contents.Scrub));
                return contents.Path;
            }
            catch (Exception e)
            {
                CrewDebugLog.Error("Report", "Could not write a report: " + e);
                try { File.Delete(contents.Path); } catch { }
                return null;
            }
        }

        // An archived session's files under session/, its blueprints unzipped. Already scrubbed when archived.
        private static void CopySession(ZipArchive zip, string sessionPath)
        {
            using (var source = new ZipArchive(new FileStream(sessionPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), ZipArchiveMode.Read))
                foreach (var entry in source.Entries)
                {
                    if (entry.FullName.EndsWith("/"))
                        continue;
                    bool gzip = entry.FullName.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);
                    string name = "session/" + (gzip ? entry.FullName.Substring(0, entry.FullName.Length - 3) : entry.FullName);
                    using (var input = entry.Open())
                    using (var output = zip.CreateEntry(name).Open())
                    {
                        if (gzip)
                            using (var unzipped = new GZipStream(input, CompressionMode.Decompress))
                                unzipped.CopyTo(output);
                        else
                            input.CopyTo(output);
                    }
                }
        }

        internal static void AddText(ZipArchive zip, string name, string text)
        {
            var entry = zip.CreateEntry(name);
            using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                writer.Write(text ?? "");
        }

        internal static void AddLines(ZipArchive zip, string name, List<string> lines, string profile)
        {
            var entry = zip.CreateEntry(name);
            using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                foreach (string line in lines)
                {
                    writer.Write(Scrub(line, profile));
                    writer.Write('\n');
                }
        }

        // The file's text, or its last MaxCopiedLogBytes when longer; null when it is missing or unreadable.
        internal static string ReadTail(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    return null;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long skipped = Math.Max(0, stream.Length - MaxCopiedLogBytes);
                    stream.Seek(skipped, SeekOrigin.Begin);
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        string text = reader.ReadToEnd();
                        if (skipped == 0)
                            return text;
                        int firstLine = text.IndexOf('\n');
                        return "[... first " + skipped / 1024 + " KB left out ...]\n" + (firstLine >= 0 ? text.Substring(firstLine + 1) : text);
                    }
                }
            }
            catch (Exception e)
            {
                return "[could not read " + Path.GetFileName(path) + ": " + e.Message + "]\n";
            }
        }

        /// <summary>Replaces the user's profile folder (C:\Users\name, either slash) with %USERPROFILE%.</summary>
        internal static string Scrub(string text, string profile)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(profile) || profile.Length < 4)
                return text;
            text = ReplaceIgnoreCase(text, profile, "%USERPROFILE%");
            return ReplaceIgnoreCase(text, profile.Replace('\\', '/'), "%USERPROFILE%");
        }

        private static string ReplaceIgnoreCase(string text, string find, string replacement)
        {
            int index = text.IndexOf(find, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                return text;
            var sb = new StringBuilder(text.Length);
            int start = 0;
            while (index >= 0)
            {
                sb.Append(text, start, index - start).Append(replacement);
                start = index + find.Length;
                index = text.IndexOf(find, start, StringComparison.OrdinalIgnoreCase);
            }
            return sb.Append(text, start, text.Length - start).ToString();
        }
    }
}
