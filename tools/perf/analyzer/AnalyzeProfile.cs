// Unity 2019.1 editor, batch mode: averages .raw profiler captures into text trees. Run by analyze.mjs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine;

public static class AnalyzeProfile
{
    class Node { public string Name; public double Total, Self, Calls, Gc; public Dictionary<string, Node> Kids = new Dictionary<string, Node>(); }

    static void Add(HierarchyFrameDataView v, int id, Node into, Dictionary<string, double[]> flat)
    {
        var kids = new List<int>();
        v.GetItemChildren(id, kids);
        foreach (int k in kids)
        {
            string name = v.GetItemName(k);
            Node n;
            if (!into.Kids.TryGetValue(name, out n)) into.Kids[name] = n = new Node { Name = name };
            double total = v.GetItemColumnDataAsSingle(k, HierarchyFrameDataView.columnTotalTime), self = v.GetItemColumnDataAsSingle(k, HierarchyFrameDataView.columnSelfTime);
            double calls = v.GetItemColumnDataAsSingle(k, HierarchyFrameDataView.columnCalls), gc = v.GetItemColumnDataAsSingle(k, HierarchyFrameDataView.columnGcMemory);
            n.Total += total; n.Self += self; n.Calls += calls; n.Gc += gc;
            double[] f;
            if (!flat.TryGetValue(name, out f)) flat[name] = f = new double[4];
            f[0] += self; f[1] += calls; f[2] += total; f[3] += gc;
            Add(v, k, n, flat);
        }
    }

    static void Print(Node n, int depth, int frames, double min, int maxDepth, StringBuilder sb)
    {
        foreach (Node k in n.Kids.Values.OrderByDescending(x => x.Total))
        {
            if (k.Total / frames < min) continue;
            sb.AppendFormat("{0}{1:0.000} (self {2:0.000}) x{3:0.#} gc {4:0.0}K  {5}\n", new string(' ', depth * 2), k.Total / frames, k.Self / frames, k.Calls / frames, k.Gc / 1024 / frames, k.Name);
            if (depth < maxDepth) Print(k, depth + 1, frames, min, maxDepth, sb);
        }
    }

    public static void Run()
    {
        try
        {
            string[] a = Environment.GetCommandLineArgs();
            string dir = a[Array.IndexOf(a, "-captures") + 1];
            foreach (string raw in Directory.GetFiles(dir, "*.raw")) One(raw);
            EditorApplication.Exit(0);
        }
        catch (Exception e) { Debug.LogError("ANALYZE " + e); EditorApplication.Exit(1); }
    }

    static void One(string raw)
    {
        ProfilerDriver.ClearAllFrames();
        bool ok = ProfilerDriver.LoadProfile(raw.Substring(0, raw.Length - 4), false) || ProfilerDriver.LoadProfile(raw, false);
        int first = ProfilerDriver.firstFrameIndex + 3, last = ProfilerDriver.lastFrameIndex - 1;
        var sb = new StringBuilder();
        sb.AppendFormat("loaded={0} frames {1}..{2}\n", ok, first, last);
        var trees = new Dictionary<string, Node>(); var flats = new Dictionary<string, Dictionary<string, double[]>>();
        int frames = 0;
        for (int f = first; f <= last; f++)
        {
            bool any = false;
            for (int t = 0; t < 64; t++)
            {
                using (var v = ProfilerDriver.GetHierarchyFrameDataView(f, t, HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName, HierarchyFrameDataView.columnDontSort, false))
                {
                    if (v == null || !v.valid) break;
                    any = true;
                    string th = v.threadGroupName + "/" + (v.threadName ?? "").TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', ' ');
                    Node root; if (!trees.TryGetValue(th, out root)) { trees[th] = root = new Node(); flats[th] = new Dictionary<string, double[]>(); }
                    Add(v, v.GetRootItemID(), root, flats[th]);
                }
            }
            if (any) frames++;
        }
        sb.AppendLine("=== RENDERING (middle frame)\n" + ProfilerDriver.GetOverviewText(UnityEngine.Profiling.ProfilerArea.Rendering, (first + last) / 2));
        sb.AppendLine("=== PHYSICS\n" + ProfilerDriver.GetOverviewText(UnityEngine.Profiling.ProfilerArea.Physics, (first + last) / 2));
        foreach (var kv in trees)
        {
            bool main = kv.Key.Contains("Main Thread");
            sb.AppendFormat("\n=== TREE {0} (ms per frame, {1} frames)\n", kv.Key, frames);
            Print(kv.Value, 0, frames, main ? 0.03 : 0.05, main ? 14 : 6, sb);
            sb.AppendFormat("\n=== FLAT SELF {0}\n", kv.Key);
            foreach (var x in flats[kv.Key].OrderByDescending(x => x.Value[0]).Take(main ? 90 : 25))
                sb.AppendFormat("{0:0.000} x{1:0.#} total {2:0.000} gc {3:0.0}K  {4}\n", x.Value[0] / frames, x.Value[1] / frames, x.Value[2] / frames, x.Value[3] / 1024 / frames, x.Key);
        }
        File.WriteAllText(raw + ".txt", sb.ToString());
        Debug.Log("ANALYZED " + raw + " frames=" + frames);
    }
}
