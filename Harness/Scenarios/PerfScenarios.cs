using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // Performance scenarios: node tools/harness/vc-harness.mjs run --tag perf
    //
    // Target (docs/ArchitectureReview.md, Decisions): 60+ FPS with every window open on the developer's
    // large-crew, large-ship save. Until the post-1.0 performance pass sets per-system budgets, these
    // scenarios record a baseline and fail only on a regression against it. The baseline lives in
    // Harness/Baselines/<scenario>.json; when it is missing, the run's perf.json is the candidate to copy there.

    [Scenario("perf.every_window_open", "at_sea_crewed", Tags = "perf", Fresh = true)]
    public sealed class EveryWindowOpen : Scenario
    {
        public override string Description => "Sailing with the 17-crew dhow under way: mod CPU time, allocations and frame rate with every window closed, then with every player window open.";
        public override float TimeoutSec => 420f;

        private const float MeasureSeconds = 15f;

        // Player windows: the Window Launcher's list without the developer tools, plus the windows opened from
        // inside other windows that make sense without a selection.
        private static readonly string[] PlayerWindows =
        {
            "CrewWindow", "SailGroupsWindow", "WorkRequestsWindow", "NavigatorWindow", "NavigatorMapWindow",
            "QuartermasterWindow", "SupercargoWindow", "StewardWindow", "FirstOfficerWindow", "StandingOrdersWindow",
            "PilotingWindow", "SkullingWindow", "CrewRosterWindow", "LookoutWindow", "FavoriteActionsWindow",
            "NavigatorShipLogWindow", "FlotillaWindow",
        };

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            var opts = HarnessPlugin.Options;
            int savedFps = opts.TargetFps;
            string savedWindowMode = opts.WindowMode;

            // ---------------------------------------------------------------- workload
            s.Step("crew to work: everyone awake, sails up, pilot and lookout posted");
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            yield return s.Seconds(2f);
            s.Note("crew", mgr.Crew.Count);

            var sails = mgr.AllSails.Where(x => x.getRealSail() != null && x.getHalyardWinch() != null).ToList();
            var orders = new List<SailWorkTask>();
            foreach (var sail in sails)
            {
                var req = new SailWorkTask(sail, "Halyard raise", new WinchTarget(sail.getHalyardWinch(), 1f));
                mgr.AddWorkRequest(req);
                if (mgr.SailWorkTasks.Contains(req)) orders.Add(req);
            }
            Crewman pilot = mgr.Crew.FirstOrDefault(c => c.Role == ShipRole.Pilot);
            if (pilot != null) mgr.StartPilot(pilot);
            Crewman lookout = mgr.Crew.FirstOrDefault(c => c.Role == ShipRole.Lookout);
            if (lookout != null) mgr.StartLookout(lookout);
            yield return s.WaitUntil(() => orders.All(o => o.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished || !mgr.SailWorkTasks.Contains(o)),
                120f, "sails raised", timeScale: 3f);
            s.Note("sailsRaised", orders.Count);
            s.Note("pilot", pilot != null ? pilot.Name : "(none)");
            s.Note("lookout", lookout != null ? lookout.Name : "(none)");

            // ---------------------------------------------------------------- measuring conditions
            s.Step("uncap the frame rate and show the window (bottom of the z-order, never focused)");
            // Minimized players skip rendering, which would hide the cost of drawing windows.
            yield return s.Cmd("window", new { mode = "bottom" });
            opts.TargetFps = -1;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            SetAllWindows(false);
            s.Note("resolution", Screen.width + "x" + Screen.height);
            s.Note("modLayerVisible", WindowLayoutVisible());

            ModProfiler.Start();
            s.Note("profiledCallbacks", ModProfiler.PatchedMethods);
            if (ModProfiler.PatchErrors.Count > 0) s.Note("profilerPatchErrors", ModProfiler.PatchErrors.ToList());

            var phases = new Dictionary<string, object>();
            try
            {
                // ------------------------------------------------------------ windows closed
                s.Step("measure " + MeasureSeconds + " s with every window closed");
                yield return s.Seconds(3f); // settle after the window mode change
                var closed = new PhaseResult();
                yield return Measure(closed);
                phases["closed"] = closed.ToJson();

                // ------------------------------------------------------------ windows open
                s.Step("open every player window");
                List<string> opened = SetAllWindows(true);
                OpenAppearanceWindow(mgr);
                s.Note("windowsOpened", opened);
                s.Require(Equals(WindowLayoutVisible(), true), "the mod's window layer is visible");
                yield return s.Seconds(3f);
                yield return s.Cmd("screenshot", new { name = "every-window-open", ui = true });

                s.Step("measure " + MeasureSeconds + " s with every window open");
                var open = new PhaseResult();
                yield return Measure(open);
                phases["open"] = open.ToJson();
                SetAllWindows(false);
                CloseAppearanceWindow();

                // ------------------------------------------------------------ results
                s.Step("results");
                s.Note("closed", closed.Summary());
                s.Note("open", open.Summary());
                s.Note("topCallbacksOpen", open.Top.Take(12).Select(e => e.Name + " " + ModProfiler.Ms(e.Ticks / Math.Max(1, open.Frames)).ToString("F3")
                    + " ms/frame, " + (e.AllocBytes / 1024.0 / Math.Max(1, open.Frames)).ToString("F1") + " KB/frame, " + e.Calls + " calls").ToList());

                var result = new Dictionary<string, object>
                {
                    { "scenario", s.Name },
                    { "fixture", "at_sea_crewed" },
                    { "capturedAt", DateTime.UtcNow.ToString("o") },
                    { "resolution", Screen.width + "x" + Screen.height },
                    { "crew", mgr.Crew.Count },
                    { "phases", phases },
                };
                string perfPath = Path.Combine(s.Dir, "perf.json");
                File.WriteAllText(perfPath, MiniJson.Write(result));
                s.Note("perfJson", perfPath);

                CompareWithBaseline(s, closed, open);
                CheckUiBudget(s, closed, open);

                // The target is 60+ FPS with every window open; tracked, not enforced, until the performance pass.
                s.KnownIssue(open.MeanFps < 60.0, "below 60 FPS with every window open (mean " + open.MeanFps.ToString("F1") + ", p95 frame "
                    + open.P95FrameMs.ToString("F1") + " ms)");
            }
            finally
            {
                ModProfiler.Stop();
                opts.TargetFps = savedFps;
                Application.targetFrameRate = savedFps;
            }

            yield return s.Cmd("window", new { mode = savedWindowMode });
            if (pilot != null) mgr.StopPilot();
            if (lookout != null) mgr.StopLookout();
        }

        // ------------------------------------------------------------------ measurement

        private sealed class PhaseResult
        {
            public int Frames;
            public double MeanFps;
            public double MeanFrameMs, P50FrameMs, P95FrameMs, P99FrameMs, MaxFrameMs;
            public double MeanModMs, P95ModMs, MaxModMs;
            public double MeanAllocKb;
            public int GcCollections;
            public List<ModProfiler.Entry> Top = new List<ModProfiler.Entry>();

            public string Summary() =>
                MeanFps.ToString("F1") + " FPS (frame mean " + MeanFrameMs.ToString("F2") + " / p95 " + P95FrameMs.ToString("F2") + " / max "
                + MaxFrameMs.ToString("F1") + " ms); mod " + MeanModMs.ToString("F3") + " ms/frame (p95 " + P95ModMs.ToString("F3") + ", max "
                + MaxModMs.ToString("F2") + "); alloc " + MeanAllocKb.ToString("F1") + " KB/frame; " + GcCollections + " GCs";

            public Dictionary<string, object> ToJson() => new Dictionary<string, object>
            {
                { "frames", Frames }, { "meanFps", R(MeanFps) },
                { "frameMs", new Dictionary<string, object> { { "mean", R(MeanFrameMs) }, { "p50", R(P50FrameMs) }, { "p95", R(P95FrameMs) }, { "p99", R(P99FrameMs) }, { "max", R(MaxFrameMs) } } },
                { "modMs", new Dictionary<string, object> { { "mean", R(MeanModMs) }, { "p95", R(P95ModMs) }, { "max", R(MaxModMs) } } },
                { "modAllocKbPerFrame", R(MeanAllocKb) },
                { "gcCollections", GcCollections },
                { "callbacks", Top.Select(e => (object)new Dictionary<string, object>
                    {
                        { "name", e.Name },
                        { "msPerFrame", R(ModProfiler.Ms(e.Ticks) / Math.Max(1, Frames)) },
                        { "allocKbPerFrame", R(e.AllocBytes / 1024.0 / Math.Max(1, Frames)) },
                        { "calls", e.Calls },
                    }).ToList() },
            };

            private static double R(double v) => Math.Round(v, 4);
        }

        private static IEnumerator Measure(PhaseResult r)
        {
            ModProfiler.Reset();
            int gc0 = GC.CollectionCount(0);
            var frames = new List<double>(2048);
            float end = Time.realtimeSinceStartup + MeasureSeconds;
            yield return null; // skip the partial frame
            while (Time.realtimeSinceStartup < end)
            {
                frames.Add(Time.unscaledDeltaTime * 1000.0);
                yield return null;
            }
            ModProfiler.FlushFrame();

            frames.Sort();
            r.Frames = frames.Count;
            r.MeanFrameMs = frames.Count > 0 ? frames.Average() : 0;
            r.MeanFps = r.MeanFrameMs > 0 ? 1000.0 / r.MeanFrameMs : 0;
            r.P50FrameMs = Pct(frames, 0.50);
            r.P95FrameMs = Pct(frames, 0.95);
            r.P99FrameMs = Pct(frames, 0.99);
            r.MaxFrameMs = frames.Count > 0 ? frames[frames.Count - 1] : 0;

            // Frames in which no mod callback ran count as zero.
            var mod = ModProfiler.FrameModMs.ToList();
            while (mod.Count < frames.Count) mod.Add(0);
            mod.Sort();
            r.MeanModMs = mod.Count > 0 ? mod.Average() : 0;
            r.P95ModMs = Pct(mod, 0.95);
            r.MaxModMs = mod.Count > 0 ? mod[mod.Count - 1] : 0;
            r.MeanAllocKb = ModProfiler.FrameAllocKb.Count > 0 ? ModProfiler.FrameAllocKb.Sum() / Math.Max(1, frames.Count) : 0;
            r.GcCollections = GC.CollectionCount(0) - gc0;
            r.Top = ModProfiler.Snapshot();
        }

        private static double Pct(List<double> sorted, double p) =>
            sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Floor(p * (sorted.Count - 1) + 0.5))];

        private static void CompareWithBaseline(ScenarioContext s, PhaseResult closed, PhaseResult open)
        {
            string repo = HarnessPlugin.Options.RepoDir;
            if (string.IsNullOrEmpty(repo)) { s.Note("baseline", "unknown repo directory (-vcHarnessRepo not passed)"); return; }
            string path = Path.Combine(Path.Combine(Path.Combine(repo, "Harness"), "Baselines"), s.Name + ".json");
            if (!File.Exists(path)) { s.Note("baseline", "none at " + path + "; copy this run's perf.json there to set it"); return; }

            var baseline = MiniJson.Parse(File.ReadAllText(path)) as Dictionary<string, object>;
            var basePhases = baseline != null && baseline.TryGetValue("phases", out object p) ? p as Dictionary<string, object> : null;
            s.Note("baseline", path);
            foreach (var pair in new[] { new KeyValuePair<string, PhaseResult>("closed", closed), new KeyValuePair<string, PhaseResult>("open", open) })
            {
                double? baseMod = Num(basePhases, pair.Key, "modMs", "mean");
                double? baseAlloc = Num(basePhases, pair.Key, "modAllocKbPerFrame");
                if (baseMod.HasValue)
                {
                    // Mod CPU time is stable enough to guard; frame rate depends on the machine and what else runs.
                    double limit = baseMod.Value * 1.5 + 0.25;
                    s.Check(pair.Value.MeanModMs <= limit, pair.Key + ": mod time " + pair.Value.MeanModMs.ToString("F3") + " ms/frame within 1.5x + 0.25 ms of baseline "
                        + baseMod.Value.ToString("F3") + " (limit " + limit.ToString("F3") + ")");
                }
                if (baseAlloc.HasValue)
                {
                    double limit = baseAlloc.Value * 1.5 + 1.0;
                    s.Check(pair.Value.MeanAllocKb <= limit, pair.Key + ": mod allocation " + pair.Value.MeanAllocKb.ToString("F1") + " KB/frame within 1.5x + 1 KB of baseline "
                        + baseAlloc.Value.ToString("F1") + " (limit " + limit.ToString("F1") + ")");
                }
            }
        }

        // The UI budget (docs/ArchitectureReview.md, step 10): with every window open and nothing much changing, the
        // windows add little to the mod's time and allocation. The appearance window's 3D preview is a render of a
        // crewman, not window work, so it is left out.
        private const double UiBudgetMs = 1.0;
        private const double UiBudgetAllocKb = 2.0;

        private static void CheckUiBudget(ScenarioContext s, PhaseResult closed, PhaseResult open)
        {
            double previewMs = open.Top.Where(e => e.Name.StartsWith("CrewPreviewStudio", StringComparison.Ordinal))
                .Sum(e => ModProfiler.Ms(e.Ticks)) / Math.Max(1, open.Frames);
            double uiMs = open.MeanModMs - closed.MeanModMs - previewMs;
            double uiAlloc = open.MeanAllocKb - closed.MeanAllocKb;
            s.Note("uiMsPerFrame", Math.Round(uiMs, 3));
            s.Note("uiAllocKbPerFrame", Math.Round(uiAlloc, 2));
            s.Check(uiMs <= UiBudgetMs, "every window open adds " + uiMs.ToString("F3") + " ms/frame (budget " + UiBudgetMs + ", preview render excluded)");
            s.Check(uiAlloc <= UiBudgetAllocKb, "every window open adds " + uiAlloc.ToString("F2") + " KB/frame of allocation (budget " + UiBudgetAllocKb + ")");
        }

        private static double? Num(Dictionary<string, object> root, params string[] path)
        {
            object cur = root;
            foreach (string key in path)
            {
                if (!(cur is Dictionary<string, object> d) || !d.TryGetValue(key, out cur)) return null;
            }
            if (cur is double dv) return dv;
            if (cur is long lv) return lv;
            if (cur is int iv) return iv;
            return null;
        }

        // ------------------------------------------------------------------ windows

        private static readonly BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static List<string> SetAllWindows(bool visible)
        {
            // Windows draw only while the mod's window layer is shown (the B key); without it OnGUI returns early.
            SetModLayerVisible(visible);
            var done = new List<string>();
            Assembly mod = typeof(VirtualCrewManager).Assembly;
            foreach (string name in PlayerWindows)
            {
                Type t = mod.GetType("SailwindVirtualCrew." + name);
                Component c = t != null ? UnityEngine.Object.FindObjectOfType(t) as Component : null;
                if (c == null) continue;
                MethodInfo setVisible = t.GetMethod("SetVisible", InstanceFlags, null, new[] { typeof(bool) }, null);
                if (setVisible != null) setVisible.Invoke(c, new object[] { visible });
                else
                {
                    FieldInfo f = t.GetField("showWindow", InstanceFlags);
                    if (f == null || f.FieldType != typeof(bool)) continue;
                    f.SetValue(c, visible);
                }
                done.Add(name);
            }
            return done;
        }

        private static void OpenAppearanceWindow(VirtualCrewManager mgr)
        {
            var w = UnityEngine.Object.FindObjectOfType<CrewAppearanceWindow>();
            if (w != null && mgr.Crew.Count > 0) w.Open(mgr.Crew[0]);
        }

        private static void CloseAppearanceWindow()
        {
            var w = UnityEngine.Object.FindObjectOfType<CrewAppearanceWindow>();
            FieldInfo f = typeof(CrewAppearanceWindow).GetField("showWindow", InstanceFlags);
            if (w != null && f != null) f.SetValue(w, false);
        }

        internal static void SetModLayerVisible(bool visible)
        {
            Type t = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.WindowLayoutUtility");
            FieldInfo f = t?.GetField("_modLayerVisible", BindingFlags.Static | BindingFlags.NonPublic);
            if (f == null) throw new ScenarioFailed("WindowLayoutUtility._modLayerVisible not found");
            f.SetValue(null, visible);
        }

        private static object WindowLayoutVisible()
        {
            Type t = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.WindowLayoutUtility");
            PropertyInfo p = t?.GetProperty("ModLayerVisible", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            return p != null ? p.GetValue(null, null) : "unknown";
        }
    }
}
