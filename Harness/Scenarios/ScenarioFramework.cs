using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Declares a scenario. Keep it on one line in this exact shape: the Node runner reads
    /// name, fixture, Tags, Fresh, Dirties and Sample from the source to plan launches before the game is running.
    ///   [Scenario("crew.sleep_at_night", "night_crew_asleep", Tags = "smoke", Fresh = false)]
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class ScenarioAttribute : Attribute
    {
        public ScenarioAttribute(string name, string fixture) { Name = name; Fixture = fixture; }
        public string Name { get; }
        public string Fixture { get; }
        /// <summary>Comma-separated tags ("smoke").</summary>
        public string Tags { get; set; } = "";
        /// <summary>True when the scenario needs its own freshly loaded fixture, before and after it.</summary>
        public bool Fresh { get; set; }
        /// <summary>
        /// True when the scenario leaves the game unusable for others (hot reload, fired crew, another boat). It may
        /// reuse the fixture's launch, but runs after the other scenarios on that fixture and forces a relaunch after it.
        /// </summary>
        public bool Dirties { get; set; }
        /// <summary>True to run with the sample mod (Samples/CrewApiSample) loaded; its launch isn't shared with those without.</summary>
        public bool Sample { get; set; }
    }

    /// <summary>
    /// A validation scenario: LoadFixture (done by the runner) → set state → act → wait → assert → capture.
    /// Run() is a coroutine on the main thread; use the context for everything observable.
    /// </summary>
    public abstract class Scenario
    {
        public virtual string Description => "";
        /// <summary>Hard limit for the whole scenario in real seconds.</summary>
        public virtual float TimeoutSec => 240f;
        /// <summary>Fail when a log line at Error level mentions SailwindVirtualCrew (an exception in the mod).</summary>
        public virtual bool FailOnModErrors => true;
        public abstract IEnumerator Run(ScenarioContext s);
    }

    /// <summary>Thrown by Require/WaitUntil to stop a scenario as failed.</summary>
    public sealed class ScenarioFailed : Exception
    {
        public ScenarioFailed(string message) : base(message) { }
    }

    public sealed class ScenarioContext
    {
        internal static ScenarioContext Current;

        public string Name { get; }
        public string Dir { get; }
        internal readonly float StartRealtime = Time.realtimeSinceStartup;
        internal readonly List<object> Steps = new List<object>();
        internal readonly List<object> Checks = new List<object>();
        internal readonly List<object> Known = new List<object>();
        internal readonly Dictionary<string, object> Notes = new Dictionary<string, object>();
        internal readonly List<string> Artifacts = new List<string>();
        internal int FailedChecks;
        private string _step = "start";

        /// <summary>Result of the last Cmd() call.</summary>
        public object Last { get; private set; }

        internal ScenarioContext(string name, string dir) { Name = name; Dir = dir; }

        public VirtualCrewManager Mgr => VirtualCrewManager.Instance;
        public float Elapsed => Time.realtimeSinceStartup - StartRealtime;

        // ------------------------------------------------------------ recording

        public void Step(string text)
        {
            _step = text;
            Steps.Add(new Dictionary<string, object> { { "t", Math.Round(Elapsed, 2) }, { "step", text } });
            HarnessPlugin.Log.LogInfo("[scenario " + Name + "] " + text);
        }

        public void Note(string key, object value) => Notes[key] = Reflect.Describe(value, 1);

        /// <summary>Non-fatal assertion. The scenario fails at the end if any check failed.</summary>
        public bool Check(bool ok, string what)
        {
            Checks.Add(new Dictionary<string, object> { { "ok", ok }, { "check", what }, { "step", _step }, { "t", Math.Round(Elapsed, 2) } });
            if (!ok)
            {
                FailedChecks++;
                HarnessPlugin.Log.LogWarning("[scenario " + Name + "] CHECK FAILED: " + what);
            }
            return ok;
        }

        public bool Equal<T>(T expected, T actual, string what) =>
            Check(EqualityComparer<T>.Default.Equals(expected, actual), what + " (expected " + expected + ", got " + actual + ")");

        public bool Near(float expected, float actual, float tolerance, string what) =>
            Check(Mathf.Abs(expected - actual) <= tolerance, what + " (expected " + expected + " ±" + tolerance + ", got " + actual + ")");

        /// <summary>Fatal assertion: stops the scenario.</summary>
        public void Require(bool ok, string what)
        {
            Check(ok, what);
            if (!ok) throw new ScenarioFailed(what);
        }

        /// <summary>
        /// Record a known defect without failing the run (it shows under "known" in the result). When the
        /// condition starts passing, it is reported as fixed so the scenario can be tightened.
        /// </summary>
        public void KnownIssue(bool stillBroken, string issue)
        {
            Known.Add(new Dictionary<string, object> { { "issue", issue }, { "stillBroken", stillBroken }, { "step", _step } });
        }

        // ------------------------------------------------------------ waiting

        public IEnumerator Seconds(float realtimeSeconds)
        {
            float end = Time.realtimeSinceStartup + realtimeSeconds;
            while (Time.realtimeSinceStartup < end) yield return null;
        }

        public IEnumerator Frames(int n)
        {
            for (int i = 0; i < n; i++) yield return null;
        }

        /// <summary>
        /// Wait until <paramref name="condition"/> holds; fail the scenario after <paramref name="timeoutSec"/>
        /// real seconds. <paramref name="timeScale"/> &gt; 0 runs the game faster (or slower) during the wait.
        /// </summary>
        public IEnumerator WaitUntil(Func<bool> condition, float timeoutSec, string what, float timeScale = 0f)
        {
            float prevScale = Time.timeScale;
            if (timeScale > 0f) Time.timeScale = timeScale;
            float start = Time.realtimeSinceStartup;
            try
            {
                while (!condition())
                {
                    if (Time.realtimeSinceStartup - start > timeoutSec)
                        throw new ScenarioFailed("timed out after " + timeoutSec + "s waiting for: " + what);
                    yield return null;
                }
            }
            finally
            {
                if (timeScale > 0f) Time.timeScale = prevScale;
            }
            Steps.Add(new Dictionary<string, object> { { "t", Math.Round(Elapsed, 2) }, { "waited", what }, { "seconds", Math.Round(Time.realtimeSinceStartup - start, 2) } });
        }

        // ------------------------------------------------------------ harness commands

        /// <summary>Run a harness command (same names and args as the HTTP API). Failure stops the scenario.</summary>
        public IEnumerator Cmd(string cmd, object args = null)
        {
            if (!Commands.All.TryGetValue(cmd, out CommandHandler handler)) throw new ScenarioFailed("unknown harness command " + cmd);
            var reply = new Reply();
            yield return handler(new Args(ToArgs(args)), reply);
            if (reply.Error != null) throw new ScenarioFailed(cmd + ": " + reply.Error);
            Last = reply.Result;
            if (reply.Result is Dictionary<string, object> d && d.TryGetValue("path", out object p) && p is string path && path.EndsWith(".png"))
                Artifacts.Add(path);
        }

        // ------------------------------------------------------------ trace (architecture step 3)

        /// <summary>The trace's current position; pass it to <see cref="TraceSince"/> to see what happened after.</summary>
        public long TraceMark() => Commands.TraceLastSeq();

        /// <summary>Trace records after <paramref name="mark"/> (parsed: seq, type, text, cmd, data), optionally one event type.</summary>
        public List<Dictionary<string, object>> TraceSince(long mark, string type = null)
        {
            object trace = Commands.CurrentTrace(out string error);
            if (trace == null) throw new ScenarioFailed("trace: " + error);
            var result = Commands.ReadTrace(trace, mark, int.MaxValue, type);
            return ((List<object>)result["records"]).Cast<Dictionary<string, object>>().ToList();
        }

        public IEnumerator Screenshot(string name, object args = null)
        {
            Dictionary<string, object> a = ToArgs(args);
            a["name"] = name;
            yield return Cmd("screenshot", a);
        }

        public IEnumerator Orbit(string target, object args = null)
        {
            Dictionary<string, object> a = ToArgs(args);
            a["target"] = target;
            if (!a.ContainsKey("name")) a["name"] = "orbit-" + target;
            yield return Cmd("orbit", a);
        }

        /// <summary>Anonymous objects / dictionaries → harness args (vectors become [x,y,z]).</summary>
        internal static Dictionary<string, object> ToArgs(object args)
        {
            var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (args == null) return d;
            if (args is IDictionary dict)
            {
                foreach (DictionaryEntry kv in dict) d[Convert.ToString(kv.Key)] = ToJsonish(kv.Value);
                return d;
            }
            foreach (PropertyInfo p in args.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                d[p.Name] = ToJsonish(p.GetValue(args, null));
            return d;
        }

        private static object ToJsonish(object v)
        {
            switch (v)
            {
                case null: return null;
                case Vector3 v3: return new List<object> { (double)v3.x, (double)v3.y, (double)v3.z };
                case string s: return s;
                case IDictionary _: return ToArgs(v);
                case IEnumerable e: return e.Cast<object>().Select(ToJsonish).ToList();
                default:
                    if (v is float f) return (double)f;
                    if (v is int i) return (double)i;
                    return v;
            }
        }

        // ------------------------------------------------------------ crew helpers

        /// <summary>The crewman's body, if the mod has spawned one (only crew with a task have one).</summary>
        public GameObject Body(Crewman c)
        {
            string safe = new string((c?.Name ?? "").Where(char.IsLetterOrDigit).ToArray());
            return H.FindAll("VC_VisualCrew_" + safe).FirstOrDefault(g => g.name == "VC_VisualCrew_" + safe && g.transform.parent);
        }

        /// <summary>
        /// A free, rested crewman of <paramref name="role"/>: wakes the role's crew onto the ad-hoc shift (fixture
        /// saves often have them in bed), and hires a random one when none is free. Result via <paramref name="got"/>.
        /// </summary>
        public IEnumerator ReadyCrew(ShipRole role, Action<Crewman> got)
        {
            yield return Cmd("crew", new { action = "wake", role = role.ToString(), shift = "AdHoc" });
            yield return Seconds(2f); // one manager tick
            Crewman c = Mgr.Crew.FirstOrDefault(x => x.Role == role && Mgr.IsCrewAssignable(x));
            if (c == null)
            {
                yield return Cmd("crew", new { action = "add", role = role.ToString(), shift = "AdHoc" });
                c = Mgr.Crew.Last();
                Note("added" + role, c.Name);
            }
            c.SetStaminaToMax();
            Require(Mgr.IsCrewAssignable(c), "a free, rested " + role + " (" + c.Name + ")");
            got(c);
        }

        public static string BodyName(Crewman c) => "VC_VisualCrew_" + new string((c?.Name ?? "").Where(char.IsLetterOrDigit).ToArray());
    }

    /// <summary>The scenarios / scenario commands.</summary>
    internal static class ScenarioRunner
    {
        private static Dictionary<string, Type> _registry;

        private static Dictionary<string, Type> Registry
        {
            get
            {
                if (_registry != null) return _registry;
                _registry = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
                foreach (Type t in typeof(ScenarioRunner).Assembly.GetTypes())
                {
                    var attr = t.GetCustomAttribute<ScenarioAttribute>();
                    if (attr != null && typeof(Scenario).IsAssignableFrom(t) && !t.IsAbstract) _registry[attr.Name] = t;
                }
                return _registry;
            }
        }

        public static IEnumerator List(Args a, Reply r)
        {
            r.Result = Registry.Select(kv =>
            {
                var attr = kv.Value.GetCustomAttribute<ScenarioAttribute>();
                var inst = (Scenario)Activator.CreateInstance(kv.Value);
                return (object)new Dictionary<string, object>
                {
                    { "name", attr.Name }, { "fixture", attr.Fixture }, { "tags", attr.Tags }, { "fresh", attr.Fresh }, { "dirties", attr.Dirties },
                    { "description", inst.Description }, { "timeoutSec", inst.TimeoutSec },
                };
            }).ToList();
            yield break;
        }

        public static IEnumerator RunOne(Args a, Reply r)
        {
            string name = a.Str("name");
            if (name == null || !Registry.TryGetValue(name, out Type type)) { r.Error = "unknown scenario '" + name + "' (try 'scenarios')"; yield break; }
            if (ScenarioContext.Current != null) { r.Error = "scenario " + ScenarioContext.Current.Name + " is already running"; yield break; }
            var attr = type.GetCustomAttribute<ScenarioAttribute>();
            var scenario = (Scenario)Activator.CreateInstance(type);

            string dir = Path.Combine(HarnessPlugin.Options.OutputDir, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Sanitize(name));
            Directory.CreateDirectory(dir);
            var s = new ScenarioContext(name, dir);
            ScenarioContext.Current = s;
            Commands.ShotDirOverride = dir;
            long logStart = HarnessPlugin.Logs.NextSeq;
            float prevTimeScale = Time.timeScale;
            bool timelineStarted = Timeline.Begin();

            string status = "passed", failure = null;
            var stack = new Stack<IEnumerator>();
            try { stack.Push(scenario.Run(s)); }
            catch (Exception e) { status = "error"; failure = e.ToString(); }
            while (stack.Count > 0)
            {
                object current;
                try
                {
                    if (s.Elapsed > scenario.TimeoutSec) throw new ScenarioFailed("scenario timed out after " + scenario.TimeoutSec + "s");
                    if (!stack.Peek().MoveNext()) { stack.Pop(); continue; }
                    current = stack.Peek().Current;
                }
                catch (ScenarioFailed e) { status = "failed"; failure = e.Message; break; }
                catch (Exception e)
                {
                    Exception inner = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                    status = "error"; failure = inner.GetType().Name + ": " + inner.Message + "\n" + inner.StackTrace;
                    break;
                }
                if (current is IEnumerator nested) { stack.Push(nested); continue; }
                yield return current;
            }
            // Dispose abandoned iterators so their finally blocks (timescale restore etc.) run.
            while (stack.Count > 0) { try { (stack.Pop() as IDisposable)?.Dispose(); } catch { } }

            Time.timeScale = prevTimeScale;
            ScenarioContext.Current = null;
            Commands.ShotDirOverride = null;
            string timeline = null;
            if (timelineStarted)
            {
                yield return null; yield return null; // let the recorder stop and flush
                timeline = Timeline.End(dir);
            }

            // Logs for this scenario: everything at warning or worse, plus the mod's own lines.
            List<LogCapture.Entry> lines = HarnessPlugin.Logs.Read(logStart, null, LogLevel.All, 20000, out _, out _);
            var problems = lines.Where(l => (l.Level & (LogLevel.Error | LogLevel.Fatal | LogLevel.Warning)) != 0 && l.Source != "VirtualCrew Harness").ToList();
            var modErrors = problems.Where(l => (l.Level & (LogLevel.Error | LogLevel.Fatal)) != 0
                                                && (l.Text ?? "").IndexOf("SailwindVirtualCrew", StringComparison.Ordinal) >= 0).ToList();
            File.WriteAllLines(Path.Combine(dir, "log.txt"), lines.Select(l => "[" + l.Frame + " " + l.Level + " " + l.Source + "] " + l.Text).ToArray());

            if (status == "passed" && s.FailedChecks > 0) { status = "failed"; failure = s.FailedChecks + " check(s) failed"; }
            if (status == "passed" && scenario.FailOnModErrors && modErrors.Count > 0) { status = "failed"; failure = modErrors.Count + " error(s) from the mod in the log"; }

            var result = new Dictionary<string, object>
            {
                { "name", name }, { "fixture", attr.Fixture }, { "tags", attr.Tags }, { "description", scenario.Description },
                { "status", status }, { "failure", failure },
                { "durationSec", Math.Round(s.Elapsed, 2) },
                { "checks", s.Checks }, { "known", s.Known }, { "notes", s.Notes }, { "steps", s.Steps },
                { "artifacts", s.Artifacts }, { "dir", dir }, { "timeline", timeline },
                { "modErrors", modErrors.Take(20).Select(l => (object)l.Text).ToList() },
                { "warningsAndErrors", problems.Count },
            };
            File.WriteAllText(Path.Combine(dir, "result.json"), MiniJson.Write(result));
            r.Result = result;
        }

        private static string Sanitize(string s)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s;
        }
    }

    /// <summary>
    /// Turns on the mod's DiagnosticRecorder for the scenario (the timeline the CrewLogReplay viewer reads).
    /// The setting is a BepInEx config entry; the mod's config is switched to not save on set, so the user's
    /// config file is never touched. The recorder writes next to Player.log, i.e. into the run folder.
    /// </summary>
    internal static class Timeline
    {
        private static object _entry;
        private static bool _prev;

        public static bool Begin()
        {
            try
            {
                Type plugin = Reflect.FindType("SailwindVirtualCrew.Plugin");
                _entry = plugin?.GetField("DiagnosticLogEnabled", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null);
                if (_entry == null) return false;
                if (BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("com.zorkinian.virtualcrew", out var info) && info.Instance != null)
                    info.Instance.Config.SaveOnConfigSet = false;
                PropertyInfo value = _entry.GetType().GetProperty("Value");
                _prev = (bool)value.GetValue(_entry, null);
                if (_prev) return false; // already recording; leave it alone
                value.SetValue(_entry, true, null);
                return true;
            }
            catch (Exception e)
            {
                HarnessPlugin.Log.LogWarning("Could not start the diagnostic timeline: " + e.Message);
                return false;
            }
        }

        /// <summary>Stops recording and copies the log into <paramref name="dir"/>; returns its path.</summary>
        public static string End(string dir)
        {
            try
            {
                _entry.GetType().GetProperty("Value").SetValue(_entry, _prev, null);
                Type log = Reflect.FindType("SailwindVirtualCrew.DiagnosticLog");
                string path = log?.GetProperty("LogPath", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null, null) as string;
                if (path == null || !File.Exists(path)) return null;
                string dest = Path.Combine(dir, "timeline.log");
                // The writer thread may still hold the file; copy with shared read.
                using (var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var dst = File.Create(dest)) src.CopyTo(dst);
                return dest;
            }
            catch (Exception e)
            {
                HarnessPlugin.Log.LogWarning("Could not collect the diagnostic timeline: " + e.Message);
                return null;
            }
        }
    }
}
