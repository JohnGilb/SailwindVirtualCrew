using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// A crew reload leaves mods built on the Crew API registered with the old generation. Our own bridges go along: the
    /// installed DLL again, renamed and bound to the new generation. They hold no patches or state, only what they
    /// register, which goes with the old generation; so nothing is torn down. Any other mod left behind is named.
    /// </summary>
    internal static partial class Commands
    {
        /// <summary>BepInPlugin GUIDs. A bridge must do all its work through the Crew API in Awake: no patches, no saved state.</summary>
        internal static readonly string[] Bridges = { "com.johngilb.realisticskiescrew", "com.johngilb.climatecrew" };

        private const string ModName = "SailwindVirtualCrew";
        private static readonly List<GameObject> BridgeHosts = new List<GameObject>();

        /// <summary>
        /// Loads a copy of each installed bridge for this generation; the types to add once it is running. One that fails is
        /// noted in <paramref name="failed"/> and doesn't stop the reload.
        /// </summary>
        private static List<Type> LoadBridges(int generation, Dictionary<string, RenamedAssembly> crew, string reloadDir, List<string> failed)
        {
            var plugins = new List<Type>();
            foreach (string id in Bridges)
            {
                if (!Chainloader.PluginInfos.TryGetValue(id, out var info) || !info.Instance)
                    continue;
                try
                {
                    Type type = info.Instance.GetType();
                    string name = type.Assembly.GetName().Name + ".g" + generation;
                    Assembly fresh = Load(RenamedCopy(info.Location, name, crew), System.IO.Path.Combine(reloadDir, name + ".dll"));
                    plugins.Add(fresh.GetType(type.FullName, true));
                }
                catch (Exception e)
                {
                    failed.Add(id + ": " + e.Message);
                }
            }
            return plugins;
        }

        /// <summary>Starts them, in place of the last reload's. The names of those now running.</summary>
        private static List<string> StartBridges(int generation, List<Type> plugins, List<string> failed)
        {
            foreach (GameObject old in BridgeHosts)
                if (old) Object.Destroy(old);
            BridgeHosts.Clear();

            var started = new List<string>();
            foreach (Type plugin in plugins)
            {
                string name = plugin.Assembly.GetName().Name;
                var host = new GameObject(name + "_PluginHost");
                Object.DontDestroyOnLoad(host);
                BridgeHosts.Add(host);
                // Unity logs an exception in Awake rather than throwing it; a constructor's gives no component.
                if (host.AddComponent(plugin)) started.Add(name);
                else failed.Add(name + ": its plugin didn't start (see the log)");
            }
            return started;
        }

        /// <summary>Other mods compiled against the crew mod: they still talk to the generation the game started with.</summary>
        private static List<string> CutOffMods() => Chainloader.PluginInfos.Values
            .Where(p => p.Instance && !Bridges.Contains(p.Metadata.GUID))
            .Where(p => p.Instance.GetType().Assembly is Assembly a && a != typeof(VirtualCrewManager).Assembly && a != typeof(Commands).Assembly
                && a.GetReferencedAssemblies().Any(r => r.Name == ModName || r.Name == CoreName))
            .Select(p => p.Metadata.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
    }
}
