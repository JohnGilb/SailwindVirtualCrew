using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Hot reload for the companion plugins kept in peer repositories (reload {mod:'zorkfixes'|'lanterntweaks'|'sailwindperformance'}), the
    /// same way as the crew mod: tear the running generation down through its Plugin.Teardown, rename the new build
    /// per generation with Mono.Cecil (ZorkFixes.g2, .g3, ...), load it from bytes and add its Plugin to a new host
    /// object. These plugins keep no state between saves, so nothing is carried across.
    ///
    /// A peer plugin needs: a Plugin class in its root namespace with a static Instance property, an internal
    /// List&lt;string&gt; Teardown() that unpatches and destroys itself, a static int Generation field and a static
    /// PatchFailures list. Add it to <see cref="PeerMods"/> here and to PEER_MODS in tools/harness/lib.mjs.
    /// </summary>
    internal static partial class Commands
    {
        internal sealed class PeerMod
        {
            public string Key;        // reload {mod:Key}; also the stage folder name
            public string Id;         // BepInPlugin GUID
            public string Name;       // assembly name, and the root namespace holding Plugin
            public string HostPrefix; // host GameObject name, + generation
            public Assembly Assembly; // the running generation; null until first looked up through BepInEx
            public int Generation = 1;
        }

        internal static readonly PeerMod[] PeerMods =
        {
            new PeerMod { Key = "zorkfixes", Id = "com.johngilb.zorkfixes", Name = "ZorkFixes", HostPrefix = "ZF_PluginHost_g" },
            new PeerMod { Key = "lanterntweaks", Id = "com.johngilb.lanterntweaks", Name = "LanternTweaks", HostPrefix = "LT_PluginHost_g" },
            new PeerMod { Key = "sailwindperformance", Id = "com.johngilb.sailwindperformance", Name = "SailwindPerformance", HostPrefix = "SP_PluginHost_g" },
        };

        internal static PeerMod FindPeerMod(string key) =>
            PeerMods.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase));

        internal static string ReloadableMods => "crew, " + string.Join(", ", PeerMods.Select(m => m.Key).ToArray());

        private static IEnumerator ReloadPeerMod(PeerMod mod, Args a, Reply r)
        {
            string path = a.Str("path");
            if (string.IsNullOrEmpty(path))
            {
                string repo = HarnessPlugin.Options.RepoDir;
                if (string.IsNullOrEmpty(repo)) { r.Error = "no 'path' and no -vcHarnessRepo to find the staged build"; yield break; }
                path = System.IO.Path.Combine(System.IO.Path.Combine(System.IO.Path.Combine(System.IO.Path.Combine(repo, ".harness"), "stage"), mod.Key), mod.Name + ".dll");
            }
            if (!File.Exists(path)) { r.Error = "no build at " + path; yield break; }

            Assembly old = mod.Assembly;
            if (old == null)
            {
                if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(mod.Id, out var info) || info.Instance == null)
                { r.Error = mod.Name + " is not loaded (deploy it and relaunch once)"; yield break; }
                old = info.Instance.GetType().Assembly;
            }

            var timings = new Dictionary<string, object>();
            float t0 = Time.realtimeSinceStartup;
            int generation = NextGeneration(mod.Generation);
            string pluginType = mod.Name + ".Plugin";

            // ---------------------------------------------------------------- tear the old generation down
            Type oldPlugin = old.GetType(pluginType, true);
            object oldInstance = oldPlugin.GetProperty("Instance", AnyStatic).GetValue(null, null);
            if (oldInstance == null) { r.Error = "the running " + mod.Name + " generation has no Plugin.Instance"; yield break; }
            MethodInfo teardown = oldPlugin.GetMethod("Teardown", AnyInstance);
            if (teardown == null) { r.Error = "the running " + mod.Name + " has no Plugin.Teardown (built before hot reload support; relaunch once)"; yield break; }

            // Loaded before the old generation goes: a build that can't be loaded must not cost the running one.
            string renamedPath = System.IO.Path.Combine(System.IO.Path.Combine(HarnessPlugin.Options.OutputDir, "reload"), mod.Name + ".g" + generation + ".dll");
            Assembly fresh;
            Type plugin;
            try
            {
                fresh = Load(RenamedCopy(path, mod.Name + ".g" + generation), renamedPath);
                plugin = fresh.GetType(pluginType, true);
            }
            catch (Exception e)
            {
                r.Error = "could not load the new " + mod.Name + " build: " + e.Message + " (nothing changed: the old generation is still running)";
                yield break;
            }

            var teardownReport = (List<string>)teardown.Invoke(oldInstance, null);
            yield return null; // Destroy() takes effect at the end of the frame
            yield return null;
            int leftoverComponents = Resources.FindObjectsOfTypeAll<MonoBehaviour>().Count(b => b && b.GetType().Assembly == old && b.gameObject.scene.IsValid());
            timings["teardownMs"] = Ms(t0);

            // ---------------------------------------------------------------- start the new generation
            plugin.GetField("Generation", AnyStatic)?.SetValue(null, generation);

            var host = new GameObject(mod.HostPrefix + generation);
            Object.DontDestroyOnLoad(host);
            host.AddComponent(plugin); // Awake: config, patches
            mod.Assembly = fresh;
            mod.Generation = generation;

            float settleUntil = Time.realtimeSinceStartup + a.Float("settleSec", 0.5f);
            while (Time.realtimeSinceStartup < settleUntil) yield return null;
            timings["totalMs"] = Ms(t0);

            var patchFailures = plugin.GetField("PatchFailures", AnyStatic)?.GetValue(null) as IList;
            r.Result = new Dictionary<string, object>
            {
                { "mod", mod.Name },
                { "generation", generation },
                { "assembly", fresh.FullName },
                { "source", path },
                { "teardown", teardownReport },
                { "leftoverOldComponents", leftoverComponents },
                { "patchFailures", patchFailures?.Cast<object>().Select(o => o.ToString()).ToList() ?? new List<string>() },
                { "patchedMethods", CountPatches(mod.Id) },
                { "timings", timings },
            };
        }

        private static int CountPatches(string owner) =>
            HarmonyLib.Harmony.GetAllPatchedMethods().Count(m =>
            {
                var info = HarmonyLib.Harmony.GetPatchInfo(m);
                return info != null && info.Owners.Any(o => o == owner || o.StartsWith(owner + ".")); // a mod may use an id per feature
            });
    }
}
