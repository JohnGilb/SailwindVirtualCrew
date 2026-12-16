using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using BepInEx;
using HarmonyLib;
using SailwindVirtualCrew.Harness;
using UnityEngine;
using UnityEngine.Experimental.LowLevel;

namespace Perf
{
    /// <summary>
    /// Profiling plugin for the mod-free copy of the game made by tools/perf/perf.mjs. Serves /rpc on
    /// -perfPort: load, eval (C# through csc), measure, shot, quit. Quits at once if the game would use the
    /// real save folder: the copy has its own product name, so it has its own saves and PlayerPrefs.
    /// </summary>
    [BepInPlugin("com.zorkinian.perfprobe", "PerfProbe", "0.1.0")]
    public class PerfProbe : BaseUnityPlugin
    {
        internal static PerfProbe Instance;
        internal static string Out, Csc;
        private ControlServer _server;
        private string _window = "bottom";
        private long _restoreFocus;
        private float _guardUntil;

        private static string Arg(string name, string fallback = null)
        {
            string[] a = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(a, name);
            return i >= 0 && i + 1 < a.Length ? a[i + 1] : fallback;
        }

        private void Awake()
        {
            Instance = this;
            string pdp = Application.persistentDataPath.Replace('\\', '/');
            if (Application.productName == "Sailwind" || pdp.EndsWith("/Sailwind"))
            {
                Logger.LogFatal("PerfProbe refuses to run against the real saves (" + pdp + ").");
                Application.Quit();
                enabled = false;
                return;
            }
            Out = Arg("-perfOut", Path.GetTempPath());
            Csc = Arg("-perfCsc");
            _window = Arg("-perfWindow", "bottom");
            long.TryParse(Arg("-perfRestoreFocus", "0"), out _restoreFocus);
            Application.runInBackground = true;
            AudioListener.volume = 0f;
            WorldControl.Apply(new Harmony("com.zorkinian.perfprobe"));
            Loop.Install();
            _guardUntil = Time.realtimeSinceStartup + 60f;
            _server = new ControlServer(int.Parse(Arg("-perfPort", "47822")), Logger);
            _server.Start();
        }

        private void Update()
        {
            AudioListener.volume = 0f;
            if (Time.realtimeSinceStartup < _guardUntil)
            {
                WindowGuard.GiveBackFocus(_restoreFocus);
                if (WindowGuard.FindGameWindow() != IntPtr.Zero && (WindowGuard.Mode != _window || WindowGuard.IsForeground() || WindowGuard.IsMinimized())) WindowGuard.Apply(_window);
            }
            ControlServer.PendingRequest req;
            while ((req = _server.Dequeue()) != null) StartCoroutine(Handle(req));
        }

        private IEnumerator Handle(ControlServer.PendingRequest req)
        {
            P.Result = null;
            string error = null;
            var args = new Args(req.Args);
            var stack = new Stack<IEnumerator>();
            try { stack.Push(Dispatch(req.Cmd, args)); } catch (Exception e) { error = e.ToString(); }
            while (stack.Count > 0 && !req.Abandoned)
            {
                object cur;
                try
                {
                    if (!stack.Peek().MoveNext()) { stack.Pop(); continue; }
                    cur = stack.Peek().Current;
                }
                catch (Exception e) { error = (e is TargetInvocationException && e.InnerException != null ? e.InnerException : e).ToString(); break; }
                if (cur is IEnumerator n) { stack.Push(n); continue; }
                yield return cur;
            }
            string json;
            try { json = MiniJson.Write(error != null ? new Dictionary<string, object> { { "ok", false }, { "error", error } } : new Dictionary<string, object> { { "ok", true }, { "result", P.Result } }); }
            catch (Exception e) { json = MiniJson.Write(new Dictionary<string, object> { { "ok", false }, { "error", "serialize: " + e.Message } }); }
            req.Complete(json);
        }

        private static IEnumerator Dispatch(string cmd, Args a)
        {
            switch (cmd)
            {
                case "load": return P.Load(a.Int("slot", 1));
                case "newgame": return P.NewGame(a.Int("region", 0));
                case "measure": return P.Measure(a.Float("seconds", 10f));
                case "shot": return P.Shot(a.Str("name", "shot"), a.Bool("ui"));
                case "eval": return Snippet.Run(a.Str("code"));
                case "quit": Application.Quit(); return P.Nothing();
            }
            throw new ArgumentException("unknown command " + cmd);
        }
    }

    /// <summary>Timestamps between every second-level system of Unity's player loop; works in a release player.</summary>
    public static class Loop
    {
        public static readonly List<string> Names = new List<string>();
        public static long[] Ticks = new long[0];
        public static int[] Hits = new int[0];
        public static PlayerLoopSystem Root;
        private static int _cur = -1;
        private static long _last;
        private static int _frames;

