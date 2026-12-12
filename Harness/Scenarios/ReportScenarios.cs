using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // Problem reports (docs/ArchitectureReview.md, step 9).

    [Scenario("shifts.watch_change", "goldrock_dhow_crewed", Tags = "sleep,crew", Dirties = true)]
    public sealed class WatchChange : Scenario
    {
        public override string Description => "With first officers aboard, letting the clock run through 18:00 and 18:05 (the core's WatchClock) hands the helm and the lookout to the night watch and sends the tired day watch below.";
        public override float TimeoutSec => 240f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Require(mgr.HasFirstOfficer, "a first officer aboard (the watch schedule needs one)");
            var day = mgr.Crew.Where(c => c.Shift == CrewShift.Day).ToList();
            var night = mgr.Crew.Where(c => c.Shift == CrewShift.Night).ToList();
            s.Note("dayWatch", day.Count);
            s.Note("nightWatch", night.Count);
            s.Require(night.Any(c => c.Role == ShipRole.Pilot), "a night-watch pilot");

            s.Step("evening, then let the clock run");
            yield return s.Cmd("time", new { hour = 17.9f });
            var tiredDeckhands = day.Where(c => c.Role == ShipRole.Deckhand).ToList();
            foreach (var c in tiredDeckhands) c.DrainStamina(c.MaxStamina * 0.5f);
            yield return s.Cmd("time", new { rate = 40f });
            yield return s.WaitUntil(() => Sun.sun.localTime >= 18.2f || Sun.sun.localTime < 6f, 120f, "local time past 18:12", timeScale: 3f);
            yield return s.Cmd("time", new { rate = 1f });
            yield return s.Seconds(2f);

            s.Step("the night watch has the deck");
            s.Note("pilot", mgr.ActivePilotTask?.AssignedCrewman?.Name);
            s.Note("lookout", mgr.ActiveLookoutTask?.AssignedCrewman?.Name);
            s.Check(mgr.ActivePilotTask?.AssignedCrewman?.Shift == CrewShift.Night, "a night-watch pilot at the helm");
            if (night.Any(c => c.Role == ShipRole.Lookout))
                s.Check(mgr.ActiveLookoutTask?.AssignedCrewman?.Shift == CrewShift.Night, "a night-watch lookout on watch");
            var turnedIn = tiredDeckhands.Where(c => c.CurrentTask is SleepTask || c.ShiftSleepPending).Select(c => c.Name).ToList();
            s.Note("tiredDayDeckhandsTurnedIn", turnedIn);
            s.Check(tiredDeckhands.Count == 0 || turnedIn.Count == tiredDeckhands.Count, "every tired day-watch deckhand turned in");
        }
    }

    [Scenario("save.json_loads", "goldrock_dhow_json", Tags = "smoke,save")]
    public sealed class JsonSaveLoads : Scenario
    {
        public override string Description => "A game whose mod save is JSON (written by the step 8 mod) loads it: the crew, their roles and the vessel data in the file are what the mod has after loading.";

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            string file = Path.Combine(SandboxRedirect.SandboxPath, "slot" + SaveSlots.currentSlot, "com.zorkinian.virtualcrew.save");
            s.Require(File.Exists(file), "the fixture's mod save is installed");
            string text = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file));
            int start = text.IndexOf("{\"format\":\"SailwindVirtualCrew\"", System.StringComparison.Ordinal);
            s.Require(start >= 0, "the installed mod save is JSON");
            var saved = (VirtualCrewSaveData)TaskKit.Internal("ModSaveIO", "FromJson", text.Substring(start, text.LastIndexOf('}') - start + 1));
            s.Note("savedCrew", saved.shipCrew.Count);
            s.Equal(saved.shipCrew.Count, mgr.Crew.Count, "crew loaded");
            s.Check(saved.shipCrew.Select(c => c.id).SequenceEqual(mgr.Crew.Select(c => c.Id)), "the same crew, in order");
            s.Check(saved.shipCrew.All(d => mgr.Crew.First(c => c.Id == d.id).RoleId == (d.roleId ?? d.role.ToString())), "every role as saved");
            s.Check(saved.vessels.Keys.All(k => mgr.AllVesselsData.ContainsKey(k)), "every vessel's data loaded");
            yield return s.Seconds(1f);
        }
    }

    [Scenario("diagnostics.report", "at_sea_crewed", Tags = "quick,lifecycle,save")]
    public sealed class ReportScenario : Scenario
    {
        public override string Description => "After a traced command, the Report Issue writer (CrewReport.Write) produces a zip with a summary naming the crew, the trace as JSON lines including that command, the mod save as JSON, the game's save, the crew log buffer with Debug lines, the vessel record buffer led by its header, and Player.log, LogOutput.log and the config with the user's profile path scrubbed.";

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            yield return s.Cmd("crew", new { action = "wake", role = "Deckhand", shift = "AdHoc" });
            TaskKit.Internal("CrewCommands", "Lanterns", CommandSource.Harness, true);
            yield return s.Seconds(1f);

            s.Step("write a report");
            string path = (string)TaskKit.Internal("CrewReport", "Write", "harness scenario");
            s.Require(path != null && File.Exists(path), "report written (" + path + ")");
            s.Note("path", path);
            s.Note("bytes", new FileInfo(path).Length);

            s.Step("contents");
            using (var zip = ZipFile.OpenRead(path))
            {
                var names = zip.Entries.Select(e => e.FullName).ToList();
                s.Note("entries", names);
                string Read(string name)
                {
                    var entry = zip.GetEntry(name);
                    if (entry == null) return null;
                    using (var reader = new StreamReader(entry.Open()))
                        return reader.ReadToEnd();
                }

                string summary = Read("summary.txt");
                s.Check(summary != null && mgr.Crew.All(c => summary.Contains(c.Name)), "summary names every crewman");
                s.Check(summary != null && summary.Contains("task board"), "summary lists the task board");

                string trace = Read("trace.jsonl");
                var lines = (trace ?? "").Split('\n').Where(l => l.Length > 0).ToList();
                s.Note("traceLines", lines.Count);
                s.Check(lines.Count > 0 && lines.All(l => { try { Core.Json.JsonData.Parse(l); return true; } catch { return false; } }), "every trace line is JSON");
                s.Check(lines.Any(l => l.Contains("lanterns.light")), "the trace has the command just issued");

                string modsave = Read("modsave.json");
                var tree = modsave != null ? Core.Json.JsonData.Parse(modsave) as System.Collections.Generic.Dictionary<string, object> : null;
                s.Check(tree != null && tree.ContainsKey("shipCrew"), "the mod save is JSON with the crew");

                s.Check(names.Any(n => n.StartsWith("gamesave/")), "the game's save is included");

                string crewLog = Read("crew-log.txt");
                var logLines = (crewLog ?? "").Split('\n').Where(l => l.Length > 0).ToList();
                s.Note("crewLogLines", logLines.Count);
                s.Check(logLines.Any(l => l.Contains(" D [")), "the crew log keeps Debug lines (Verbose off)");
                s.Check(logLines.Any(l => l.Contains("Report Issue: harness scenario")), "the crew log has the report marker");

                string vessel = Read("vessel.jsonl");
                var records = (vessel ?? "").Split('\n').Where(l => l.Length > 0).ToList();
                s.Note("vesselRecords", records.Count);
                s.Check(records.Count > 0 && records[0].StartsWith("{\"k\":\"hdr\""), "the vessel record starts with its header");
                s.Check(records.Any(l => l.StartsWith("{\"k\":\"s\"")), "the vessel record has snapshots");
                s.Check(records.All(l => { try { Core.Json.JsonData.Parse(l); return true; } catch { return false; } }), "every vessel record is JSON");

                string blueprint = Read("vessel-blueprint.json");
                s.Check(blueprint != null && Core.Json.JsonData.Parse(blueprint) is System.Collections.Generic.Dictionary<string, object>,
                    "the vessel blueprint is included and is JSON");
                s.Check(names.Contains("vessel-preview.obj"), "the blueprint's OBJ preview is included");
                s.Check(summary != null && summary.Contains("vessel blueprint "), "the summary describes the blueprint");

                s.Check(names.Contains("logs/Player.log"), "Player.log is included");
                s.Check(names.Contains("logs/LogOutput.log"), "BepInEx's log is included");
                s.Check(names.Any(n => n.StartsWith("logs/") && n.EndsWith(".cfg")), "the mod's config is included");

                string profile = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
                string player = Read("logs/Player.log") ?? "";
                s.Check(player.IndexOf(profile, System.StringComparison.OrdinalIgnoreCase) < 0
                        && player.IndexOf(profile.Replace('\\', '/'), System.StringComparison.OrdinalIgnoreCase) < 0,
                    "Player.log has the user's profile folder scrubbed");
            }
            mgr.CancelBoardTasks<LanternTask>("scenario cleanup");
        }
    }

    [Scenario("diagnostics.blueprint", "at_sea_crewed", Tags = "quick,lifecycle")]
    public sealed class BlueprintScenario : Scenario
    {
        public override string Description => "The vessel blueprint of the fixture's boat has its walk colliders (with mesh triangles), a baked NavMesh, a live helm station with a stand spot, the object tree with plain fields of game components, the hull's rigidbody, the game as an origin, and the same hash when taken twice.";

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return s.Seconds(1f);

            s.Step("capture");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            object bp = TaskKit.Internal("VesselBlueprint", "Capture");
            sw.Stop();
            s.Require(bp != null, "a blueprint was taken");
            s.Note("ms", sw.ElapsedMilliseconds);
            string json = (string)H.Get(bp, "Json");
            s.Note("summary", H.Get(bp, "Summary"));
            s.Note("jsonKB", json.Length / 1024);
            s.Check(sw.ElapsedMilliseconds < 1000, "taken in under a second");
            s.Check(json.Length < 4 * 1024 * 1024, "under 4 MB");

            var root = Core.Json.JsonData.Parse(json) as Dictionary<string, object>;
            s.Require(root != null, "the blueprint is JSON");
            Dictionary<string, object> Obj(object o, string key) => (o as Dictionary<string, object>)?[key] as Dictionary<string, object>;
            List<object> List(object o, string key) => (o as Dictionary<string, object>)?[key] as List<object>;

            s.Step("walk colliders and NavMesh");
            var walk = Obj(root, "walk");
            var colliders = List(walk, "colliders") ?? new List<object>();
            s.Note("walkColliders", colliders.Count);
            s.Check(colliders.Count > 0, "walk colliders recorded");
            s.Check(colliders.Cast<Dictionary<string, object>>().All(c => c.ContainsKey("m") && c.ContainsKey("t")), "each has its transform and type");
            var meshes = List(walk, "meshes") ?? new List<object>();
            s.Note("meshes", meshes.Count);
            s.Note("readableMeshes", meshes.Cast<Dictionary<string, object>>().Count(m => m.ContainsKey("v")));
            var nav = Obj(root, "nav");
            s.Check(nav != null && Equals(nav["baked"], true), "the NavMesh was baked");
            s.Check(nav != null && nav.ContainsKey("v") && List(nav, "t").Count >= 3, "NavMesh triangles recorded");

            s.Step("stations");
            var stations = (List(root, "stations") ?? new List<object>()).Cast<Dictionary<string, object>>().ToList();
            s.Note("stations", stations.Count);
            s.Note("rejected", stations.Count(st => st.ContainsKey("reject")));
            s.Check(stations.Any(st => (string)st["type"] == "helm" && !st.ContainsKey("reject") && st.ContainsKey("stand")), "a live helm with a stand spot");
            s.Check(stations.Any(st => (string)st["type"] == "rope" && st.ContainsKey("rope")), "rope winches name their rope");

            s.Step("tree, physics and origin");
            var tree = Obj(root, "tree");
            var objects = (List(tree, "objects") ?? new List<object>()).Cast<Dictionary<string, object>>().ToList();
            s.Note("objects", objects.Count);
            s.Check(objects.Count > 10, "the object tree is recorded");
            var comps = objects.SelectMany(o => (o["c"] as List<object>).Cast<Dictionary<string, object>>()).ToList();
            s.Check(comps.Any(c => (string)c["t"] == "Sail" && c.ContainsKey("f")), "sails carry their fields");
            s.Check(comps.Any(c => (string)c["t"] == "Rudder"), "the rudder is in the tree");
            var rb = Obj(Obj(root, "physics"), "rigidbody");
            s.Check(rb != null && System.Convert.ToDouble(rb["mass"]) > 0, "the hull's rigidbody has its mass");
            var origin = (List(root, "origin") ?? new List<object>()).Cast<Dictionary<string, object>>().ToList();
            s.Note("origin", origin.Select(o => o["asm"] + (o.ContainsKey("plugin") ? " = " + o["plugin"] : "")).ToList());
            s.Check(origin.Any(o => o.ContainsKey("plugin") && (string)o["plugin"] == "(game)"), "the game is named as an origin");

            s.Step("hash");
            object again = TaskKit.Internal("VesselBlueprint", "Capture");
            s.Check(again != null && (string)H.Get(again, "Hash") == (string)H.Get(bp, "Hash"), "the same boat gives the same hash");
            s.Note("sectionMs", H.Get(bp, "TimingJson"));
        }
    }

    [Scenario("diagnostics.blueprint_ring", "at_sea_crewed", Tags = "quick,lifecycle")]
    public sealed class BlueprintRingScenario : Scenario
    {
        public override string Description => "The blueprint watcher keeps the boat's blueprint in the blueprint buffer once the crew runtime has baked it; seeing the same boat again refreshes that entry instead of adding one; a report carries the kept blueprints under blueprints/ and lists them in its summary.";
        public override float TimeoutSec => 90f;

        public override IEnumerator Run(ScenarioContext s)
        {
            const string Ring = "SailwindVirtualCrew.ReportBuffers.Blueprints";
            s.Step("the watcher keeps the boat");
            float until = UnityEngine.Time.realtimeSinceStartup + 30f;
            while ((int)H.Get(Ring + ".Count") == 0 && UnityEngine.Time.realtimeSinceStartup < until)
                yield return s.Seconds(1f);
            var first = ((IEnumerable)H.Call(H.Get(Ring), "Snapshot")).Cast<object>().ToList();
            s.Require(first.Count >= 1, "a blueprint was kept");
            s.Note("kept", first.Select(e => H.Get(e, "Summary") + " / " + H.Get(e, "Reason")).ToList());
            s.Note("compressedKB", (long)H.Get(Ring + ".Size") / 1024);

            s.Step("the same boat again");
            int count = first.Count;
            TaskKit.Internal("BlueprintWatcher", "Reset");
            until = UnityEngine.Time.realtimeSinceStartup + 25f;
            object newest = null;
            while (UnityEngine.Time.realtimeSinceStartup < until)
            {
                yield return s.Seconds(1f);
                newest = ((IEnumerable)H.Call(H.Get(Ring), "Snapshot")).Cast<object>().LastOrDefault();
                if (newest != null && (int)H.Get(newest, "Seen") > 1)
                    break;
            }
            s.Check(newest != null && (int)H.Get(newest, "Seen") > 1, "the kept entry was seen again");
            s.Check((int)H.Get(Ring + ".Count") == count, "no second copy");

            s.Step("a report carries them");
            string path = (string)TaskKit.Internal("CrewReport", "Write", "ring scenario");
            s.Require(path != null, "report written");
            using (var zip = new ZipArchive(File.OpenRead(path), ZipArchiveMode.Read))
            {
                var names = zip.Entries.Select(e => e.FullName).ToList();
                var blueprints = names.Where(n => n.StartsWith("blueprints/") && n.EndsWith(".json")).ToList();
                s.Note("blueprints", blueprints);
                s.Check(blueprints.Count >= 1, "blueprints/ holds the kept blueprints");
                string summary;
                using (var reader = new StreamReader(zip.GetEntry("summary.txt").Open()))
                    summary = reader.ReadToEnd();
                s.Check(summary.Contains("blueprints kept this session: "), "the summary lists them");
            }
        }
    }

    [Scenario("diagnostics.session_archive", "at_sea_crewed", Tags = "quick,lifecycle")]
    public sealed class SessionArchiveScenario : Scenario
    {
        public override string Description => "Flushing the session archive writes this session's zip (session.json, the log and vessel buffers, the kept blueprints gzipped, Player.log and LogOutput.log); an earlier session's zip is listed with its times and boats, and a report for it carries that session's files under session/ with the blueprints unzipped and a summary saying which session it is about.";
        public override float TimeoutSec => 90f;

        public override IEnumerator Run(ScenarioContext s)
        {
            // Have a blueprint in the ring first.
            float until = UnityEngine.Time.realtimeSinceStartup + 30f;
            while ((int)H.Get("SailwindVirtualCrew.ReportBuffers.Blueprints.Count") == 0 && UnityEngine.Time.realtimeSinceStartup < until)
                yield return s.Seconds(1f);

            s.Step("flush this session");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            TaskKit.Internal("SessionArchive", "Flush", false);
            s.Note("flushMs", sw.ElapsedMilliseconds);
            string current = (string)H.Get("SailwindVirtualCrew.SessionArchive.CurrentPath");
            s.Require(File.Exists(current), "this session's zip exists (" + current + ")");
            s.Note("currentKB", new FileInfo(current).Length / 1024);
            using (var zip = new ZipArchive(File.OpenRead(current), ZipArchiveMode.Read))
            {
                var names = zip.Entries.Select(e => e.FullName).ToList();
                s.Note("entries", names);
                foreach (string name in new[] { "session.json", "crew-log.txt", "vessel.jsonl", "logs/Player.log", "logs/LogOutput.log" })
                    s.Check(names.Contains(name), name + " archived");
                s.Check(names.Any(n => n.StartsWith("blueprints/") && n.EndsWith(".json.gz")), "blueprints archived, gzipped");
            }
            object info = TaskKit.Internal("SessionArchive", "Read", current);
            s.Check(info != null && !(bool)H.Get(info, "Ended"), "a flush that isn't the quit leaves the session open");

            s.Step("an earlier session");
            string earlier = Path.Combine(Path.GetDirectoryName(current), "session-29991231-235959.zip");
            File.Copy(current, earlier, true);
            try
            {
                var list = ((IEnumerable)TaskKit.Internal("SessionArchive", "Earlier", 3)).Cast<object>().ToList();
                s.Note("earlier", list.Select(i => H.Get(i, "Label") + " " + string.Join(",", ((IEnumerable)H.Get(i, "Vessels")).Cast<object>())).ToList());
                // By file name: the paths mix slash styles (persistentDataPath uses '/').
                s.Check(list.Any(i => Path.GetFileName((string)H.Get(i, "Path")) == Path.GetFileName(earlier)), "listed as an earlier session");
                s.Check(list.All(i => Path.GetFileName((string)H.Get(i, "Path")) != Path.GetFileName(current)), "this session is not listed");

                string path = (string)TaskKit.Internal("CrewReport", "Write", "earlier session scenario", earlier);
                s.Require(path != null, "report for the earlier session written");
                using (var zip = new ZipArchive(File.OpenRead(path), ZipArchiveMode.Read))
                {
                    var names = zip.Entries.Select(e => e.FullName).ToList();
                    s.Note("reportEntries", names);
                    s.Check(names.Contains("session/crew-log.txt") && names.Contains("session/vessel.jsonl") && names.Contains("session/logs/Player.log"),
                        "the session's buffers and logs are under session/");
                    s.Check(names.Any(n => n.StartsWith("session/blueprints/") && n.EndsWith(".json")), "its blueprints are unzipped");
                    s.Check(!names.Contains("crew-log.txt") && !names.Contains("logs/Player.log"), "this session's buffers and logs are left out");
                    s.Check(names.Contains("modsave.json"), "the current mod save is included");
                    string summary;
                    using (var reader = new StreamReader(zip.GetEntry("summary.txt").Open()))
                        summary = reader.ReadToEnd();
                    s.Check(summary.Contains("REPORTED FOR AN EARLIER SESSION"), "the summary says which session");
                    string bp;
                    using (var reader = new StreamReader(zip.Entries.First(e => e.FullName.StartsWith("session/blueprints/")).Open()))
                        bp = reader.ReadToEnd();
                    s.Check(bp.StartsWith("{\"v\":"), "an unzipped blueprint reads as JSON");
                }
            }
            finally
            {
                File.Delete(earlier);
            }
        }
    }
}
