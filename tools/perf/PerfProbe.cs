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

        // From 1.0.3 the game sets the volume itself every frame. Found by name: older versions do not have it.
        private static void Mute()
        {
            AudioListener.volume = 0f;
            var master = AccessTools.TypeByName("AudioVolumeMaster");
            var one = master != null ? AccessTools.Field(master, "instance").GetValue(null) as MonoBehaviour : null;
            if (one) one.enabled = false;
        }

        private void Update()
        {
            if (AudioListener.volume != 0f) Mute();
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
                case "load": return P.Load(a.Int("slot", 1), a.Bool("raw"));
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
        public static bool SkipIt() => false;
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

        public static IEnumerator Load(int slot, bool raw = false)
        {
            StartMenu menu = null;
            yield return Menu(m => menu = m);
            SaveSlots.slotsActive[slot] = true;
            SaveSlots.currentSlot = slot;
            if (!raw) Sanitize(slot); // raw: the save fits the installed mods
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

    /// <summary>Self time per method of one mod assembly, by Harmony timers. The timers themselves cost time: use it to rank, not to size.</summary>
    public static class AsmProf
    {
        public sealed class M { public string Asm, Name, Kind; public long Self, Worst, Mem; public int Hits, Kids, Slow, Gc; }
        static readonly Dictionary<MethodBase, M> Map = new Dictionary<MethodBase, M>();
        static readonly long[] Start = new long[512], Child = new long[512]; static readonly M[] Who = new M[512];
        static readonly long[] MemAt = new long[512], MemKids = new long[512];
        static int _depth, _frame, _thread; static readonly int[] Gcs = new int[512]; static readonly long SlowTicks = Stopwatch.Frequency / 1000;
        public static int Failed;
        [HarmonyPriority(Priority.First)]
        public static void Pre(MethodBase __originalMethod, out int __state)
        {
            __state = -1;
            if (Thread.CurrentThread.ManagedThreadId != _thread) return;
            if (_frame != Time.frameCount) { _frame = Time.frameCount; _depth = 0; }
            M m; if (_depth >= 500 || !Map.TryGetValue(__originalMethod, out m)) return;
            __state = _depth; Who[_depth] = m; Child[_depth] = 0; Gcs[_depth] = GC.CollectionCount(0); MemKids[_depth] = 0; MemAt[_depth] = GC.GetTotalMemory(false); Start[_depth++] = Stopwatch.GetTimestamp();
        }
        [HarmonyPriority(Priority.Last)]
        public static void Post(int __state)
        {
            if (__state < 0 || __state >= _depth) return;
            long t = Stopwatch.GetTimestamp() - Start[__state]; _depth = __state;
            M w = Who[__state]; long own = t - Child[__state]; w.Self += own; w.Hits++;
            if (own > w.Worst) w.Worst = own; if (own > SlowTicks) { w.Slow++; if (GC.CollectionCount(0) != Gcs[__state]) w.Gc++; }
            long made = Math.Max(0, GC.GetTotalMemory(false) - MemAt[__state]); w.Mem += made - MemKids[__state];
            if (__state > 0) { Child[__state - 1] += t; MemKids[__state - 1] += made; Who[__state - 1].Kids++; }
        }
        static void Nothing() { }

        static readonly string[] NotMods = { "Assembly-CSharp", "Crest", "Unity", "Oculus", "com.unity", "System", "mscorlib", "0Harmony", "BepInEx", "Mono", "PerfProbe", "netstandard", "S1", "S2", "S0" };
        static readonly Dictionary<string, string> Messages = new Dictionary<string, string> {
            { "OnGUI", "gui" }, { "Update", "frame" }, { "LateUpdate", "frame" }, { "FixedUpdate", "physics" }, { "OnTriggerStay", "physics" }, { "OnCollisionStay", "physics" },
            { "OnPreRender", "render" }, { "OnPostRender", "render" }, { "OnPreCull", "render" }, { "OnWillRenderObject", "render" }, { "OnRenderImage", "render" } };

        /// <summary>
        /// What each mod costs a frame: its OnGUI, its per-frame and physics methods, its coroutines and its patches on the
        /// game, less the timers' own cost (measured on an empty method first).
        /// </summary>
        public static IEnumerator Mods(float seconds)
        {
            _thread = Thread.CurrentThread.ManagedThreadId;
            var h = new Harmony("perf.modprof");
            var all = AccessTools.all | BindingFlags.DeclaredOnly;
            var kinds = new Dictionary<MethodBase, string>();
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies().Where(x => !NotMods.Any(n => x.GetName().Name.StartsWith(n))))
                foreach (Type t in AccessTools.GetTypesFromAssembly(a))
                {
                    if (t.ContainsGenericParameters) continue;
                    if (typeof(MonoBehaviour).IsAssignableFrom(t))
                        foreach (var m in t.GetMethods(all)) { string k; if (!m.IsAbstract && Messages.TryGetValue(m.Name, out k)) kinds[m] = k; }
                    else if (typeof(IEnumerator).IsAssignableFrom(t) && t.Name.StartsWith("<"))
                    { var m = t.GetMethod("MoveNext", all); if (m != null) kinds[m] = "coroutine"; }
                }
            foreach (var o in Harmony.GetAllPatchedMethods().ToList())
            {
                var i = Harmony.GetPatchInfo(o); if (i == null) continue;
                foreach (var p in i.Prefixes.Concat(i.Postfixes).Concat(i.Finalizers))
                    if (p.PatchMethod != null && !(p.PatchMethod is System.Reflection.Emit.DynamicMethod) && !NotMods.Any(n => p.PatchMethod.DeclaringType.Assembly.GetName().Name.StartsWith(n))) kinds[p.PatchMethod] = "patch";
            }
            var pre = new HarmonyMethod(typeof(AsmProf), "Pre"); var post = new HarmonyMethod(typeof(AsmProf), "Post");
            var nothing = AccessTools.Method(typeof(AsmProf), "Nothing"); kinds[nothing] = "timer";
            foreach (var k in kinds)
            {
                var m = k.Key;
                Map[m] = new M { Asm = m.DeclaringType.Assembly.GetName().Name, Kind = k.Value, Name = (m.DeclaringType.DeclaringType != null ? m.DeclaringType.DeclaringType.Name + "." : "") + m.DeclaringType.Name + "." + m.Name };
                try { h.Patch(m, pre, post); } catch (Exception) { Failed++; Map.Remove(m); }
            }
            yield return P.Seconds(2f);
            var call = (Action)Delegate.CreateDelegate(typeof(Action), (MethodInfo)nothing); _frame = Time.frameCount; _depth = 0;
            for (int i = 0; i < 5000; i++) call();
            var none = Map[nothing]; none.Self = 0; none.Hits = 0;
            long began = Stopwatch.GetTimestamp(); for (int i = 0; i < 20000; i++) call();
            double whole = (Stopwatch.GetTimestamp() - began) / 20000.0, inside = none.Self / (double)Math.Max(1, none.Hits), outside = Math.Max(0, whole - inside);
            foreach (var m in Map.Values) { m.Self = 0; m.Hits = 0; m.Kids = 0; m.Worst = 0; m.Slow = 0; m.Gc = 0; }
            int f0 = Time.frameCount; yield return P.Seconds(seconds); int f = Math.Max(1, Time.frameCount - f0);
            double ms = 1000.0 / Stopwatch.Frequency / f;
            var rows = Map.Values.Where(m => m.Hits > 0 && m.Kind != "timer").Select(m => new { m.Asm, m.Name, m.Kind, Ms = Math.Max(0, m.Self - m.Hits * inside - m.Kids * outside) * ms, H = m.Hits / (double)f }).ToList();
            var cols = new[] { "gui", "frame", "physics", "render", "coroutine", "patch" };
            P.Result = "frames " + f + " fps " + (f / seconds).ToString("0") + " patched " + Map.Count + " failed " + Failed + " timer ns " + (whole * 1e9 / Stopwatch.Frequency).ToString("0")
                + "\n" + "mod".PadRight(34) + "total".PadLeft(8) + string.Concat(cols.Select(c => c.PadLeft(10)).ToArray()) + "\n"
                + string.Join("\n", rows.GroupBy(x => x.Asm).OrderByDescending(g => g.Sum(x => x.Ms)).Select(g => g.Key.PadRight(34) + g.Sum(x => x.Ms).ToString("0.000").PadLeft(8)
                    + string.Concat(cols.Select(c => g.Where(x => x.Kind == c).Sum(x => x.Ms).ToString("0.000").PadLeft(10)).ToArray())).ToArray())
                + "\nBY METHOD\n" + string.Join("\n", rows.OrderByDescending(x => x.Ms).Take(90).Select(x => x.Ms.ToString("0.0000") + " x" + x.H.ToString("0.0").PadRight(8) + x.Kind.PadRight(10) + x.Asm + "  " + x.Name).ToArray());
            h.UnpatchSelf();
        }

        /// <summary>
        /// Every script's share of the Update, LateUpdate and FixedUpdate stages, the game's and the mods' alike, with how
        /// often each is called. A method's time includes the patches on it unless they are timed as well (they are listed).
        /// </summary>
        public static IEnumerator Scripts(float seconds)
        {
            _thread = Thread.CurrentThread.ManagedThreadId; Map.Clear(); Failed = 0;
            var h = new Harmony("perf.scripts"); var all = AccessTools.all | BindingFlags.DeclaredOnly;
            string[] stages = { "Update", "LateUpdate", "FixedUpdate" }, skip = { "PerfProbe", "0Harmony", "BepInEx", "Mono", "mscorlib", "System", "S0", "S1", "S2" };
            var kinds = new Dictionary<MethodBase, string>();
            // Only what there is one of: patching everything takes minutes, more after a few hot reloads.
            var live = new HashSet<Type>();
            foreach (var b in Resources.FindObjectsOfTypeAll<MonoBehaviour>()) for (Type t = b.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType) if (!live.Add(t)) break;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies().Where(x => !skip.Any(n => x.GetName().Name.StartsWith(n))))
                foreach (Type t in AccessTools.GetTypesFromAssembly(a))
                {
                    if (t.ContainsGenericParameters) continue;
                    if (!live.Contains(t) && !(t.DeclaringType != null && live.Contains(t.DeclaringType))) continue;
                    if (typeof(MonoBehaviour).IsAssignableFrom(t))
                        foreach (var m in t.GetMethods(all)) { if (!m.IsAbstract && m.GetParameters().Length == 0 && stages.Contains(m.Name)) kinds[m] = m.Name; }
                    else if (typeof(IEnumerator).IsAssignableFrom(t) && t.Name.StartsWith("<"))
                    { var m = t.GetMethod("MoveNext", all); if (m != null) kinds[m] = "coroutine"; }
                }
            foreach (var o in Harmony.GetAllPatchedMethods().ToList())
            {
                var i = Harmony.GetPatchInfo(o); if (i == null || !kinds.ContainsKey(o)) continue;
                foreach (var p in i.Prefixes.Concat(i.Postfixes).Concat(i.Finalizers))
                    if (p.PatchMethod != null && !(p.PatchMethod is System.Reflection.Emit.DynamicMethod) && !kinds.ContainsKey(p.PatchMethod)) kinds[p.PatchMethod] = kinds[o] + "+";
            }
            var pre = new HarmonyMethod(typeof(AsmProf), "Pre"); var post = new HarmonyMethod(typeof(AsmProf), "Post");
            var nothing = AccessTools.Method(typeof(AsmProf), "Nothing"); kinds[nothing] = "timer";
            foreach (var k in kinds)
            {
                var m = k.Key;
                Map[m] = new M { Asm = m.DeclaringType.Assembly.GetName().Name, Kind = k.Value, Name = (m.DeclaringType.DeclaringType != null ? m.DeclaringType.DeclaringType.Name + "." : "") + m.DeclaringType.Name + "." + m.Name };
                try { h.Patch(m, pre, post); } catch (Exception) { Failed++; Map.Remove(m); }
            }
            yield return P.Seconds(2f);
            var call = (Action)Delegate.CreateDelegate(typeof(Action), (MethodInfo)nothing); _frame = Time.frameCount; _depth = 0;
            for (int i = 0; i < 5000; i++) call();
            var none = Map[nothing]; none.Self = 0; none.Hits = 0;
            long began = Stopwatch.GetTimestamp(); for (int i = 0; i < 20000; i++) call();
            double whole = (Stopwatch.GetTimestamp() - began) / 20000.0, inside = none.Self / (double)Math.Max(1, none.Hits), outside = Math.Max(0, whole - inside);
            foreach (var m in Map.Values) { m.Self = 0; m.Hits = 0; m.Kids = 0; m.Worst = 0; m.Slow = 0; m.Gc = 0; }
            Loop.Reset(); int f0 = Time.frameCount; yield return P.Seconds(seconds); int f = Math.Max(1, Time.frameCount - f0); var loop = Loop.Read(0.0);
            double ms = 1000.0 / Stopwatch.Frequency / f;
            var rows = Map.Values.Where(m => m.Hits > 0 && m.Kind != "timer").Select(m => new { m.Asm, m.Name, m.Kind, Ms = Math.Max(0, m.Self - m.Hits * inside - m.Kids * outside) * ms, H = m.Hits / (double)f, Worst = m.Worst * 1000.0 / Stopwatch.Frequency }).ToList();
            var sb = new System.Text.StringBuilder("frames " + f + " fps " + (f / seconds).ToString("0") + " patched " + Map.Count + " failed " + Failed + " timer ns " + (whole * 1e9 / Stopwatch.Frequency).ToString("0") + "\n");
            foreach (string st in stages)
            {
                var mine = rows.Where(x => x.Kind.TrimEnd('+') == st).ToList(); double own = mine.Sum(x => x.Ms), calls = mine.Where(x => x.Kind == st).Sum(x => x.H);
                var key = loop.Keys.FirstOrDefault(x => x.EndsWith(st == "Update" ? ".ScriptRunBehaviourUpdate" : st == "LateUpdate" ? ".ScriptRunBehaviourLateUpdate" : ".ScriptRunBehaviourFixedUpdate")); double stage = key == null ? 0 : Convert.ToDouble(loop[key]);
                sb.AppendLine("STAGE " + st + ": engine says " + stage.ToString("0.000") + " ms with timers; scripts " + own.ToString("0.000") + " ms in " + calls.ToString("0") + " calls of " + mine.Count(x => x.Kind == st) + " kinds; timers about " + (mine.Sum(x => x.H) * whole * 1000.0 / Stopwatch.Frequency).ToString("0.000") + " ms");
            }
            sb.AppendLine("BY OWNER"); foreach (var g in rows.GroupBy(x => x.Asm).OrderByDescending(g => g.Sum(x => x.Ms)).Take(25)) sb.AppendLine("  " + g.Key.PadRight(34) + g.Sum(x => x.Ms).ToString("0.000").PadLeft(8) + "   calls " + g.Sum(x => x.H).ToString("0.0"));
            sb.AppendLine("BY METHOD (ms a frame, calls a frame, microseconds a call, worst call ms)");
            foreach (var x in rows.OrderByDescending(x => x.Ms).Take(110)) sb.AppendLine(x.Ms.ToString("0.0000") + "  x" + x.H.ToString("0.0").PadRight(8) + (x.H > 0 ? x.Ms * 1000 / x.H : 0).ToString("0.00").PadLeft(8) + " us  " + x.Worst.ToString("0.00").PadLeft(6) + "  " + x.Kind.PadRight(12) + x.Asm + "  " + x.Name);
            sb.AppendLine("MOST CALLED"); foreach (var x in rows.OrderByDescending(x => x.H).Take(30)) sb.AppendLine("x" + x.H.ToString("0.0").PadRight(8) + x.Ms.ToString("0.0000") + " ms  " + x.Kind.PadRight(12) + x.Asm + "  " + x.Name);
            P.Result = sb.ToString(); h.UnpatchSelf();
        }

        public static IEnumerator Run(string assembly, float seconds, int minIl = 60, string types = null)
        {
            _thread = Thread.CurrentThread.ManagedThreadId;
            var h = new Harmony("perf.asmprof");
            var methods = new HashSet<MethodBase>();
            var all = AccessTools.all | BindingFlags.DeclaredOnly;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies().Where(x => x.GetName().Name == assembly))
                foreach (Type t in AccessTools.GetTypesFromAssembly(a))
                {
                    if (t.ContainsGenericParameters || t.IsValueType || (types != null && !types.Split(',').Any(n => t.FullName.Contains(n)))) continue;
                    foreach (var m in t.GetMethods(all))
                    {
                        if (m.IsAbstract || m.ContainsGenericParameters) continue;
                        MethodBody body = null; try { body = m.GetMethodBody(); } catch { }
                        if (body != null && body.GetILAsByteArray().Length >= minIl) methods.Add(m);
                    }
                }
            var pre = new HarmonyMethod(typeof(AsmProf), "Pre"); var post = new HarmonyMethod(typeof(AsmProf), "Post");
            foreach (var m in methods)
            {
                if (m.DeclaringType == null || m.DeclaringType == typeof(AsmProf)) continue;
                Map[m] = new M { Asm = m.DeclaringType.Assembly.GetName().Name, Name = m.DeclaringType.Name + "." + m.Name };
                try { h.Patch(m, pre, post); } catch (Exception) { Failed++; Map.Remove(m); }
            }
            yield return P.Seconds(2f);
            foreach (var m in Map.Values) { m.Self = 0; m.Hits = 0; m.Worst = 0; m.Slow = 0; m.Gc = 0; m.Mem = 0; }
            int f0 = Time.frameCount; yield return P.Seconds(seconds); int f = Math.Max(1, Time.frameCount - f0);
            double k = 1000.0 / Stopwatch.Frequency / f;
            var rows = Map.Values.Select(m => new { m.Asm, m.Name, Ms = m.Self * k, H = m.Hits / (double)f }).ToList();
            P.Result = "frames " + f + " fps " + (f / seconds).ToString("0") + " patched " + Map.Count + " failed " + Failed + "\nBY METHOD\n" + string.Join("\n", rows.OrderByDescending(r => r.Ms).Take(70).Select(r => r.Ms.ToString("0.000") + " x" + r.H.ToString("0.0") + " " + r.Asm + " " + r.Name).ToArray())
                + "\nGARBAGE (KB a frame, own)\n" + string.Join("\n", Map.Values.OrderByDescending(m => m.Mem).Take(30).Select(m => (m.Mem / 1024.0 / f).ToString("0.00") + " KB x" + (m.Hits / (double)f).ToString("0.0") + "  " + m.Name).ToArray())
                + "\nWORST SINGLE CALL (own time; calls over 1 ms; of those with a garbage collection)\n" + string.Join("\n", Map.Values.OrderByDescending(m => m.Worst).Take(30).Select(m => (m.Worst * 1000.0 / Stopwatch.Frequency).ToString("0.00") + " ms  over " + m.Slow + " gc " + m.Gc + " of " + m.Hits + "  " + m.Name).ToArray());
            h.UnpatchSelf();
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