        public static void Install()
        {
            PlayerLoopSystem root = PlayerLoop.GetDefaultPlayerLoop();
            for (int i = 0; i < root.subSystemList.Length; i++)
            {
                PlayerLoopSystem phase = root.subSystemList[i];
                var subs = new List<PlayerLoopSystem>();
                foreach (PlayerLoopSystem s in phase.subSystemList ?? new PlayerLoopSystem[0])
                {
                    subs.Add(Marker(phase.type.Name + "." + s.type.Name));
                    subs.Add(s);
                }
                subs.Add(Marker("(between phases)"));
                phase.subSystemList = subs.ToArray();
                root.subSystemList[i] = phase;
            }
            Ticks = new long[Names.Count];
            Hits = new int[Names.Count];
            Root = root;
            PlayerLoop.SetPlayerLoop(root);
        }

        private static PlayerLoopSystem Marker(string name)
        {
            int id = Names.IndexOf(name);
            if (id < 0) { id = Names.Count; Names.Add(name); }
            return new PlayerLoopSystem { type = typeof(Loop), updateDelegate = () => Mark(id) };
        }

        private static void Mark(int id)
        {
            long now = Stopwatch.GetTimestamp();
            if (_cur >= 0) { Ticks[_cur] += now - _last; Hits[_cur]++; }
            _cur = id;
            _last = now;
        }

        public static void Reset() { Array.Clear(Ticks, 0, Ticks.Length); Array.Clear(Hits, 0, Hits.Length); _frames = Time.frameCount; }
        public static Dictionary<string, object> Read(double minMs = 0.03)
        {
            int frames = Math.Max(1, Time.frameCount - _frames);
            return Names.Select((n, i) => new { n, ms = Ticks[i] * 1000.0 / Stopwatch.Frequency / frames })
                .Where(x => x.ms >= minMs).OrderByDescending(x => x.ms).ToDictionary(x => x.n, x => (object)Math.Round(x.ms, 3));
        }
    }

    /// <summary>Helpers for snippets.</summary>
    public static class P
    {
        public static object Result;
        public static readonly Dictionary<string, object> Vars = new Dictionary<string, object>();
        public static IEnumerator Nothing() { yield break; }
        public static void Log(object o) => UnityEngine.Debug.Log("[perf] " + o);
        public static object Get(object o, string field) => Traverse.Create(o).Field(field).GetValue();
        public static void Set(object o, string field, object v) => Traverse.Create(o).Field(field).SetValue(v);
        public static object Call(object o, string method, params object[] args) => Traverse.Create(o).Method(method, args).GetValue();
        public static IEnumerator Seconds(float s) { float end = Time.realtimeSinceStartup + s; while (Time.realtimeSinceStartup < end) yield return null; }
        public static IEnumerator Until(Func<bool> c, float timeout = 60f)
        {
            float end = Time.realtimeSinceStartup + timeout;
            while (!c()) { if (Time.realtimeSinceStartup > end) throw new TimeoutException("Until timed out"); yield return null; }
        }

        public static void FreezeWorld(float fromDeg, float speed, float hour)
        {
            WorldControl.FrozenWind = Quaternion.Euler(0f, fromDeg, 0f) * Vector3.back * speed;
            WorldControl.WeatherFrozen = true;
            Weather w = Weather.instance;
            if (w && w.currentRegion) { w.ChangeWeather(w.currentRegion.clearWeather); Set(w, "lerp", w.currentTargetLerp); }
            Sun sun = Sun.sun;
            float lon = FloatingOriginManager.instance.GetGlobeCoords(Refs.observerMirror.transform).x;
            sun.globalTime = Mathf.Repeat(hour - lon / 15f, 24f);
            sun.initialTimescale = 0f;
        }

        /// <summary>Moves the player (off any boat), lets the world re-centre and islands stream in, then looks at a point.</summary>
        public static IEnumerator Go(Func<Vector3> where, Func<Vector3> lookAt)
        {
            var embarker = UnityEngine.Object.FindObjectOfType<PlayerEmbarkerNew>();
            if (GameState.currentBoat != null && embarker) Call(embarker, "PlayerDisembark");
            GameState.recovering = true; // the origin shift is instant while recovering
            for (int i = 0; i < 12; i++)
            {
                Vector3 d = where();
                Refs.charController.enabled = false;
                Refs.charController.transform.position = d;
                Refs.observerMirror.transform.position = d;
                if (embarker) embarker.transform.position = d;
                Physics.SyncTransforms();
                yield return Seconds(0.25f);
            }
            yield return Seconds(2f);
            yield return Until(() => GameState.loadingScenes == 0, 60f);
            Vector3 at = where();
            Refs.charController.transform.position = at;
            Refs.observerMirror.transform.position = at;
            Physics.SyncTransforms();
            Refs.charController.enabled = true;
            GameState.recovering = false;
            yield return Seconds(3f);
            Look(lookAt());
            yield return Seconds(2f);
        }

