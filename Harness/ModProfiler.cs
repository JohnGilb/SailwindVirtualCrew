using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Times every Unity callback (Update, LateUpdate, FixedUpdate, OnGUI, ...) declared on a MonoBehaviour in
    /// the mod assembly, with no change to the mod. Used by the performance scenarios. Patches are applied on
    /// Start and removed on Stop, so normal harness runs pay nothing.
    ///
    /// Not covered: the mod's Harmony patches on game methods, and engine work the mod causes (uGUI canvas
    /// rebuilds, physics on mod objects). Whole-frame time covers those.
    /// </summary>
    internal static class ModProfiler
    {
        private const string HarmonyId = "com.zorkinian.virtualcrew.harness.profiler";
        private static readonly string[] Callbacks = { "Update", "LateUpdate", "FixedUpdate", "OnGUI", "OnRenderObject", "OnWillRenderObject" };

        internal sealed class Entry
        {
            public string Name;
            public long Ticks;
            public long Calls;
            public long AllocBytes;
        }

        internal struct Probe
        {
            public long Mem;
            public long Start;
        }

        private static Harmony _harmony;
        private static readonly Dictionary<MethodBase, Entry> Entries = new Dictionary<MethodBase, Entry>();
        private static bool _recording;
        private static int _depth;
        private static int _depthFrame = -1;
        private static int _frame = -1;
        private static long _frameTicks;
        private static long _frameAlloc;
        internal static readonly List<double> FrameModMs = new List<double>(4096);
        internal static readonly List<double> FrameAllocKb = new List<double>(4096);
        internal static int PatchedMethods { get; private set; }
        internal static readonly List<string> PatchErrors = new List<string>();

        internal static void Start()
        {
            if (_harmony == null)
            {
                _harmony = new Harmony(HarmonyId);
                var prefix = new HarmonyMethod(typeof(ModProfiler), nameof(Prefix));
                var postfix = new HarmonyMethod(typeof(ModProfiler), nameof(Postfix));
                Assembly mod = typeof(VirtualCrewManager).Assembly;
                Type[] types;
                try { types = mod.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }

                foreach (Type t in types)
                {
                    if (t.IsAbstract || t.ContainsGenericParameters || !typeof(MonoBehaviour).IsAssignableFrom(t)) continue;
                    foreach (string name in Callbacks)
                    {
                        MethodInfo m = t.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                        if (m == null || m.GetMethodBody() == null) continue;
                        try
                        {
                            _harmony.Patch(m, prefix: prefix, postfix: postfix);
                            Entries[m] = new Entry { Name = t.Name + "." + name };
                            PatchedMethods++;
                        }
                        catch (Exception e)
                        {
                            PatchErrors.Add(t.Name + "." + name + ": " + e.Message);
                        }
                    }
                }

                // IMGUI runs each GUI.Window body later, through GUI.CallWindowDelegate, outside the OnGUI that
                // declared it. Time that too, attributed to the window function's declaring type.
                MethodInfo callWindow = AccessTools.Method(typeof(GUI), "CallWindowDelegate");
                if (callWindow != null)
                {
                    try
                    {
                        _harmony.Patch(callWindow, prefix: new HarmonyMethod(typeof(ModProfiler), nameof(WindowPrefix)),
                            postfix: new HarmonyMethod(typeof(ModProfiler), nameof(WindowPostfix)));
                        PatchedMethods++;
                    }
                    catch (Exception e) { PatchErrors.Add("GUI.CallWindowDelegate: " + e.Message); }
                }
                else PatchErrors.Add("GUI.CallWindowDelegate not found; window bodies are not timed");
            }
            Reset();
            _recording = true;
        }

        private static readonly Dictionary<Type, Entry> WindowEntries = new Dictionary<Type, Entry>();

        /// <summary>
        /// The window class behind a window function. The mod wraps every window body in a closure
        /// (WindowLayoutUtility.DrawClampedWindow), so look through captured WindowFunction fields to the real one.
        /// </summary>
        private static Type WindowOwner(GUI.WindowFunction func)
        {
            for (int hops = 0; hops < 4 && func != null; hops++)
            {
                Type declaring = func.Method.DeclaringType;
                bool generated = declaring != null && declaring.Name.StartsWith("<", StringComparison.Ordinal);
                if (!generated || func.Target == null) return declaring;
                GUI.WindowFunction inner = null;
                foreach (FieldInfo f in func.Target.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (f.FieldType == typeof(GUI.WindowFunction) && f.GetValue(func.Target) is GUI.WindowFunction w && w != func) { inner = w; break; }
                }
                if (inner == null) return declaring;
                func = inner;
            }
            return func?.Method.DeclaringType;
        }

        private static void WindowPrefix(GUI.WindowFunction func, out Probe __state)
        {
            if (!_recording || func == null || func.Method.DeclaringType == null || func.Method.DeclaringType.Assembly != typeof(VirtualCrewManager).Assembly)
            { __state = default(Probe); return; }
            __state.Mem = GC.GetTotalMemory(false);
            __state.Start = Stopwatch.GetTimestamp();
        }

        private static void WindowPostfix(GUI.WindowFunction func, Probe __state)
        {
            if (!_recording || __state.Start == 0) return;
            long ticks = Stopwatch.GetTimestamp() - __state.Start;
            long alloc = GC.GetTotalMemory(false) - __state.Mem;
            if (alloc < 0) alloc = 0;
            Type owner = WindowOwner(func);
            if (!WindowEntries.TryGetValue(owner, out Entry e))
                WindowEntries[owner] = e = new Entry { Name = owner.Name + ".<window body>" };
            e.Ticks += ticks;
            e.Calls++;
            e.AllocBytes += alloc;
            // A window body run from inside a profiled callback is already in that callback's time.
            if (_depth == 0) AddToFrame(ticks, alloc);
            else e.Name = owner.Name + ".<window body, nested>";
        }

        internal static void Reset()
        {
            foreach (Entry e in Entries.Values.Concat(WindowEntries.Values)) { e.Ticks = 0; e.Calls = 0; e.AllocBytes = 0; }
            FrameModMs.Clear();
            FrameAllocKb.Clear();
            _frame = -1;
            _frameTicks = 0;
            _frameAlloc = 0;
            _depth = 0;
        }

        /// <summary>Stops recording and removes every profiler patch.</summary>
        internal static void Stop()
        {
            _recording = false;
            if (_harmony != null)
            {
                _harmony.UnpatchSelf();
                _harmony = null;
                Entries.Clear();
                WindowEntries.Clear();
                PatchedMethods = 0;
            }
        }

        /// <summary>Closes the current frame's totals; call before reading FrameModMs.</summary>
        internal static void FlushFrame()
        {
            if (_frame >= 0)
            {
                FrameModMs.Add(_frameTicks * 1000.0 / Stopwatch.Frequency);
                FrameAllocKb.Add(_frameAlloc / 1024.0);
            }
            _frame = -1;
            _frameTicks = 0;
            _frameAlloc = 0;
        }

        internal static List<Entry> Snapshot() => Entries.Values.Concat(WindowEntries.Values).Where(e => e.Calls > 0).OrderByDescending(e => e.Ticks).ToList();

        internal static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        private static void Prefix(out Probe __state)
        {
            if (!_recording) { __state = default(Probe); return; }
            // Memory first and time last, so the GC query is outside the timed span.
            // A callback that throws (IMGUI's ExitGUIException is routine) skips its postfix; never carry depth across frames.
            if (Time.frameCount != _depthFrame) { _depth = 0; _depthFrame = Time.frameCount; }
            _depth++;
            __state.Mem = GC.GetTotalMemory(false);
            __state.Start = Stopwatch.GetTimestamp();
        }

        private static void Postfix(MethodBase __originalMethod, Probe __state)
        {
            if (!_recording || __state.Start == 0) return;
            long ticks = Stopwatch.GetTimestamp() - __state.Start;
            long alloc = GC.GetTotalMemory(false) - __state.Mem;
            if (alloc < 0) alloc = 0; // a collection ran inside the call
            if (_depth > 0) _depth--;

            if (Entries.TryGetValue(__originalMethod, out Entry e))
            {
                e.Ticks += ticks;
                e.Calls++;
                e.AllocBytes += alloc;
            }

            AddToFrame(ticks, alloc);
        }

        private static void AddToFrame(long ticks, long alloc)
        {
            int frame = Time.frameCount;
            if (frame != _frame)
            {
                if (_frame >= 0)
                {
                    FrameModMs.Add(_frameTicks * 1000.0 / Stopwatch.Frequency);
                    FrameAllocKb.Add(_frameAlloc / 1024.0);
                }
                _frame = frame;
                _frameTicks = 0;
                _frameAlloc = 0;
            }
            _frameTicks += ticks;
            _frameAlloc += alloc;
        }
    }
}
