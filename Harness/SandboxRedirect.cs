using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Redirects Application.persistentDataPath into the harness sandbox so the game, ModSaveBackups,
    /// SaveSlotsPlus and any other mod read and write saves there instead of the user's real folder.
    /// <see cref="VerifyOrAbort"/> is the safety interlock: if anything still resolves to the real
    /// folder, the game is quit before it can save.
    /// </summary>
    internal static class SandboxRedirect
    {
        private static string _sandbox;
        private static string _sandboxUnity; // forward slashes, as Unity returns it

        public static string RealPath { get; private set; }
        public static string SandboxPath => _sandbox;
        public static readonly List<string> Rewrites = new List<string>();

        public static void Apply(Harmony harmony, string sandboxDir, ManualLogSource log)
        {
            RealPath = Application.persistentDataPath;
            Directory.CreateDirectory(sandboxDir);
            _sandbox = Path.GetFullPath(sandboxDir).TrimEnd('\\', '/');
            _sandboxUnity = _sandbox.Replace('\\', '/');

            MethodInfo getter = AccessTools.PropertyGetter(typeof(Application), nameof(Application.persistentDataPath));
            harmony.Patch(getter, postfix: new HarmonyMethod(typeof(SandboxRedirect), nameof(PersistentDataPathPostfix)));

            log.LogInfo("persistentDataPath redirected: '" + RealPath + "' -> '" + Application.persistentDataPath + "'");
        }

        private static void PersistentDataPathPostfix(ref string __result)
        {
            if (_sandboxUnity != null) __result = _sandboxUnity;
        }

        /// <summary>
        /// Runs from Start (after every plugin's Awake). Rewrites static string fields that cached the
        /// real save folder before our patch ran, and refreshes the game's slot table.
        /// </summary>
        public static void FixUpCachedPaths(ManualLogSource log)
        {
            string realFwd = Normalize(RealPath);
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.IsDynamic || asm == typeof(SandboxRedirect).Assembly) continue;
                string location;
                try { location = asm.Location ?? ""; } catch { continue; }
                bool candidate = location.IndexOf("BepInEx", StringComparison.OrdinalIgnoreCase) >= 0
                    || asm.GetName().Name == "Assembly-CSharp";
                if (!candidate) continue;

                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types; }
                catch { continue; }

                foreach (Type t in types)
                {
                    if (t == null || t.ContainsGenericParameters) continue;
                    FieldInfo[] fields;
                    try { fields = t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly); }
                    catch { continue; }
                    foreach (FieldInfo f in fields)
                    {
                        if (f.FieldType != typeof(string) || f.IsLiteral) continue;
                        string value;
                        try { value = f.GetValue(null) as string; } catch { continue; }
                        if (string.IsNullOrEmpty(value)) continue;
                        if (!Normalize(value).StartsWith(realFwd, StringComparison.OrdinalIgnoreCase)) continue;
                        string rewritten = _sandboxUnity + value.Substring(RealPath.Length).Replace('\\', '/');
                        try
                        {
                            f.SetValue(null, rewritten);
                            string msg = t.FullName + "." + f.Name + ": '" + value + "' -> '" + rewritten + "'";
                            Rewrites.Add(msg);
                            log.LogInfo("Rewrote cached save path " + msg);
                        }
                        catch (Exception e)
                        {
                            log.LogError("Could not rewrite cached save path " + t.FullName + "." + f.Name + ": " + e.Message);
                        }
                    }
                }
            }

            RefreshSlotTable(log);
        }

        private static void RefreshSlotTable(ManualLogSource log)
        {
            if (SaveSlots.slotsActive == null) return;
            int count = 0;
            for (int i = 0; i < SaveSlots.slotsActive.Length; i++)
            {
                SaveSlots.slotsActive[i] = File.Exists(SaveSlots.GetSlotSavePath(i));
                if (SaveSlots.slotsActive[i]) count++;
            }
            SaveSlots.activeSlotsCount = count;
            log.LogInfo("Sandbox slot table refreshed: " + count + " active slot(s).");
        }

        /// <summary>Returns null when safe, otherwise the reason it is not.</summary>
        public static string Check()
        {
            string pdp = Normalize(Application.persistentDataPath);
            if (!pdp.Equals(Normalize(_sandbox), StringComparison.OrdinalIgnoreCase))
                return "Application.persistentDataPath is '" + Application.persistentDataPath + "'";
            string slotPath = Normalize(SaveSlots.GetSlotSavePath(0));
            if (!slotPath.StartsWith(Normalize(_sandbox) + "/", StringComparison.OrdinalIgnoreCase))
                return "SaveSlots.GetSlotSavePath(0) is '" + slotPath + "'";
            return null;
        }

        public static bool VerifyOrAbort(ManualLogSource log)
        {
            string problem;
            try { problem = Check(); }
            catch (Exception e) { problem = "check threw " + e; }
            if (problem == null) return true;
            log.LogFatal("SANDBOX REDIRECT FAILED (" + problem + "). Quitting to protect the real save folder.");
            Application.Quit();
            return false;
        }

        private static string Normalize(string p) => (p ?? "").Replace('\\', '/').TrimEnd('/');
    }
}
