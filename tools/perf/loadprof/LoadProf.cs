// Times launch and save loading. -lpOut <file> switches it on; -lpDeep also times startup methods, patches and coroutines.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

[BepInPlugin("0.loadprof", "Load Profiler", "1.0.0")]
public class LoadProf : BaseUnityPlugin
{
    static DateTime _born; static readonly Stopwatch Clock = Stopwatch.StartNew(); static double _offset;
    static double Now { get { return _offset + Clock.Elapsed.TotalMilliseconds; } }
    static readonly StringBuilder Out = new StringBuilder(); static string _file; static bool _deep; static double _menuAt; static string _picked;
    static string _phase = "before mods"; static int _main;
    static void Line(string s) { lock (Out) Out.Append(Now.ToString("0")).Append('\t').Append(s).Append('\n'); }

    void Awake()
    {
        var a = Environment.GetCommandLineArgs(); int i = Array.IndexOf(a, "-lpOut"); if (i < 0) return;
        _file = a[i + 1]; _deep = a.Contains("-lpDeep"); int pick = Array.IndexOf(a, "-lpTypes"); if (pick > 0) _picked = a[pick + 1]; _main = Thread.CurrentThread.ManagedThreadId;
        _born = Process.GetCurrentProcess().StartTime; _offset = (DateTime.Now - _born).TotalMilliseconds; Clock.Restart();
        Line("PHASE first plugin");
        BepInEx.Logging.Logger.Listeners.Add(new Tap());
        SceneManager.sceneLoaded += (s, m) => { if (s.buildIndex == 24 || s.buildIndex == 0) Line("SCENE " + s.buildIndex + " " + s.name); };
        if (_deep) Early();
        int trial = Array.IndexOf(a, "-lpTry"); if (trial > 0) Trials.Begin(a[trial + 1]);
        int sample = Array.IndexOf(a, "-lpSample"); if (sample > 0) Sampler.Begin(a[sample + 1], () => Now, 75);
        var go = new GameObject("loadprof"); DontDestroyOnLoad(go); go.hideFlags = HideFlags.HideAndDontSave; go.AddComponent<Frames>();
        new Thread(Sample) { IsBackground = true }.Start();
    }

    // ------------------------------------------------------------ marks from the log
    sealed class Tap : ILogListener
    {
        static string _last; static double _at;
        public void LogEvent(object sender, LogEventArgs e)
        {
            string s = e.Data == null ? "" : e.Data.ToString();
            if (e.Source.SourceName == "BepInEx")
            {
                bool end = s.StartsWith("Chainloader startup complete");
                if (s.StartsWith("Loading [") || end)
                {
                    double n = Now; if (_last != null) Line("PLUGIN\t" + (n - _at).ToString("0.0") + "\t" + _last);
                    _last = end ? null : s.Substring(9).TrimEnd(']'); _at = n; _phase = end ? "scene" : "mod " + _last;
                }
                if (end) { Line("NOTE " + Trials.Plugins()); Line("PHASE chainloader complete"); if (_picked != null) Picked(); if (_deep) { double t = Now; Deep(); Line("NOTE deep timers installed in " + (Now - t).ToString("0") + " ms"); } Line("PHASE scene"); }
            }
            else if (s.StartsWith("StartMenu: calling LoadGame")) { Line("PHASE LoadGame called"); _phase = "load"; }
            else if (s.StartsWith("Loaded game.")) Line("PHASE LoadGame returned (vanilla end)");
            else if (s.StartsWith("start menu load animation finished")) { Line("PHASE control"); }
            else if (s.StartsWith("just started 2 false")) { Line("PHASE justStarted2 off"); }
        }
        public void Dispose() { }
    }

