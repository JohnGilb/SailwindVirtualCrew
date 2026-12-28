// Ideas for a faster launch, tried here before they go in a mod: -lpTry path,saves,gc
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine.Scripting;

static class Trials
{
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool SetEnvironmentVariableW(string n, string v);
    static string _path; static bool _hold; static readonly HashSet<ConfigFile> Waiting = new HashSet<ConfigFile>(); static int _held; static bool _gc;

    internal static void Begin(string what)
    {
        if (what.Contains("path"))
        {
            // Mono asks for a compiled twin of every assembly it loads, and Harmony makes one per patch: Windows looks in every folder of PATH.
            _path = Environment.GetEnvironmentVariable("PATH"); string win = Environment.GetEnvironmentVariable("SystemRoot") ?? "C:\\Windows";
            SetEnvironmentVariableW("PATH", win + "\\System32");
        }
        if (what.Contains("saves"))
        {
            _hold = true; var h = new Harmony("0.loadprof.trials");
            h.Patch(AccessTools.Method(typeof(ConfigFile), "Save"), new HarmonyMethod(typeof(Trials), "Hold")); h.Patch(AccessTools.Method(typeof(ConfigFile), "Reload"), new HarmonyMethod(typeof(Trials), "First"));
        }
        if (what.Contains("gc")) { _gc = true; GarbageCollector.GCMode = GarbageCollector.Mode.Disabled; }
    }
    static bool Hold(ConfigFile __instance) { if (!_hold) return true; _held++; lock (Waiting) Waiting.Add(__instance); return false; }
    static void First(ConfigFile __instance) { bool was; lock (Waiting) was = Waiting.Remove(__instance); if (was) { _hold = false; __instance.Save(); _hold = true; } }
    // After the last plugin.
    internal static string Plugins()
    {
        if (!_hold) return "";
        _hold = false; var w = Stopwatch.StartNew(); foreach (var c in Waiting) c.Save(); return "saves held " + _held + ", files written " + Waiting.Count + " in " + w.ElapsedMilliseconds + " ms";
    }
    internal static string Menu()
    {
        if (_path != null) SetEnvironmentVariableW("PATH", _path);
        long heap = GC.GetTotalMemory(false) >> 20; long ws = Process.GetCurrentProcess().PrivateMemorySize64 >> 20; if (_gc) GarbageCollector.GCMode = GarbageCollector.Mode.Enabled;
        return "managed heap " + heap + " MB, process " + ws + " MB";
    }
}