        public static void Look(Vector3 point)
        {
            Vector3 dir = (point - Camera.main.transform.position).normalized;
            Transform frame = Refs.observerMirror.transform.parent;
            Vector3 local = frame ? frame.InverseTransformDirection(dir) : dir;
            foreach (MouseLook look in UnityEngine.Object.FindObjectsOfType<MouseLook>().Where(l => l.isActiveAndEnabled))
            {
                Vector3 e = look.transform.localEulerAngles;
                if (look.axes == MouseLook.RotationAxes.MouseX) look.transform.localEulerAngles = new Vector3(e.x, Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg, e.z);
                else if (look.axes == MouseLook.RotationAxes.MouseY)
                {
                    float pitch = Mathf.Asin(Mathf.Clamp(local.y, -1f, 1f)) * Mathf.Rad2Deg;
                    Set(look, "rotationY", pitch);
                    look.transform.localEulerAngles = new Vector3(-pitch, e.y, 0f);
                }
            }
        }

        private static IEnumerator Menu(Action<StartMenu> done)
        {
            StartMenu menu = null;
            yield return Until(() => (menu = UnityEngine.Object.FindObjectOfType<StartMenu>()) && (int)Get(menu, "animsPlaying") == 0, 90f);
            done(menu);
        }

        private static IEnumerator WaitPlaying(StartMenu menu)
        {
            yield return Until(() =>
            {
                if ((bool)Get(menu, "waitingForFInput")) Set(menu, "fPressed", true);
                return GameState.playing && !GameState.justStarted && !GameState.currentlyLoading;
            }, 180f);
            yield return Until(() => !GameState.loadingBoatLocalItems && GameState.loadingScenes == 0, 120f);
            yield return Seconds(5f);
            Result = "playing; boat=" + (GameState.currentBoat ? GameState.currentBoat.name : "none");
        }

        /// <summary>Drops items and sails that only mods define, so a modded save loads in the plain game.</summary>
        public static void Sanitize(int slot)
        {
            string path = SaveSlots.GetSlotSavePath(slot);
            var bf = new System.Runtime.Serialization.Formatters.Binary.BinaryFormatter();
            SaveContainer c;
            using (var f = File.OpenRead(path)) c = (SaveContainer)bf.Deserialize(f);
            var dir = UnityEngine.Object.FindObjectOfType<PrefabsDirectory>();
            int before = c.savedPrefabs.Count;
            c.savedPrefabs = c.savedPrefabs.Where(p => p.prefabIndex >= 0 && p.prefabIndex < dir.directory.Length && dir.directory[p.prefabIndex] != null).ToList();
            int sails = 0;
            foreach (SaveObjectData o in c.savedObjects)
                if (o.customization != null && o.customization.sails != null)
                    sails += o.customization.sails.RemoveAll(x => x.prefabIndex < 0 || x.prefabIndex >= dir.sails.Length || dir.sails[x.prefabIndex] == null);
            c.modData = null;
            using (var f = File.Create(path)) bf.Serialize(f, c);
            Log("sanitized slot " + slot + ": dropped " + (before - c.savedPrefabs.Count) + " of " + before + " items, " + sails + " sails");
        }

        public static IEnumerator Load(int slot)
        {
            StartMenu menu = null;
            yield return Menu(m => menu = m);
            SaveSlots.slotsActive[slot] = true;
            SaveSlots.currentSlot = slot;
            Sanitize(slot);
            menu.selectedContinue = true;
            Traverse.Create(menu).Method("LoadGame", new[] { typeof(int) }).GetValue(0);
            yield return WaitPlaying(menu);
        }

        public static IEnumerator NewGame(int region)
        {
            StartMenu menu = null;
            yield return Menu(m => menu = m);
            SaveSlots.currentSlot = 1;
            for (int i = 0; i < region; i++) // the menu's own button, so the world re-centres on the way
            {
                Traverse.Create(menu).Method("ChangeRegion", new[] { typeof(int) }).GetValue(1);
                yield return Seconds(1f);
                yield return Until(() => (int)Get(menu, "animsPlaying") == 0, 30f);
                yield return Seconds(8f);
            }
            yield return Seconds(8f);
            Traverse.Create(menu).Method("StartNewGame").GetValue();
            yield return WaitPlaying(menu);
        }

