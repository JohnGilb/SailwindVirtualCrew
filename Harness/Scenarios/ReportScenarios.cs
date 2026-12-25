using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // Problem reports: written by Black Box, with Virtual Crew's part under mods/ (CrewReport).

    /// <summary>Black Box, which the harness deploys with Virtual Crew, by reflection.</summary>
    internal static class BlackBoxKit
    {
        internal const string Ours = "mods/com.zorkinian.virtualcrew/";
        private const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static object Call(string type, string method, params object[] args) =>
            System.AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "BlackBox").GetType("BlackBox." + type, true).GetMethod(method, Any).Invoke(null, args);

        /// <summary>Writes a report on this session, as the window's button does, and gives its path.</summary>
        internal static IEnumerator Write(ScenarioContext s, string note, System.Action<string> done)
        {
            bool written = false;
            string path = null;
            s.Require((bool)Call("ReportWriter", "Begin", note, null, (System.Action<string>)(p => { path = p; written = true; })), "Black Box began a report");
            yield return s.WaitUntil(() => written, 60f, "the report is written");
            s.Require(path != null && File.Exists(path), "report written (" + path + ")");
            done(path);
        }

        /// <summary>One of Black Box's own recordings of the game ("ship", "sleep", "player", "events"); null without one.</summary>
        internal static object GameBuffer(string name)
        {
            var type = System.AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "BlackBox")?.GetType("BlackBox.GameRecorder");
            object part = type?.GetField(char.ToUpperInvariant(name[0]) + name.Substring(1), Any)?.GetValue(null);
            return part?.GetType().GetField("Buffer", Any).GetValue(part);
        }

        /// <summary>Writes what the record of this session would hold now to a file.</summary>
        internal static void WriteSession(string path)
        {
            object package = Call("ReportWriter", "GatherSession", "start: 2026-01-01T00:00:00\n");
            package.GetType().GetMethod("Write", Any).Invoke(package, new object[] { path });
        }
    }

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
        public override string Description => "After a traced command, a Black Box report has Virtual Crew's part: a summary naming the crew, the trace as JSON lines including that command, the mod save as JSON, the crew log buffer with Debug lines, the vessel record led by its header, the vessel blueprint and the settings; beside the game's save and logs, with the user's profile path scrubbed.";

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            yield return s.Cmd("crew", new { action = "wake", role = "Deckhand", shift = "AdHoc" });
            TaskKit.Internal("CrewCommands", "Lanterns", CommandSource.Harness, true);
            yield return s.Seconds(1f);

            s.Step("write a report");
            string path = null;
            yield return BlackBoxKit.Write(s, "harness scenario", p => path = p);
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

                string summary = Read(BlackBoxKit.Ours + "summary.txt");
                s.Check(summary != null && mgr.Crew.All(c => summary.Contains(c.Name)), "summary names every crewman");
                s.Check(summary != null && summary.Contains("task board"), "summary lists the task board");

                string report = Read("summary.txt") ?? "";
                s.Check(report.Contains("note: harness scenario") && report.Contains("(com.zorkinian.virtualcrew)"), "the report's own summary has the note and the plugins");
                // The blueprint takes a few hundred milliseconds, which the report mentions.
                s.Check(!report.Contains(" failed: "), "none of our files failed");
                s.Note("reportSummary", report.Substring(System.Math.Max(0, report.IndexOf("mods recording here"))).Split('\n').Take(12).ToArray());

                string trace = Read(BlackBoxKit.Ours + "trace.jsonl");
                var lines = (trace ?? "").Split('\n').Where(l => l.Length > 0).ToList();
                s.Note("traceLines", lines.Count);
                s.Check(lines.Count > 0 && lines.All(l => { try { Core.Json.JsonData.Parse(l); return true; } catch { return false; } }), "every trace line is JSON");
                s.Check(lines.Any(l => l.Contains("lanterns.light")), "the trace has the command just issued");

                string modsave = Read(BlackBoxKit.Ours + "modsave.json");
                var tree = modsave != null ? Core.Json.JsonData.Parse(modsave) as System.Collections.Generic.Dictionary<string, object> : null;
                s.Check(tree != null && tree.ContainsKey("shipCrew"), "the mod save is JSON with the crew");

                s.Check(names.Any(n => n.StartsWith("gamesave/")), "the game's save is included");

                string crewLog = Read(BlackBoxKit.Ours + "crew-log.txt");
                var logLines = (crewLog ?? "").Split('\n').Where(l => l.Length > 0).ToList();
                s.Note("crewLogLines", logLines.Count);
                s.Check(logLines.Any(l => l.Contains(" D [")), "the crew log keeps Debug lines (Verbose off)");
                s.Check(logLines.Any(l => l.Contains("Report Issue: harness scenario")), "the crew log has the report marker");

                string vessel = Read(BlackBoxKit.Ours + "vessel.jsonl");
                var records = (vessel ?? "").Split('\n').Where(l => l.Length > 0).ToList();
                s.Note("vesselRecords", records.Count);
                s.Check(records.Count > 0 && records[0].StartsWith("{\"k\":\"hdr\""), "the vessel record starts with its header");
                s.Check(records.Any(l => l.StartsWith("{\"k\":\"s\"")), "the vessel record has snapshots");
                s.Check(records.All(l => { try { Core.Json.JsonData.Parse(l); return true; } catch { return false; } }), "every vessel record is JSON");

                string blueprint = Read(BlackBoxKit.Ours + "vessel-blueprint.json");
                s.Check(blueprint != null && Core.Json.JsonData.Parse(blueprint) is System.Collections.Generic.Dictionary<string, object>,
                    "the vessel blueprint is included and is JSON");
                s.Check(names.Contains(BlackBoxKit.Ours + "vessel-preview.obj"), "the blueprint's OBJ preview is included");
                s.Check(summary != null && summary.Contains("vessel blueprint "), "the summary describes the blueprint");

                s.Check(names.Contains("logs/Player.log"), "Player.log is included");
                s.Check(names.Contains("logs/LogOutput.log"), "BepInEx's log is included");
                s.Check(names.Contains("config/com.zorkinian.virtualcrew.cfg"), "the mod's config is included");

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
        public override string Description => "The crew's blueprint of the fixture's boat has its walk colliders, a baked NavMesh, a live helm station with a stand spot, and the same hash when taken twice. Black Box's has the boat herself: objects, components with their plain fields, colliders with mesh triangles, joints and origins, with paths that match the crew's.";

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
            var colliders = (List(walk, "colliders") ?? new List<object>()).Cast<Dictionary<string, object>>().ToList();
            s.Note("walkColliders", colliders.Count);
            s.Check(colliders.Count > 0, "walk colliders recorded");
            var nav = Obj(root, "nav");
            s.Check(nav != null && Equals(nav["baked"], true), "the NavMesh was baked");
            s.Check(nav != null && nav.ContainsKey("v") && List(nav, "t").Count >= 3, "NavMesh triangles recorded");
            s.Check(((string)H.Get(bp, "Obj")).Contains("o walk "), "the preview shows the decks");

            s.Step("stations");
            var stations = (List(root, "stations") ?? new List<object>()).Cast<Dictionary<string, object>>().ToList();
            s.Note("stations", stations.Count);
            s.Note("rejected", stations.Count(st => st.ContainsKey("reject")));
            s.Check(stations.Any(st => (string)st["type"] == "helm" && !st.ContainsKey("reject") && st.ContainsKey("stand")), "a live helm with a stand spot");
            s.Check(stations.Any(st => (string)st["type"] == "rope" && st.ContainsKey("rope")), "rope winches name their rope");

            s.Step("Black Box has the boat herself");
            string path = null;
            yield return BlackBoxKit.Write(s, "blueprint scenario", p => path = p);
            string text = null;
            using (var zip = ZipFile.OpenRead(path))
            {
                var entries = zip.Entries.Where(e => e.FullName.StartsWith("game/blueprints/")).ToList();
                s.Note("entries", entries.Select(e => e.FullName + " " + e.Length / 1024 + " KB").ToList());
                s.Require(entries.Count > 0, "game/blueprints/ has the boat");
                using (var reader = new StreamReader(entries.Last().Open()))
                    text = reader.ReadToEnd();
                s.Check(!zip.Entries.Any(e => e.FullName.EndsWith(".error.txt")), "nothing failed");
            }
            var boat = Core.Json.JsonData.Parse(text) as Dictionary<string, object>;
            s.Require(boat != null, "it is JSON");
            s.Note("ms", boat["ms"]);
            var hull = List(Obj(boat, "hull"), "list").Cast<Dictionary<string, object>>().ToList();
            var decks = List(Obj(boat, "walk"), "list").Cast<Dictionary<string, object>>().ToList();
            var meshes = List(boat, "meshes").Cast<Dictionary<string, object>>().ToList();
            s.Note("objects", hull.Count + " hull, " + decks.Count + " walk, " + meshes.Count + " meshes, " + meshes.Count(m => m.ContainsKey("v")) + " read");
            s.Check(meshes.Any(m => m.ContainsKey("v") && ((List<object>)m["v"]).Count == 3 * System.Convert.ToInt32(m["vc"])), "meshes have their vertices");
            List<Dictionary<string, object>> Comps(IEnumerable<Dictionary<string, object>> objects) =>
                objects.SelectMany(o => ((List<object>)o["c"]).Cast<Dictionary<string, object>>()).ToList();
            var comps = Comps(hull);
            s.Check(comps.Any(c => (string)c["t"] == "Sail" && c.ContainsKey("f")), "sails carry their fields");
            s.Check(comps.Any(c => (string)c["t"] == "Rudder"), "the rudder is there");
            s.Check(comps.Any(c => (string)c["t"] == "HingeJoint" && c.ContainsKey("max")), "joints have their limits");
            s.Check(Comps(hull.Take(1)).Any(c => (string)c["t"] == "Rigidbody" && System.Convert.ToDouble(c["mass"]) > 0), "the hull has her mass");
            s.Check(Comps(decks).Any(c => (string)c["t"] == "MeshCollider" && c.ContainsKey("mesh")), "decks point to their meshes");
            s.Check(!comps.Any(c => c.ContainsKey("failed")), "every component could be read");
            s.Check(List(boat, "origin").Cast<Dictionary<string, object>>().Any(o => (string)o["asm"] == "Assembly-CSharp"), "the game is named as an origin");
            var known = new HashSet<string>(decks.Select(o => (string)o["p"]));
            s.Check(colliders.All(c => known.Contains((string)c["p"])), "the crew's walk colliders are found there by path");

            s.Step("hash");
            object again = TaskKit.Internal("VesselBlueprint", "Capture");
            s.Check(again != null && (string)H.Get(again, "Hash") == (string)H.Get(bp, "Hash"), "the same boat gives the same hash");
            s.Note("sectionMs", H.Get(bp, "TimingJson"));
        }
    }

    [Scenario("diagnostics.blueprint_ring", "at_sea_crewed", Tags = "quick,lifecycle")]
    public sealed class BlueprintRingScenario : Scenario
    {
        public override string Description => "The blueprint watcher keeps the boat's blueprint in the blueprint buffer once the crew runtime has baked it; seeing the same boat again refreshes that entry instead of adding one; a report carries the kept blueprints under blueprints/, gzipped, and lists them in the crew's summary.";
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
            string path = null;
            yield return BlackBoxKit.Write(s, "ring scenario", p => path = p);
            using (var zip = new ZipArchive(File.OpenRead(path), ZipArchiveMode.Read))
            {
                var names = zip.Entries.Select(e => e.FullName).ToList();
                var blueprints = names.Where(n => n.StartsWith(BlackBoxKit.Ours + "blueprints/") && n.EndsWith(".json.gz")).ToList();
                s.Note("blueprints", blueprints);
                s.Check(blueprints.Count >= 1, "blueprints/ holds the kept blueprints");
                string summary;
                using (var reader = new StreamReader(zip.GetEntry(BlackBoxKit.Ours + "summary.txt").Open()))
                    summary = reader.ReadToEnd();
                s.Check(summary.Contains("blueprints kept this session: "), "the summary lists them");
            }
        }
    }

    [Scenario("diagnostics.session_record", "at_sea_crewed", Tags = "quick,lifecycle")]
    public sealed class SessionRecordScenario : Scenario
    {
        public override string Description => "What Black Box keeps of a session for later has Virtual Crew's recordings, blueprints, summary, mod save and settings, and gathering it doesn't hold up a save for long. After the game saves, a report has the save the session was loaded from and the one just made.";
        public override float TimeoutSec => 90f;

        public override IEnumerator Run(ScenarioContext s)
        {
            // Have a blueprint in the ring first.
            float until = UnityEngine.Time.realtimeSinceStartup + 30f;
            while ((int)H.Get("SailwindVirtualCrew.ReportBuffers.Blueprints.Count") == 0 && UnityEngine.Time.realtimeSinceStartup < until)
                yield return s.Seconds(1f);

            s.Step("record this session");
            string path = Path.Combine(SandboxRedirect.SandboxPath, "session-scenario.zip");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            BlackBoxKit.WriteSession(path);
            s.Note("gatherAndWriteMs", sw.ElapsedMilliseconds);
            try
            {
                using (var zip = new ZipArchive(File.OpenRead(path), ZipArchiveMode.Read))
                {
                    var names = zip.Entries.Select(e => e.FullName).ToList();
                    s.Note("entries", names);
                    foreach (string name in new[] { "crew-log.txt", "vessel.jsonl", "summary.txt", "modsave.json" })
                        s.Check(names.Contains(BlackBoxKit.Ours + name), name + " recorded");
                    foreach (string name in new[] { "ship.jsonl", "player.jsonl", "events.jsonl", "state.txt" })
                        s.Check(names.Contains("game/" + name), "game/" + name + " recorded");
                    s.Check(names.Any(n => n.StartsWith(BlackBoxKit.Ours + "blueprints/")), "blueprints recorded");
                    s.Check(names.Any(n => n.StartsWith("game/blueprints/")), "the boat recorded");
                    s.Check(names.Contains("config/com.zorkinian.virtualcrew.cfg"), "settings recorded");
                    s.Check(!names.Contains(BlackBoxKit.Ours + "vessel-blueprint.json"), "no blueprint is taken for it");
                    using (var reader = new StreamReader(zip.GetEntry("summary.txt").Open()))
                    {
                        string summary = reader.ReadToEnd();
                        int trouble = summary.IndexOf("trouble making this report");
                        s.Note("trouble", trouble < 0 ? "none" : summary.Substring(trouble));
                        s.Check(trouble < 0, "none of our files failed or was slow");
                    }
                }
            }
            finally
            {
                File.Delete(path);
            }

            s.Step("a report after the game has saved");
            yield return s.Cmd("save");
            yield return s.Seconds(1f);
            string report = null;
            yield return BlackBoxKit.Write(s, "saves scenario", p => report = p);
            using (var zip = new ZipArchive(File.OpenRead(report), ZipArchiveMode.Read))
            {
                string slot = "slot" + SaveSlots.currentSlot + ".save";
                s.Check(zip.GetEntry("gamesave/start/" + slot)?.Length > 0, "the save the session was loaded from");
                s.Check(zip.GetEntry("gamesave/" + slot)?.Length == new FileInfo(SaveSlots.GetCurrentSavePath()).Length, "the save just made, whole");
                using (var reader = new StreamReader(zip.GetEntry("summary.txt").Open()))
                {
                    string summary = reader.ReadToEnd();
                    s.Note("saves", summary.Substring(System.Math.Max(0, summary.IndexOf("saves:"))).Split('\n').Take(9).ToArray());
                    s.Check(summary.Contains("gamesave/" + slot + ": the last save made in the session"), "the summary says which is which");
                }
            }
        }
    }

    [Scenario("diagnostics.game_record", "at_sea_crewed", Tags = "quick,lifecycle,sleep", Dirties = true)]
    public sealed class GameRecordScenario : Scenario
    {
        public override string Description => "What Black Box records of the game by itself: the ship, the player, events and a sleep aboard, each as JSON lines with sensible figures, and state.txt with every section made. None of its recorders fails.";
        public override float TimeoutSec => 120f;

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return s.Seconds(4f);
            s.Step("a short sleep");
            try
            {
                Sleep.instance.FallAsleep();
                yield return s.WaitUntil(() => GameState.eyesFullyClosed, 15f, "asleep");
                yield return s.Seconds(3f);
            }
            finally
            {
                if (GameState.sleeping) Sleep.instance.WakeUp();
            }
            yield return s.Seconds(8f);

            s.Step("write a report");
            string path = null;
            yield return BlackBoxKit.Write(s, "game record scenario", p => path = p);
            using (var zip = ZipFile.OpenRead(path))
            {
                string Read(string name)
                {
                    var entry = zip.GetEntry(name);
                    if (entry == null) return "";
                    using (var reader = new StreamReader(entry.Open()))
                        return reader.ReadToEnd();
                }
                List<Dictionary<string, object>> Records(string name)
                {
                    var records = Read("game/" + name).Split('\n').Where(l => l.Length > 0).Select(l => (Dictionary<string, object>)Core.Json.JsonData.Parse(l)).ToList();
                    s.Note(name, records.GroupBy(r => (string)r["k"]).Select(g => g.Key + " " + g.Count()).ToArray());
                    return records;
                }
                float Figure(Dictionary<string, object> r, string name) => System.Convert.ToSingle(r[name]);

                s.Step("the ship");
                var ship = Records("ship.jsonl");
                s.Require(ship.Count > 5 && (string)ship[0]["k"] == "hdr", "led by its header");
                s.Check(((IList)ship[0]["sails"]).Count == s.Mgr.AllSails.Count, "every sail is listed");
                s.Check(((IList)ship[0]["sails"]).Cast<Dictionary<string, object>>().Select(x => (string)x["id"]).OrderBy(x => x)
                    .SequenceEqual(s.Mgr.AllSails.Select(x => x.getDefaultIdentifier()).OrderBy(x => x)), "by the names Virtual Crew uses");
                s.Note("firstSail", string.Join(", ", ((Dictionary<string, object>)((IList)ship[0]["sails"])[0]).Select(p => p.Key + "=" + p.Value).ToArray()));
                foreach (Dictionary<string, object> sail in (IList)ship[0]["sails"])
                {
                    var real = s.Mgr.AllSails.First(x => x.getDefaultIdentifier() == (string)sail["id"]);
                    s.Check((string)sail["cat"] == real.getRealSail().category.ToString() && (string)sail["rig"]
                        == (real is SimpleSail ? "single" : ((DualSheetSail)real).getSubtype() == DualSheetSail.DualSheetSailSubtype.Square ? "square" : "jib")
                        && sail["at"] is IList at && at.Count == 3, sail["id"] + " is described as the crew know her");
                }
                var samples = ship.Where(r => (string)r["k"] == "m").ToList();
                s.Note("sample", Read("game/ship.jsonl").Split('\n').Last(l => l.StartsWith("{\"k\":\"m\"")));
                s.Check(samples.Any(r => r["sea"] != null) && samples.Any(r => ((IList)r["rail"]).Cast<object>().Any(d => d != null)), "the waves are read");
                s.Check(samples.All(r => Figure(r, "fps") > 0f), "with the frame rate");
                s.Check(samples.Any(r => (string)r["who"] == "asleep") && samples.Any(r => (string)r["who"] == "aboard"), "and whether the player sleeps");
                var body = GameState.lastBoat.GetComponent<UnityEngine.Rigidbody>();
                s.Near(body.velocity.magnitude, UnityEngine.Mathf.Abs(Figure(samples.Last(), "fwd")), 1.5f, "her speed is right");

                s.Step("the sleep");
                var sleep = Records("sleep.jsonl");
                s.Require(sleep.Count > 0 && (string)sleep[0]["k"] == "hdr", "led by its header");
                foreach (string kind in new[] { "ev", "fr", "st" })
                    s.Check(sleep.Any(r => (string)r["k"] == kind), "has \"" + kind + "\" records");
                s.Note("sleepEvents", sleep.Where(r => (string)r["k"] == "ev").Select(r => (string)r["e"]).ToArray());
                s.Check(sleep.Any(r => (string)r["k"] == "ev" && (string)r["e"] == "end"), "to a moment after waking");

                s.Step("the player and events");
                var player = Records("player.jsonl");
                s.Check(player.Count > 3 && player.Last()["on"] != null, "the player is recorded, aboard");
                var events = Records("events.jsonl");
                s.Note("events", events.Select(r => r["e"] + ": " + r["v"]).ToArray());
                s.Check(events.Any(r => (string)r["e"] == "loaded") && events.Any(r => (string)r["e"] == "asleep"), "loading and sleeping are events");
                s.Check(!events.Any(r => (string)r["e"] == "can't read"), "every state could be read");

                s.Step("the state");
                string state = Read("game/state.txt");
                s.Note("state", state.Split('\n').Take(150).ToArray());
                foreach (string section in new[] { "machine:", "game settings:", "game state:", "player:", "own boats:", "ship:", "items aboard" })
                    s.Check(state.Contains(section), section + " is there");
                s.Check(!state.Contains("  failed: "), "no section failed");
                string status = Read("summary.txt").Split('\n').First(l => l.StartsWith("recording the game:"));
                s.Note("status", status);
                s.Check(!status.Contains("error"), "no recorder failed");
            }
        }
    }
}
