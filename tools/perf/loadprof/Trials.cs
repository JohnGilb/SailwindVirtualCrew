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
        _swan = what.Contains("swan"); Checked = what.Contains("check");
        if (what.Contains("gc")) { _gc = true; GarbageCollector.GCMode = GarbageCollector.Mode.Disabled; }
    }
    static bool Hold(ConfigFile __instance) { if (!_hold) return true; _held++; lock (Waiting) Waiting.Add(__instance); return false; }
    static void First(ConfigFile __instance) { bool was; lock (Waiting) was = Waiting.Remove(__instance); if (was) { _hold = false; __instance.Save(); _hold = true; } }
    // After the last plugin.
    internal static string Plugins()
    {
        if (_swan) Swan();
        if (!_hold) return "";
        _hold = false; var w = Stopwatch.StartNew(); foreach (var c in Waiting) c.Save(); return "saves held " + _held + ", files written " + Waiting.Count + " in " + w.ElapsedMilliseconds + " ms";
    }
    internal static string Menu()
    {
        if (_path != null) SetEnvironmentVariableW("PATH", _path);
        long heap = GC.GetTotalMemory(false) >> 20; long ws = Process.GetCurrentProcess().PrivateMemorySize64 >> 20; if (_gc) GarbageCollector.GCMode = GarbageCollector.Mode.Enabled;
        return "managed heap " + heap + " MB, process " + ws + " MB";
    }

    // Swan reads its meshes four bytes at a time from the disk: the same reader over the whole file in memory.
    static bool _swan, Checked; static int _files, _differ;
    static void Swan()
    {
        var t = AccessTools.TypeByName("Swan.TrialMesh"); var m = t == null ? null : AccessTools.Method(t, "Read", new[] { typeof(string), typeof(bool), typeof(string) });
        if (m != null) new Harmony("0.loadprof.swan").Patch(m, transpiler: new HarmonyMethod(typeof(Trials), "InMemory"));
    }
    static IEnumerable<CodeInstruction> InMemory(IEnumerable<CodeInstruction> code)
    {
        var from = AccessTools.Constructor(typeof(BinaryReader), new[] { typeof(Stream) });
        foreach (var i in code) { if (i.opcode == System.Reflection.Emit.OpCodes.Newobj && Equals(i.operand, from)) { i.opcode = System.Reflection.Emit.OpCodes.Call; i.operand = AccessTools.Method(typeof(Trials), "Open"); } yield return i; }
    }
    static BinaryReader Open(Stream file)
    {
        using (file)
        {
            var all = new byte[file.Length]; int at = 0, n; while (at < all.Length && (n = file.Read(all, at, all.Length - at)) > 0) at += n; _files++;
            if (Checked) { var a = new BinaryReader(new MemoryStream(all)); var b = new Quick(all); for (int i = 0; i + 4 <= all.Length; i += 4) { if (BitConverter.ToInt32(BitConverter.GetBytes(a.ReadSingle()), 0) != BitConverter.ToInt32(BitConverter.GetBytes(b.ReadSingle()), 0)) _differ++; } }
            return new Quick(all);
        }
    }
    internal static string SwanFiles { get { return "swan files " + _files + (Checked ? ", floats that differ " + _differ : ""); } }
    sealed unsafe class Quick : BinaryReader
    {
        readonly byte[] _all; readonly MemoryStream _at;
        internal Quick(byte[] all) : this(all, new MemoryStream(all)) { }
        Quick(byte[] all, MemoryStream s) : base(s) { _all = all; _at = s; }
        int Take() { int p = (int)_at.Position; if (p + 4 > _all.Length) throw new EndOfStreamException(); _at.Position = p + 4; return p; }
        public override float ReadSingle() { int p = Take(); fixed (byte* b = &_all[p]) return *(float*)b; }
        public override int ReadInt32() { int p = Take(); fixed (byte* b = &_all[p]) return *(int*)b; }
    }
}