        public static IEnumerator Measure(float seconds)
        {
            yield return null;
            var ms = new List<double>(8192);
            var fixedMs = new List<double>(); var plainMs = new List<double>();
            GC.Collect();
            yield return null; yield return null;
            Loop.Reset();
            int gc0 = GC.CollectionCount(0);
            long mem = GC.GetTotalMemory(false); long alloc = 0;
            float fixedT = Time.fixedTime;
            long last = Stopwatch.GetTimestamp(), start = last;
            long end = start + (long)(seconds * Stopwatch.Frequency);
            while (last < end)
            {
                yield return null;
                long now = Stopwatch.GetTimestamp();
                double d = (now - last) * 1000.0 / Stopwatch.Frequency;
                last = now;
                ms.Add(d);
                float ft = Time.fixedTime;
                (ft != fixedT ? fixedMs : plainMs).Add(d);
                fixedT = ft;
                long m = GC.GetTotalMemory(false);
                if (m > mem) alloc += m - mem;
                mem = m;
            }
            double total = (last - start) / (double)Stopwatch.Frequency;
            var sorted = ms.OrderBy(x => x).ToList();
            Func<double, double> pct = p => Math.Round(sorted[(int)Math.Min(sorted.Count - 1, p * sorted.Count)], 2);
            Result = new Dictionary<string, object>
            {
                { "fps", Math.Round(ms.Count / total, 1) }, { "meanMs", Math.Round(ms.Average(), 2) },
                { "p50", pct(.5) }, { "p95", pct(.95) }, { "p99", pct(.99) }, { "max", Math.Round(sorted.Last(), 1) },
                { "fixedFrameMs", fixedMs.Count > 0 ? Math.Round(fixedMs.Average(), 2) : 0 },
                { "plainFrameMs", plainMs.Count > 0 ? Math.Round(plainMs.Average(), 2) : 0 },
                { "fixedFrameShare", Math.Round(fixedMs.Count / (double)ms.Count, 3) },
                { "allocKBPerFrame", Math.Round(alloc / 1024.0 / ms.Count, 1) }, { "gcs", GC.CollectionCount(0) - gc0 },
                { "screen", Screen.width + "x" + Screen.height },
                { "loop", Loop.Read() },
            };
        }

        public static IEnumerator Shot(string name, bool ui)
        {
            yield return new WaitForEndOfFrame();
            var t = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
            t.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0);
            t.Apply();
            string path = Path.Combine(PerfProbe.Out, name + ".png");
            File.WriteAllBytes(path, t.EncodeToPNG());
            UnityEngine.Object.Destroy(t);
            Result = path;
        }
    }

    /// <summary>C# snippets, compiled out of process (the player's Reflection.Emit is disabled).</summary>
    internal static class Snippet
    {
        private static int _n;
        private static string _rsp;

        public static IEnumerator Run(string code)
        {
            string dir = Path.Combine(PerfProbe.Out, "eval");
            Directory.CreateDirectory(dir);
            string name = "S" + DateTime.Now.ToString("HHmmss") + "_" + ++_n;
            string src = Path.Combine(dir, name + ".cs"), dll = Path.Combine(dir, name + ".dll");
            File.WriteAllText(src, "using System; using System.Linq; using System.Text; using System.Collections; using System.Collections.Generic; using System.Reflection;\n"
                + "using UnityEngine; using HarmonyLib; using Perf; using Crest;\nusing Object = UnityEngine.Object; using Debug = UnityEngine.Debug; using Random = UnityEngine.Random;\n"
                + "public static class " + name + " { public static IEnumerator Run() {\n#line 1 \"snippet\"\n" + code + "\n#line default\nyield break; } }\n");
            if (_rsp == null)
            {
                _rsp = Path.Combine(dir, "refs.rsp");
                var seen = new HashSet<string>();
                File.WriteAllLines(_rsp, AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && !string.IsNullOrEmpty(Safe(a)) && seen.Add(a.GetName().Name))
                    .Select(a => "-r:\"" + a.Location + "\"").ToArray());
            }
            string output = null; int exit = -1;
            var worker = new Thread(() =>
            {
                var psi = new ProcessStartInfo(PerfProbe.Csc, "-nologo -shared -noconfig -nostdlib+ -target:library -unsafe+ -langversion:latest -optimize+ -warn:0 -out:\"" + dll + "\" @\"" + _rsp + "\" \"" + src + "\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                using (Process p = Process.Start(psi)) { output = p.StandardOutput.ReadToEnd(); p.WaitForExit(); exit = p.ExitCode; }
            }) { IsBackground = true };
            worker.Start();
            while (worker.IsAlive) yield return null;
            if (exit != 0) throw new Exception("compile:\n" + output);
            Type t = Assembly.Load(File.ReadAllBytes(dll)).GetType(name);
            yield return (IEnumerator)t.GetMethod("Run").Invoke(null, null);
        }

        private static string Safe(Assembly a) { try { return File.Exists(a.Location) ? a.Location : null; } catch { return null; } }
    }
}
