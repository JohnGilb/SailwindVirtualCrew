public static class Prof
{
    public sealed class M { public string Asm, Name; public long Self; public int Hits; }
    static readonly Dictionary<System.Reflection.MethodBase, M> Map = new Dictionary<System.Reflection.MethodBase, M>();
    static readonly long[] Start = new long[512], Child = new long[512]; static readonly M[] Who = new M[512];
    static int _depth, _frame, _thread;
    public static int Failed;
    [HarmonyPriority(Priority.First)]
    public static void Pre(System.Reflection.MethodBase __originalMethod, out int __state)
    {
        __state = -1;
        if (System.Threading.Thread.CurrentThread.ManagedThreadId != _thread) return;
        if (_frame != Time.frameCount) { _frame = Time.frameCount; _depth = 0; }
        M m; if (_depth >= 500 || !Map.TryGetValue(__originalMethod, out m)) return;
        __state = _depth; Who[_depth] = m; Child[_depth] = 0; Start[_depth++] = System.Diagnostics.Stopwatch.GetTimestamp();
    }
    [HarmonyPriority(Priority.Last)]
    public static void Post(int __state)
    {
        if (__state < 0 || __state >= _depth) return;
        long t = System.Diagnostics.Stopwatch.GetTimestamp() - Start[__state]; _depth = __state;
        Who[__state].Self += t - Child[__state]; Who[__state].Hits++;
        if (__state > 0) Child[__state - 1] += t;
    }
    static readonly string[] Messages = { "Update", "LateUpdate", "FixedUpdate", "OnGUI", "OnPreRender", "OnPostRender", "OnPreCull", "OnWillRenderObject", "OnRenderImage", "OnTriggerStay", "OnCollisionStay" };
    public static IEnumerator Run(float seconds)
    {
        _thread = System.Threading.Thread.CurrentThread.ManagedThreadId;
        var h = new Harmony("perf.modprof");
        var methods = new HashSet<System.Reflection.MethodBase>();
        var all = AccessTools.all | System.Reflection.BindingFlags.DeclaredOnly;
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            string an = a.GetName().Name;
            if (an.StartsWith("Unity") || an.StartsWith("System") || an.StartsWith("mscorlib") || an.StartsWith("VCHarnessSnippet")) continue;
            foreach (var t in AccessTools.GetTypesFromAssembly(a))
                if (typeof(MonoBehaviour).IsAssignableFrom(t) && !t.ContainsGenericParameters)
                    foreach (string n in Messages) { var m = t.GetMethods(all).FirstOrDefault(x => x.Name == n); if (m != null && !m.IsAbstract) methods.Add(m); }
        }
        foreach (var o in Harmony.GetAllPatchedMethods().ToList())
        {
            var i = Harmony.GetPatchInfo(o); if (i == null) continue;
            foreach (var p in i.Prefixes.Concat(i.Postfixes).Concat(i.Finalizers)) if (p.PatchMethod != null && !(p.PatchMethod is System.Reflection.Emit.DynamicMethod)) methods.Add(p.PatchMethod);
        }
        var pre = new HarmonyMethod(typeof(Prof), "Pre"); var post = new HarmonyMethod(typeof(Prof), "Post");
        foreach (var m in methods)
        {
            if (m.DeclaringType == null || m.DeclaringType == typeof(Prof)) continue;
            Map[m] = new M { Asm = m.DeclaringType.Assembly.GetName().Name, Name = m.DeclaringType.Name + "." + m.Name };
            try { h.Patch(m, pre, post); } catch (Exception) { Failed++; Map.Remove(m); }
        }
        yield return H.Seconds(2f);
        foreach (var m in Map.Values) { m.Self = 0; m.Hits = 0; }
        int f0 = Time.frameCount; yield return H.Seconds(seconds); int f = Math.Max(1, Time.frameCount - f0);
        double k = 1000.0 / System.Diagnostics.Stopwatch.Frequency / f;
        var rows = Map.Values.Select(m => new { m.Asm, m.Name, Ms = m.Self * k, H = m.Hits / (double)f }).ToList();
        H.Result = "frames " + f + " fps " + (f / seconds).ToString("0") + " patched " + Map.Count + " failed " + Failed + "\nBY ASSEMBLY\n"
            + string.Join("\n", rows.GroupBy(r => r.Asm).Select(g => new { g.Key, Ms = g.Sum(r => r.Ms), H = g.Sum(r => r.H) }).OrderByDescending(g => g.Ms).Take(40).Select(g => g.Ms.ToString("0.000") + " x" + g.H.ToString("0") + " " + g.Key).ToArray())
            + "\nBY METHOD\n" + string.Join("\n", rows.OrderByDescending(r => r.Ms).Take(70).Select(r => r.Ms.ToString("0.000") + " x" + r.H.ToString("0.0") + " " + r.Asm + " " + r.Name).ToArray());
        h.UnpatchSelf();
    }
}
