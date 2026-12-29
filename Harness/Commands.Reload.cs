using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Hot reload spike (docs/ArchitectureReview.md, step 1): replace the running mod with a freshly built copy
    /// without restarting the game.
    ///
    /// Mono cannot unload assemblies, and a second assembly with the same name would bind to the first, so each
    /// generation is renamed with Mono.Cecil (SailwindVirtualCrew.g2, .g3, ...) and loaded from bytes, as BepInEx's
    /// ScriptEngine does. State crosses over through the mod's own save model (ModSaveIO), serialised by the old
    /// generation and bound to the new generation's types on the way back in.
    ///
    /// Everything here talks to the mod through reflection on the *current* generation's assembly. The harness's
    /// compiled scenarios and commands still bind to generation 1 (they reference the mod at compile time); see
    /// the hot-reload notes in docs/ValidationTooling.md.
    /// </summary>
    internal static partial class Commands
    {
        internal static Assembly ModAssembly = typeof(VirtualCrewManager).Assembly;
        internal static int ModGeneration = 1;
        /// <summary>The newest reloaded generation's renamed DLL on disk (eval compiles against it).</summary>
        internal static string ModDllPath;
        /// <summary>The newest reloaded generation's renamed core DLL on disk.</summary>
        internal static string CoreDllPath;
        internal const string CoreName = "SailwindVirtualCrew.Core";
        private static bool _resolverInstalled;

        private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static IEnumerator Reload(Args a, Reply r)
        {
            string mod = a.Str("mod", "crew");
            PeerMod peer = FindPeerMod(mod);
            if (peer != null)
                return ReloadPeerMod(peer, a, r);
            if (!string.Equals(mod, "crew", StringComparison.OrdinalIgnoreCase))
            {
                r.Error = "unknown mod '" + mod + "' (" + ReloadableMods + ")";
                return Enumerable.Empty<object>().GetEnumerator();
            }
            return ReloadCrew(a, r);
        }

        private static IEnumerator ReloadCrew(Args a, Reply r)
        {
            string path = a.Str("path");
            if (string.IsNullOrEmpty(path))
            {
                string repo = HarnessPlugin.Options.RepoDir;
                if (string.IsNullOrEmpty(repo)) { r.Error = "no 'path' and no -vcHarnessRepo to find the staged build"; yield break; }
                path = System.IO.Path.Combine(System.IO.Path.Combine(System.IO.Path.Combine(System.IO.Path.Combine(repo, ".harness"), "stage"), "mod"), "SailwindVirtualCrew.dll");
            }
            if (!File.Exists(path)) { r.Error = "no build at " + path; yield break; }
            if (!GameState.playing) { r.Error = "load a game first"; yield break; }

            var timings = new Dictionary<string, object>();
            float t0 = Time.realtimeSinceStartup;
            Assembly old = ModAssembly;
            int generation = NextGeneration(ModGeneration);

            // ---------------------------------------------------------------- load the new generation
            // Before the old one is touched: a build that can't be loaded must not cost the player the running mod.
            // Two assemblies (step 3): the core first, then the plugin with its reference to the core renamed to
            // match, so this generation's plugin binds to this generation's core. Nothing in them runs yet.
            string reloadDir = System.IO.Path.Combine(HarnessPlugin.Options.OutputDir, "reload");
            string renamedPath = System.IO.Path.Combine(reloadDir, "SailwindVirtualCrew.g" + generation + ".dll");
            string corePath = null;
            Assembly fresh;
            Type plugin;
            List<Type> bridges;
            var bridgeFailures = new List<string>();
            try
            {
                var references = new Dictionary<string, RenamedAssembly>();
                string coreSource = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path), CoreName + ".dll");
                RenamedAssembly core = null;
                if (File.Exists(coreSource))
                {
                    core = RenamedCopy(coreSource, CoreName + ".g" + generation);
                    references[CoreName] = core;
                }
                RenamedAssembly renamed = RenamedCopy(path, ModName + ".g" + generation, references);

                InstallResolver();
                if (core != null)
                {
                    corePath = System.IO.Path.Combine(reloadDir, core.Name + ".dll");
                    Load(core, corePath);
                }
                fresh = Load(renamed, renamedPath);
                plugin = fresh.GetType("SailwindVirtualCrew.Plugin", true);
                references[ModName] = renamed;
                bridges = LoadBridges(generation, references, reloadDir, bridgeFailures);
            }
            catch (Exception e)
            {
                r.Error = "could not load the new build: " + e.Message + " (nothing changed: the old generation is still running)";
                yield break;
            }
            timings["loadMs"] = Ms(t0);

            // ---------------------------------------------------------------- capture the old generation
            Type oldPlugin = old.GetType("SailwindVirtualCrew.Plugin", true);
            object oldInstance = oldPlugin.GetProperty("Instance", AnyStatic).GetValue(null, null);
            if (oldInstance == null) { r.Error = "the running generation has no Plugin.Instance"; yield break; }
            MethodInfo teardown = oldPlugin.GetMethod("Teardown", AnyInstance);
            if (teardown == null) { r.Error = "the running generation has no Plugin.Teardown (built before step 1?)"; yield break; }

            Type oldSaveIO = old.GetType("SailwindVirtualCrew.ModSaveIO", true);
            object before = StateDump.Of(oldSaveIO.GetMethod("Capture", AnyStatic).Invoke(null, null));
            byte[] state = (byte[])oldSaveIO.GetMethod("CaptureForReload", AnyStatic).Invoke(null, null);
            timings["captureMs"] = Ms(t0);

            // ---------------------------------------------------------------- tear it down
            var teardownReport = (List<string>)teardown.Invoke(oldInstance, null);
            yield return null; // Destroy() takes effect at the end of the frame
            yield return null;
            int leftovers = Resources.FindObjectsOfTypeAll<GameObject>().Count(g => g && g.scene.IsValid() && g.name.StartsWith("VC_", StringComparison.Ordinal));
            int leftoverComponents = Resources.FindObjectsOfTypeAll<MonoBehaviour>().Count(b => b && b.GetType().Assembly == old && b.gameObject.scene.IsValid());
            timings["teardownMs"] = Ms(t0);

            // ---------------------------------------------------------------- start the new generation
            ModDllPath = renamedPath;
            CoreDllPath = corePath ?? CoreDllPath;
            Eval.InvalidateReferences();
            plugin.GetField("Generation", AnyStatic).SetValue(null, generation);

            var host = new GameObject("VC_PluginHost_g" + generation);
            Object.DontDestroyOnLoad(host);
            host.AddComponent(plugin); // Awake: config, patches, runtime
            // Before the restore, as in a normal start: what they register is there when the save is read.
            List<string> bridgesStarted = StartBridges(generation, bridges, bridgeFailures);

            // Restore before the new generation's first frame, as a game load does: its update loop would otherwise
            // scan the vessel with empty data first, and keep those empty sail groups.
            Type saveIO = fresh.GetType("SailwindVirtualCrew.ModSaveIO", true);
            saveIO.GetMethod("RestoreAfterReload", AnyStatic).Invoke(null, new object[] { state });
            timings["startMs"] = Ms(t0);
            ModAssembly = fresh;
            ModGeneration = generation;

            // The vessel scan runs from the runtime's update loop.
            float settleUntil = Time.realtimeSinceStartup + a.Float("settleSec", 3f);
            while (Time.realtimeSinceStartup < settleUntil) yield return null;
            timings["totalMs"] = Ms(t0);

            object after = StateDump.Of(saveIO.GetMethod("Capture", AnyStatic).Invoke(null, null));
            StateDump.DropInactivePilotingOrder(before);
            StateDump.DropInactivePilotingOrder(after);
            List<string> diffs = StateDump.Diff(before, after, a.Str("ignore", "windowPositions,windowVisibility").Split(','));
            var patchFailures = (IList)plugin.GetField("PatchFailures", AnyStatic).GetValue(null);

            r.Result = new Dictionary<string, object>
            {
                { "generation", generation },
                { "assembly", fresh.FullName },
                { "source", path },
                { "teardown", teardownReport },
                { "leftoverVcObjects", leftovers },
                { "leftoverOldComponents", leftoverComponents },
                { "patchFailures", patchFailures.Cast<object>().Select(o => o.ToString()).ToList() },
                { "bridges", bridgesStarted },
                { "bridgeFailures", bridgeFailures },
                { "cutOffUntilRelaunch", CutOffMods() },
                { "stateDiffs", diffs },
                { "stateEqual", diffs.Count == 0 },
                { "timings", timings },
            };
        }

        private static double Ms(float since) => Math.Round((Time.realtimeSinceStartup - since) * 1000.0, 1);

        /// <summary>
        /// Assemblies loaded from bytes are not found by name; snippets compiled against a reloaded generation
        /// reference it by name, so resolve the mod's generations from what is loaded.
        /// </summary>
        private static void InstallResolver()
        {
            if (_resolverInstalled) return;
            _resolverInstalled = true;
            AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
            {
                string name = new AssemblyName(e.Name).Name;
                // SailwindVirtualCrew.g3, SailwindVirtualCrew.Core.g3, ...
                if (!name.StartsWith("SailwindVirtualCrew", StringComparison.Ordinal) || !name.Contains(".g")) return null;
                return AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x => x.GetName().Name == name);
            };
        }

        // The number used by the last attempt (of any mod): a failed one may have left its assemblies loaded, and the
        // next must not share their names.
        private static int _lastGeneration;

        /// <summary>A generation number no earlier attempt used.</summary>
        internal static int NextGeneration(int running) => _lastGeneration = Math.Max(running, _lastGeneration) + 1;

        /// <summary>A build under a unique name for this generation; see <see cref="AssemblyRenamer"/>.</summary>
        internal static RenamedAssembly RenamedCopy(string path, string newName, Dictionary<string, RenamedAssembly> references = null) =>
            new RenamedAssembly(newName, AssemblyRenamer.Rename(path, newName, references));

        /// <summary>Loads a renamed build from bytes, and writes it to disk for eval to compile against.</summary>
        internal static Assembly Load(RenamedAssembly renamed, string writeTo)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(writeTo));
            File.WriteAllBytes(writeTo, renamed.Bytes);
            return Assembly.Load(renamed.Bytes);
        }
    }

    /// <summary>
    /// A generation-independent view of an object graph (the mod's save model): public and private fields as
    /// nested dictionaries and lists, so two generations' captures compare without their types.
    /// </summary>
    internal static class StateDump
    {
        internal static object Of(object value, int depth = 0)
        {
            if (value == null) return null;
            if (depth > 12) return "<depth>";
            Type t = value.GetType();
            if (value is string || t.IsPrimitive) return value is float f ? Math.Round(f, 4) : value is double d ? Math.Round(d, 6) : value;
            if (t.IsEnum) return value.ToString();
            if (value is IDictionary dict)
            {
                var o = new SortedDictionary<string, object>(StringComparer.Ordinal);
                foreach (DictionaryEntry e in dict) o[Convert.ToString(e.Key, CultureInfo.InvariantCulture)] = Of(e.Value, depth + 1);
                return o;
            }
            if (value is IEnumerable list) return list.Cast<object>().Select(x => Of(x, depth + 1)).ToList();
            var fields = new SortedDictionary<string, object>(StringComparer.Ordinal);
            for (Type c = t; c != null && c != typeof(object); c = c.BaseType)
                foreach (FieldInfo field in c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (!field.IsNotSerialized && !fields.ContainsKey(field.Name))
                        fields[field.Name] = Of(field.GetValue(value), depth + 1);
            return fields;
        }

        /// <summary>
        /// Loading resets a piloting order the player had not selected (PilotingWindow.RestorePilotingSaveData), so
        /// stale destination and heading fields are cleared by any load, reload or not. Drop them when inactive.
        /// </summary>
        internal static void DropInactivePilotingOrder(object dump)
        {
            if (!(dump is IDictionary<string, object> root) || !root.TryGetValue("piloting", out object p) || !(p is IDictionary<string, object> piloting))
                return;
            if (piloting.TryGetValue("hasPlayerSelection", out object selected) && Equals(selected, false))
                foreach (string key in piloting.Keys.Where(k => k.StartsWith("destination", StringComparison.Ordinal) || k.StartsWith("playerSelected", StringComparison.Ordinal)).ToList())
                    piloting.Remove(key);
        }

        internal static List<string> Diff(object a, object b, IEnumerable<string> ignore)
        {
            var diffs = new List<string>();
            var skip = new HashSet<string>(ignore.Where(s => !string.IsNullOrEmpty(s)));
            Walk("", a, b, diffs, skip);
            return diffs;
        }

        private static void Walk(string path, object a, object b, List<string> diffs, HashSet<string> skip)
        {
            if (diffs.Count >= 50) return;
            if (a is IDictionary<string, object> da && b is IDictionary<string, object> db)
            {
                foreach (string k in da.Keys.Union(db.Keys))
                {
                    if (skip.Contains(k)) continue;
                    string p = path.Length == 0 ? k : path + "." + k;
                    if (!da.ContainsKey(k)) diffs.Add(p + ": only after");
                    else if (!db.ContainsKey(k)) diffs.Add(p + ": only before");
                    else Walk(p, da[k], db[k], diffs, skip);
                }
                return;
            }
            if (a is List<object> la && b is List<object> lb)
            {
                if (la.Count != lb.Count) { diffs.Add(path + ": " + la.Count + " items before, " + lb.Count + " after"); return; }
                for (int i = 0; i < la.Count; i++) Walk(path + "[" + i + "]", la[i], lb[i], diffs, skip);
                return;
            }
            if (!Equals(a, b)) diffs.Add(path + ": " + Show(a) + " -> " + Show(b));
        }

        private static string Show(object v) => v == null ? "null" : v is IDictionary<string, object> || v is List<object> ? "<" + v.GetType().Name + ">" : Convert.ToString(v, CultureInfo.InvariantCulture);
    }
}