    // ------------------------------------------------------------ frames, disk and processor
    [StructLayout(LayoutKind.Sequential)] struct IO { public ulong ReadOps, WriteOps, OtherOps, Read, Write, Other; }
    [DllImport("kernel32.dll")] static extern bool GetProcessIoCounters(IntPtr h, out IO io);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    static void Sample()
    {
        var p = Process.GetCurrentProcess();
        while (true)
        {
            IO io; GetProcessIoCounters(GetCurrentProcess(), out io); p.Refresh();
            Line("CPU\t" + p.TotalProcessorTime.TotalMilliseconds.ToString("0") + "\t" + (io.Read >> 20) + "\t" + (p.WorkingSet64 >> 20));
            string s; lock (Out) { s = Out.ToString(); Out.Length = 0; }
            try { File.AppendAllText(_file, s); } catch { }
            Thread.Sleep(250);
        }
    }
    [DefaultExecutionOrder(-32000)]
    public class Frames : MonoBehaviour
    {
        double _last; int _gc; bool _menu; float _done = -1;
        void Update()
        {
            double n = Now, dt = n - _last; _last = n; int gc = GC.CollectionCount(0);
            if (dt > 50) Line("FRAME\t" + dt.ToString("0") + "\tgc " + (gc - _gc) + "\t" + Top());
            foreach (var m in Touched) { m.Frame = 0; } Touched.Clear(); _gc = gc;
            if (_menuAt > 0 && Now > _menuAt + 8500) { _menuAt = 0; Line("NOTE " + Trials.SwanFiles); }
            if (!_menu && FindMenu()) { _menu = true; { Line("PHASE menu shown"); Line("NOTE " + Trials.Menu()); _menuAt = Now; } _phase = "menu"; }
            if (_phase == "load" && GameState.playing && !GameState.currentlyLoading && !GameState.justStarted && !GameState.justStarted2)
            { if (_done < 0) _done = Time.realtimeSinceStartup + 10; else if (Time.realtimeSinceStartup > _done) { _phase = "after"; if (_picked != null) Islands(); Report(); Line("PHASE done"); } }
        }
        static bool FindMenu() { return SceneManager.GetActiveScene().buildIndex != 0 && Time.frameCount % 2 == 0 && UnityEngine.Object.FindObjectOfType<StartMenu>(); }
        static string Top() { return string.Join("; ", Touched.OrderByDescending(m => m.Frame).Take(8).Where(m => Ms(m.Frame) > 3).Select(m => Ms(m.Frame).ToString("0") + " " + m.Name).ToArray()); }
    }

    // ------------------------------------------------------------ method timers
    sealed class Cell { public long Self, Total, Worst; public int Hits; }
    sealed class M { public string Name, Asm, Kind; public long Frame; public readonly Dictionary<string, Cell> By = new Dictionary<string, Cell>(); }
    static readonly Dictionary<MethodBase, M> Map = new Dictionary<MethodBase, M>(); static readonly HashSet<M> Touched = new HashSet<M>();
    static readonly long[] Began = new long[1024], Child = new long[1024]; static readonly M[] Who = new M[1024]; static int _depth;
    static double Ms(long t) { return t * 1000.0 / Stopwatch.Frequency; }
    [HarmonyPriority(Priority.First + 100)]
    static void Pre(MethodBase __originalMethod, out int __state)
    {
        __state = -1; M m; if (Thread.CurrentThread.ManagedThreadId != _main || _depth >= 1000 || !Map.TryGetValue(__originalMethod, out m)) return;
        __state = _depth; Who[_depth] = m; Child[_depth] = 0; Began[_depth++] = Stopwatch.GetTimestamp();
    }
    // A finalizer, so that a method that throws still closes its timer.
    [HarmonyPriority(Priority.Last - 100)]
    static void Post(int __state)
    {
        if (__state < 0 || __state >= _depth) return;
        long t = Stopwatch.GetTimestamp() - Began[__state]; _depth = __state; M m = Who[__state]; long own = t - Child[__state];
        Cell c; if (!m.By.TryGetValue(_phase, out c)) m.By[_phase] = c = new Cell();
        c.Self += own; c.Total += t; c.Hits++; if (own > c.Worst) c.Worst = own; m.Frame += own; Touched.Add(m);
        if (__state > 0) Child[__state - 1] += t;
    }
    static readonly Harmony H = new Harmony("0.loadprof"); static int _failed;
    static void Time1(MethodBase m, string kind)
    {
        if (m == null || Map.ContainsKey(m) || m.IsAbstract || m.ContainsGenericParameters || m.DeclaringType == null || m.DeclaringType.Assembly == typeof(LoadProf).Assembly) return;
        if (m.GetMethodBody() == null) return;
        var t = m.DeclaringType;
        var e = new M { Asm = t.Assembly.GetName().Name, Kind = kind, Name = t.Assembly.GetName().Name + ":" + (t.DeclaringType != null ? t.DeclaringType.Name + "." : "") + t.Name + "." + m.Name };
        try { H.Patch(m, new HarmonyMethod(typeof(LoadProf), "Pre"), null, null, new HarmonyMethod(typeof(LoadProf), "Post"), null); Map[m] = e; } catch { _failed++; }
    }
    static void All(Type t, string kind, params string[] names)
    { foreach (var m in t.GetMethods(AccessTools.all | BindingFlags.DeclaredOnly)) if (names.Contains(m.Name)) Time1(m, kind); }

