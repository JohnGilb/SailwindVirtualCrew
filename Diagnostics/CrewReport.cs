using System;
using System.Linq;
using System.Text;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The mod's part of a problem report. Black Box writes the report (a zip the player can send: every mod's log, the
    /// game's logs and save, the list of mods) and remembers earlier sessions; ours goes in mods/com.zorkinian.virtualcrew/:
    ///  - crew-log.txt, vessel.jsonl, blueprints/: the recordings in <see cref="ReportBuffers"/>.
    ///    The CrewLogReplay viewer reads vessel.jsonl. The ship's motion is Black Box's own record, in game/;
    ///  - flotilla/*.jsonl: a vessel record for each of the Captain's other ships that had orders, and flotilla/passages.txt:
    ///    the last times they went alongside or put out (<see cref="RemoteLog"/>);
    ///  - summary.txt: settings that matter, the crew, the other ships and the task board right now;
    ///  - modsave.json: the mod's save;
    ///  - trace.jsonl: every command, event and task transition the core recorded;
    ///  - docking.txt, departure.txt: the last of each, when there were any;
    ///  - vessel-blueprint.json and vessel-preview.obj: what the mod makes of the active boat (<see cref="VesselBlueprint"/>);
    ///    how she is built is in Black Box's game/blueprints/.
    /// The recordings, the summary, the save and the passages are also in the record of each session.
    /// Settings go in config/. All of it is made on the main thread.
    /// </summary>
    internal static class CrewReport
    {
        // Taken as a report begins and read by the files made for it, all in the same frame.
        private static VesselBlueprint _blueprint;
        private static int _blueprintFrame = -1;

        private static VesselBlueprint Blueprint => _blueprintFrame == Time.frameCount ? _blueprint : null;

        /// <summary>Offers our files to Black Box. Once at start-up, and again by a hot-reloaded copy, which replaces them.</summary>
        internal static void Register(BepInEx.Configuration.ConfigFile config)
        {
            var box = ReportBuffers.Box;
            box.IncludeConfig(config);
            box.OnReport(Begin);
            box.AddSummary(Headline);
            box.AddFile("summary.txt", Summary, inSessions: true);
            box.AddFile("modsave.json", ModSaveJson, inSessions: true);
            box.AddFile("flotilla/passages.txt", RemoteLog.PassagesText, inSessions: true);
            box.AddFile("docking.txt", DockingOrder.Report);
            box.AddFile("departure.txt", PutToSeaOrder.Report);
            box.AddFile("trace.jsonl", () =>
            {
                var core = CrewRuntime.Current?.Core;
                return core == null ? null : TraceJson.Lines(core.Trace.Since(0));
            });
            box.AddFile("vessel-blueprint.json", () => Blueprint?.Json);
            box.AddFile("vessel-preview.obj", () => Blueprint?.Obj);
        }

        /// <summary>Called every frame: lets go of a report's blueprint, whose preview is several megabytes.</summary>
        internal static void Tick()
        {
            if (_blueprint != null && _blueprintFrame != Time.frameCount)
                _blueprint = null;
        }

        private static void Begin(string note)
        {
            // A marker in both buffers, so the moment the player reported lines up across them.
            string marker = "Report Issue" + (string.IsNullOrEmpty(note) ? "" : ": " + note);
            DiagnosticRecorder.Mark(marker);
            if (!DiagnosticLog.IsRecording)
                CrewDebugLog.BufferOnly("Report", marker);
            CrewRuntime.Current?.Core?.Note("report");
            _blueprint = VesselBlueprint.Capture();
            _blueprintFrame = Time.frameCount;
            if (_blueprint != null)
                BlueprintWatcher.Keep(_blueprint, "report");
        }

        private static string ModSaveJson()
        {
            // In the main menu there is no crew, and an empty one would pass for the player's.
            return GameState.playing ? Core.Json.JsonData.Serialize(ModSaveIO.Capture(), indented: true) : null;
        }

        /// <summary>For the report's own summary, which everyone reads first.</summary>
        private static string Headline()
        {
            var mgr = VirtualCrewManager.Instance;
            return "generation " + Plugin.Generation + ", vessel " + (mgr.Vessels.DisplayName(mgr.CurrentVesselKey) ?? "none") + ", crew of " + mgr.Crew.Count
                + (Plugin.PatchFailures.Count > 0 ? ", PATCH FAILURES: " + string.Join("; ", Plugin.PatchFailures.ToArray()) : "")
                + "\nthe rest is in mods/" + Plugin.PLUGIN_ID + "/summary.txt";
        }

        private static string Summary()
        {
            var blueprint = Blueprint;
            var sb = new StringBuilder();
            sb.AppendLine("Virtual Crew " + Plugin.PLUGIN_VERSION + ", generation " + Plugin.Generation);
            sb.AppendLine("written: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " local (crew-log.txt times are local)");
            sb.AppendLine("game time: day " + GameState.day + ", " + (Sun.sun != null ? Sun.sun.globalTime.ToString("0.000") : "?")
                          + " h (vessel.jsonl \"g\" = " + (GameState.day * 24.0 + (Sun.sun != null ? Sun.sun.globalTime : 0f)).ToString("0.0000") + ")"
                          + ", realtime " + Time.realtimeSinceStartup.ToString("0.0") + " s");
            var kept = ReportBuffers.Blueprints.Snapshot();
            sb.AppendLine("blueprints kept this session: " + kept.Count + " (" + ReportBuffers.Blueprints.Size / 1024 + " KB of "
                          + ReportBuffers.Blueprints.Capacity / (1024 * 1024) + " MB), in blueprints/");
            foreach (var b in kept)
                sb.AppendLine("  " + b.FirstLocal.ToString("HH:mm:ss") + (b.Seen > 1 ? "-" + b.LastLocal.ToString("HH:mm:ss") + " x" + b.Seen : "")
                              + " " + b.Hash + " " + b.VesselName + " (" + b.Reason + ")");
            sb.AppendLine("settings: verbose log " + OnOff(Plugin.VerboseLogging) + ", diagnostic log file " + OnOff(Plugin.DiagnosticLogEnabled)
                          + Room("log", ReportBuffers.Log) + Room("vessel", ReportBuffers.Vessel));

            var mgr = VirtualCrewManager.Instance;
            if (mgr != null)
            {
                sb.AppendLine();
                sb.AppendLine("vessel: " + (mgr.CurrentVesselKey ?? "none") + " (" + (mgr.Vessels.DisplayName(mgr.CurrentVesselKey) ?? "-") + ")");
                sb.AppendLine(blueprint != null ? blueprint.Summary : "vessel blueprint: none taken with this (see blueprints/ and crew-log.txt)");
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

        private static string Room(string name, ReportBuffer buffer) =>
            ", " + name + " buffer " + buffer.Size / 1024 + " KB of " + buffer.Capacity / (1024 * 1024) + " MB";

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
    }
}