    static void Early()
    {
        double t = Now;
        All(typeof(AssetBundle), "bundle", "LoadFromFile", "LoadFromMemory", "LoadFromStream", "LoadAsset", "LoadAllAssets", "LoadAssetWithSubAssets", "Unload");
        All(typeof(UnityEngine.Object), "engine", "Instantiate", "FindObjectsOfType", "DestroyImmediate");
        All(typeof(Resources), "engine", "FindObjectsOfTypeAll", "Load", "LoadAll");
        All(typeof(ImageConversion), "image", "LoadImage"); All(typeof(Texture2D), "image", "Apply", "SetPixels", "GetPixels", "SetPixels32", "GetPixels32");
        All(typeof(Mesh), "engine", "CombineMeshes", "RecalculateNormals", "RecalculateTangents");
        All(typeof(GameObject), "engine", "AddComponent", "SetActive"); All(typeof(File), "file", "ReadAllBytes", "ReadAllText", "ReadAllLines");
        All(typeof(PatchProcessor), "harmony", "Patch"); All(typeof(AccessTools), "reflection", "GetTypesFromAssembly", "AllTypes", "TypeByName");
        Line("NOTE early timers " + Map.Count + " in " + (Now - t).ToString("0") + " ms, failed " + _failed);
    }
    static readonly string[] Skip = { "Unity", "Oculus", "com.unity", "System", "mscorlib", "0Harmony", "BepInEx", "Mono", "LoadProf", "netstandard", "HarmonyX" };
    static readonly string[] Stages = { "Awake", "OnEnable", "Start", "Update", "LateUpdate", "FixedUpdate", "OnGUI", "OnDisable" };
    static readonly string[] Loads = { "Load", "LoadData", "LoadGame", "LoadModData", "LoadSaveData", "LoadCachedItems", "AddCachedItemFromSaveData", "LoadAsPurchased", "SaveGame" };
    // -lpTypes Assembly:Type,...: every method of those types that has a body of some size.
    static void Picked()
    {
        double t = Now;
        foreach (var one in _picked.Split(','))
        {
            var k = one.Split(':'); var a = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x => x.GetName().Name == k[0]); if (a == null) { Line("NOTE no " + one); continue; }
            foreach (var type in AccessTools.GetTypesFromAssembly(a).Where(x => x.Name == k[1] && !x.ContainsGenericParameters))
                foreach (var m in type.GetMethods(AccessTools.all | BindingFlags.DeclaredOnly))
                    if (m.GetMethodBody() != null && m.GetMethodBody().GetILAsByteArray().Length > 150) Time1(m, "picked");
        }
        Line("NOTE picked timers " + Map.Count + " in " + (Now - t).ToString("0") + " ms, failed " + _failed);
    }
    // How far the player is from every island, the mods' too.
    static void Islands()
    {
        var eye = Camera.main.transform.position;
        foreach (var h in UnityEngine.Object.FindObjectsOfType<IslandHorizon>()) Line("ISLAND\t" + (h.GetPosition() - eye).magnitude.ToString("0") + "\t" + h.name);
        var cape = GameObject.Find("Cape Mercy"); if (cape) Line("ISLAND\t" + (cape.transform.position - eye).magnitude.ToString("0") + "\tCape Mercy");
    }
    static void Deep()
    {
        var all = AccessTools.all | BindingFlags.DeclaredOnly;
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies().Where(x => !Skip.Any(n => x.GetName().Name.StartsWith(n))))
            foreach (Type t in AccessTools.GetTypesFromAssembly(a))
            {
                if (t.ContainsGenericParameters) continue;
                try
                {
                    if (typeof(MonoBehaviour).IsAssignableFrom(t))
                    { foreach (var m in t.GetMethods(all)) if ((Stages.Contains(m.Name) && m.GetParameters().Length == 0) || Loads.Contains(m.Name)) Time1(m, m.Name); }
                    else if (typeof(IEnumerator).IsAssignableFrom(t) && t.Name.StartsWith("<")) Time1(t.GetMethod("MoveNext", all), "coroutine");
                }
                catch { _failed++; }
            }
        foreach (var o in Harmony.GetAllPatchedMethods().ToList())
        {
            var i = Harmony.GetPatchInfo(o); if (i == null) continue;
            foreach (var p in i.Prefixes.Concat(i.Postfixes).Concat(i.Finalizers)) if (p.owner != "0.loadprof") try { Time1(p.PatchMethod, "patch"); } catch { _failed++; }
        }
        // What mods hang on "scene loaded".
        var f = typeof(SceneManager).GetField("sceneLoaded", AccessTools.all); var d = f == null ? null : f.GetValue(null) as Delegate;
        if (d != null) foreach (var x in d.GetInvocationList()) try { Time1(x.Method, "sceneLoaded"); } catch { _failed++; }
        Line("NOTE timers " + Map.Count + " failed " + _failed);
    }
    static void Report()
    {
        foreach (var m in Map.Values) foreach (var c in m.By) if (Ms(c.Value.Total) > 1)
            Line("M\t" + c.Key + "\t" + Ms(c.Value.Self).ToString("0.0") + "\t" + Ms(c.Value.Total).ToString("0.0") + "\t" + c.Value.Hits + "\t" + Ms(c.Value.Worst).ToString("0.0") + "\t" + m.Kind + "\t" + m.Asm + "\t" + m.Name);
    }
}
